from __future__ import annotations

import ipaddress
import json
from datetime import datetime
from typing import Any

import fwo_const
from fw_modules.checkpointR8x import cp_const
from fwo_base import cidr_to_range
from fwo_const import ANY_IP_END, ANY_IP_START, LIST_DELIMITER
from fwo_log import FWOLogger
from models.networkobject import NETWORK_OBJECT_TYPES_WITHOUT_STATIC_IP
from models.time_object import TimeObject, vendor_instant
from services.service_provider import ServiceProvider

# name of a group member that is not found, as the resolver of the FortiManager importer names it
UNRESOLVED_MEMBER_NAME = 'ERROR: uid "{uid}" not found'


def normalize_network_objects(
    full_config: dict[str, Any],
    config2import: dict[str, Any],
    import_id: int,
    mgm_id: int = 0,
    global_nw_objects: list[dict[str, Any]] | None = None,
):
    """
    Normalize the network objects of a native config.

    Args:
        full_config: Native config of one manager.
        config2import: Normalized config the network objects are written to.
        import_id: Id of the current import.
        mgm_id: Id of the management.
        global_nw_objects: Normalized network objects of the super manager, if the manager is a domain of one. Its
            groups may have members that are predefined or global objects, which are part of the super manager
            config only.

    """
    nw_objects: list[dict[str, Any]] = []
    global_domain = initialize_global_domain(full_config["objects"])

    for obj_dict in full_config["objects"]:
        if obj_dict["type"] in cp_const.time_obj_table_names:
            continue  # time objects are handled in separate function
        collect_nw_objects(obj_dict, nw_objects, global_domain, mgm_id=mgm_id)

        for nw_obj in nw_objects:
            nw_obj.update({"control_id": import_id})
            if nw_obj["obj_typ"] == "interoperable-device":
                nw_obj.update({"obj_typ": "external-gateway"})
            set_dummy_ip_for_object_without_ip(nw_obj)

    name_index = build_nw_name_index(nw_objects, global_nw_objects)
    for nw_obj in nw_objects:
        if nw_obj["obj_typ"] == "group":
            add_member_names_for_nw_group(nw_obj, name_index)

    config2import.update({"network_objects": nw_objects})


def build_nw_name_index(
    nw_objects: list[dict[str, Any]], global_nw_objects: list[dict[str, Any]] | None = None
) -> dict[str, str]:
    """
    Return the network object names by uid, for resolving group members.

    The objects of the super manager (global_nw_objects) come first, so that an object of the domain itself wins
    over a global one with the same uid.
    """
    name_index: dict[str, str] = {obj["obj_uid"]: obj["obj_name"] for obj in global_nw_objects or []}
    name_index.update({obj["obj_uid"]: obj["obj_name"] for obj in nw_objects})
    return name_index


def add_member_names_for_nw_group(group: dict[str, Any], name_index: dict[str, str]) -> None:
    """
    Set the member names of a network group from its member refs.

    A member that is neither an object of the domain nor of its super manager is named UNRESOLVED_MEMBER_NAME.
    """
    member_refs: str | None = group.get("obj_member_refs")
    if not member_refs:
        group["obj_member_names"] = None
        group["obj_member_refs"] = None
        return

    member_names: list[str] = []
    for ref in member_refs.split(LIST_DELIMITER):
        member_name = name_index.get(ref)
        if member_name is None:
            FWOLogger.warning(f"member {ref} of network group {group['obj_name']} not found")
            member_name = UNRESOLVED_MEMBER_NAME.format(uid=ref)
        member_names.append(member_name)
    group["obj_member_names"] = LIST_DELIMITER.join(member_names)


def set_dummy_ip_for_object_without_ip(nw_obj: dict[str, Any]) -> None:
    if nw_obj["obj_typ"] in NETWORK_OBJECT_TYPES_WITHOUT_STATIC_IP:
        nw_obj.update({"obj_ip": None, "obj_ip_end": None})
    elif nw_obj["obj_ip"] is None or nw_obj["obj_ip"] == "":
        FWOLogger.warning(
            "found object without IP :" + nw_obj["obj_name"] + " (type=" + nw_obj["obj_typ"] + ") - setting dummy IP"
        )
        nw_obj.update({"obj_ip": fwo_const.DUMMY_IP})
        nw_obj.update({"obj_ip_end": fwo_const.DUMMY_IP})


def initialize_global_domain(objects: list[dict[str, Any]]) -> dict[str, Any]:
    """
    Returns CP Global Domain for MDS and standalone domain otherwise
    """
    if len(objects) == 0:
        FWOLogger.warning("No objects found in full config, cannot initialize global domain")
        return {}

    if "domain_uid" not in objects[0] or "domain_name" not in objects[0]:
        FWOLogger.debug("No domain information found in objects, this seems to be a standalone management")
        return {}

    return {"domain": {"uid": objects[0]["domain_uid"], "name": objects[0]["domain_name"]}}


