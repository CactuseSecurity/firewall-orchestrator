"""
Normalization of an FMC: a single domain (one manager) or a multi-domain FMC (super manager for the Global domain
with one sub-manager per domain).
"""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fw_modules.ciscofirepowerdomain7ff.cifp_mapping import (
    FmcDomainRef,
    find_domain,
    find_sub_manager_domains,
    get_global_domain,
    get_importable_devices,
    get_importable_sub_managers,
    match_fmc_device,
)
from fw_modules.ciscofirepowerdomain7ff.cifp_network import normalize_network_objects
from fw_modules.ciscofirepowerdomain7ff.cifp_objects import FmcObjectStore
from fw_modules.ciscofirepowerdomain7ff.cifp_rule import normalize_policy_rules
from fw_modules.ciscofirepowerdomain7ff.cifp_service import normalize_service_objects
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

    from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcAccessPolicy, FmcDomainConfig, FmcNativeConfig
    from models.management import Management


class FmcManagerConfig:
    """The objects, rulebases and gateways of one manager while they are normalized."""

    def __init__(
        self, management: Management, store: FmcObjectStore, is_super_manager: bool, domain_uid: str | None = None
    ) -> None:
        self.management = management
        self.store = store
        self.is_super_manager = is_super_manager
        self.domain_uid = domain_uid
        self.rulebases: dict[str, Rulebase] = {}
        self.gateways: list[Gateway] = []

    def to_manager(self) -> FwConfigManager:
        normalized_config = FwConfigNormalized()
        normalized_config.network_objects = self.store.network_objects
        normalized_config.service_objects = self.store.service_objects
        normalized_config.zone_objects = dict(self.store.zones)
        normalized_config.rulebases = list(self.rulebases.values())
        normalized_config.gateways = self.gateways
        return FwConfigManager(
            manager_uid=self.management.uid,
            manager_name=self.management.name,
            is_super_manager=self.is_super_manager,
            domain_name=self.management.domain_name,
            domain_uid=self.management.domain_uid,
            sub_manager_ids=self.management.sub_manager_ids if self.is_super_manager else [],
            configs=[normalized_config],
        )


def normalize_domain_objects(domain_config: FmcDomainConfig, store: FmcObjectStore, skip_owner: str | None) -> None:
    """Normalize the objects of a domain, without those owned by skip_owner (the Global domain of a sub-manager)."""
    network_objects = [
        obj for obj in domain_config.network_objects if skip_owner is None or obj.owner_domain_uid != skip_owner
    ]
    network_groups = [
        obj for obj in domain_config.network_groups if skip_owner is None or obj.owner_domain_uid != skip_owner
    ]
    port_objects = [
        obj for obj in domain_config.port_objects if skip_owner is None or obj.owner_domain_uid != skip_owner
    ]
    port_groups = [obj for obj in domain_config.port_groups if skip_owner is None or obj.owner_domain_uid != skip_owner]
    normalize_network_objects(network_objects, network_groups, store)
    normalize_service_objects(port_objects, port_groups, store)
    for zone in domain_config.security_zones:
        if zone.name:
            store.resolve_zone(zone.name)


def add_policy_rulebase(manager_config: FmcManagerConfig, policy: FmcAccessPolicy, is_global: bool) -> None:
    """Add an access policy as rulebase of a manager, unless it is there already."""
    if policy.id not in manager_config.rulebases:
        manager_config.rulebases[policy.id] = Rulebase(
            uid=policy.id,
            name=policy.name,
            mgm_uid=manager_config.management.uid,
            is_global=is_global,
            rules=normalize_policy_rules(policy, manager_config.store),
        )


def add_gateways(
    manager_config: FmcManagerConfig,
    domain_config: FmcDomainConfig,
    devices: list[dict[str, Any]],
    global_config: FmcManagerConfig | None,
) -> None:
    """
    Normalize the access policies of the devices of a domain and add a gateway per device.

    A policy owned by the Global domain of a multi-domain FMC becomes a rulebase of the super manager.
    """
    policies = {policy.id: policy for policy in domain_config.access_policies}
    for device in devices:
        fmc_device = match_fmc_device(device, domain_config.devices)
        links: list[tuple[str, bool]] = []
        policy_id = fmc_device.access_policy.id if fmc_device.access_policy is not None else None
        if global_config is not None and policy_id in global_config.rulebases:
            # a policy of the Global domain, already a rulebase of the super manager
            links.append((policy_id, True))
        elif policy_id is not None and policy_id in policies:
            policy = policies[policy_id]
            is_global = global_config is not None and policy.owner_domain_uid == global_config.domain_uid
            target_config = global_config if is_global and global_config is not None else manager_config
            add_policy_rulebase(target_config, policy, is_global)
            links.append((policy.id, is_global))
        else:
            FWOLogger.warning(f"no access policy found for FMC device '{fmc_device.name}'")
        manager_config.gateways.append(
            Gateway(
                Uid=get_gateway_uid(device), Name=device.get("name"), RulebaseLinks=build_ordered_rulebase_links(links)
            )
        )


