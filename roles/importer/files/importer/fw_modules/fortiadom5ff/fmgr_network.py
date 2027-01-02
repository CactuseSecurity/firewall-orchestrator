from __future__ import annotations

import ipaddress
from typing import Any

from fw_modules.fortiadom5ff.fmgr_consts import nw_obj_types
from fw_modules.fortiadom5ff.fmgr_zone import find_zones_in_normalized_config
from fwo_base import sort_and_join_refs
from fwo_const import ANY_IP_END, ANY_IP_START, LIST_DELIMITER, NAT_POSTFIX
from fwo_exceptions import FwoImporterErrorInconsistenciesError
from fwo_log import FWOLogger
from services.service_provider import ServiceProvider

# vip types whose nat target is neither in mappedip nor in realservers (e.g. fqdn vips use mapped-addr)
VIP_TYPES_WITH_OTHER_NAT_TARGET = frozenset({"fqdn", "access-proxy"})
REAL_SERVER_STATUS_DISABLED = "disable"

IPV6_OBJECT_TYPE_SUFFIXES = (
    "firewall/address6",
    "firewall/addrgrp6",
    "firewall/ippool6",
    "firewall/vipgrp6",
)


def normalize_network_objects(
    native_config: dict[str, Any],
    normalized_config_adom: dict[str, Any],
    normalized_config_global: dict[str, Any],
    nw_obj_types: list[str],
) -> None:
    nw_objects: list[dict[str, Any]] = []

    if "objects" not in native_config:
        return  # no objects to normalize
    # objects dicts have type as toplevel key due to rewrite_native_config_obj_type_as_key
    for current_obj_type in native_config["objects"]:
        if not (current_obj_type in nw_obj_types and "data" in native_config["objects"][current_obj_type]):
            continue
        for obj_orig in native_config["objects"][current_obj_type]["data"]:
            normalize_network_object(
                obj_orig,
                nw_objects,
                normalized_config_adom,
                normalized_config_global,
                native_config["objects"],
                current_obj_type,
            )

    if native_config.get("is-super-manager", False):
        # finally add "Original" network object for natting (only in global domain)
        original_obj_name = "Original"
        original_obj_uid = "Original"
        nw_objects.append(
            create_network_object(
                name=original_obj_name,
                obj_type="network",
                ip=ANY_IP_START,
                ip_end=ANY_IP_END,
                uid=original_obj_uid,
                zone="global",
                color="black",
                comment='"original" network object created by FWO importer for NAT purposes',
            )
        )

    normalized_config_adom.update({"network_objects": nw_objects})


def get_obj_member_refs_list(
    obj_orig: dict[str, Any], native_config_objects: dict[str, Any], current_obj_type: str
) -> list[str]:
    obj_member_refs_list: list[str] = []
    for member_name in obj_orig["member"]:
        for obj_type in native_config_objects:
            if exclude_object_types_in_member_ref_search(obj_type, current_obj_type):
                continue
            for potential_member in native_config_objects[obj_type]["data"]:
                if potential_member["name"] == member_name:
                    obj_member_refs_list.append(potential_member.get("uuid", potential_member["name"]))  # noqa: PERF401
    if len(obj_member_refs_list) != len(obj_orig["member"]):
        raise FwoImporterErrorInconsistenciesError(
            f"Member inconsistent for object {obj_orig['name']}, found members={obj_orig['member']!s} and member_refs={obj_member_refs_list!s}"
        )
    return obj_member_refs_list


def exclude_object_types_in_member_ref_search(obj_type: str, current_obj_type: str) -> bool:
    # TODO: expand for all kinds of missmatches in group and member
    skip_member_ref_loop = False
    if current_obj_type.endswith("firewall/addrgrp") and obj_type.endswith("firewall/ippool"):
        skip_member_ref_loop = True
    return skip_member_ref_loop


def get_native_obj_type(object_type: str) -> str:
    for native_obj_type in nw_obj_types:
        if object_type.endswith(native_obj_type):
            return native_obj_type
    return "unknown"


