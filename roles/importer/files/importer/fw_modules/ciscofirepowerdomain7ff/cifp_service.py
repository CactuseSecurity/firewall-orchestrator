"""Normalization of FMC port objects, port object groups and port literals."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fwo_log import FWOLogger
from models.serviceobject import ServiceObject
from utils.vendor_normalization import (
    PORT_MAX,
    PORT_MIN,
    create_named_service_object,
    join_refs_and_names,
    parse_port_range,
)

if TYPE_CHECKING:
    from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcPortGroup, FmcPortLiteral, FmcPortObject
    from fw_modules.ciscofirepowerdomain7ff.cifp_objects import FmcObjectStore

PROTOCOLS_WITH_PORTS = frozenset({6, 17, 132})
PROTOCOL_NAMES: dict[int, str] = {number: name.lower() for name, number in cifp_const.FMC_PROTOCOL_NUMBERS.items()}


def get_protocol_number(protocol: str | None) -> int | None:
    """Return the IP protocol number of an FMC protocol given by name (TCP) or number (6)."""
    if not protocol:
        return None
    if protocol.isdigit():
        return int(protocol)
    return cifp_const.FMC_PROTOCOL_NUMBERS.get(protocol.upper())


def _protocol_and_ports(
    object_type: str, protocol: str | None, port: str | None
) -> tuple[int | None, tuple[int, int] | None]:
    """Return the IP protocol and the port range of a port object or literal, all ports if a TCP/UDP/SCTP port is unset."""
    if object_type in cifp_const.FMC_ICMPV4_TYPES:
        return cifp_const.FMC_ICMPV4_PROTOCOL, None
    if object_type in cifp_const.FMC_ICMPV6_TYPES:
        return cifp_const.FMC_ICMPV6_PROTOCOL, None
    ip_proto = get_protocol_number(protocol)
    if ip_proto not in PROTOCOLS_WITH_PORTS:
        return ip_proto, None
    if not port:
        return ip_proto, (PORT_MIN, PORT_MAX)
    return ip_proto, parse_port_range(port)


def build_port_service(
    uid: str, name: str, ip_proto: int | None, ports: tuple[int, int] | None, comment: str | None
) -> ServiceObject:
    if ip_proto is None:
        return create_named_service_object(uid, name, comment)
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="simple",
        ip_proto=ip_proto,
        svc_port=ports[0] if ports else None,
        svc_port_end=ports[1] if ports else None,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def normalize_port_object(port_object: FmcPortObject) -> ServiceObject:
    ip_proto, ports = _protocol_and_ports(port_object.type, port_object.protocol, port_object.port)
    if ip_proto is None:
        FWOLogger.warning(f"port object '{port_object.name}' has an unknown protocol, importing it without protocol")
    return build_port_service(port_object.id, port_object.name, ip_proto, ports, port_object.description)


def resolve_port_literal(literal: FmcPortLiteral, store: FmcObjectStore) -> tuple[str, str]:
    """Return (uid, name) of a port literal, named '<protocol>/<port>' or 'icmp/<type>'."""
    ip_proto, ports = _protocol_and_ports(literal.type, literal.protocol, literal.port)
    if ip_proto == cifp_const.FMC_ICMPV4_PROTOCOL:
        name = f"{cifp_const.FMC_ICMP_UID_PREFIX}/{literal.icmp_type or cifp_const.FMC_ANY}"
    elif ip_proto == cifp_const.FMC_ICMPV6_PROTOCOL:
        name = f"{cifp_const.FMC_ICMPV6_UID_PREFIX}/{literal.icmp_type or cifp_const.FMC_ANY}"
    else:
        protocol_name = PROTOCOL_NAMES.get(ip_proto, literal.protocol or "") if ip_proto is not None else ""
        name = f"{protocol_name or literal.protocol or cifp_const.FMC_ANY}/{literal.port or cifp_const.FMC_ANY}"
    if store.find_service(name) is None:
        store.add_service_object(build_port_service(name, name, ip_proto, ports, "port literal"))
    return name, name


def normalize_port_group(group: FmcPortGroup, store: FmcObjectStore) -> ServiceObject:
    member_refs, member_names = join_refs_and_names([store.resolve_service_ref(ref) for ref in group.objects])
    return ServiceObject(
        svc_uid=group.id,
        svc_name=group.name,
        svc_typ="group",
        svc_member_refs=member_refs or None,
        svc_member_names=member_names or None,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=group.description,
    )


def normalize_service_objects(
    port_objects: list[FmcPortObject], port_groups: list[FmcPortGroup], store: FmcObjectStore
) -> None:
    """
    Normalize the port objects and port object groups of a domain into its store.

    All groups are added before their members are resolved, so that groups can hold groups in any order.
    """
    for port_object in port_objects:
        store.add_service_object(normalize_port_object(port_object))
    for group in port_groups:
        store.add_service_object(
            ServiceObject(svc_uid=group.id, svc_name=group.name, svc_typ="group", svc_color=fwo_const.DEFAULT_COLOR)
        )
    for group in port_groups:
        store.add_service_object(normalize_port_group(group, store))
