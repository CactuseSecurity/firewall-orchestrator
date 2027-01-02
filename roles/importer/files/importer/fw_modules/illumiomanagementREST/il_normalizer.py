from __future__ import annotations

from typing import TYPE_CHECKING, Any, cast

from fw_modules.illumiomanagementREST.il_label_logic import IlLabelResolver
from fw_modules.illumiomanagementREST.il_network import IlNetworkObjectCollector
from fw_modules.illumiomanagementREST.il_rule import IlRuleContext, build_rulebase_links, normalize_rule_sets
from fw_modules.illumiomanagementREST.il_service import normalize_services
from fwo_log import FWOLogger
from model_controllers.policy_gateway import get_policy_gateway_uid
from models.fwconfig_normalized import FwConfigNormalized
from models.gateway import Gateway
from models.label import LabelNormalized

if TYPE_CHECKING:
    from fw_modules.illumiomanagementREST.il_models import IllumioConfig
    from model_controllers.management_controller import ManagementController
    from models.rulebase import Rulebase

MAX_NAMED_PENDING_CHANGES = 50
DRAFT_PATH_PART = "/sec_policy/draft/"
ACTIVE_PATH_PART = "/sec_policy/active/"


def normalize_labels(collector: IlNetworkObjectCollector) -> list[LabelNormalized]:
    """Return the labels for the labelling tables: key = label dimension key, e.g. env: Production."""
    unique_labels = {(label.key, label.value) for label in collector.labels}
    return [LabelNormalized(key_name=key, value=value) for key, value in sorted(unique_labels)]


def get_active_object_names(native_config: IllumioConfig) -> dict[str, str]:
    objects = [*native_config.label_groups, *native_config.ip_lists, *native_config.services]
    return {obj.href: obj.name for obj in objects}


def describe_pending_change(change: object, active_names: dict[str, str]) -> str:
    """Name a pending change by its name, else by the name of its active version, else by its href."""
    if not isinstance(change, dict):
        return str(change)
    change_dict = cast("dict[str, Any]", change)
    href = str(change_dict.get("href", ""))
    name = change_dict.get("name") or active_names.get(href.replace(DRAFT_PATH_PART, ACTIVE_PATH_PART))
    return f"{name} ({href})" if name else href


def describe_pending_changes(native_config: IllumioConfig) -> list[str]:
    """Return "object type: object" for each object of the org with a draft change not provisioned yet."""
    active_names = get_active_object_names(native_config)
    descriptions: list[str] = []
    for object_type, changes in native_config.pending_changes.items():
        change_list = cast("list[object]", changes) if isinstance(changes, list) else [changes]
        descriptions += [f"{object_type}: {describe_pending_change(change, active_names)}" for change in change_list]
    return descriptions


def warn_about_pending_changes(native_config: IllumioConfig) -> None:
    """Log a warning naming the objects with changes that are not provisioned yet, as their active version is used."""
    descriptions = describe_pending_changes(native_config)
    if not descriptions:
        return
    named = ", ".join(descriptions[:MAX_NAMED_PENDING_CHANGES])
    more = len(descriptions) - MAX_NAMED_PENDING_CHANGES
    suffix = f" and {more} more" if more > 0 else ""
    FWOLogger.warning(
        f"Illumio PCE org {native_config.org_id} has {len(descriptions)} changes not provisioned yet, importing the "
        f"active policy (version {native_config.active_policy_version}) instead: {named}{suffix}"
    )


def build_policy_gateway(mgm_details: ManagementController, rulebases: list[Rulebase]) -> Gateway:
    """Return the dummy gateway of the management, as the policy is enforced on the workloads, with the rulebases."""
    gateway_uid = get_policy_gateway_uid(mgm_details)
    return Gateway(
        Uid=gateway_uid,
        Name=gateway_uid,
        Routing=[],
        RulebaseLinks=build_rulebase_links(rulebases),
        GlobalPolicyUid=None,
        EnforcedPolicyUids=[],
        EnforcedNatPolicyUids=[],
        ImportDisabled=False,
        ShowInUI=True,
    )


def normalize_config(native_config: IllumioConfig, mgm_details: ManagementController) -> FwConfigNormalized:
    """
    Normalize the configuration of an Illumio Core PCE org.

    Workloads become network object groups of their interface addresses (uid "workload:<id>"). Labels go to the
    labelling tables and become groups of the workloads carrying them (uid = href), label groups become groups of
    their labels and label groups, IP lists groups of their addresses and FQDNs, services service groups of their
    ports. The policy is enforced on the workloads, so FWO shows it on one dummy gateway of the management.

    Each rule set becomes one rulebase per rule kind ("1 Override Deny <name>", "2 Deny <name>", "3 Allow <name>"),
    chained in evaluation order. Rule sides become their labels as ORed AND-groups (rule labels, ANDed with the scope)
    and one network object per AND-group, the workloads carrying all its labels.

    Args:
        native_config (IllumioConfig): The native configuration of the org.
        mgm_details (ManagementController): The management details object.

    Returns:
        FwConfigNormalized: The normalized configuration.

    """
    warn_about_pending_changes(native_config)
    collector = IlNetworkObjectCollector(native_config)
    collector.add_workloads()
    collector.add_labels()
    collector.add_label_groups(native_config.label_groups)
    collector.add_ip_lists(native_config.ip_lists)
    rule_context = IlRuleContext(
        resolver=IlLabelResolver(collector.labels, native_config.label_groups),
        collector=collector,
        service_objects=normalize_services(native_config.services),
        rule_installon=get_policy_gateway_uid(mgm_details),
        mgm_uid=mgm_details.uid,
    )
    rulebases = normalize_rule_sets(native_config.rule_sets, rule_context)

    normalized_config = FwConfigNormalized()
    normalized_config.network_objects = collector.network_objects
    normalized_config.service_objects = rule_context.service_objects
    normalized_config.labels = normalize_labels(collector)
    normalized_config.rulebases = rulebases
    normalized_config.gateways = [build_policy_gateway(mgm_details, rulebases)]
    FWOLogger.debug(
        f"normalized Illumio PCE org {native_config.org_id} (version {native_config.product_version.version}, active "
        f"policy version {native_config.active_policy_version}): {len(normalized_config.network_objects)} network "
        f"objects, {len(normalized_config.service_objects)} services, {len(normalized_config.labels)} labels, "
        f"{len(rulebases)} rulebases"
    )
    return normalized_config
