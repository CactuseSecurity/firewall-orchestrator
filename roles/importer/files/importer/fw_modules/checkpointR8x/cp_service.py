from __future__ import annotations

import re
from typing import Any

from fw_modules.checkpointR8x import cp_const
from fwo_const import ANY_IP_PROTOCOL_ID, LIST_DELIMITER
from fwo_exceptions import FwoImporterErrorInconsistenciesError


# collect_svcobjects writes svc info into global users dict
def collect_svc_objects(object_table: dict[str, Any], svc_objects: list[dict[str, Any]]):
    if object_table["type"] in cp_const.svc_obj_table_names:
        typ = "undef"
        if object_table["type"] in cp_const.group_svc_obj_types:
            typ = "group"
        if object_table["type"] in cp_const.simple_svc_obj_types or object_table["type"] == "CpmiAnyObject":
            typ = "simple"
        for chunk in object_table["chunks"]:
            if "objects" in chunk:
                for obj in chunk["objects"]:
                    collect_single_svc_object(obj)
                    svc_objects.append(
                        {
                            "svc_uid": obj["uid"],
                            "svc_name": obj["name"],
                            "svc_color": obj["color"],
                            "svc_comment": obj["comments"],
                            "svc_domain": obj["domain_uid"],
                            "svc_typ": typ,
                            "svc_port": obj["port"],
                            "svc_port_end": obj["port_end"],
                            "svc_member_refs": obj["svc_member_refs"],
                            "svc_member_names": None,
                            "ip_proto": obj["proto"],
                            "svc_timeout": obj["session_timeout"],
                            "rpc_nr": obj["rpc_nr"],
                        }
                    )


def _set_default_values(obj: dict[str, Any]):
    """
    Set default values for color, comments, and domain_uid.
    """
    if "color" not in obj or obj["color"] == "" or obj["color"] == "none":
        obj["color"] = "black"

    if "comments" not in obj or obj["comments"] == "":
        obj["comments"] = None

    obj["domain_uid"] = get_obj_domain_uid(obj)


def _get_rpc_number(obj: dict[str, Any]) -> str | None:
    """
    Extract RPC number from interface-uuid or program-number.
    Returns RPC number or None.
    """
    if "interface-uuid" in obj:
        return str(obj["interface-uuid"])
    if "program-number" in obj:
        return str(obj["program-number"])
    return None


def _get_session_timeout(obj: dict[str, Any]) -> str | None:
    """
    Extract and stringify session timeout.
    Returns session timeout as string or None.
    """
    if "session-timeout" in obj:
        return str(obj["session-timeout"])
    return None


def _get_member_references(obj: dict[str, Any]) -> str | None:
    """
    Process members list and return concatenated member references.
    Returns member reference string or None.
    """
    if "members" not in obj:
        return None

    member_refs = ""
    for member in obj["members"]:
        if isinstance(member, str):
            member_refs += member + LIST_DELIMITER
        elif isinstance(member, dict) and "uid" in member and isinstance(member["uid"], str):
            member_refs += member["uid"] + LIST_DELIMITER
    return member_refs[:-1] if member_refs else None


def _get_protocol_number(obj: dict[str, Any]) -> int | None:
    """
    Extract and validate protocol number from object.
    Returns validated protocol number or None.
    """
    if obj.get("uid") == cp_const.any_obj_uid:
        return ANY_IP_PROTOCOL_ID

    proto_map = {"service-tcp": 6, "service-udp": 17, "service-icmp": 1, "service-icmp6": 58, "service-sctp": 132}

    proto = None
    if "type" in obj and obj["type"] in proto_map:
        proto = proto_map[obj["type"]]
    elif "ip-protocol" in obj:
        proto_value = obj["ip-protocol"]
        if isinstance(proto_value, str):
            try:
                proto = int(proto_value)
            except ValueError:
                proto = None
        else:
            proto = proto_value

    if not isinstance(proto, int):
        return None
    return proto if proto >= 0 else None


def collect_single_svc_object(obj: dict[str, Any]) -> None:
    """
    Collects a single service object and appends its details to the svc_objects list.
    Handles different types of service objects and normalizes port information.
    """
    obj["proto"] = _get_protocol_number(obj)

    obj["svc_member_refs"] = _get_member_references(obj)
    # svc_member_names are added later in add_member_names_for_svc_group()

    obj["session_timeout"] = _get_session_timeout(obj)
    obj["rpc_nr"] = _get_rpc_number(obj)

    obj["port"], obj["port_end"] = normalize_port(obj)
    _set_default_values(obj)


