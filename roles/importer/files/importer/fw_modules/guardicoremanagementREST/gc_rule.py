from __future__ import annotations

import json
import re
from datetime import datetime, timezone
from typing import TYPE_CHECKING

import fwo_const
from fw_modules.guardicoremanagementREST import gc_const
from fw_modules.guardicoremanagementREST.gc_service import build_rule_services
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from models.rule import RuleAction, RuleLabelGroup, RuleLabels, RuleNormalized, RuleTrack, RuleType
from models.rulebase import Rulebase
from models.rulebase_link import RulebaseLinkUidBased

if TYPE_CHECKING:
    from fw_modules.guardicoremanagementREST.gc_models import (
        GcAndLabels,
        GcLabelRef,
        GcRule,
        GcRuleSide,
        GuardicoreConfig,
    )
    from fw_modules.guardicoremanagementREST.gc_network import GcNetworkObjectCollector
    from model_controllers.management_controller import ManagementController
    from models.serviceobject import ServiceObject

MILLISECONDS_PER_SECOND = 1000

GC_RULE_ACTIONS: dict[str, RuleAction] = {
    gc_const.GC_ACTION_ALLOW: RuleAction.ACCEPT,
    gc_const.GC_ACTION_ALLOW_AND_ENCRYPT: RuleAction.ACCEPT,
    gc_const.GC_ACTION_ALERT: RuleAction.INFORM,
    gc_const.GC_ACTION_BLOCK: RuleAction.DROP,
    gc_const.GC_ACTION_BLOCK_AND_ALERT: RuleAction.DROP,
}


def get_rule_installon(mgm_details: ManagementController) -> str:
    if mgm_details.devices and "name" in mgm_details.devices[0]:
        return mgm_details.devices[0]["name"]
    if mgm_details.name:
        return mgm_details.name
    if mgm_details.hostname:
        return mgm_details.hostname
    raise FwoImporterError("Management details must contain a device name or management name/hostname.")


def get_section(rule: GcRule) -> gc_const.GcSection:
    section = gc_const.GC_SECTIONS.get(rule.section_position.upper())
    if section is None:
        raise FwoImporterError(f"Guardicore rule {rule.id} has unknown section position '{rule.section_position}'")
    return section


def get_ruleset_name(rule: GcRule) -> str:
    return (rule.ruleset_name or gc_const.GC_RULESET_NAME_NONE).strip()


def get_rulebase_name(rule: GcRule) -> str:
    """
    Name the rulebase of a rule after its section and ruleset (app), e.g. "05 Allow APP-1234".

    The leading section number keeps the order of the rulebases equal to the Guardicore evaluation order.
    """
    section = get_section(rule)
    name = f"{section.number:02d} {section.name}"
    ruleset_name = get_ruleset_name(rule)
    return f"{name} {ruleset_name}" if ruleset_name else name


def get_effective_ruleset_format(ruleset_format: str | None) -> str:
    """
    Return the configured format of the common service rulesets, the default if it is empty or cannot name a ruleset per
    app: it needs {id} exactly once and {name} at most once (the FWO settings check the format in full on saving).
    """
    trimmed = (ruleset_format or "").strip()
    id_count = trimmed.count(gc_const.GC_RULESET_FORMAT_ID_PLACEHOLDER)
    name_count = trimmed.count(gc_const.GC_RULESET_FORMAT_NAME_PLACEHOLDER)
    if id_count != 1 or name_count > 1:
        return gc_const.GC_DEFAULT_COMMON_SERVICE_RULESET_FORMAT
    return trimmed


def get_ruleset_pattern(ruleset_format: str) -> re.Pattern[str]:
    """Return the pattern of the ruleset names of a format, e.g. "ComSvc .+" for "ComSvc {id}"."""
    placeholders = (gc_const.GC_RULESET_FORMAT_ID_PLACEHOLDER, gc_const.GC_RULESET_FORMAT_NAME_PLACEHOLDER)
    parts = re.split(r"(\{id\}|\{name\})", get_effective_ruleset_format(ruleset_format))
    return re.compile("".join(".+" if part in placeholders else re.escape(part) for part in parts))


def get_rulebase_sort_key(rule: GcRule, common_service_pattern: re.Pattern[str]) -> tuple[int, bool, str]:
    """
    Order the rulebases by section, within a section the rulesets of common services (named by the common service
    ruleset format) first, then alphabetically by ruleset, e.g. "05 Allow ComSvc COM-1613" before
    "05 Allow Exchange (COM-1611)".
    """
    ruleset_name = get_ruleset_name(rule)
    is_common_service = common_service_pattern.fullmatch(ruleset_name) is not None
    return get_section(rule).number, not is_common_service, ruleset_name


def get_rule_action(rule: GcRule) -> RuleAction:
    action = GC_RULE_ACTIONS.get(rule.action.upper())
    if action is None:
        raise FwoImporterError(f"Guardicore rule {rule.id} has unknown action '{rule.action}'")
    return action