def get_domain_refs(native_config: FmcNativeConfig) -> list[FmcDomainRef]:
    return [FmcDomainRef(uid=domain.domain_uid, name=domain.domain_name) for domain in native_config.domains]


def get_domain_config(native_config: FmcNativeConfig, domain: FmcDomainRef) -> FmcDomainConfig:
    for domain_config in native_config.domains:
        if domain_config.domain_uid == domain.uid:
            return domain_config
    raise FwoImporterError(f"the native config contains no FMC domain '{domain.name}'")


def normalize_single_domain(
    native_config: FmcNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    domain_config = get_domain_config(native_config, find_domain(get_domain_refs(native_config), mgm_details))
    manager_config = FmcManagerConfig(mgm_details, FmcObjectStore(), is_super_manager=False)
    normalize_domain_objects(domain_config, manager_config.store, skip_owner=None)
    require_unique_gateway_uids(mgm_details)
    add_gateways(manager_config, domain_config, get_importable_devices(mgm_details.devices, force_import), None)
    manager_list = FwConfigManagerListController()
    manager_list.add_manager(manager_config.to_manager())
    return manager_list


def normalize_multi_domain(
    native_config: FmcNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    """
    Normalize a multi-domain FMC: the super manager holds the objects and access policies of the Global domain,
    each sub-manager those of its domain. Objects of intermediate domains are imported into each sub-manager below.
    """
    check_super_manager(
        mgm_details,
        get_importable_devices(mgm_details.devices, force_import),
        get_importable_sub_managers(mgm_details, force_import),
        cifp_const.FMC_SUB_MANAGEMENT_TYPE,
    )
    domain_refs = get_domain_refs(native_config)
    global_domain = get_global_domain(domain_refs)
    global_store = FmcObjectStore()
    global_config = FmcManagerConfig(mgm_details, global_store, is_super_manager=True, domain_uid=global_domain.uid)
    global_domain_config = get_domain_config(native_config, global_domain)
    normalize_domain_objects(global_domain_config, global_store, skip_owner=None)
    # all policies of the Global domain, also those of paused sub-managers whose gateways keep linking to them
    for policy in global_domain_config.access_policies:
        add_policy_rulebase(global_config, policy, is_global=True)

    sub_configs: list[FmcManagerConfig] = []
    sub_managers = get_importable_sub_managers(mgm_details, force_import)
    for sub_manager, domain in find_sub_manager_domains(domain_refs, sub_managers):
        domain_config = get_domain_config(native_config, domain)
        sub_config = FmcManagerConfig(sub_manager, FmcObjectStore(parent=global_store), is_super_manager=False)
        normalize_domain_objects(domain_config, sub_config.store, skip_owner=global_domain.uid)
        require_unique_gateway_uids(sub_manager)
        add_gateways(
            sub_config, domain_config, get_importable_devices(sub_manager.devices, force_import), global_config
        )
        sub_configs.append(sub_config)

    # the global objects are complete only now: rules of the domains may have added 'any' objects
    manager_list = FwConfigManagerListController()
    manager_list.add_manager(global_config.to_manager())
    for sub_config in sub_configs:
        manager_list.add_manager(sub_config.to_manager())
    return manager_list


def normalize_config(
    native_config: FmcNativeConfig, mgm_details: Management, force_import: bool
) -> FwConfigManagerListController:
    """
    Normalize the native configuration of an FMC.

    Raises:
        FwoImporterError: If the native config does not match the kind of management.

    """
    if native_config.is_multi_domain != mgm_details.is_super_manager:
        raise FwoImporterError(
            f"the native config is {'' if native_config.is_multi_domain else 'not '}from a multi-domain FMC, "
            f"but management '{mgm_details.name}' is {'' if mgm_details.is_super_manager else 'no '}super manager"
        )
    if native_config.is_multi_domain:
        return normalize_multi_domain(native_config, mgm_details, force_import)
    return normalize_single_domain(native_config, mgm_details, force_import)
