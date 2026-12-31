"""Normalized objects of an NSX domain and the lookup of the paths and literals used in rules and groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.nsx4ff import nsx_const
from fwo_log import FWOLogger
from utils.vendor_normalization import (
    create_any_network_object,
    create_any_service_object,
    create_dynamic_network_object,
    create_named_service_object,
    network_object_from_ip_literal,
)

if TYPE_CHECKING:
    from models.networkobject import NetworkObject
    from models.serviceobject import ServiceObject


def name_from_path(path: str) -> str:
    """Return the last segment of a policy path, the id of the object."""
    return path.rstrip(nsx_const.NSX_PATH_SEPARATOR).rsplit(nsx_const.NSX_PATH_SEPARATOR, 1)[-1] or path


class NsxObjectStore:
    """
    The normalized network and service objects of an NSX domain.

    Groups and services are identified by their policy path. IP literals in groups and rules become objects named
    like the literal, 'ANY' becomes the any objects, and paths that are no group or service of the domain (segments,
    segment ports, virtual machines, objects of other domains) become dynamic objects.
    """

    def __init__(self) -> None:
        self.network_objects: dict[str, NetworkObject] = {}
        self.service_objects: dict[str, ServiceObject] = {}
        self.group_names: dict[str, str] = {}
        self.service_names: dict[str, str] = {}

    def add_network_object(self, nw_obj: NetworkObject) -> None:
        self.network_objects[nw_obj.obj_uid] = nw_obj

    def add_service_object(self, svc_obj: ServiceObject) -> None:
        self.service_objects[svc_obj.svc_uid] = svc_obj

    def resolve_network(self, item: str) -> tuple[str, str]:
        """Return (uid, name) of a group path, 'ANY' (any case) or IP literal of a rule or group."""
        item = item.strip()
        if item.upper() == nsx_const.NSX_ANY:
            item = nsx_const.NSX_ANY
        if item in self.group_names:
            return item, self.group_names[item]
        if item == nsx_const.NSX_ANY:
            if item not in self.network_objects:
                self.add_network_object(create_any_network_object(item, item))
            return item, item
        if item not in self.network_objects:
            nw_obj = network_object_from_ip_literal(item)
            if nw_obj is None:
                FWOLogger.debug(f"'{item}' is no group of the domain, importing it as dynamic object")
                nw_obj = create_dynamic_network_object(item, name_from_path(item), f"members of {item}")
            self.add_network_object(nw_obj)
        return item, self.network_objects[item].obj_name

    def resolve_service(self, item: str) -> tuple[str, str]:
        """Return (uid, name) of a service path or 'ANY' (any case)."""
        if item.upper() == nsx_const.NSX_ANY:
            item = nsx_const.NSX_ANY
        if item in self.service_names:
            return item, self.service_names[item]
        if item not in self.service_objects:
            if item == nsx_const.NSX_ANY:
                self.add_service_object(create_any_service_object(item, item))
            else:
                FWOLogger.warning(f"service '{item}' not found, importing it without ports")
                self.add_service_object(create_named_service_object(item, name_from_path(item), "service not found"))
        return item, self.service_objects[item].svc_name