def get_rule_track(rule: GcRule) -> RuleTrack:
    """Alert rules raise incidents, all other connections are recorded in the Guardicore network log."""
    return RuleTrack.ALERT if rule.action.upper() in gc_const.GC_ALERTING_ACTIONS else RuleTrack.LOG


def convert_last_hit(last_hit: int | None) -> str | None:
    if last_hit is None:
        return None
    return datetime.fromtimestamp(last_hit / MILLISECONDS_PER_SECOND, tz=timezone.utc).isoformat(timespec="seconds")


def get_rule_scope_note(rule: GcRule) -> str | None:
    """
    Name the restrictions of where a rule applies that the normalized rule cannot express: a network profile other than
    the corporate network and the worksite, e.g. "network profile: BOTH_NETWORKS; worksite: ws-1"; None for none.
    """
    notes: list[str] = []
    network_profile = (rule.network_profile or "").strip()
    if network_profile and network_profile.upper() != gc_const.GC_DEFAULT_NETWORK_PROFILE:
        notes.append(f"network profile: {network_profile}")
    worksite = rule.attributes.get(gc_const.GC_WORKSITE_ATTRIBUTE)
    if worksite:
        notes.append(f"worksite: {worksite}")
    return "; ".join(notes) if notes else None


def get_rule_comment(rule: GcRule) -> str | None:
    """Return the comment of a rule, followed by its scope restrictions in brackets (see get_rule_scope_note)."""
    comment = (rule.comments or "").strip()
    scope_note = get_rule_scope_note(rule)
    if scope_note is None:
        return comment or None
    return f"{comment} [{scope_note}]".strip()


def get_rules_to_import(rules: list[GcRule]) -> list[GcRule]:
    """
    Return the rules Centra enforces, ordered by creation time and id, and log the rules with unpublished changes.

    Centra keeps a created, modified or deleted rule in the rule list with its state until the next policy revision.
    Created rules are not enforced yet and are left out. Deleted rules are still enforced and are imported. Modified
    rules are imported with their unpublished content, as the API offers no call for the published one.
    Centra has no rule position within a section (the API names none and sorts the list by section only), so the rules
    are sorted by creation time to keep their order stable between imports.
    """
    ids_by_state: dict[str, list[str]] = {}
    for rule in rules:
        ids_by_state.setdefault((rule.state or "").upper(), []).append(rule.id)
    unpublished_notes = {
        gc_const.GC_RULE_STATE_CREATED: "created but not yet published, leaving them out",
        gc_const.GC_RULE_STATE_MODIFIED: "modified but not yet published, importing their unpublished content",
        gc_const.GC_RULE_STATE_DELETED: "deleted but not yet published, importing them as still enforced",
    }
    for state, note in unpublished_notes.items():
        if state in ids_by_state:
            FWOLogger.warning(f"Guardicore rules {', '.join(ids_by_state[state])} are {note}")
    enforced = [rule for rule in rules if (rule.state or "").upper() != gc_const.GC_RULE_STATE_CREATED]
    return sorted(enforced, key=lambda rule: rule.get_creation_order())


def resolve_label_key_value(label_ref: GcLabelRef, collector: GcNetworkObjectCollector) -> tuple[str, str] | None:
    """
    Return key and value of a referenced label, preferring the full label over the reference.

    Returns None if key or value is missing.
    """
    label = collector.labels_by_id.get(label_ref.id)
    key = label.key if label is not None else label_ref.key
    value = label.value if label is not None else label_ref.value
    if key is None or value is None:
        FWOLogger.warning(
            f"Guardicore label {label_ref.id} has no key or value, leaving its AND-group out of the rule labels"
        )
        return None
    return key, value


def get_label_group(and_labels: GcAndLabels, collector: GcNetworkObjectCollector) -> RuleLabelGroup | None:
    """
    Return an AND-group of labels as {"label-key": "label-value"}, several values of one key as sorted list.

    Returns None if the group is empty or contains a label without key or value: leaving out such a label would widen
    the group, whereas its network object matches no address at all.
    """
    values_by_key: dict[str, list[str]] = {}
    for label_ref in and_labels.and_labels:
        key_value = resolve_label_key_value(label_ref, collector)
        if key_value is None:
            return None
        key, value = key_value
        values = values_by_key.setdefault(key, [])
        if value not in values:
            values.append(value)
    if len(values_by_key) == 0:
        return None
    return {key: values[0] if len(values) == 1 else sorted(values) for key, values in sorted(values_by_key.items())}


