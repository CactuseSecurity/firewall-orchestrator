"""
Turns the native configuration of an F5 BIG-IP into config items.

One item per virtual server with everything it uses (pool, members and monitors, iRules, LTM policies, profiles,
persistence, SNAT pool, data groups), and one per self IP address, route, SNAT and NAT:

- uid: '<kind>:<full path>', scope: partition and folder
- match: destination, protocol and restrictions of a virtual server; address, network or origins of the other kinds
- action: pool of a virtual server, otherwise its iRules and policies; port lockdown, gateway or translation
- owner: external app id from the metadata entry 'owner' or a line 'owner: <id>' of the description
- attributes: kind and, depending on it, protocol, pool, members, irules, policies, snat, metadata
- raw: the object and the objects it uses, without volatile values and secrets
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from fw_modules.f5bigip15ff.f5_address import (
    ANY,
    format_address,
    format_endpoint,
    format_port,
    get_folder,
    get_name,
    is_any_source,
    split_destination,
)
from fw_modules.f5bigip15ff.f5_cleaner import NO_VALUE, clean_object, has_value
from fw_modules.f5bigip15ff.f5_sections import (
    SectionBuilder,
    entry_path,
    find_policy_values,
    format_member,
    path_list,
)
from fwo_log import FWOLogger
from models.generic_config import GenericConfigItem
from utils.generic_items import as_dict, extract_owner
from utils.vendor_normalization import dict_list

if TYPE_CHECKING:
    from collections.abc import Callable

    from fw_modules.f5bigip15ff.f5_models import F5NativeConfig

OWNER_METADATA_NAME = "owner"
KIND_VIRTUAL = "virtual"
KIND_SELF_IP = "self-ip"
KIND_ROUTE = "route"
KIND_SNAT = "snat"
KIND_NAT = "nat"
AUTOMAP = "automap"
DISABLED_VALUES = (False, "no", "false", "disabled")
# virtual servers without pool that handle the traffic themselves
FORWARDING_ACTIONS = {
    "ipForward": "forward (ip)",
    "l2Forward": "forward (layer 2)",
    "reject": "reject",
    "internal": "internal",
    "dhcpRelay": "dhcp relay",
}
MAX_LOGGED_REFERENCES = 10


def text_of(value: object) -> str:
    """A setting as text, empty if it is missing, empty or 'none'."""
    return str(value) if has_value(value) else ""


def is_enabled(native_object: dict[str, Any]) -> bool:
    """Objects have either 'enabled' or 'disabled', depending on the kind as boolean or text; neither means enabled."""
    return native_object.get("disabled") is not True and native_object.get("enabled", True) not in DISABLED_VALUES


def get_metadata(cleaned: dict[str, Any]) -> dict[str, str]:
    return {str(entry.get("name", "")): str(entry.get("value") or "") for entry in dict_list(cleaned.get("metadata"))}


def find_owner(native_object: dict[str, Any]) -> str | None:
    """External app id of the owner: metadata entry 'owner', otherwise a description line 'owner: <id>'."""
    for name, value in get_metadata(native_object).items():
        if name.strip().lower() == OWNER_METADATA_NAME and value.strip():
            return value.strip()
    return extract_owner(str(native_object.get("description") or ""))


def without_empty(values: dict[str, Any]) -> dict[str, Any]:
    return {key: value for key, value in values.items() if value not in (None, "", [], {})}


def build_item(
    kind: str, native_object: dict[str, Any], effect: tuple[str, str], attributes: dict[str, Any], raw: dict[str, Any]
) -> GenericConfigItem:
    """Build the item of an object; effect holds match and action."""
    full_path = entry_path(native_object)
    match, action = effect
    return GenericConfigItem(
        uid=f"{kind}:{full_path}",
        name=str(native_object.get("name") or get_name(full_path)),
        scope=get_folder(full_path).strip("/"),
        enabled=is_enabled(native_object),
        match=match,
        action=action,
        description=text_of(native_object.get("description")) or None,
        owner=find_owner(native_object),
        attributes={"kind": kind, **without_empty(attributes)},
        raw=without_empty(raw),
    )


def describe_vlans(native_object: dict[str, Any]) -> str:
    """The VLANs an object is restricted to, empty if it applies to all of them."""
    vlans = ", ".join(path_list(native_object.get("vlans")))
    if native_object.get("vlansEnabled") is True:
        return f" on {vlans or 'no vlan'}"
    return f" except on {vlans}" if vlans else ""


def describe_criteria(criteria: dict[str, Any]) -> str:
    """Destination given by traffic matching criteria, i.e. by address or port lists."""
    address_list = text_of(criteria.get("destinationAddressList"))
    port_list = text_of(criteria.get("destinationPortList"))
    address, _, mask = str(criteria.get("destinationAddressInline") or ANY).partition("/")
    address_text = format_address(address, mask)
    port = str(criteria.get("destinationPortInline") or "")
    if not address_list and not port_list:
        return format_endpoint(address_text, port)
    return " ".join(
        [
            f"address list {address_list}" if address_list else address_text,
            f"port list {port_list}" if port_list else f"port {format_port(port)}",
        ]
    )


class ItemBuilder:
    """Builds the config items of all kinds."""

    def __init__(self, native_config: F5NativeConfig) -> None:
        self.native_config = native_config
        self.sections = SectionBuilder(native_config)

    def build_items(self) -> list[GenericConfigItem]:
        """All items, virtual servers first, those of each kind sorted by path."""
        native = self.native_config
        kinds: list[tuple[list[dict[str, Any]], Callable[[dict[str, Any]], GenericConfigItem]]] = [
            (native.virtuals, self.build_virtual),
            (native.self_ips, self.build_self_ip),
            (native.routes, self.build_route),
            (native.snats, self.build_snat),
            (native.nats, self.build_nat),
        ]
        return [build(entry) for entries, build in kinds for entry in sorted(entries, key=entry_path)]

    def _members(self, pool_path: str) -> list[str]:
        pool = self.sections.pool(pool_path) if pool_path else None
        return [format_member(member) for member in dict_list(as_dict(pool).get("members"))]

    def _describe_virtual(self, virtual: dict[str, Any], criteria: dict[str, Any] | None) -> tuple[str, bool]:
        """Match of a virtual server, and whether its virtual address is enabled."""
        address_enabled = True
        if criteria is not None:
            destination = describe_criteria(criteria)
            source = text_of(criteria.get("sourceAddressList")) or text_of(criteria.get("sourceAddressInline"))
        else:
            address_object, address, port = split_destination(
                str(virtual.get("destination") or ""), self.native_config.virtual_addresses
            )
            address_enabled = address_object is None or is_enabled(address_object)
            destination = format_endpoint(format_address(address, str(virtual.get("mask") or "")), port)
            source = text_of(virtual.get("source"))
        restriction = "" if is_any_source(source) else f" from {source}"
        protocol = text_of(virtual.get("ipProtocol")) or ANY
        return f"{destination} {protocol}{restriction}{describe_vlans(virtual)}", address_enabled

    def _virtual_raw(
        self, virtual: dict[str, Any], cleaned: dict[str, Any], criteria: dict[str, Any] | None
    ) -> dict[str, Any]:
        """The virtual server and everything it uses."""
        native, sections = self.native_config, self.sections
        irule_paths = path_list(virtual.get("rules"))
        policies = sections.policy_sections(self._policy_paths(cleaned))
        pool_path = text_of(virtual.get("pool"))
        further_pools = {
            *find_policy_values(policies, "actions", "pool"),
            *sections.find_in_irules(irule_paths, "pool", native.pools),
            *(entry_path(pool) for pool in dict_list(virtual.get("clonePools"))),
            text_of(virtual.get("lastHopPool")),
        } - {"", pool_path}
        snatpool_path = text_of(as_dict(virtual.get("sourceAddressTranslation")).get("pool"))
        address_object = split_destination(str(virtual.get("destination") or ""), native.virtual_addresses)[0]
        return {
            "virtual": {key: value for key, value in cleaned.items() if key not in ("profiles", "policies")},
            "virtual_address": clean_object(address_object) if address_object and criteria is None else None,
            "pool": sections.pool(pool_path) if pool_path else None,
            "further_pools": sections.pools(sorted(further_pools)),
            "irules": sections.irules(irule_paths),
            "policies": policies,
            "profiles": self._profiles(cleaned),
            "persistence": self._persistence(cleaned),
            "snatpool": sections.simple("SNAT pool", snatpool_path, native.snatpools) if snatpool_path else None,
            "datagroups": sections.data_groups(irule_paths, policies),
            **self._criteria_raw(criteria),
        }

    @staticmethod
    def _policy_paths(cleaned_virtual: dict[str, Any]) -> list[str]:
        return sorted(entry_path(policy) for policy in dict_list(cleaned_virtual.get("policies")))

    def _profiles(self, cleaned_virtual: dict[str, Any]) -> list[dict[str, Any]]:
        result: list[dict[str, Any]] = []
        for reference in sorted(dict_list(cleaned_virtual.get("profiles")), key=entry_path):
            path = entry_path(reference)
            profile = self.sections.typed("profile", path, self.native_config.profiles) or {"name": path}
            result.append({**profile, "context": reference.get("context")})
        return result

    def _persistence(self, cleaned_virtual: dict[str, Any]) -> list[dict[str, Any]]:
        """The persistence profiles; the fallback one is only a path."""
        paths = [entry_path(reference) for reference in dict_list(cleaned_virtual.get("persist"))]
        paths.append(text_of(cleaned_virtual.get("fallbackPersistence")))
        sections = [self.sections.typed("persistence", path, self.native_config.persistence) for path in paths if path]
        return [section for section in sections if section is not None]

    def _criteria_raw(self, criteria: dict[str, Any] | None) -> dict[str, Any]:
        """Traffic matching criteria with the content of their address and port lists."""
        if criteria is None:
            return {}
        native = self.native_config
        address_lists: list[dict[str, Any]] = []
        for key in ("destinationAddressList", "sourceAddressList"):
            if path := text_of(criteria.get(key)):
                address_lists += self.sections.lists("address list", path, native.address_lists, "addressLists")
        port_list = text_of(criteria.get("destinationPortList"))
        return {
            "traffic_matching_criteria": criteria,
            "address_lists": address_lists,
            "port_lists": self.sections.lists("port list", port_list, native.port_lists, "portLists")
            if port_list
            else [],
        }

    def build_virtual(self, virtual: dict[str, Any]) -> GenericConfigItem:
        criteria_path = text_of(virtual.get("trafficMatchingCriteria"))
        criteria = (
            self.sections.simple(
                "traffic matching criteria", criteria_path, self.native_config.traffic_matching_criteria
            )
            if criteria_path
            else None
        )
        match, address_enabled = self._describe_virtual(virtual, criteria)
        cleaned = clean_object(virtual)
        pool = text_of(virtual.get("pool"))
        irules = path_list(virtual.get("rules"))
        policies = self._policy_paths(cleaned)
        translation = as_dict(virtual.get("sourceAddressTranslation"))
        attributes = {
            "protocol": text_of(virtual.get("ipProtocol")),
            "pool": pool,
            "members": self._members(pool),
            "irules": irules,
            "policies": policies,
            "snat": text_of(translation.get("pool")) or text_of(translation.get("type")) or NO_VALUE,
            "metadata": get_metadata(cleaned),
        }
        action = describe_virtual_action(virtual, pool, irules, policies)
        raw = self._virtual_raw(virtual, cleaned, criteria)
        item = build_item(KIND_VIRTUAL, virtual, (match, action), attributes, raw)
        item.enabled = item.enabled and address_enabled
        return item

    def build_self_ip(self, self_ip: dict[str, Any]) -> GenericConfigItem:
        vlan = text_of(self_ip.get("vlan"))
        match = str(self_ip.get("address", "")) + (f" on {vlan}" if vlan else "")
        return build_item(
            KIND_SELF_IP, self_ip, (match, describe_port_lockdown(self_ip)), {}, {KIND_SELF_IP: clean_object(self_ip)}
        )

    def build_route(self, route: dict[str, Any]) -> GenericConfigItem:
        pool = text_of(route.get("pool"))
        return build_item(
            KIND_ROUTE,
            route,
            (str(route.get("network", "")), describe_route_target(route)),
            {"pool": pool, "members": self._members(pool)},
            {KIND_ROUTE: clean_object(route), "pool": self.sections.pool(pool) if pool else None},
        )

    def build_snat(self, snat: dict[str, Any]) -> GenericConfigItem:
        cleaned = clean_object(snat)
        snatpool = text_of(snat.get("snatpool"))
        is_automap = snat.get("automap") is True
        translation = AUTOMAP if is_automap else snatpool or text_of(snat.get("translation")) or NO_VALUE
        match = (", ".join(path_list(snat.get("origins"))) or ANY) + describe_vlans(snat)
        return build_item(
            KIND_SNAT,
            snat,
            (match, f"translate to {translation}"),
            {"snat": translation, "metadata": get_metadata(cleaned)},
            {
                KIND_SNAT: cleaned,
                "snatpool": self.sections.simple("SNAT pool", snatpool, self.native_config.snatpools)
                if snatpool
                else None,
            },
        )

    def build_nat(self, nat: dict[str, Any]) -> GenericConfigItem:
        translation = text_of(nat.get("translationAddress")) or NO_VALUE
        match = str(nat.get("originatingAddress", "")) + describe_vlans(nat)
        return build_item(
            KIND_NAT, nat, (match, f"translate to {translation}"), {"snat": translation}, {KIND_NAT: clean_object(nat)}
        )


def describe_virtual_action(virtual: dict[str, Any], pool: str, irules: list[str], policies: list[str]) -> str:
    """What a virtual server does: its pool, otherwise forwarding or rejecting, otherwise its iRules and policies."""
    if pool:
        return f"pool {pool}"
    for key, action in FORWARDING_ACTIONS.items():
        if virtual.get(key) is True:
            return action
    parts = [f"{label} {', '.join(paths)}" for label, paths in (("iRules", irules), ("policies", policies)) if paths]
    return "; ".join(parts) or NO_VALUE


def describe_port_lockdown(self_ip: dict[str, Any]) -> str:
    """The services a self IP address accepts: none without 'allowService', otherwise 'all' or a list."""
    allowed = self_ip.get("allowService")
    services = [allowed] if isinstance(allowed, str) else path_list(allowed)
    return f"allow {', '.join(services) or NO_VALUE}"


def describe_route_target(route: dict[str, Any]) -> str:
    if route.get("blackhole") is True:
        return "blackhole"
    targets = (("gateway", "gw"), ("pool", "pool"), ("interface", "tmInterface"))
    return next((f"{label} {route[key]}" for label, key in targets if has_value(route.get(key))), NO_VALUE)


def build_config_items(native_config: F5NativeConfig) -> list[GenericConfigItem]:
    """Build the config items of a device and log references that could not be resolved."""
    builder = ItemBuilder(native_config)
    items = builder.build_items()
    unresolved = sorted(builder.sections.unresolved)
    if unresolved:
        FWOLogger.warning(
            f"f5: {len(unresolved)} used objects were not found in the configuration read, their content is missing in "
            f"the config items: {', '.join(unresolved[:MAX_LOGGED_REFERENCES])}"
        )
    return items