def collect_nw_objects(
    object_table: dict[str, Any], nw_objects: list[dict[str, Any]], global_domain: dict[str, Any], mgm_id: int = 0
) -> None:
    """
    Collect nw_objects from object tables and write them into global nw_objects dict
    """
    table_type = object_table["type"]
    if table_type not in cp_const.nw_obj_table_names and not cp_const.is_object_dictionary_only_obj_type(table_type):
        return
    for chunk in object_table["chunks"]:
        if "objects" in chunk:
            for obj in chunk["objects"]:
                if is_obj_already_collected(nw_objects, obj):
                    continue
                member_refs, member_names = handle_members(obj)
                ip_addr = get_ip_of_obj(obj, mgm_id=mgm_id)
                obj_type, first_ip, last_ip = handle_object_type_and_ip(obj, ip_addr)
                comments = get_comment_and_color_of_obj(obj)

                nw_objects.append(
                    {
                        "obj_uid": obj["uid"],
                        "obj_name": obj["name"],
                        "obj_color": obj["color"],
                        "obj_comment": comments,
                        "obj_domain": get_domain_uid(obj, global_domain),
                        "obj_typ": obj_type,
                        "obj_ip": first_ip,
                        "obj_ip_end": last_ip,
                        "obj_member_refs": member_refs,
                        "obj_member_names": member_names,
                    }
                )


def get_domain_uid(obj: dict[str, Any], global_domain: dict[str, Any]) -> str | dict[str, Any] | None:
    """
    Returns the domain UID for the given object.
    If the object has a 'domain' key with a 'uid', it returns that UID.
    Otherwise, it returns the global domain UID.
    """
    if "domain" not in obj or "uid" not in obj["domain"]:
        return obj.update({"domain": global_domain})  # TODO: check if the None value is wanted
    return obj["domain"]["uid"]


def is_obj_already_collected(nw_objects: list[dict[str, Any]], obj: dict[str, Any]) -> bool:
    if "uid" not in obj:
        FWOLogger.warning("found nw_object without uid: " + str(obj))
        return False

    if "domain" in obj:
        for already_collected_obj in nw_objects:
            if (
                obj["uid"] == already_collected_obj["obj_uid"]
                and obj["domain"]["uid"] == already_collected_obj["obj_domain"]
            ):
                return True
    else:
        FWOLogger.warning("found nw_object without domain: " + obj["uid"])

    return False


def handle_members(obj: dict[str, Any]) -> tuple[str | None, str | None]:
    """
    Gets group member uids, currently no member_names
    """
    member_refs = None
    member_names = None
    if "members" in obj:
        member_refs = ""
        member_names = ""
        for member in obj["members"]:
            member_refs += member + LIST_DELIMITER
        member_refs = member_refs[:-1]
        if obj["members"] == "":
            obj["members"] = None
    return member_refs, member_names


def handle_object_type_and_ip(obj: dict[str, Any], ip_addr: str | None) -> tuple[str, str | None, str | None]:
    obj_type = "undef"
    ip_array = cidr_to_range(ip_addr)
    first_ip = None
    last_ip = None
    if len(ip_array) == 2:  # noqa: PLR2004
        first_ip = ip_array[0]
        last_ip = ip_array[1]
    elif len(ip_array) == 1:
        first_ip = ip_array[0]
        last_ip = None

    if "type" in obj:
        obj_type = obj["type"]

    if obj_type == "updatable-object":
        first_ip = None
        last_ip = None
        obj_type = "dynamic_net_obj"

    if obj_type in ["group-with-exclusion", "security-zone", "dynamic-object"]:
        obj_type = "group"
        # TODO: handle exclusion groups correctly

    if obj_type == "dns-domain":
        obj_type = "domain"
        first_ip = None
        last_ip = None

    if obj_type == "security-zone":
        first_ip = ANY_IP_START
        last_ip = ANY_IP_END
        obj_type = "network"

    if obj_type in ["address-range", "multicast-address-range"]:
        obj_type = "ip_range"
        if "-" in str(ip_addr):
            first_ip, last_ip = str(ip_addr).split("-")
        else:
            FWOLogger.warning(
                "parse_network::collect_nw_objects - found range object '"
                + obj["name"]
                + "' without hyphen: "
                + ip_addr
            )
    elif obj_type in cp_const.cp_specific_object_types or cp_const.is_voip_domain_obj_type(obj_type):
        FWOLogger.debug(f"rewriting non-standard cp-host-type '{obj['name']}' with object type '{obj_type}' to host", 6)
        FWOLogger.debug("obj_dump:" + json.dumps(obj, indent=3), 6)
        obj_type = "host"

    return obj_type, first_ip, last_ip


