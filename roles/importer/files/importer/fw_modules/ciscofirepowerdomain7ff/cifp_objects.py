"""Normalized objects of an FMC domain and the lookup of the objects and literals used in rules and groups."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fwo_log import FWOLogger
from utils.vendor_normalization import (
    create_any_network_object,
    create_any_service_object,
    create_dynamic_network_object,
    create_named_service_object,
    network_object_from_ip_literal,
)

if TYPE_CHECKING:
    from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcNetworkLiteral, FmcRef
    from models.networkobject import NetworkObject
    from models.serviceobject import ServiceObject


class FmcObjectStore:
    """
    The normalized objects of one manager config: the Global domain or another domain.

    Objects are identified by their FMC id. A lookup searches this domain, then the parent (Global) domain. Objects a
    rule needs that are not configured (literals, applications, 'any', countries and other dynamic objects) are
    created on demand: 'any' in the topmost domain, the others in the domain of the rule unless the parent already
    has them.
    """

    def __init__(self, parent: FmcObjectStore | None = None) -> None:
        self.parent = parent
        self.network_objects: dict[str, NetworkObject] = {}
        self.service_objects: dict[str, ServiceObject] = {}
        self.zones: dict[str, dict[str, str]] = {}

    @property
    def root(self) -> FmcObjectStore:
        return self.parent.root if self.parent is not None else self

    def find_network(self, uid: str) -> NetworkObject | None:
        if uid in self.network_objects:
            return self.network_objects[uid]
        return self.parent.find_network(uid) if self.parent is not None else None

    def find_service(self, uid: str) -> ServiceObject | None:
        if uid in self.service_objects:
            return self.service_objects[uid]
        return self.parent.find_service(uid) if self.parent is not None else None

    def add_network_object(self, nw_obj: NetworkObject) -> None:
        self.network_objects[nw_obj.obj_uid] = nw_obj

    def add_service_object(self, svc_obj: ServiceObject) -> None:
        self.service_objects[svc_obj.svc_uid] = svc_obj

    def resolve_any_network(self) -> tuple[str, str]:
        if self.find_network(cifp_const.FMC_ANY) is None:
            self.root.add_network_object(create_any_network_object(cifp_const.FMC_ANY, cifp_const.FMC_ANY))
        return cifp_const.FMC_ANY, cifp_const.FMC_ANY

    def resolve_any_service(self) -> tuple[str, str]:
        if self.find_service(cifp_const.FMC_ANY) is None:
            self.root.add_service_object(create_any_service_object(cifp_const.FMC_ANY, cifp_const.FMC_ANY))
        return cifp_const.FMC_ANY, cifp_const.FMC_ANY

    def resolve_network_ref(self, ref: FmcRef) -> tuple[str, str]:
        """
        Return (uid, name) of a referenced network object.

        References to objects that are not read (countries, continents, geolocations, dynamic objects, security
        group tags, objects of other domains) become dynamic objects.
        """
        uid = ref.id or ref.name or ""
        nw_obj = self.find_network(uid)
        if nw_obj is None:
            FWOLogger.debug(f"network object '{ref.name}' of type {ref.type} is imported as dynamic object")
            nw_obj = create_dynamic_network_object(uid, ref.name or uid, f"{ref.type} object")
            self.add_network_object(nw_obj)
        return nw_obj.obj_uid, nw_obj.obj_name

    def resolve_network_literal(self, literal: FmcNetworkLiteral) -> tuple[str, str]:
        """Return (uid, name) of an address literal, the uid is the literal."""
        nw_obj = self.find_network(literal.value)
        if nw_obj is None:
            nw_obj = network_object_from_ip_literal(literal.value)
            if nw_obj is None:
                FWOLogger.warning(f"invalid address literal '{literal.value}', importing it as dynamic object")
                nw_obj = create_dynamic_network_object(literal.value, literal.value, "invalid address literal")
            self.add_network_object(nw_obj)
        return nw_obj.obj_uid, nw_obj.obj_name

    def resolve_service_ref(self, ref: FmcRef) -> tuple[str, str]:
        """Return (uid, name) of a referenced port object, an unknown one becomes a service without ports."""
        uid = ref.id or ref.name or ""
        svc_obj = self.find_service(uid)
        if svc_obj is None:
            FWOLogger.warning(f"port object '{ref.name}' of type {ref.type} not found, importing it without ports")
            svc_obj = create_named_service_object(uid, ref.name or uid, f"{ref.type} object")
            self.add_service_object(svc_obj)
        return svc_obj.svc_uid, svc_obj.svc_name

    def resolve_application(
        self, ref: FmcRef, uid_prefix: str = cifp_const.FMC_APPLICATION_UID_PREFIX, kind: str = "application"
    ) -> tuple[str, str]:
        """Return (uid, name) of an application (or application filter), imported as service without ports."""
        name = ref.name or ref.id or ""
        uid = uid_prefix + name
        if self.find_service(uid) is None:
            self.add_service_object(create_named_service_object(uid, name, kind))
        return uid, name

    def resolve_zone(self, zone_name: str) -> str:
        if not self.has_zone(zone_name):
            self.zones[zone_name] = {"zone_name": zone_name}
        return zone_name

    def has_zone(self, zone_name: str) -> bool:
        if zone_name in self.zones:
            return True
        return self.parent is not None and self.parent.has_zone(zone_name)
