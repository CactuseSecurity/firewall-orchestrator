"""Normalization of FMC network objects and network groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fwo_log import FWOLogger
from models.networkobject import NetworkObject
from utils.vendor_normalization import (
    create_dynamic_network_object,
    join_refs_and_names,
    network_object_from_ip_literal,
)

if TYPE_CHECKING:
    from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcNetworkGroup, FmcNetworkObject
    from fw_modules.ciscofirepowerdomain7ff.cifp_objects import FmcObjectStore

FMC_FQDN_TYPE = "FQDN"


def normalize_network_object(fmc_object: FmcNetworkObject) -> NetworkObject:
    """Normalize a Host, Network or Range object (IPv4 or IPv6) or an FQDN object."""
    if fmc_object.type == FMC_FQDN_TYPE:
        return NetworkObject(
            obj_uid=fmc_object.id,
            obj_name=fmc_object.name,
            obj_typ="domain",
            obj_color=fwo_const.DEFAULT_COLOR,
            obj_comment=fmc_object.description,
        )
    nw_obj = network_object_from_ip_literal(
        fmc_object.value or "", uid=fmc_object.id, name=fmc_object.name, comment=fmc_object.description
    )
    if nw_obj is None:
        FWOLogger.warning(
            f"{fmc_object.type} object '{fmc_object.name}' has the invalid value '{fmc_object.value}', "
            "importing it as dynamic object"
        )
        return create_dynamic_network_object(fmc_object.id, fmc_object.name, fmc_object.description)
    return nw_obj


def normalize_network_group(group: FmcNetworkGroup, store: FmcObjectStore) -> NetworkObject:
    """Normalize a network group with its referenced objects and its address literals."""
    members = [store.resolve_network_ref(ref) for ref in group.objects]
    members += [store.resolve_network_literal(literal) for literal in group.literals]
    member_refs, member_names = join_refs_and_names(members)
    return NetworkObject(
        obj_uid=group.id,
        obj_name=group.name,
        obj_typ="group",
        obj_member_refs=member_refs or None,
        obj_member_names=member_names or None,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=group.description,
    )


def normalize_network_objects(
    network_objects: list[FmcNetworkObject], network_groups: list[FmcNetworkGroup], store: FmcObjectStore
) -> None:
    """
    Normalize the network objects and groups of a domain into its store.

    All groups are added before their members are resolved, so that groups can hold groups in any order.
    """
    for fmc_object in network_objects:
        store.add_network_object(normalize_network_object(fmc_object))
    for group in network_groups:
        store.add_network_object(
            NetworkObject(obj_uid=group.id, obj_name=group.name, obj_typ="group", obj_color=fwo_const.DEFAULT_COLOR)
        )
    for group in network_groups:
        store.add_network_object(normalize_network_group(group, store))