def normalize_network_object(
    obj_orig: dict[str, Any],
    nw_objects: list[dict[str, Any]],
    normalized_config_adom: dict[str, Any],
    normalized_config_global: dict[str, Any],
    native_config_objects: dict[str, Any],
    current_obj_type: str,
) -> None:
    obj: dict[str, Any] = {}
    obj.update({"obj_name": obj_orig["name"]})
    # Retain this only while rules are normalized. FwConfigNormalized discards unknown fields before persistence.
    obj.update({"_ip_version": 6 if current_obj_type.endswith(IPV6_OBJECT_TYPE_SUFFIXES) else 4})
    if "subnet" in obj_orig:  # ipv4 object
        _parse_subnet(obj, obj_orig)
    elif "ip6" in obj_orig:  # ipv6 object
        normalize_network_object_ipv6(obj_orig, obj)
    elif "member" in obj_orig:  # addrgrp4, TODO for addrgrp6 change obj_typ to 'group_v6' and adjust obj_member_refs
        member_name_list: list[str] = obj_orig["member"]
        member_ref_list: list[str] = get_obj_member_refs_list(obj_orig, native_config_objects, current_obj_type)
        sorted_member_refs, sorted_member_names = sort_and_join_refs(
            list(zip(member_ref_list, member_name_list, strict=False))
        )
        obj.update({"obj_typ": "group"})
        obj.update({"obj_member_names": sorted_member_names})
        obj.update({"obj_member_refs": sorted_member_refs})
    elif "startip" in obj_orig:  # ippool object
        obj.update({"obj_typ": "ip_range"})
        obj.update({"obj_ip": obj_orig["startip"]})
        obj.update({"obj_ip_end": obj_orig["endip"]})
    elif "start-ip" in obj_orig:  # standard ip range object
        obj.update({"obj_typ": "ip_range"})
        obj.update({"obj_ip": obj_orig["start-ip"]})
        obj.update({"obj_ip_end": obj_orig["end-ip"]})
    elif "extip" in obj_orig:  # vip object, simplifying to a single ip
        normalize_vip_object(obj_orig, obj, nw_objects)
    elif "wildcard-fqdn" in obj_orig or "fqdn" in obj_orig:  # domain or wildcard-domain
        obj.update({"obj_typ": "domain"})
        obj.update({"obj_ip": None})
        obj.update({"obj_ip_end": None})
    elif "q_origin_key" in obj_orig:
        obj.update({"obj_typ": "dynamic_net_obj"})
        obj.update({"obj_ip": None})
        obj.update({"obj_ip_end": None})
    else:  # unknown types
        obj.update({"obj_typ": "network"})
        obj.update({"obj_ip": ANY_IP_START})
        obj.update({"obj_ip_end": ANY_IP_END})

    # if obj_ip_end is not define, set it to obj_ip (assuming host)
    if obj.get("obj_ip_end") is None and obj.get("obj_typ") == "host":
        obj["obj_ip_end"] = obj.get("obj_ip")

    obj.update({"obj_comment": obj_orig.get("comment")})
    # TODO: deal with all other colors (will be currently ignored)
    # we would need a list of fortinet color codes, maybe:
    # https://community.fortinet.com/t5/Support-Forum/Object-color-codes-for-CLI/td-p/249479
    obj.update({"obj_color": "black"})

    obj.update(
        {"obj_uid": obj_orig.get("uuid", obj_orig["name"])}
    )  # using name as fallback, but this should not happen

    associated_interfaces = find_zones_in_normalized_config(
        obj_orig.get("associated-interface", []), normalized_config_adom, normalized_config_global
    )
    obj.update({"obj_zone": LIST_DELIMITER.join(associated_interfaces)})
    obj.update({"obj_native_type": get_native_obj_type(current_obj_type)})

    nw_objects.append(obj)


def _parse_subnet(obj: dict[str, Any], obj_orig: dict[str, Any]) -> None:
    ipa = ipaddress.ip_network(str(obj_orig["subnet"][0]) + "/" + str(obj_orig["subnet"][1]))
    if ipa.num_addresses > 1:
        obj.update({"obj_typ": "network"})
    else:
        obj.update({"obj_typ": "host"})
    obj.update({"obj_ip": str(ipa.network_address)})
    obj.update({"obj_ip_end": str(ipa.broadcast_address)})


