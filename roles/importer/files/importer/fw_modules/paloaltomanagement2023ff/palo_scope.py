"""Normalized objects of one PAN-OS location and the lookup of names used in rules and groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.paloaltomanagement2023ff import palo_const
from fw_modules.paloaltomanagement2023ff.palo_service import create_port_service_objects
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


def scoped_uid(scope_name: str | None, name: str) -> str:
    """Uid of a named object: its name in the shared location, '<vsys or device group>/<name>' elsewhere."""
    if scope_name is None:
        return name
    return f"{scope_name}{palo_const.PALO_SCOPE_UID_SEPARATOR}{name}"


class PaloScopeObjects:
    """
    The normalized objects of one manager config: the shared location or a virtual system or device group.

    Names are looked up in this location first, then in the shared location (the parent), as PAN-OS does. Objects
    that a rule needs but that are not configured (IP literals, applications, predefined services, unknown names) are
    created on demand: 'any' and predefined services always in the shared location, the others in the location of
    the rule unless the shared location already has them.
    """

    def __init__(self, scope_name: str | None, parent: PaloScopeObjects | None = None) -> None:
        self.scope_name = scope_name
        self.parent = parent
        self.network_objects: dict[str, NetworkObject] = {}
        self.service_objects: dict[str, ServiceObject] = {}
        self.zones: dict[str, dict[str, str]] = {}
        self.network_names: dict[str, str] = {}
        self.service_names: dict[str, str] = {}

    @property
    def root(self) -> PaloScopeObjects:
        return self.parent.root if self.parent is not None else self

    def uid_for(self, name: str) -> str:
        return scoped_uid(self.scope_name, name)

    def register_network_name(self, name: str) -> str:
        uid = self.uid_for(name)
        self.network_names[name] = uid
        return uid

    def register_service_name(self, name: str) -> str:
        uid = self.uid_for(name)
        self.service_names[name] = uid
        return uid

    def add_network_object(self, nw_obj: NetworkObject) -> None:
        self.network_objects[nw_obj.obj_uid] = nw_obj

    def add_service_object(self, svc_obj: ServiceObject) -> None:
        self.service_objects[svc_obj.svc_uid] = svc_obj

    def find_network_name(self, name: str) -> str | None:
        if name in self.network_names:
            return self.network_names[name]
        return self.parent.find_network_name(name) if self.parent is not None else None

    def find_service_name(self, name: str) -> str | None:
        if name in self.service_names:
            return self.service_names[name]
        return self.parent.find_service_name(name) if self.parent is not None else None

    def has_network_uid(self, uid: str) -> bool:
        if uid in self.network_objects:
            return True
        return self.parent is not None and self.parent.has_network_uid(uid)

    def has_service_uid(self, uid: str) -> bool:
        if uid in self.service_objects:
            return True
        return self.parent is not None and self.parent.has_service_uid(uid)

    def resolve_network(self, name: str) -> tuple[str, str]:
        """
        Return (uid, name) of an address, address group, 'any' or IP literal used in a rule or group.

        Names that are neither configured nor IP literals (e.g. regions, external dynamic lists or objects of a
        parent device group) become dynamic objects.
        """
        uid = self.find_network_name(name)
        if uid is not None:
            return uid, name
        if name == palo_const.PALO_ANY:
            if not self.has_network_uid(name):
                self.root.add_network_object(create_any_network_object(name, name))
            return name, name
        if not self.has_network_uid(name):
            nw_obj = network_object_from_ip_literal(name)
            if nw_obj is None:
                FWOLogger.warning(
                    f"address '{name}' is not configured in {self.scope_name or 'shared'}, importing it as dynamic object"
                )
                nw_obj = create_dynamic_network_object(name, name, "address not found in the configuration")
            self.add_network_object(nw_obj)
        return name, name

    def resolve_service(self, name: str) -> tuple[str, str]:
        """Return (uid, name) of a service, service group, 'any', 'application-default' or predefined service."""
        uid = self.find_service_name(name)
        if uid is not None:
            return uid, name
        if not self.has_service_uid(name):
            self._create_unconfigured_service(name)
        return name, name

    def _create_unconfigured_service(self, name: str) -> None:
        if name == palo_const.PALO_ANY:
            self.root.add_service_object(create_any_service_object(name, name))
        elif name == palo_const.PALO_APPLICATION_DEFAULT:
            self.root.add_service_object(
                create_named_service_object(name, name, "the default ports of the applications of the rule")
            )
        elif name in palo_const.PALO_PREDEFINED_SERVICES:
            protocol, ports = palo_const.PALO_PREDEFINED_SERVICES[name]
            for svc_obj in create_port_service_objects(name, name, protocol, ports, "predefined service"):
                self.root.add_service_object(svc_obj)
        else:
            FWOLogger.warning(
                f"service '{name}' is not configured in {self.scope_name or 'shared'}, importing it without ports"
            )
            self.add_service_object(create_named_service_object(name, name, "service not found in the configuration"))

    def resolve_application(self, name: str) -> tuple[str, str]:
        """Return (uid, name) of an application, imported as service without ports."""
        uid = palo_const.PALO_APPLICATION_UID_PREFIX + name
        if not self.has_service_uid(uid):
            self.add_service_object(create_named_service_object(uid, name, "application"))
        return uid, name

    def resolve_zone(self, zone_name: str) -> str:
        if not self.has_zone(zone_name):
            self.zones[zone_name] = {"zone_name": zone_name}
        return zone_name

    def has_zone(self, zone_name: str) -> bool:
        if zone_name in self.zones:
            return True
        return self.parent is not None and self.parent.has_zone(zone_name)
