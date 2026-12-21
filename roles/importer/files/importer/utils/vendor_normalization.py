"""Normalization helpers shared by the vendor importer modules (IP literals, any objects, ports, rulebase links)."""

from __future__ import annotations

import ipaddress
from typing import TYPE_CHECKING, Any, cast

import fwo_const
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from models.networkobject import NetworkObject
from models.rulebase_link import RulebaseLinkUidBased
from models.serviceobject import ServiceObject
from netaddr import AddrFormatError, IPAddress, IPNetwork

if TYPE_CHECKING:
    from models.management import Management

IPV4_VERSION = 4
IPV4_HOST_BITS = 32
IPV6_HOST_BITS = 128
PORT_MIN = 0
PORT_MAX = 65535
IP_RANGE_SEPARATOR = "-"
CREATED_OBJECT_COMMENT = "object created by FWO importer"
FQDN_NOTE_PREFIX = "fqdn: "
SOURCE_PORT_NOTE_PREFIX = "source ports (not imported): "


def host_network(address: IPAddress) -> IPNetwork:
    """Return the single-address network (/32 or /128) of an IP address."""
    host_bits = IPV4_HOST_BITS if address.version == IPV4_VERSION else IPV6_HOST_BITS
    return IPNetwork(f"{address}/{host_bits}")


def _parse_ip_range_literal(literal: str) -> tuple[IPAddress, IPAddress] | None:
    start_raw, end_raw = literal.split(IP_RANGE_SEPARATOR, 1)
    try:
        ip_start = IPAddress(start_raw.strip())
        ip_end = IPAddress(end_raw.strip())
    except (AddrFormatError, ValueError):
        return None
    if ip_start.version != ip_end.version or ip_start > ip_end:
        return None
    return ip_start, ip_end


def _parse_ip_network_literal(literal: str) -> tuple[IPAddress, IPAddress, bool] | None:
    try:
        network = IPNetwork(literal.strip())
    except (AddrFormatError, ValueError, TypeError):
        return None
    ip_start = IPAddress(network.first, network.version)
    ip_end = IPAddress(network.last, network.version)
    return ip_start, ip_end, network.size > 1