def normalize_network_object_ipv6(obj_orig: dict[str, Any], obj: dict[str, Any]) -> None:
    ipa = ipaddress.ip_network(obj_orig["ip6"])
    if ipa.num_addresses > 1:
        obj.update({"obj_typ": "network"})
    else:
        obj.update({"obj_typ": "host"})
    obj.update({"obj_ip": str(ipa.network_address)})
    obj.update({"obj_ip_end": str(ipa.broadcast_address)})


def normalize_vip_object(obj_orig: dict[str, Any], obj: dict[str, Any], nw_objects: list[dict[str, Any]]) -> None:
    obj.update({"obj_typ": "host"})
    if "extip" not in obj_orig or len(obj_orig["extip"]) == 0:
        FWOLogger.error("vip (extip): found empty extip field for " + obj_orig["name"])
        return

    if len(obj_orig["extip"]) > 1:
        FWOLogger.warning("vip (extip): found more than one extip, just using the first one for " + obj_orig["name"])
    set_ip_in_obj(obj, obj_orig["extip"][0])  # resolving nat range if there is one
    nat_obj: dict[str, Any] = {}
    nat_obj.update({"obj_typ": "host"})
    nat_obj.update({"obj_color": "black"})
    nat_obj.update({"obj_comment": "FWO-auto-generated nat object for VIP"})
    if "obj_ip_end" in obj:  # this obj is a range - include the end ip in name and uid as well to avoid akey conflicts
        nat_obj.update({"obj_ip_end": str(obj["obj_ip_end"])})

    normalize_vip_object_nat_ip(obj_orig, obj, nat_obj)

    obj_zone = get_vip_zone(obj_orig)
    if "obj_nat_ip" in obj:  # classic vip: a mapped ip was found
        _finalize_vip_nat_object(obj, nat_obj, nw_objects, obj_zone)
        return

    # no mappedip: for virtual server (load balancer) vips the nat targets are in realservers instead
    if normalize_vip_real_servers(obj_orig, obj, nw_objects, obj_zone):
        return

    report_vip_without_nat_target(obj_orig)


def _finalize_vip_nat_object(
    obj: dict[str, Any], nat_obj: dict[str, Any], nw_objects: list[dict[str, Any]], obj_zone: str
) -> None:
    if "obj_ip_end" not in nat_obj:
        nat_obj.update({"obj_ip_end": str(obj["obj_nat_ip"])})
    nat_obj.update({"obj_zone": obj_zone})
    # rare case when a destination nat is down for two different orig ips to the same dest ip
    append_nat_object_if_new(nat_obj, nw_objects)


def append_nat_object_if_new(nat_obj: dict[str, Any], nw_objects: list[dict[str, Any]]) -> None:
    """Appends an auto-generated nat object unless an object with the same uid was already created."""
    nat_obj_uid = nat_obj["obj_uid"]
    if any(nw_obj.get("obj_uid") == nat_obj_uid for nw_obj in nw_objects):
        return
    nw_objects.append(nat_obj)


def get_vip_zone(obj_orig: dict[str, Any]) -> str:
    if (
        "associated-interface" in obj_orig and len(obj_orig["associated-interface"]) > 0
    ):  # and obj_orig['associated-interface'][0] != 'any':
        return str(obj_orig["associated-interface"][0])
    return "global"


def normalize_vip_real_servers(
    obj_orig: dict[str, Any], obj: dict[str, Any], nw_objects: list[dict[str, Any]], obj_zone: str
) -> bool:
    """
    Normalizes the realservers of a virtual server vip into one host object per real server.

    Returns True if at least one real server could be normalized. The uids of the created objects
    are kept on the vip object so the nat rule parser can use them as translated destinations.
    """
    real_server_ips = extract_real_server_ips(obj_orig)
    if len(real_server_ips) == 0:
        return False

    real_server_refs: list[str] = []
    for real_server_ip in real_server_ips:
        real_server_obj: dict[str, Any] = {
            "obj_typ": "host",
            "obj_color": "black",
            "obj_comment": "FWO-auto-generated nat object for VIP real server",
            "obj_zone": obj_zone,
        }
        set_ip_in_obj(real_server_obj, real_server_ip)
        if "obj_ip_end" not in real_server_obj:
            real_server_obj.update({"obj_ip_end": str(real_server_obj["obj_ip"])})
        real_server_obj.update({"obj_name": f"{real_server_obj['obj_ip']}{NAT_POSTFIX}"})
        real_server_obj.update({"obj_uid": str(real_server_obj["obj_name"])})

        if real_server_obj["obj_uid"] not in real_server_refs:
            real_server_refs.append(str(real_server_obj["obj_uid"]))
        # several vips may share the same real server, or a classic vip may map to the same ip
        append_nat_object_if_new(real_server_obj, nw_objects)

    # working-only key, dropped when the dict is validated into the NetworkObject model
    obj.update({"obj_nat_real_server_refs": real_server_refs})
    return True


