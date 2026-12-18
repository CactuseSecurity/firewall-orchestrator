"""Normalization of PAN-OS security rules."""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.paloaltomanagement2023ff import palo_const
from fw_modules.paloaltomanagement2023ff.palo_models import members_of
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from models.rule import RuleNormalized, RuleTrack, RuleType
from utils.vendor_normalization import join_refs_and_names

if TYPE_CHECKING:
    from fw_modules.paloaltomanagement2023ff.palo_models import PaloMemberList, PaloSecurityRule
    from fw_modules.paloaltomanagement2023ff.palo_scope import PaloScopeObjects


def _members_or_any(member_list: PaloMemberList | None) -> list[str]:
    """Return the members of a rule field, ['any'] if it is empty or contains 'any'."""
    members = members_of(member_list)
    if not members or palo_const.PALO_ANY in members:
        return [palo_const.PALO_ANY]
    return members


def normalize_rule_networks(member_list: PaloMemberList | None, scope_objects: PaloScopeObjects) -> tuple[str, str]:
    """Return the (refs, names) of the source or destination of a rule."""
    return join_refs_and_names([scope_objects.resolve_network(name) for name in _members_or_any(member_list)])


def normalize_rule_services(rule: PaloSecurityRule, scope_objects: PaloScopeObjects) -> tuple[str, str]:
    """
    Return the (refs, names) of the services of a rule, which combine its services and applications.

    PAN-OS matches a rule if both an application and a service match. The normalized rule has only one service
    field, so it lists the applications and services: with 'any' or 'application-default' as service the
    applications alone describe the rule, with 'any' as application the services alone.
    """
    applications = _members_or_any(rule.application)
    services = _members_or_any(rule.service)
    has_applications = applications != [palo_const.PALO_ANY]
    service_is_unrestricted = services in ([palo_const.PALO_ANY], [palo_const.PALO_APPLICATION_DEFAULT])

    refs_and_names: list[tuple[str, str]] = []
    if not (has_applications and service_is_unrestricted):
        refs_and_names += [scope_objects.resolve_service(name) for name in services]
    if has_applications:
        refs_and_names += [scope_objects.resolve_application(name) for name in applications]
    return join_refs_and_names(refs_and_names)


def normalize_rule_zones(member_list: PaloMemberList | None, scope_objects: PaloScopeObjects) -> str | None:
    """Return the zones of a rule side, None for 'any'."""
    zones = _members_or_any(member_list)
    if zones == [palo_const.PALO_ANY]:
        return None
    return fwo_const.LIST_DELIMITER.join(sorted({scope_objects.resolve_zone(zone) for zone in zones}))


def get_unimported_criteria(rule: PaloSecurityRule) -> list[str]:
    """
    The match criteria of a rule that the normalized rule cannot express: source users, and the restriction of the
    applications to their default ports ('application-default' as service, listed like 'any').
    """
    criteria: list[str] = []
    source_users = members_of(rule.source_user)
    if source_users not in ([], [palo_const.PALO_ANY]):
        criteria.append(f"source users {', '.join(source_users)}")
    has_applications = _members_or_any(rule.application) != [palo_const.PALO_ANY]
    if has_applications and _members_or_any(rule.service) == [palo_const.PALO_APPLICATION_DEFAULT]:
        criteria.append(palo_const.PALO_APPLICATION_DEFAULT_NOTE)
    return criteria


def get_rule_comment(rule: PaloSecurityRule) -> str | None:
    """
    The rule description, followed by a note on the criteria that are not imported: without them the rule looks
    broader than it is, so a change of them shows as a change of the comment.
    """
    unimported_criteria = get_unimported_criteria(rule)
    if not unimported_criteria:
        return rule.description
    FWOLogger.debug(f"rule '{rule.name}' has criteria that are not imported: {'; '.join(unimported_criteria)}")
    note = palo_const.PALO_UNIMPORTED_CRITERIA_NOTE + "; ".join(unimported_criteria)
    return f"{rule.description}; {note}" if rule.description else note


def get_rule_track(rule: PaloSecurityRule) -> RuleTrack:
    """PAN-OS logs at session end unless log-end is switched off."""
    logs = rule.log_end != palo_const.PALO_NO or rule.log_start == palo_const.PALO_YES
    return RuleTrack.LOG if logs else RuleTrack.NONE


def get_rule_uid(rule: PaloSecurityRule, rulebase_uid: str) -> str:
    """
    The rule uid is its uuid. Only as a fallback for an answer without uuid (PAN-OS has rule uuids from 9.0 on, which
    the importer requires), the rule name, unique in its rulebase, is used.
    """
    if rule.uuid:
        return rule.uuid
    FWOLogger.warning(f"rule '{rule.name}' has no uuid, using its name as uid")
    return f"{rulebase_uid}{palo_const.PALO_SCOPE_UID_SEPARATOR}{rule.name}"


def normalize_rule(rule: PaloSecurityRule, rulebase_uid: str, scope_objects: PaloScopeObjects) -> RuleNormalized:
    """
    Normalize a security rule.

    The rule has no install-on: the rulebase links of the gateways decide where it is enforced. Criteria that are not
    imported are named in the rule comment.
    """
    rule_src_refs, rule_src = normalize_rule_networks(rule.source, scope_objects)
    rule_dst_refs, rule_dst = normalize_rule_networks(rule.destination, scope_objects)
    rule_svc_refs, rule_svc = normalize_rule_services(rule, scope_objects)
    return RuleNormalized(
        rule_num_numeric=0,  # set during import
        rule_disabled=rule.disabled == palo_const.PALO_YES,
        rule_src_neg=rule.negate_source == palo_const.PALO_YES,
        rule_src=rule_src,
        rule_src_refs=rule_src_refs,
        rule_dst_neg=rule.negate_destination == palo_const.PALO_YES,
        rule_dst=rule_dst,
        rule_dst_refs=rule_dst_refs,
        rule_svc_neg=False,  # PAN-OS cannot negate services
        rule_svc=rule_svc,
        rule_svc_refs=rule_svc_refs,
        rule_action=palo_const.PALO_RULE_ACTIONS[rule.action],
        rule_track=get_rule_track(rule),
        rule_name=rule.name,
        rule_uid=get_rule_uid(rule, rulebase_uid),
        rule_implied=False,
        rule_type=RuleType.ACCESS,
        rule_comment=get_rule_comment(rule),
        rule_src_zone=normalize_rule_zones(rule.from_zones, scope_objects),
        rule_dst_zone=normalize_rule_zones(rule.to_zones, scope_objects),
    )


def normalize_rules(
    rules: list[PaloSecurityRule], rulebase_uid: str, scope_objects: PaloScopeObjects
) -> dict[str, RuleNormalized]:
    """Normalize the rules of a rulebase, keeping their order."""
    normalized_rules: dict[str, RuleNormalized] = {}
    for rule in rules:
        normalized_rule = normalize_rule(rule, rulebase_uid, scope_objects)
        rule_uid = str(normalized_rule.rule_uid)
        if rule_uid in normalized_rules:
            raise FwoImporterError(f"duplicate rule uid '{rule_uid}' in rulebase '{rulebase_uid}'")
        normalized_rules[rule_uid] = normalized_rule
    return normalized_rules
