"""Normalization of NSX services and service entries."""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING

import fwo_const
from fw_modules.nsx4ff import nsx_const
from fwo_log import FWOLogger
from models.serviceobject import ServiceObject
from utils.vendor_normalization import (
    PORT_MAX,
    PORT_MIN,
    add_source_port_note,
    join_refs_and_names,
    parse_port_range,
)

if TYPE_CHECKING:
    from fw_modules.nsx4ff.nsx_models import NsxService, NsxServiceEntry
    from fw_modules.nsx4ff.nsx_objects import NsxObjectStore


@dataclass(frozen=True)
class ServiceComponent:
    """One protocol with one port range (or none) of a service entry."""

    suffix: str
    ip_proto: int | None
    ports: tuple[int, int] | None
    # source ports the entry is restricted to; the normalized model cannot hold them
    source_ports: str | None = None


def _port_components(entry: NsxServiceEntry, ip_proto: int) -> list[ServiceComponent]:
    """One component per destination port (range), all ports if none are given."""
    if not entry.destination_ports:
        return [ServiceComponent(entry.id, ip_proto, (PORT_MIN, PORT_MAX))]
    if len(entry.destination_ports) == 1:
        return [ServiceComponent(entry.id, ip_proto, parse_port_range(entry.destination_ports[0]))]
    # NSX ids hold no '/', so '<entry id>/<ports>' cannot collide with the id of another entry (e.g. 'web_80')
    return [
        ServiceComponent(f"{entry.id}/{port}", ip_proto, parse_port_range(port)) for port in entry.destination_ports
    ]


def _get_entry_protocol(entry: NsxServiceEntry) -> tuple[int | None, bool]:
    """Return the IP protocol of an entry and whether its destination ports apply."""
    if entry.resource_type == nsx_const.NSX_L4_PORT_SET_ENTRY:
        return nsx_const.NSX_L4_PROTOCOLS.get(entry.l4_protocol or ""), True
    if entry.resource_type == nsx_const.NSX_ALG_TYPE_ENTRY:
        return nsx_const.NSX_ALG_PROTOCOLS.get(entry.alg or ""), True
    if entry.resource_type == nsx_const.NSX_ICMP_TYPE_ENTRY:
        return nsx_const.NSX_ICMP_PROTOCOLS.get(entry.protocol or ""), False
    if entry.resource_type == nsx_const.NSX_IP_PROTOCOL_ENTRY:
        return entry.protocol_number, False
    if entry.resource_type == nsx_const.NSX_IGMP_TYPE_ENTRY:
        return nsx_const.NSX_IGMP_PROTOCOL, False
    return None, False


def get_entry_components(entry: NsxServiceEntry) -> list[ServiceComponent]:
    """
    Split a service entry into its protocol and port ranges.

    Entries without an IP protocol (e.g. ether types) become one component without protocol.
    """
    ip_proto, has_ports = _get_entry_protocol(entry)
    if ip_proto is None:
        FWOLogger.debug(f"service entry '{entry.id}' of type {entry.resource_type} has no IP protocol")
        components = [ServiceComponent(entry.id, None, None)]
    elif has_ports:
        components = _port_components(entry, ip_proto)
    else:
        components = [ServiceComponent(entry.id, ip_proto, None)]
    if not entry.source_ports:
        return components
    source_ports = ",".join(entry.source_ports)
    return [
        ServiceComponent(component.suffix, component.ip_proto, component.ports, source_ports)
        for component in components
    ]


def _component_service(uid: str, name: str, component: ServiceComponent, comment: str | None) -> ServiceObject:
    if component.source_ports:
        comment = add_source_port_note(comment, name, component.source_ports)
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="simple",
        ip_proto=component.ip_proto,
        svc_port=component.ports[0] if component.ports else None,
        svc_port_end=component.ports[1] if component.ports else None,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def normalize_service_entries(
    uid: str, name: str, comment: str | None, entries: list[NsxServiceEntry], store: NsxObjectStore
) -> ServiceObject:
    """
    Normalize the entries of a service (or of a rule) into one service object.

    A single protocol and port range becomes a simple service. Several become a group named like the service that
    holds the nested services and a simple service per protocol and port range: '<uid>/<entry id>', or
    '<uid>/<entry id>/<ports>' if the entry has several destination port ranges.
    """
    nested_members = [
        store.resolve_service(entry.nested_service_path)
        for entry in entries
        if entry.resource_type == nsx_const.NSX_NESTED_SERVICE_ENTRY and entry.nested_service_path
    ]
    components = [
        component
        for entry in entries
        if entry.resource_type != nsx_const.NSX_NESTED_SERVICE_ENTRY
        for component in get_entry_components(entry)
    ]
    if len(components) == 1 and not nested_members:
        return _component_service(uid, name, components[0], comment)
    members = list(nested_members)
    for component in components:
        member = _component_service(f"{uid}/{component.suffix}", f"{name}/{component.suffix}", component, None)
        store.add_service_object(member)
        members.append((member.svc_uid, member.svc_name))
    member_refs, member_names = join_refs_and_names(members)
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="group",
        svc_member_refs=member_refs or None,
        svc_member_names=member_names or None,
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def normalize_services(services: list[NsxService], store: NsxObjectStore) -> None:
    """Normalize all services into the store, registering their paths first so that services can nest services."""
    for service in services:
        store.service_names[service.path] = service.display_name
    for service in services:
        store.add_service_object(
            normalize_service_entries(
                service.path, service.display_name, service.description, service.service_entries, store
            )
        )