def extract_real_server_ips(obj_orig: dict[str, Any]) -> list[str]:
    real_server_entries: list[Any] = obj_orig.get("realservers") or []
    real_server_ips: list[str] = []
    for real_server in real_server_entries:
        real_server_ip = extract_real_server_ip(real_server, obj_orig["name"])
        if real_server_ip is not None:
            real_server_ips.append(real_server_ip)
    return real_server_ips


def extract_real_server_ip(real_server: Any, vip_name: str) -> str | None:
    """
    Returns the ip of a usable real server, or None for entries that cannot be a nat target.

    Skipped are malformed entries, disabled real servers and entries without a valid ip. Real servers
    of type address keep the placeholder ip 0.0.0.0, so unspecified addresses are skipped as well.
    """
    get_field = getattr(real_server, "get", None)  # tolerates entries that are not dicts
    if not callable(get_field):
        return None
    if get_field("status") == REAL_SERVER_STATUS_DISABLED:
        FWOLogger.debug(f"vip (realservers): skipping disabled real server of {vip_name}")
        return None
    real_server_ip = str(get_field("ip") or "").strip()
    try:
        parsed_ip = ipaddress.ip_address(real_server_ip)
    except ValueError:
        FWOLogger.debug(f"vip (realservers): skipping real server with invalid ip '{real_server_ip}' of {vip_name}")
        return None
    if parsed_ip.is_unspecified:
        FWOLogger.debug(f"vip (realservers): skipping real server without ip (e.g. type address) of {vip_name}")
        return None
    return real_server_ip


def has_other_nat_target(obj_orig: dict[str, Any]) -> bool:
    """Returns True for vips whose nat target lives outside mappedip and realservers (e.g. fqdn vips)."""
    return obj_orig.get("type") in VIP_TYPES_WITH_OTHER_NAT_TARGET or bool(obj_orig.get("mapped-addr"))


def report_vip_without_nat_target(obj_orig: dict[str, Any]) -> None:
    vip_name = obj_orig["name"]
    if has_other_nat_target(obj_orig):
        FWOLogger.debug(f"vip: {vip_name} has its nat target outside mappedip and realservers, not normalized")
        return

    description = f"vip: found no nat target (neither mappedip nor realservers) for {vip_name} - nat info is missing"
    FWOLogger.warning(description)
    import_state = ServiceProvider().get_global_state().import_state
    import_state.api_call.create_data_issue(
        obj_name=vip_name,
        mgm_id=import_state.state.mgm_details.current_mgm_id,
        import_id=import_state.state.import_id,
        severity=1,
        description=description,
    )


def normalize_vip_object_nat_ip(obj_orig: dict[str, Any], obj: dict[str, Any], nat_obj: dict[str, Any]) -> None:
    # now dealing with the nat ip obj (mappedip)
    if "mappedip" not in obj_orig or len(obj_orig["mappedip"]) == 0:
        FWOLogger.debug("vip (mappedip): found empty mappedip field for " + obj_orig["name"])
        return

    if len(obj_orig["mappedip"]) > 1:
        FWOLogger.warning(
            "vip (mappedip): found more than one mappedip, just using the first one for " + obj_orig["name"]
        )
    nat_ip = obj_orig["mappedip"][0]
    set_ip_in_obj(nat_obj, str(nat_ip))
    obj.update({"obj_nat_ip": str(nat_obj["obj_ip"])})  # save nat ip in vip obj
    if (
        "obj_ip_end" in nat_obj
    ):  # this nat obj is a range - include the end ip in name and uid as well to avoid akey conflicts
        obj.update({"obj_nat_ip_end": str(nat_obj["obj_ip_end"])})  # save nat ip in vip obj
        nat_obj.update({"obj_name": nat_obj["obj_ip"] + "-" + nat_obj["obj_ip_end"] + NAT_POSTFIX})
    else:
        obj.update({"obj_nat_ip_end": str(nat_obj["obj_ip"])})  # assuming host with obj_nat_ip_end = obj_nat_ip
        nat_obj.update({"obj_name": nat_obj["obj_ip"] + NAT_POSTFIX})
    nat_obj.update({"obj_uid": nat_obj["obj_name"]})
    ###### range handling