def get_comment_and_color_of_obj(obj: dict[str, Any]) -> str | None:
    """
    Returns comment and sets missing color to black
    """
    comments = None if "comments" not in obj or obj["comments"] == "" else obj["comments"]
    if "color" not in obj or obj["color"] == "" or obj["color"] == "none":
        obj["color"] = "black"
    return comments


def validate_ip_address(address: str) -> bool:
    try:
        ipaddress.ip_network(address)
        return True
    except ValueError:
        return False


def get_ip_of_obj(obj: dict[str, Any], mgm_id: int | None = None) -> str | None:
    if "ipv4-address" in obj:
        ip_addr = obj["ipv4-address"]
    elif "ipv6-address" in obj:
        ip_addr = obj["ipv6-address"]
    elif "subnet4" in obj:
        ip_addr = obj["subnet4"] + "/" + str(obj["mask-length4"])
    elif "subnet6" in obj:
        ip_addr = obj["subnet6"] + "/" + str(obj["mask-length6"])
    elif "ipv4-address-first" in obj and "ipv4-address-last" in obj:
        ip_addr = obj["ipv4-address-first"] + "-" + str(obj["ipv4-address-last"])
    elif "ipv6-address-first" in obj and "ipv6-address-last" in obj:
        ip_addr = obj["ipv6-address-first"] + "-" + str(obj["ipv6-address-last"])
    else:
        ip_addr = None

    ## fix malformed ip addresses (should not regularly occur and constitutes a data issue in CP database)
    if ip_addr is None or (
        "type" in obj and (obj["type"] == "address-range" or obj["type"] == "multicast-address-range")
    ):
        pass  # ignore None and ranges here
    elif not validate_ip_address(ip_addr):
        alert_description = "object is not a valid ip address (" + str(ip_addr) + ")"
        service_provider = ServiceProvider()
        global_state = service_provider.get_global_state()
        api_call = global_state.import_state.api_call
        api_call.create_data_issue(
            severity=2, obj_name=obj["name"], object_type=obj["type"], description=alert_description, mgm_id=mgm_id
        )
        alert_description = (
            "object '" + obj["name"] + "' (type=" + obj["type"] + ") is not a valid ip address (" + str(ip_addr) + ")"
        )
        api_call.set_alert(
            title="import error",
            severity=2,
            description=alert_description,
            source="import",
            alert_code=17,
            mgm_id=mgm_id,
        )
        ip_addr = fwo_const.DUMMY_IP  # setting syntactically correct dummy ip
    return ip_addr


def make_host(ip_in: str) -> str | None:
    ip_obj: ipaddress.IPv4Address | ipaddress.IPv6Address = ipaddress.ip_address(ip_in)

    # If it's a valid address, append the appropriate CIDR notation
    if isinstance(ip_obj, ipaddress.IPv4Address):
        return f"{ip_in}/32"
    if isinstance(ip_obj, ipaddress.IPv6Address):  # TODO: check if just else is sufficient # type: ignore  # noqa: PGH003
        return f"{ip_in}/128"
    return None


def convert_timestamp(timestamp: str, zone_name: str = "UTC") -> str:
    """Interpret offset-free Check Point times in the management zone."""
    try:
        local_time = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
        return vendor_instant(local_time, zone_name).isoformat()
    except ValueError:
        FWOLogger.warning(f"Failed to parse timestamp '{timestamp}', leaving it unchanged")
        return timestamp


def normalize_time_objects(full_config: dict[str, Any], config2import: dict[str, Any], zone_name: str = "UTC") -> None:
    time_objects: list[dict[str, Any]] = []

    for obj_dict in full_config["objects"]:
        if obj_dict["type"] not in cp_const.time_obj_table_names:
            continue
        for chunk in obj_dict["chunks"]:
            time_objects.extend(
                TimeObject(
                    time_obj_uid=obj["uid"],
                    time_obj_name=obj["name"],
                    start_time=None if obj["start-now"] else convert_timestamp(obj["start"]["iso-8601"], zone_name),
                    end_time=None if obj["end-never"] else convert_timestamp(obj["end"]["iso-8601"], zone_name),
                ).model_dump()  # TODO: rework dicts to models everywhere
                for obj in chunk.get("objects", [])
            )

    # add default 'Any' time object
    time_objects.append(
        TimeObject(
            time_obj_uid="Any",
            time_obj_name="Any",
            start_time=None,
            end_time=None,
        ).model_dump()
    )

    config2import.update({"time_objects": time_objects})