def network_object_from_ip_literal(
    literal: str, uid: str | None = None, name: str | None = None, comment: str | None = None
) -> NetworkObject | None:
    """
    Normalize an IP literal into a network object.

    Accepted literals are single addresses, CIDR prefixes, address/netmask pairs and ranges 'start-end', IPv4 or IPv6.

    Args:
        literal: The IP literal.
        uid: The uid of the object, the literal itself if not given.
        name: The name of the object, the literal itself if not given.
        comment: An optional comment.

    Returns:
        NetworkObject | None: The network object (host, network or ip_range), None if the literal is no IP literal.

    """
    literal = literal.strip()
    if not literal:
        return None
    obj_typ = "host"
    if IP_RANGE_SEPARATOR in literal:
        bounds = _parse_ip_range_literal(literal)
        if bounds is None:
            return None
        ip_start, ip_end = bounds
        if ip_start != ip_end:
            obj_typ = "ip_range"
    else:
        parsed = _parse_ip_network_literal(literal)
        if parsed is None:
            return None
        ip_start, ip_end, is_network = parsed
        if is_network:
            obj_typ = "network"
    return NetworkObject(
        obj_uid=uid or literal,
        obj_name=name or literal,
        obj_typ=obj_typ,
        obj_ip=host_network(ip_start),
        obj_ip_end=host_network(ip_end),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_any_network_object(uid: str, name: str, comment: str = CREATED_OBJECT_COMMENT) -> NetworkObject:
    """Create the network object for a vendor's 'any' address (the full IPv4 range, as in the other importers)."""
    return NetworkObject(
        obj_uid=uid,
        obj_name=name,
        obj_typ="network",
        obj_ip=IPNetwork(fwo_const.ANY_IP_START),
        obj_ip_end=IPNetwork(fwo_const.ANY_IP_END),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_fqdn_network_object(uid: str, name: str, fqdn: str | None, comment: str | None = None) -> NetworkObject:
    """
    Create a domain object. The normalized model has no field for the host name, so the comment names it: a change of
    the host name alone then shows as a change of the object.
    """
    fqdn_note = f"{FQDN_NOTE_PREFIX}{fqdn}" if fqdn else None
    return NetworkObject(
        obj_uid=uid,
        obj_name=name,
        obj_typ="domain",
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment="; ".join(text for text in (comment, fqdn_note) if text) or None,
    )


def create_dynamic_network_object(uid: str, name: str, comment: str | None = None) -> NetworkObject:
    """Create a network object whose addresses are not known statically (tags, regions, external lists, ...)."""
    return NetworkObject(
        obj_uid=uid,
        obj_name=name,
        obj_typ="dynamic_net_obj",
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_any_service_object(uid: str, name: str, comment: str = CREATED_OBJECT_COMMENT) -> ServiceObject:
    """Create the protocol-agnostic 'any' service (ip_proto -1 without ports)."""
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="simple",
        ip_proto=fwo_const.ANY_IP_PROTOCOL_ID,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def create_named_service_object(uid: str, name: str, comment: str | None = None) -> ServiceObject:
    """Create a service object without protocol and ports, e.g. for an application or a non-IP service."""
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="simple",
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def create_service_group(uid: str, name: str, member_refs: list[str], comment: str | None = None) -> ServiceObject:
    """Create a service group, member names are the member uids."""
    refs, names = join_refs_and_names([(member_ref, member_ref) for member_ref in member_refs])
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="group",
        svc_member_refs=refs or None,
        svc_member_names=names or None,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def add_source_port_note(comment: str | None, service_name: str, source_ports: str) -> str:
    """
    Note source ports in the comment of a service: the normalized model has no source ports, so the service
    matches more traffic than configured, which the comment and a warning make visible.
    """
    FWOLogger.warning(f"service '{service_name}' is restricted to source ports {source_ports}, which are not imported")
    note = f"{SOURCE_PORT_NOTE_PREFIX}{source_ports}"
    return f"{comment}; {note}" if comment else note


def parse_port_range(port_text: str) -> tuple[int, int]:
    """
    Parse a port or port range ('80', '1000-2000').

    Raises:
        FwoImporterError: If the text is no valid port or port range.

    Returns:
        tuple[int, int]: Start and end port, both equal for a single port.

    """
    start_raw, _, end_raw = port_text.strip().partition(IP_RANGE_SEPARATOR)
    try:
        port_start = int(start_raw)
        port_end = int(end_raw) if end_raw else port_start
    except ValueError:
        raise FwoImporterError(f"invalid port or port range '{port_text}'") from None
    if not PORT_MIN <= port_start <= port_end <= PORT_MAX:
        raise FwoImporterError(f"invalid port or port range '{port_text}'")
    return port_start, port_end


def build_ordered_rulebase_links(rulebases: list[tuple[str, bool]]) -> list[RulebaseLinkUidBased]:
    """
    Chain rulebases in processing order: the first one is the initial rulebase, each other one follows its predecessor.

    Args:
        rulebases: The rulebase uids in processing order, each with a flag whether it belongs to the super manager.

    Returns:
        list[RulebaseLinkUidBased]: The links of one gateway.

    """
    links: list[RulebaseLinkUidBased] = []
    previous_uid: str | None = None
    for rulebase_uid, is_global in rulebases:
        links.append(
            RulebaseLinkUidBased(
                from_rulebase_uid=previous_uid,
                to_rulebase_uid=rulebase_uid,
                link_type="ordered",
                is_initial=previous_uid is None,
                is_global=is_global,
                is_section=False,
            )
        )
        previous_uid = rulebase_uid
    return links


def join_refs_and_names(refs_and_names: list[tuple[str, str]]) -> tuple[str, str]:
    """
    Join (uid, name) pairs into the delimited refs and names of a rule field or group, each uid only once.

    The pairs are sorted by name (then uid), so that a changed order on the device does not show up as a change.

    Returns:
        tuple[str, str]: The joined uids and the joined names.

    """
    unique_pairs = dict(refs_and_names)
    sorted_pairs = sorted(unique_pairs.items(), key=lambda pair: (pair[1], pair[0]))
    refs = fwo_const.LIST_DELIMITER.join(uid for uid, _ in sorted_pairs)
    names = fwo_const.LIST_DELIMITER.join(name for _, name in sorted_pairs)
    return refs, names


def format_url_host(hostname: str) -> str:
    """
    The host part of a URL: an IPv6 address literal needs brackets, and the '%' of its zone id is encoded. Anything
    else (a name, an IPv4 address, a host already written with brackets or with a port) is kept as it is.
    """
    try:
        address = ipaddress.ip_address(hostname)
    except ValueError:
        return hostname
    if address.version == IPV4_VERSION:
        return hostname
    return f"[{hostname.replace('%', '%25')}]"


def get_gateway_uid(device: dict[str, Any]) -> str:
    """
    The gateway uid is the uid of the FWO device: the import maps gateways to devices by it.

    Raises:
        FwoImporterError: If the device has no uid.

    """
    gateway_uid = str(device.get("uid") or "")
    if not gateway_uid.strip():
        raise FwoImporterError(
            f"gateway '{device.get('name')}' has no uid; set the uid of the gateway, the import maps gateways by it"
        )
    return gateway_uid


def require_unique_gateway_uids(management: Management) -> None:
    """
    The import maps the gateways of a management to its devices by uid, all of its devices, also disabled ones. Two
    devices with the same uid (e.g. a cloned device) would receive each other's rulebase links.

    Raises:
        FwoImporterError: If two devices of the management share a uid.

    """
    device_names_by_uid: dict[str, str] = {}
    for device in management.devices:
        device_uid = str(device.get("uid") or "")
        if not device_uid.strip():
            continue  # an importable device without uid fails in get_gateway_uid
        device_name = str(device.get("name"))
        if device_uid in device_names_by_uid:
            raise FwoImporterError(
                f"gateways '{device_names_by_uid[device_uid]}' and '{device_name}' of management '{management.name}' "
                f"share the uid '{device_uid}'; give each gateway a uid of its own, the import maps gateways by it"
            )
        device_names_by_uid[device_uid] = device_name


def require_super_manager_flag(mgm_details: Management, super_manager_type_name: str) -> None:
    """
    The device type decides whether a management is a super manager, the import reads the stored flag. A management
    saved before its type could be a super manager (or with another type before) carries a flag that does not match
    its type: the import would read it in the wrong mode, so it stops with an instruction instead.

    Raises:
        FwoImporterError: If the stored flag or the sub-managements do not match the device type.

    """
    is_super_manager_type = mgm_details.device_type_name == super_manager_type_name
    if is_super_manager_type and not mgm_details.is_super_manager:
        raise FwoImporterError(
            f"management '{mgm_details.name}' of type '{mgm_details.device_type_name}' is not stored as super "
            "management; save it again in the management settings, which stores it as super management"
        )
    if not is_super_manager_type and mgm_details.is_super_manager:
        raise FwoImporterError(
            f"management '{mgm_details.name}' is stored as super management, but its type "
            f"'{mgm_details.device_type_name}' cannot be one; save it again in the management settings"
        )
    if not is_super_manager_type and mgm_details.sub_managers:
        raise FwoImporterError(
            f"management '{mgm_details.name}' has sub-managements, but only the type '{super_manager_type_name}' can "
            "have them; change its type to that in the management settings"
        )


def check_super_manager(
    mgm_details: Management,
    devices: list[dict[str, Any]],
    importable_sub_managers: list[Management],
    sub_management_type: str,
) -> None:
    """
    Check the setup of a super manager before importing it: no gateways of its own and a unique uid for it and each
    sub-manager that is imported.

    Raises:
        FwoImporterError: If the setup would lose gateways or put configs into the wrong management.

    """
    reject_super_manager_devices(mgm_details, devices, sub_management_type)
    require_manager_uids(mgm_details, importable_sub_managers)


def require_manager_uids(mgm_details: Management, importable_sub_managers: list[Management]) -> None:
    """
    The import assigns the configs of a super manager and its sub-managers to the managements by their uids, so
    missing or shared uids would put rulebases, rules and objects into the wrong management. A manager that is
    imported needs a uid of its own; it must not even share it with a disabled sub-manager, as the import skips the
    configs of disabled sub-managers by their uid. A disabled sub-manager may keep an empty uid.

    Raises:
        FwoImporterError: If an imported manager has no uid or shares it with another manager.

    """
    all_managers = [mgm_details, *mgm_details.sub_managers]
    for manager in [mgm_details, *importable_sub_managers]:
        if not manager.uid.strip():
            raise FwoImporterError(f"management '{manager.name}' has no uid; set a unique uid for it")
        sharing_manager = next(
            (other for other in all_managers if other is not manager and other.uid == manager.uid), None
        )
        if sharing_manager is not None:
            raise FwoImporterError(
                f"managements '{manager.name}' and '{sharing_manager.name}' share the uid '{manager.uid}'"
            )


def reject_super_manager_devices(
    mgm_details: Management, devices: list[dict[str, Any]], sub_management_type: str
) -> None:
    """
    A super manager imports only the gateways of its sub-managers, so gateways of its own would silently be lost.

    Raises:
        FwoImporterError: If the super manager has gateways to import.

    """
    if devices:
        raise FwoImporterError(
            f"super management '{mgm_details.name}' has gateways of its own, but it imports only the gateways of its "
            f"sub-managements; for a stand-alone management use the type '{sub_management_type}' without a super "
            "management"
        )


def dict_list(value: object) -> list[dict[str, Any]]:
    """Return the dict elements of a JSON list (a single dict as list of one), nothing for any other value."""
    if isinstance(value, dict):
        return [cast("dict[str, Any]", value)]
    if not isinstance(value, list):
        return []
    return [cast("dict[str, Any]", item) for item in cast("list[object]", value) if isinstance(item, dict)]