def set_ip_in_obj(nw_obj: dict[str, Any], ip: str) -> None:
    # sets start and end ip in nw_obj for a range, or just the ip for a host - clearing any
    # previously set obj_ip_end so a stale range end can't leak in from an earlier ip in nw_obj
    if "-" in ip:  # dealing with range
        ip_start, ip_end = ip.split("-")
        nw_obj.update({"obj_ip": str(ip_start)})
        if ip_end != ip_start:
            nw_obj.update({"obj_ip_end": str(ip_end)})
        else:
            nw_obj.pop("obj_ip_end", None)
    else:
        nw_obj.update({"obj_ip": str(ip)})
        nw_obj.pop("obj_ip_end", None)


# for members of groups, the name of the member obj needs to be fetched separately (starting from API v1.?)
def resolve_nw_uid_to_name(uid: str, nw_objects: list[dict[str, Any]]) -> str:
    # return name of nw_objects element where obj_uid = uid
    for obj in nw_objects:
        if obj["obj_uid"] == uid:
            return obj["obj_name"]
    return 'ERROR: uid "' + uid + '" not found'


def add_member_names_for_nw_group(idx: int, nw_objects: list[dict[str, Any]]) -> None:
    group = nw_objects.pop(idx)
    if group["obj_member_refs"] == "" or group["obj_member_refs"] is None:
        group["obj_member_names"] = None
        group["obj_member_refs"] = None
    else:
        member_names = ""
        obj_member_refs = group["obj_member_refs"].split(LIST_DELIMITER)
        for ref in obj_member_refs:
            member_name = resolve_nw_uid_to_name(ref, nw_objects)
            member_names += member_name + LIST_DELIMITER
        group["obj_member_names"] = member_names[:-1]
    nw_objects.insert(idx, group)


def create_network_object(
    name: str, obj_type: str, ip: str, ip_end: str | None, uid: str, color: str, comment: str | None, zone: str | None
) -> dict[str, Any]:
    return {
        "obj_name": name,
        "obj_typ": obj_type,
        "obj_ip": ip,
        "obj_ip_end": ip_end,
        "obj_uid": uid,
        "obj_color": color,
        "obj_comment": comment,
        "obj_zone": zone,
    }


def get_nw_obj(nat_obj_name: str, nwobjects: list[dict[str, Any]]) -> dict[str, Any] | None:
    for obj in nwobjects:
        if "obj_name" in obj and obj["obj_name"] == nat_obj_name:
            return obj
    return None


# this removes all obj_nat_ip entries from all network objects
# these were used during import but might cause issues if imported into db
def remove_nat_ip_entries(config2import: dict[str, Any]) -> None:
    for obj in config2import["network_objects"]:
        if "obj_nat_ip" in obj:
            obj.pop("obj_nat_ip")


def get_first_ip_of_destination(obj_ref: str, config2import: dict[str, Any]) -> str | None:
    if LIST_DELIMITER in obj_ref:
        obj_ref = obj_ref.split(LIST_DELIMITER, maxsplit=1)[0]
        # if destination does not contain exactly one ip, raise a warning
        FWOLogger.info(
            "src nat behind interface: more than one NAT IP - just using the first one for routing decision for obj_ref "
            + obj_ref
        )

    for obj in config2import["network_objects"]:
        if "obj_uid" in obj and obj["obj_uid"] == obj_ref:
            if "obj_type" in obj and obj["obj_type"] == "group":
                if "obj_member_refs" in obj and LIST_DELIMITER in obj["obj_member_refs"]:
                    return get_first_ip_of_destination(obj["obj_member_refs"].split(LIST_DELIMITER)[0], config2import)
            elif "obj_ip" in obj:
                return obj["obj_ip"]
    FWOLogger.warning("src nat behind interface: found no IP info for destination object " + obj_ref)
    return None
