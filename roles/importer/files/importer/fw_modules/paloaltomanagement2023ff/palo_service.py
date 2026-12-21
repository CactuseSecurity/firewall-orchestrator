"""Normalization of PAN-OS services and service groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.paloaltomanagement2023ff import palo_const
from fw_modules.paloaltomanagement2023ff.palo_models import members_of
from fwo_log import FWOLogger
from models.serviceobject import ServiceObject
from utils.vendor_normalization import (
    add_source_port_note,
    create_named_service_object,
    create_service_group,
    join_refs_and_names,
    parse_port_range,
)

if TYPE_CHECKING:
    from fw_modules.paloaltomanagement2023ff.palo_models import PaloScopeConfig, PaloService
    from fw_modules.paloaltomanagement2023ff.palo_scope import PaloScopeObjects


def create_port_service_objects(
    uid: str, name: str, protocol: str, ports: str, comment: str | None
) -> list[ServiceObject]:
    """
    Create the service objects of a protocol with a comma separated list of ports and port ranges.

    A single port (range) becomes one simple service. Several become one simple service per port (range), named
    '<name>_<protocol>_<ports>' with the uid '<uid>:<protocol>:<ports>' (no PAN-OS object can have it), and a group
    named like the service that holds them.

    Returns:
        list[ServiceObject]: The service objects, the one with the given uid last.

    """
    ip_proto = palo_const.PALO_IP_PROTOCOL_NUMBERS[protocol]
    port_texts = [port.strip() for port in ports.split(palo_const.PALO_PORT_LIST_SEPARATOR) if port.strip()]
    if len(port_texts) <= 1:
        port_start, port_end = parse_port_range(port_texts[0] if port_texts else ports)
        return [_port_service(uid, name, ip_proto, (port_start, port_end), comment)]
    members: list[ServiceObject] = []
    for port_text in port_texts:
        member_name = f"{name}_{protocol}_{port_text}"
        members.append(
            _port_service(
                palo_const.PALO_GENERATED_UID_SEPARATOR.join([uid, protocol, port_text]),
                member_name,
                ip_proto,
                parse_port_range(port_text),
                None,
            )
        )
    group = create_service_group(uid, name, [member.svc_uid for member in members], comment)
    return [*members, group]


def _port_service(
    uid: str, name: str, ip_proto: int, port_range: tuple[int, int], comment: str | None
) -> ServiceObject:
    return ServiceObject(
        svc_uid=uid,
        svc_name=name,
        svc_typ="simple",
        ip_proto=ip_proto,
        svc_port=port_range[0],
        svc_port_end=port_range[1],
        svc_color=fwo_const.DEFAULT_COLOR,
        svc_comment=comment,
    )


def normalize_service(service: PaloService, scope_objects: PaloScopeObjects) -> list[ServiceObject]:
    """Normalize a service, which has exactly one of the protocols tcp, udp or sctp with its destination ports."""
    uid = scope_objects.uid_for(service.name)
    protocols = service.protocol
    for protocol in palo_const.PALO_IP_PROTOCOL_NUMBERS:
        port_spec = getattr(protocols, protocol, None) if protocols is not None else None
        if port_spec is not None:
            comment = service.description
            if port_spec.source_port:
                comment = add_source_port_note(comment, service.name, port_spec.source_port)
            return create_port_service_objects(uid, service.name, protocol, port_spec.port, comment)
    FWOLogger.warning(f"service '{service.name}' has no supported protocol, importing it without ports")
    return [create_named_service_object(uid, service.name, service.description)]


def normalize_scope_services(scope: PaloScopeConfig, scope_objects: PaloScopeObjects) -> None:
    """
    Normalize the services and service groups of a location into its scope objects.

    All names are registered first, so that groups can hold services and groups of this location in any order.
    """
    for service in scope.services:
        scope_objects.register_service_name(service.name)
    for service_group in scope.service_groups:
        scope_objects.register_service_name(service_group.name)

    for service in scope.services:
        for svc_obj in normalize_service(service, scope_objects):
            scope_objects.add_service_object(svc_obj)
    for service_group in scope.service_groups:
        member_refs, member_names = join_refs_and_names(
            [scope_objects.resolve_service(member) for member in members_of(service_group.members)]
        )
        scope_objects.add_service_object(
            ServiceObject(
                svc_uid=scope_objects.uid_for(service_group.name),
                svc_name=service_group.name,
                svc_typ="group",
                svc_member_refs=member_refs or None,
                svc_member_names=member_names or None,
                svc_color=fwo_const.DEFAULT_COLOR,
            )
        )
