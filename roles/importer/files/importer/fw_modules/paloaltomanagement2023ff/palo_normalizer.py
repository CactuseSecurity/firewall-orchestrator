"""Normalization of a PAN-OS firewall (one manager) or Panorama (super manager with one sub-manager per device group)."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.paloaltomanagement2023ff import palo_const
from fw_modules.paloaltomanagement2023ff.palo_mapping import (
    get_device_group_name,
    get_importable_devices,
    get_importable_sub_managers,
    get_vsys_name,
)
from fw_modules.paloaltomanagement2023ff.palo_network import normalize_scope_network_objects
from fw_modules.paloaltomanagement2023ff.palo_rule import normalize_rules
from fw_modules.paloaltomanagement2023ff.palo_scope import PaloScopeObjects
from fw_modules.paloaltomanagement2023ff.palo_service import normalize_scope_services
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from models.fwconfig_normalized import FwConfigNormalized
from models.fwconfigmanager import FwConfigManager
from models.gateway import Gateway
from models.rulebase import Rulebase
from utils.vendor_normalization import (
    build_ordered_rulebase_links,
    check_super_manager,
    get_gateway_uid,
    require_unique_gateway_uids,
)

if TYPE_CHECKING:
    from typing import Any

    from fw_modules.paloaltomanagement2023ff.palo_models import PaloNativeConfig, PaloScopeConfig
    from models.management import Management


def get_rulebase_uid(scope: PaloScopeConfig, rulebase_key: str) -> str:
    """Rulebase uid '<location>/<vsys or device group>/<pre|post|security>', 'shared/<pre|post>' for shared rules."""
    if scope.location == palo_const.PALO_LOCATION_SHARED:
        return f"{palo_const.PALO_LOCATION_SHARED}/{rulebase_key}"
    return f"{scope.location}/{scope.name}/{rulebase_key}"


def normalize_scope_objects(scope: PaloScopeConfig, scope_objects: PaloScopeObjects) -> None:
    normalize_scope_network_objects(scope, scope_objects)
    normalize_scope_services(scope, scope_objects)
    for zone in scope.zones:
        scope_objects.resolve_zone(zone.name)


def normalize_scope_rulebases(
    scope: PaloScopeConfig,
    scope_objects: PaloScopeObjects,
    mgm_uid: str,
    rulebase_keys: tuple[str, ...],
    is_global: bool = False,
) -> list[Rulebase]:
    """Normalize the rulebases of a location, an absent rulebase becomes an empty one."""
    rulebases: list[Rulebase] = []
    for rulebase_key in rulebase_keys:
        rulebase_uid = get_rulebase_uid(scope, rulebase_key)
        rules = normalize_rules(scope.rulebases.get(rulebase_key, []), rulebase_uid, scope_objects)
        rulebases.append(
            Rulebase(
                uid=rulebase_uid,
                name=f"{scope.name} {rulebase_key}",
                mgm_uid=mgm_uid,
                is_global=is_global,
                rules=rules,
            )
        )
    return rulebases


def build_config(
    object_scopes: list[PaloScopeObjects], rulebases: list[Rulebase], gateways: list[Gateway]
) -> FwConfigNormalized:
    normalized_config = FwConfigNormalized()
    for scope_objects in object_scopes:
        normalized_config.network_objects.update(scope_objects.network_objects)
        normalized_config.service_objects.update(scope_objects.service_objects)
        normalized_config.zone_objects.update(scope_objects.zones)
    normalized_config.rulebases = rulebases
    normalized_config.gateways = gateways
    return normalized_config


def build_gateway(device: dict[str, Any], rulebases: list[tuple[str, bool]]) -> Gateway:
    return Gateway(
        Uid=get_gateway_uid(device),
        Name=device.get("name"),
        RulebaseLinks=build_ordered_rulebase_links(rulebases),
    )


def build_manager(management: Management, config: FwConfigNormalized, is_super_manager: bool) -> FwConfigManager:
    return FwConfigManager(
        manager_uid=management.uid,
        manager_name=management.name,
        is_super_manager=is_super_manager,
        domain_name=management.domain_name,
        domain_uid=management.domain_uid,
        sub_manager_ids=management.sub_manager_ids if is_super_manager else [],
        configs=[config],
    )


def find_scope(native_config: PaloNativeConfig, location: str, name: str) -> PaloScopeConfig:
    for scope in native_config.scopes:
        if scope.location == location and scope.name == name:
            return scope
    raise FwoImporterError(f"the native config contains no {location} '{name}'")


def normalize_panorama(
    native_config: PaloNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    """
    Normalize a Panorama: the super manager holds the shared objects and the shared pre and post rules, each
    sub-manager the objects and rules of its device group.

    A firewall of a device group processes the shared pre rules, the pre rules of the device group, its local rules
    (not part of Panorama), the post rules of the device group and the shared post rules. The links of its gateway
    follow this order. Device groups nested in other device groups are imported without the objects and rules of
    their parent device groups.
    """
    check_super_manager(
        mgm_details,
        get_importable_devices(mgm_details.devices, force_import),
        get_importable_sub_managers(mgm_details, force_import),
        palo_const.PALO_SUB_MANAGEMENT_TYPE,
    )
    rulebase_keys = (palo_const.PALO_RULEBASE_PRE, palo_const.PALO_RULEBASE_POST)
    shared_objects = PaloScopeObjects(None)
    normalize_scope_objects(native_config.shared, shared_objects)
    shared_rulebases = normalize_scope_rulebases(
        native_config.shared, shared_objects, mgm_details.uid, rulebase_keys, is_global=True
    )
    shared_pre_uid, shared_post_uid = (rulebase.uid for rulebase in shared_rulebases)

    sub_managers: list[tuple[Management, PaloScopeObjects, list[Rulebase], list[Gateway]]] = []
    for sub_manager in get_importable_sub_managers(mgm_details, force_import):
        scope = find_scope(native_config, palo_const.PALO_LOCATION_DEVICE_GROUP, get_device_group_name(sub_manager))
        scope_objects = PaloScopeObjects(scope.name, parent=shared_objects)
        normalize_scope_objects(scope, scope_objects)
        rulebases = normalize_scope_rulebases(scope, scope_objects, sub_manager.uid, rulebase_keys)
        dg_pre_uid, dg_post_uid = (rulebase.uid for rulebase in rulebases)
        link_order = [(shared_pre_uid, True), (dg_pre_uid, False), (dg_post_uid, False), (shared_post_uid, True)]
        require_unique_gateway_uids(sub_manager)
        gateways = [
            build_gateway(device, link_order) for device in get_importable_devices(sub_manager.devices, force_import)
        ]
        sub_managers.append((sub_manager, scope_objects, rulebases, gateways))

    # the shared objects are complete only now: rules of device groups may have added 'any' or predefined services
    manager_list = FwConfigManagerListController()
    manager_list.add_manager(
        build_manager(mgm_details, build_config([shared_objects], shared_rulebases, []), is_super_manager=True)
    )
    for sub_manager, scope_objects, rulebases, gateways in sub_managers:
        manager_list.add_manager(
            build_manager(sub_manager, build_config([scope_objects], rulebases, gateways), is_super_manager=False)
        )
    return manager_list


def normalize_firewall(
    native_config: PaloNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    """
    Normalize a firewall: one manager with the shared objects and the objects and rules of the virtual systems of
    its devices. Each device (gateway) is linked to the rulebase of its virtual system.
    """
    rulebase_keys = (palo_const.PALO_RULEBASE_LOCAL,)
    shared_objects = PaloScopeObjects(None)
    normalize_scope_objects(native_config.shared, shared_objects)

    object_scopes = [shared_objects]
    rulebases: list[Rulebase] = []
    for scope in native_config.scopes:
        scope_objects = PaloScopeObjects(scope.name, parent=shared_objects)
        normalize_scope_objects(scope, scope_objects)
        rulebases += normalize_scope_rulebases(scope, scope_objects, mgm_details.uid, rulebase_keys)
        object_scopes.append(scope_objects)

    gateways: list[Gateway] = []
    require_unique_gateway_uids(mgm_details)
    for device in get_importable_devices(mgm_details.devices, force_import):
        scope = find_scope(native_config, palo_const.PALO_LOCATION_VSYS, get_vsys_name(device))
        gateways.append(build_gateway(device, [(get_rulebase_uid(scope, palo_const.PALO_RULEBASE_LOCAL), False)]))

    manager_list = FwConfigManagerListController()
    manager_list.add_manager(
        build_manager(mgm_details, build_config(object_scopes, rulebases, gateways), is_super_manager=False)
    )
    return manager_list


def normalize_config(
    native_config: PaloNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    """
    Normalize the native configuration of a Panorama (super manager) or a firewall.

    Raises:
        FwoImporterError: If the native config does not match the kind of management.

    """
    if native_config.is_panorama != mgm_details.is_super_manager:
        raise FwoImporterError(
            "the native config is from a "
            + ("Panorama" if native_config.is_panorama else "firewall")
            + f", but management '{mgm_details.name}' is "
            + ("" if mgm_details.is_super_manager else "no ")
            + "super manager"
        )
    if native_config.is_panorama:
        manager_list = normalize_panorama(native_config, mgm_details, force_import)
    else:
        manager_list = normalize_firewall(native_config, mgm_details, force_import)
    FWOLogger.debug(f"normalized {len(manager_list.ManagerSet)} Palo Alto manager config(s)")
    return manager_list