def normalize_port(obj: dict[str, Any]) -> tuple[str | None, str | None]:
    """
    Normalizes the port information in the given object.
    If the 'port' key exists, it processes the port value to handle ranges and special cases.
    """
    port = None
    port_end = None
    if "port" in obj:
        port = str(obj["port"])
        pattern = re.compile(r"^\>(\d+)$")
        match = pattern.match(port)
        if match:
            return str(int(match.group()[1:]) + 1), str(65535)
        pattern = re.compile(r"^\<(\d+)$")
        match = pattern.match(port)
        if match:
            return str(1), str(int(match.group()[1:]) - 1)
        pattern = re.compile(r"^(\d+)\-(\d+)$")
        match = pattern.match(port)
        if match:
            match_result_list = match.group().split("-")
            return match_result_list[0], match_result_list[1]

        # standard port without "<>-"
        pattern = re.compile(r"^(\d+)$")
        match = pattern.match(port)
        if match:
            # port stays unchanged
            port_end = port
        else:  # Any
            pattern = re.compile(r"^(Any)$")
            match = pattern.match(port)
            if match:
                port = str(1)
                port_end = str(65535)
            else:  # e.g. suspicious cases
                port = None
                port_end = None
    return port, port_end


def get_obj_domain_uid(obj: dict[str, Any]) -> str:
    """
    Returns the domain UID for the given object.
    If the object has a 'domain' key with a 'uid', it returns that UID.
    Otherwise, it returns the global domain UID.
    """
    if "domain" in obj and "uid" in obj["domain"]:
        return obj["domain"]["uid"]
    return "DUMMY"  # TODO: set domain uid correctly (updatable objects?)


def build_svc_name_index(
    svc_objects: list[dict[str, Any]], global_svc_objects: list[dict[str, Any]] | None = None
) -> dict[str, str]:
    """
    Return the service names by uid, for resolving group members.

    The services of the super manager (global_svc_objects) come first, so that a service of the domain itself wins
    over a global one with the same uid.
    """
    name_index: dict[str, str] = {obj["svc_uid"]: obj["svc_name"] for obj in global_svc_objects or []}
    name_index.update({obj["svc_uid"]: obj["svc_name"] for obj in svc_objects})
    return name_index


def add_member_names_for_svc_group(group: dict[str, Any], name_index: dict[str, str]) -> None:
    """
    Set the member names of a service group from its member refs.

    Raises:
        FwoImporterErrorInconsistenciesError: A member is neither a service of the domain nor of its super manager.

    """
    member_refs: str | None = group.get("svc_member_refs")
    if member_refs is None:
        return

    member_names: list[str] = []
    for ref in member_refs.split(LIST_DELIMITER):
        member_name = name_index.get(ref)
        if member_name is None:
            raise FwoImporterErrorInconsistenciesError("Service object member uid " + ref + " not found")
        member_names.append(member_name)
    group["svc_member_names"] = LIST_DELIMITER.join(member_names)


def normalize_service_objects(
    full_config: dict[str, Any],
    config2import: dict[str, Any],
    import_id: int,
    global_svc_objects: list[dict[str, Any]] | None = None,
) -> None:
    """
    Normalize the service objects of a native config.

    Args:
        full_config: Native config of one manager.
        config2import: Normalized config the service objects are written to.
        import_id: Id of the current import.
        global_svc_objects: Normalized service objects of the super manager, if the manager is a domain of one. Its
            groups may have members that are predefined or global services, which are part of the super manager
            config only.

    """
    svc_objects: list[dict[str, Any]] = []
    for obj_dict in full_config["objects"]:
        collect_svc_objects(obj_dict, svc_objects)
    for obj in svc_objects:
        obj.update({"control_id": import_id})

    name_index = build_svc_name_index(svc_objects, global_svc_objects)
    for svc_object in svc_objects:
        if svc_object["svc_typ"] == "group":
            add_member_names_for_svc_group(svc_object, name_index)
    config2import.update({"service_objects": svc_objects})
