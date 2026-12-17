"""Normalization of NSX distributed firewall rules."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.nsx4ff import nsx_const
from fw_modules.nsx4ff.nsx_service import normalize_service_entries
from fwo_exceptions import FwoImporterError
from models.rule import RuleNormalized, RuleTrack, RuleType
from utils.vendor_normalization import join_refs_and_names

if TYPE_CHECKING:
    from fw_modules.nsx4ff.nsx_models import NsxRule, NsxSecurityPolicy
    from fw_modules.nsx4ff.nsx_objects import NsxObjectStore


def _items_or_any(items: list[str]) -> list[str]:
    """'ANY' (the API compares it case-insensitively) or no item at all means any."""
    if not items or any(item.strip().upper() == nsx_const.NSX_ANY for item in items):
        return [nsx_const.NSX_ANY]
    return items


def normalize_rule_networks(items: list[str], store: NsxObjectStore) -> tuple[str, str]:
    """Return the (refs, names) of the source or destination groups of a rule."""
    return join_refs_and_names([store.resolve_network(item) for item in _items_or_any(items)])


def normalize_rule_services(rule: NsxRule, store: NsxObjectStore) -> tuple[str, str]:
    """
    Return the (refs, names) of the services of a rule.

    Service entries defined in the rule itself become a service '<rule path>/service-entries'; they restrict the
    rule together with the referenced services, so 'ANY' is dropped when the rule has service entries.
    """
    services = _items_or_any(rule.services)
    refs_and_names: list[tuple[str, str]] = []
    if rule.service_entries:
        inline_service = normalize_service_entries(
            f"{rule.path}/service-entries", f"{rule.display_name} services", None, rule.service_entries, store
        )
        store.add_service_object(inline_service)
        refs_and_names.append((inline_service.svc_uid, inline_service.svc_name))
        services = [service for service in services if service.strip().upper() != nsx_const.NSX_ANY]
    refs_and_names += [store.resolve_service(service) for service in services]
    return join_refs_and_names(refs_and_names)


def normalize_rule(rule: NsxRule, store: NsxObjectStore) -> RuleNormalized:
    """
    Normalize a rule.

    The rule has no install-on, the distributed firewall gateways are linked to all policies. The applied-to
    scope and the direction of the rule are not imported.
    """
    rule_src_refs, rule_src = normalize_rule_networks(rule.source_groups, store)
    rule_dst_refs, rule_dst = normalize_rule_networks(rule.destination_groups, store)
    rule_svc_refs, rule_svc = normalize_rule_services(rule, store)
    return RuleNormalized(
        rule_num_numeric=0,  # set during import
        rule_disabled=rule.disabled,
        rule_src_neg=rule.sources_excluded,
        rule_src=rule_src,
        rule_src_refs=rule_src_refs,
        rule_dst_neg=rule.destinations_excluded,
        rule_dst=rule_dst,
        rule_dst_refs=rule_dst_refs,
        rule_svc_neg=False,
        rule_svc=rule_svc,
        rule_svc_refs=rule_svc_refs,
        rule_action=nsx_const.NSX_RULE_ACTIONS[rule.action],
        rule_track=RuleTrack.LOG if rule.logged else RuleTrack.NONE,
        rule_name=rule.display_name,
        rule_uid=rule.unique_id or rule.path,
        rule_implied=False,
        rule_type=RuleType.ACCESS,
        rule_comment=rule.description or rule.notes,
    )


def normalize_policy_rules(policy: NsxSecurityPolicy, store: NsxObjectStore) -> dict[str, RuleNormalized]:
    """Normalize the rules of a policy in the order of their sequence numbers."""
    rules: dict[str, RuleNormalized] = {}
    for rule in sorted(policy.rules, key=lambda policy_rule: policy_rule.sequence_number):
        normalized_rule = normalize_rule(rule, store)
        rule_uid = str(normalized_rule.rule_uid)
        if rule_uid in rules:
            raise FwoImporterError(f"duplicate rule uid '{rule_uid}' in NSX policy '{policy.path}'")
        rules[rule_uid] = normalized_rule
    return rules