def get_side_labels(side: GcRuleSide, collector: GcNetworkObjectCollector) -> RuleLabels | None:
    """
    Return the labels of a rule side as list of ORed AND-groups, e.g. [{"AppRole": "AR1", "Stage": "Prod"}].

    The groups are deduplicated and sorted, so that a different order in Guardicore is no rule change.
    Labels referenced via Guardicore label groups are not part of the result, they only become network objects.
    Returns None if the side has no labels.
    """
    if side.labels is None:
        return None
    groups_by_sort_key: dict[str, RuleLabelGroup] = {}
    for and_labels in side.labels.or_labels:
        group = get_label_group(and_labels, collector)
        if group is not None:
            groups_by_sort_key[json.dumps(group, sort_keys=True)] = group
    if len(groups_by_sort_key) == 0:
        return None
    return [groups_by_sort_key[sort_key] for sort_key in sorted(groups_by_sort_key)]


def normalize_rule(
    rule: GcRule,
    collector: GcNetworkObjectCollector,
    services: list[ServiceObject],
    rule_installon: str,
) -> RuleNormalized:
    src_uids = collector.resolve_rule_side(rule.source, rule.id)
    dst_uids = collector.resolve_rule_side(rule.destination, rule.id)
    svc_uids = [service.svc_uid for service in services]
    return RuleNormalized(
        rule_num_numeric=0,  # set during import
        rule_disabled=not rule.enabled,
        rule_src_neg=False,
        rule_src=fwo_const.LIST_DELIMITER.join(collector.get_names(src_uids)),
        rule_src_refs=fwo_const.LIST_DELIMITER.join(src_uids),
        rule_dst_neg=False,
        rule_dst=fwo_const.LIST_DELIMITER.join(collector.get_names(dst_uids)),
        rule_dst_refs=fwo_const.LIST_DELIMITER.join(dst_uids),
        rule_svc_neg=False,
        rule_svc=fwo_const.LIST_DELIMITER.join(service.svc_name for service in services),
        rule_svc_refs=fwo_const.LIST_DELIMITER.join(svc_uids),
        rule_action=get_rule_action(rule),
        rule_track=get_rule_track(rule),
        rule_installon=rule_installon,
        rule_name=rule.ruleset_name or None,
        rule_uid=rule.id,
        rule_implied=False,
        rule_type=RuleType.ACCESS,
        # the database does not store the last change admin yet, so a value would differ from the previous config
        # read back from the database on every import (as for the other modules)
        last_change_admin=None,
        last_hit=convert_last_hit(rule.last_hit),
        rule_comment=get_rule_comment(rule),
        rule_src_labels=get_side_labels(rule.source, collector),
        rule_dst_labels=get_side_labels(rule.destination, collector),
    )


def normalize_rules(
    native_config: GuardicoreConfig,
    collector: GcNetworkObjectCollector,
    mgm_details: ManagementController,
    service_objects: dict[str, ServiceObject],
    common_service_ruleset_format: str = gc_const.GC_DEFAULT_COMMON_SERVICE_RULESET_FORMAT,
) -> list[Rulebase]:
    """
    Normalize the Guardicore segmentation rules into one rulebase per section and ruleset, sorted by section, within a
    section the rulesets of common services first and then by name (see get_rulebase_sort_key).

    Only the rules Centra enforces are normalized, ordered by creation time (see get_rules_to_import).
    The services used by the rules are added to service_objects.
    """
    rule_installon = get_rule_installon(mgm_details)
    common_service_pattern = get_ruleset_pattern(common_service_ruleset_format)
    rulebases: dict[str, Rulebase] = {}
    sort_keys: dict[str, tuple[int, bool, str]] = {}
    for rule in get_rules_to_import(native_config.rules):
        services = build_rule_services(rule)
        if len(services) == 0:
            FWOLogger.warning(f"skipping Guardicore rule {rule.id} as it matches no service")
            continue
        for service in services:
            service_objects.setdefault(service.svc_uid, service)
        rulebase_name = get_rulebase_name(rule)
        rulebase = rulebases.setdefault(
            rulebase_name, Rulebase(uid=rulebase_name, name=rulebase_name, mgm_uid=mgm_details.uid, rules={})
        )
        sort_keys.setdefault(rulebase_name, get_rulebase_sort_key(rule, common_service_pattern))
        rulebase.rules[rule.id] = normalize_rule(rule, collector, services, rule_installon)
    return [rulebases[name] for name in sorted(rulebases, key=lambda name: sort_keys[name])]


def build_rulebase_links(rulebases: list[Rulebase]) -> list[RulebaseLinkUidBased]:
    """Chain the rulebases in their order, starting with the first one."""
    links: list[RulebaseLinkUidBased] = []
    for index, rulebase in enumerate(rulebases):
        links.append(
            RulebaseLinkUidBased(
                from_rulebase_uid=rulebases[index - 1].uid if index > 0 else None,
                to_rulebase_uid=rulebase.uid,
                link_type="ordered",
                is_initial=index == 0,
                is_global=False,
                is_section=False,
            )
        )
    return links
