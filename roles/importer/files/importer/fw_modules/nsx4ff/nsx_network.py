"""Normalization of NSX groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.nsx4ff import nsx_const
from models.networkobject import NetworkObject
from utils.vendor_normalization import create_dynamic_network_object, join_refs_and_names

if TYPE_CHECKING:
    from fw_modules.nsx4ff.nsx_models import NsxGroup
    from fw_modules.nsx4ff.nsx_objects import NsxObjectStore


def collect_group_members(group: NsxGroup, store: NsxObjectStore) -> tuple[list[tuple[str, str]], bool]:
    """
    Collect the static members of a group: IP addresses and paths.

    Returns:
        tuple[list[tuple[str, str]], bool]: (uid, name) of the static members and whether the group also selects
            members at runtime (tag or name conditions, virtual machines, identity groups, ...).

    """
    members: list[tuple[str, str]] = []
    has_dynamic_members = False
    for expression in group.expression:
        if expression.resource_type == nsx_const.NSX_IP_ADDRESS_EXPRESSION:
            members += [store.resolve_network(ip_address) for ip_address in expression.ip_addresses]
        elif expression.resource_type == nsx_const.NSX_PATH_EXPRESSION:
            members += [store.resolve_network(path) for path in expression.paths]
        elif expression.resource_type != nsx_const.NSX_CONJUNCTION_OPERATOR:
            has_dynamic_members = True
    return members, has_dynamic_members


def normalize_group(group: NsxGroup, store: NsxObjectStore) -> NetworkObject:
    """
    Normalize a group.

    A group with only runtime criteria becomes a dynamic object. A group with static members and runtime criteria
    becomes a group whose members are the static ones plus a dynamic object for the runtime criteria.
    """
    members, has_dynamic_members = collect_group_members(group, store)
    if has_dynamic_members and not members:
        return create_dynamic_network_object(group.path, group.display_name, group.description)
    if has_dynamic_members:
        dynamic_uid = group.path + nsx_const.NSX_DYNAMIC_MEMBER_SUFFIX
        dynamic_name = f"{group.display_name} (runtime members)"
        store.add_network_object(
            create_dynamic_network_object(dynamic_uid, dynamic_name, f"members of {group.path} selected at runtime")
        )
        members.append((dynamic_uid, dynamic_name))
    member_refs, member_names = join_refs_and_names(members)
    return NetworkObject(
        obj_uid=group.path,
        obj_name=group.display_name,
        obj_typ="group",
        obj_member_refs=member_refs or None,
        obj_member_names=member_names or None,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=group.description,
    )


def normalize_groups(groups: list[NsxGroup], store: NsxObjectStore) -> None:
    """Normalize all groups into the store, registering their paths first so that groups can hold groups."""
    for group in groups:
        store.group_names[group.path] = group.display_name
    for group in groups:
        store.add_network_object(normalize_group(group, store))
