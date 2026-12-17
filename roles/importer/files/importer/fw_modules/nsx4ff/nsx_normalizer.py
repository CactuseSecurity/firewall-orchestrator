"""Normalization of the distributed firewall configuration of an NSX domain."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.nsx4ff import nsx_const
from fw_modules.nsx4ff.nsx_network import normalize_groups
from fw_modules.nsx4ff.nsx_objects import NsxObjectStore
from fw_modules.nsx4ff.nsx_rule import normalize_policy_rules
from fw_modules.nsx4ff.nsx_service import normalize_services
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from models.fwconfig_normalized import FwConfigNormalized
from models.gateway import Gateway
from models.rulebase import Rulebase
from utils.vendor_normalization import build_ordered_rulebase_links

if TYPE_CHECKING:
    from typing import Any

    from fw_modules.nsx4ff.nsx_models import NsxNativeConfig, NsxSecurityPolicy


def policy_sort_key(policy: NsxSecurityPolicy) -> tuple[int, int, str]:
    """Distributed firewall order: category, then sequence number of the policy (path as tie breaker)."""
    category = policy.category or ""
    if category in nsx_const.NSX_CATEGORY_ORDER:
        category_index = nsx_const.NSX_CATEGORY_ORDER.index(category)
    else:
        category_index = len(nsx_const.NSX_CATEGORY_ORDER)
    return category_index, policy.sequence_number, policy.path


def get_gateway_uid(device: dict[str, Any]) -> str:
    """The gateway uid is the device uid, which the import maps to the FWO device, its name if no uid is set."""
    gateway_uid = device.get("uid") or device.get("name")
    if not gateway_uid:
        raise FwoImporterError(f"device {device.get('id')} has neither a uid nor a name.")
    return str(gateway_uid)


def normalize_config(native_config: NsxNativeConfig, devices: list[dict[str, Any]], mgm_uid: str) -> FwConfigNormalized:
    """
    Normalize groups, services and security policies of an NSX domain.

    Each security policy becomes a rulebase. The distributed firewall evaluates all policies of all categories in
    one sequence, so every device (gateway) is linked to all rulebases in this order.

    Args:
        native_config: The native configuration.
        devices: The devices (distributed firewall gateways) to import.
        mgm_uid: The uid of the management.

    Returns:
        FwConfigNormalized: The normalized configuration.

    """
    store = NsxObjectStore()
    normalize_groups(native_config.groups, store)
    normalize_services(native_config.services, store)

    rulebases = [
        Rulebase(
            uid=policy.path,
            name=policy.display_name,
            mgm_uid=mgm_uid,
            is_global=False,
            rules=normalize_policy_rules(policy, store),
        )
        for policy in sorted(native_config.security_policies, key=policy_sort_key)
    ]
    link_order = [(rulebase.uid, False) for rulebase in rulebases]
    if not devices:
        FWOLogger.warning("NSX management has no device to import, the rules are not linked to a gateway")

    normalized_config = FwConfigNormalized()
    normalized_config.network_objects = store.network_objects
    normalized_config.service_objects = store.service_objects
    normalized_config.rulebases = rulebases
    normalized_config.gateways = [
        Gateway(
            Uid=get_gateway_uid(device), Name=device.get("name"), RulebaseLinks=build_ordered_rulebase_links(link_order)
        )
        for device in devices
    ]
    FWOLogger.debug(
        f"normalized {len(store.network_objects)} network objects, {len(store.service_objects)} service objects and "
        f"{sum(len(rulebase.rules) for rulebase in rulebases)} rules of NSX domain {native_config.domain}"
    )
    return normalized_config
