"""Normalization of FMC access rules."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fw_modules.ciscofirepowerdomain7ff.cifp_service import resolve_port_literal
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from models.rule import RuleNormalized, RuleTrack, RuleType
from utils.vendor_normalization import join_refs_and_names

if TYPE_CHECKING:
    from fw_modules.ciscofirepowerdomain7ff.cifp_models import (
        FmcAccessPolicy,
        FmcAccessRule,
        FmcCriteriaSelection,
        FmcNetworkSelection,
        FmcObjectSelection,
    )
    from fw_modules.ciscofirepowerdomain7ff.cifp_objects import FmcObjectStore


def normalize_rule_networks(
    selection: FmcNetworkSelection | None, dynamic_objects: FmcObjectSelection | None, store: FmcObjectStore
) -> tuple[str, str]:
    """
    Return the (refs, names) of the source or destination networks of a rule, 'any' if none are set.

    Dynamic objects (their addresses change at runtime) count as networks and become dynamic objects.
    """
    members: list[tuple[str, str]] = []
    if selection is not None:
        members += [store.resolve_network_ref(ref) for ref in selection.objects]
        members += [store.resolve_network_literal(literal) for literal in selection.literals]
    if dynamic_objects is not None:
        members += [store.resolve_network_ref(ref) for ref in dynamic_objects.objects]
    if not members:
        members.append(store.resolve_any_network())
    return join_refs_and_names(members)


def normalize_rule_services(rule: FmcAccessRule, store: FmcObjectStore) -> tuple[str, str]:
    """
    Return the (refs, names) of the destination ports and applications of a rule, 'any' if neither is set.

    The FMC matches a rule if both a port and an application match. The normalized rule has only one service field,
    so it lists the ports, applications and application filters. Source ports are not imported (see
    get_unimported_criteria).
    """
    members: list[tuple[str, str]] = []
    if rule.destination_ports is not None:
        members += [store.resolve_service_ref(ref) for ref in rule.destination_ports.objects]
        members += [resolve_port_literal(literal, store) for literal in rule.destination_ports.literals]
    if rule.applications is not None:
        members += [store.resolve_application(application) for application in rule.applications.applications]
        members += [
            store.resolve_application(
                application_filter, cifp_const.FMC_APPLICATION_FILTER_UID_PREFIX, "application filter"
            )
            for application_filter in rule.applications.application_filters
        ]
    if not members:
        members.append(store.resolve_any_service())
    return join_refs_and_names(members)


def normalize_rule_zones(selection: FmcObjectSelection | None, store: FmcObjectStore) -> str | None:
    """Return the zones of a rule side, None for any zone."""
    zone_names: set[str] = {ref.name for ref in selection.objects if ref.name} if selection is not None else set()
    if not zone_names:
        return None
    return fwo_const.LIST_DELIMITER.join(sorted(store.resolve_zone(zone_name) for zone_name in zone_names))


def _is_set(selection: FmcCriteriaSelection | None) -> bool:
    return selection is not None and selection.has_entries()


def get_unimported_criteria(rule: FmcAccessRule) -> list[str]:
    """The criteria of a rule that the normalized rule cannot express, so that the rule matches less than it shows."""
    source_ports = rule.source_ports
    criteria = {
        "source ports": source_ports is not None and bool(source_ports.objects or source_ports.literals),
        "users": _is_set(rule.users),
        "URLs": _is_set(rule.urls),
        "VLAN tags": _is_set(rule.vlan_tags),
        "security group tags": _is_set(rule.source_security_group_tags)
        or _is_set(rule.destination_security_group_tags),
        "time ranges": bool(rule.time_range_objects),
        "inline application filters": rule.applications is not None
        and any(selection.has_entries() for selection in rule.applications.inline_application_filters),
    }
    return [criterion for criterion, is_set in criteria.items() if is_set]


def get_rule_comment(rule: FmcAccessRule) -> str | None:
    """The rule description, followed by a note on the criteria that are not imported."""
    unimported_criteria = get_unimported_criteria(rule)
    if not unimported_criteria:
        return rule.description
    FWOLogger.warning(f"rule '{rule.name}' also matches on {', '.join(unimported_criteria)}, which are not imported")
    note = cifp_const.FMC_UNIMPORTED_CRITERIA_NOTE + ", ".join(unimported_criteria)
    return f"{rule.description}; {note}" if rule.description else note


def normalize_rule(rule: FmcAccessRule, store: FmcObjectStore) -> RuleNormalized:
    """Normalize an access rule; the gateways' rulebase links decide where it is enforced, so it has no install-on."""
    rule_src_refs, rule_src = normalize_rule_networks(rule.source_networks, rule.source_dynamic_objects, store)
    rule_dst_refs, rule_dst = normalize_rule_networks(
        rule.destination_networks, rule.destination_dynamic_objects, store
    )
    rule_svc_refs, rule_svc = normalize_rule_services(rule, store)
    return RuleNormalized(
        rule_num_numeric=0,  # set during import
        rule_disabled=not rule.enabled,
        rule_src_neg=False,
        rule_src=rule_src,
        rule_src_refs=rule_src_refs,
        rule_dst_neg=False,
        rule_dst=rule_dst,
        rule_dst_refs=rule_dst_refs,
        rule_svc_neg=False,
        rule_svc=rule_svc,
        rule_svc_refs=rule_svc_refs,
        rule_action=cifp_const.FMC_RULE_ACTIONS[rule.action],
        rule_track=RuleTrack.LOG if rule.log_begin or rule.log_end else RuleTrack.NONE,
        rule_name=rule.name,
        rule_uid=rule.id,
        rule_implied=False,
        rule_type=RuleType.ACCESS,
        rule_comment=get_rule_comment(rule),
        rule_src_zone=normalize_rule_zones(rule.source_zones, store),
        rule_dst_zone=normalize_rule_zones(rule.destination_zones, store),
    )


def normalize_policy_rules(policy: FmcAccessPolicy, store: FmcObjectStore) -> dict[str, RuleNormalized]:
    """Normalize the rules of an access policy in rule order, skipping monitor rules (they only log)."""
    rules: dict[str, RuleNormalized] = {}
    for rule in policy.rules:
        if rule.action == cifp_const.FMC_MONITOR_ACTION:
            FWOLogger.debug(f"skipping monitor rule '{rule.name}' of access policy '{policy.name}'")
            continue
        if rule.id in rules:
            raise FwoImporterError(f"duplicate rule id '{rule.id}' in access policy '{policy.name}'")
        rules[rule.id] = normalize_rule(rule, store)
    return rules
