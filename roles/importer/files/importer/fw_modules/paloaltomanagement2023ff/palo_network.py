"""Normalization of PAN-OS addresses and address groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.paloaltomanagement2023ff.palo_models import members_of
from fwo_log import FWOLogger
from models.networkobject import NetworkObject
from utils.vendor_normalization import (
    create_dynamic_network_object,
    join_refs_and_names,
    network_object_from_ip_literal,
)

if TYPE_CHECKING:
    from fw_modules.paloaltomanagement2023ff.palo_models import PaloAddress, PaloAddressGroup, PaloScopeConfig
    from fw_modules.paloaltomanagement2023ff.palo_scope import PaloScopeObjects


def normalize_address(address: PaloAddress, uid: str) -> NetworkObject:
    """
    Normalize an address object.

    ip-netmask and ip-range become host, network or range objects, fqdn a domain object. Wildcard masks can describe
    non-contiguous addresses, which the normalized model cannot represent, so they become dynamic objects.
    """
    ip_literal = address.ip_netmask or address.ip_range
    if ip_literal:
        nw_obj = network_object_from_ip_literal(ip_literal, uid=uid, name=address.name, comment=address.description)
        if nw_obj is not None:
            return nw_obj
        FWOLogger.warning(
            f"address '{address.name}' has the invalid value '{ip_literal}', importing it as dynamic object"
        )
    elif address.fqdn:
        return NetworkObject(
            obj_uid=uid,
            obj_name=address.name,
            obj_typ="domain",
            obj_color=fwo_const.DEFAULT_COLOR,
            obj_comment=address.description,
        )
    elif not address.ip_wildcard:
        FWOLogger.warning(f"address '{address.name}' has no supported type, importing it as dynamic object")
    return create_dynamic_network_object(uid, address.name, address.description)


def normalize_address_group(address_group: PaloAddressGroup, scope_objects: PaloScopeObjects) -> NetworkObject:
    """
    Normalize an address group.

    Static groups list their members. Dynamic groups match tags at runtime, including addresses registered on the
    firewall that are not part of the configuration, so their members are not known and they become dynamic objects.
    """
    uid = scope_objects.uid_for(address_group.name)
    if address_group.dynamic is not None:
        comment = f"dynamic address group, filter: {address_group.dynamic.filter}"
        if address_group.description:
            comment = f"{address_group.description}; {comment}"
        return create_dynamic_network_object(uid, address_group.name, comment)
    member_refs, member_names = join_refs_and_names(
        [scope_objects.resolve_network(member) for member in members_of(address_group.static)]
    )
    return NetworkObject(
        obj_uid=uid,
        obj_name=address_group.name,
        obj_typ="group",
        obj_member_refs=member_refs or None,
        obj_member_names=member_names or None,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=address_group.description,
    )


def normalize_scope_network_objects(scope: PaloScopeConfig, scope_objects: PaloScopeObjects) -> None:
    """
    Normalize the addresses and address groups of a location into its scope objects.

    All names are registered first, so that groups can hold addresses and groups of this location in any order.
    """
    for address in scope.addresses:
        scope_objects.register_network_name(address.name)
    for address_group in scope.address_groups:
        scope_objects.register_network_name(address_group.name)

    for address in scope.addresses:
        scope_objects.add_network_object(normalize_address(address, scope_objects.uid_for(address.name)))
    for address_group in scope.address_groups:
        scope_objects.add_network_object(normalize_address_group(address_group, scope_objects))
