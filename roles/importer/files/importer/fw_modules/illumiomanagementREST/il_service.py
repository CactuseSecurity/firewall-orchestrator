from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.illumiomanagementREST import il_const
from models.serviceobject import ServiceObject

if TYPE_CHECKING:
    from fw_modules.illumiomanagementREST.il_models import IlService, IlServicePort


def get_protocol_name(proto: int) -> str:
    """Return the name of an IP protocol number, e.g. "tcp" for 6 or "proto 47" for one without a name."""
    return il_const.IL_PROTOCOL_NAMES.get(proto, f"proto {proto}")


def get_port_entry_name(entry: IlServicePort) -> str:
    """
    Return the name of a port entry, e.g. "tcp/443", "udp/1000-2000", "tcp" (all ports), "icmp type 8 code 0", "any".

    A Windows service entry names its service or process in brackets, e.g. "tcp/445 (LanmanServer)".
    """
    name = get_protocol_part_name(entry)
    restriction = entry.service_name or entry.process_name
    return f"{name} ({restriction})" if restriction else name


def get_protocol_part_name(entry: IlServicePort) -> str:
    proto = entry.proto
    if proto is None:
        return il_const.IL_ANY_SERVICE_NAME if not (entry.service_name or entry.process_name) else "process"
    if proto == il_const.IL_ANY_PROTOCOL:
        return il_const.IL_ANY_SERVICE_NAME
    proto_name = get_protocol_name(proto)
    if proto in il_const.IL_PORTED_PROTOCOLS and entry.port is not None:
        port_end = entry.to_port if entry.to_port is not None else entry.port
        return f"{proto_name}/{entry.port}" if port_end == entry.port else f"{proto_name}/{entry.port}-{port_end}"
    if proto in il_const.IL_ICMP_PROTOCOLS and entry.icmp_type is not None:
        icmp_code = f" code {entry.icmp_code}" if entry.icmp_code is not None else ""
        return f"{proto_name} type {entry.icmp_type}{icmp_code}"
    return proto_name


def get_port_range(entry: IlServicePort) -> tuple[int | None, int | None]:
    """Return the destination port range of a TCP or UDP entry, all ports if it names none; none for other protocols."""
    if entry.proto not in il_const.IL_PORTED_PROTOCOLS:
        return None, None
    if entry.port is None:
        return il_const.MIN_PORT, il_const.MAX_PORT
    return entry.port, entry.to_port if entry.to_port is not None else entry.port


def get_ip_protocol(entry: IlServicePort) -> int | None:
    """Return the protocol number of an entry for FWO: -1 for any protocol, none for a process without protocol."""
    if entry.proto is None:
        return None if entry.service_name or entry.process_name else fwo_const.ANY_IP_PROTOCOL_ID
    if entry.proto == il_const.IL_ANY_PROTOCOL:
        return fwo_const.ANY_IP_PROTOCOL_ID
    return entry.proto


def build_port_entry_service(entry: IlServicePort) -> ServiceObject:
    """Build the simple service of a port entry; its name is its uid, so that services share equal entries."""
    name = get_port_entry_name(entry)
    port, port_end = get_port_range(entry)
    comment = None
    if entry.service_name:
        comment = f"Windows service {entry.service_name}"
    elif entry.process_name:
        comment = f"process {entry.process_name}"
    return ServiceObject(
        svc_uid=name,
        svc_name=name,
        svc_port=port,
        svc_port_end=port_end,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_typ="simple",
        ip_proto=get_ip_protocol(entry),
        svc_comment=comment,
    )


def get_service_comment(service: IlService) -> str | None:
    parts: list[str] = [service.description] if service.description else []
    if service.process_name:
        parts.append(f"process {service.process_name}")
    return "; ".join(parts) if parts else None


def normalize_services(services: list[IlService]) -> dict[str, ServiceObject]:
    """
    Turn Illumio services into FWO services: one group per service (uid = its href) whose members are the simple
    services of its port entries and Windows services; equal entries of different services share one member.
    """
    service_objects: dict[str, ServiceObject] = {}
    for service in services:
        member_uids: list[str] = []
        for entry in [*(service.service_ports or []), *(service.windows_services or [])]:
            member = build_port_entry_service(entry)
            if member.svc_uid not in service_objects:
                service_objects[member.svc_uid] = member
            member_uids.append(member.svc_uid)
        unique_member_uids = list(dict.fromkeys(member_uids))
        service_objects[service.href] = ServiceObject(
            svc_uid=service.href,
            svc_name=service.name,
            svc_color=fwo_const.DEFAULT_COLOR,
            svc_typ="group",
            svc_member_refs=fwo_const.LIST_DELIMITER.join(unique_member_uids) if unique_member_uids else None,
            svc_member_names=fwo_const.LIST_DELIMITER.join(unique_member_uids) if unique_member_uids else None,
            svc_comment=get_service_comment(service),
        )
    return service_objects
