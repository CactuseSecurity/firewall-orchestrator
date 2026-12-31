from __future__ import annotations

import json
import re
from dataclasses import dataclass
from typing import TYPE_CHECKING, NamedTuple

import fwo_const
from fw_modules.illumiomanagementREST import il_const
from fw_modules.illumiomanagementREST.il_label_logic import (
    AndGroupLimit,
    IlLabelResolver,
    TooManyAndGroupsError,
    get_and_group_key,
    unique_and_groups,
)
from fw_modules.illumiomanagementREST.il_models import IlRuleService
from fw_modules.illumiomanagementREST.il_service import build_port_entry_service
from fwo_log import FWOLogger
from models.rule import RuleAction, RuleNormalized, RuleTrack, RuleType
from models.rulebase import Rulebase
from models.rulebase_link import RulebaseLinkUidBased
from models.serviceobject import ServiceObject

if TYPE_CHECKING:
    from collections.abc import Iterator

    from fw_modules.illumiomanagementREST.il_label_logic import LabelAndGroup
    from fw_modules.illumiomanagementREST.il_models import IlActor, IlRule, IlRuleSet
    from fw_modules.illumiomanagementREST.il_network import IlNetworkObjectCollector
    from models.rule import RuleLabels

ScopeGroups = list["LabelAndGroup"]


class IlScope(NamedTuple):
    """A scope of a rule set: its labels as ORed AND-groups, and its key, which names it in rule uids."""

    groups: ScopeGroups
    key: str


@dataclass
class IlRuleContext:
    """What normalizing the rules of an org needs: label logic, network objects, services and the gateway."""

    resolver: IlLabelResolver
    collector: IlNetworkObjectCollector
    service_objects: dict[str, ServiceObject]
    rule_installon: str
    mgm_uid: str


class InstanceGroups(NamedTuple):
    """The labels of both sides of a rule instance as ORed AND-groups, ANDed with its scope."""

    consumers: list[LabelAndGroup]
    providers: list[LabelAndGroup]


class SideResult(NamedTuple):
    """A resolved rule side: the uids of its network objects (ORed) and its labels as ORed AND-groups."""

    uids: list[str]
    labels: RuleLabels | None


def get_natural_sort_key(text: str) -> list[int | str]:
    """Sort key that orders numbers by value, e.g. sec_rules/2 before sec_rules/10."""
    return [int(part) if part.isdigit() else part for part in re.split(r"(\d+)", text)]


def resolves_workloads(rule: IlRule, side: str) -> bool:
    """Tell whether the labels of a rule side resolve to workloads (the default) rather than to virtual services only."""
    if rule.resolve_labels_as is None:
        return True
    return il_const.IL_RESOLVE_AS_WORKLOADS in rule.resolve_labels_as.get(side, [il_const.IL_RESOLVE_AS_WORKLOADS])


def get_side_actors(rule: IlRule, side: str) -> list[IlActor]:
    return rule.consumers if side == il_const.IL_SIDE_CONSUMERS else rule.providers


def get_side_context(rule: IlRule, side: str) -> str:
    """Name a rule side in log messages."""
    return f"Illumio rule {rule.href} {side}"


def iterate_side_groups(
    label_groups: list[LabelAndGroup], has_all_workloads: bool, scope_groups: ScopeGroups | None
) -> Iterator[LabelAndGroup]:
    """
    Yield the AND-groups of a side in a scope one by one: its labels, ANDed with the scope if the side is restricted to
    it, and for "all workloads" the labels of the scope. Without scope labels, "all workloads" is no AND-group, see
    includes_all_workloads.
    """
    if scope_groups is None:
        yield from label_groups
        return
    yield from IlLabelResolver.restrict(label_groups, scope_groups)
    if has_all_workloads:
        yield from (scope_group for scope_group in scope_groups if scope_group)


def get_side_groups(
    rule: IlRule, side: str, scopes: list[ScopeGroups | None], resolver: IlLabelResolver
) -> list[list[LabelAndGroup]]:
    """
    Return the AND-groups of a rule side in each of the scopes, without adding network objects.

    Raises:
        TooManyAndGroupsError: If the side expands to too many AND-groups, counted over all scopes.

    """
    actors = get_side_actors(rule, side)
    context = get_side_context(rule, side)
    label_groups = resolver.get_and_groups(actors, context) if resolver.has_labels(actors) else []
    has_all_workloads = any(actor.actors == il_const.IL_ACTORS_ALL_WORKLOADS for actor in actors)
    limit = AndGroupLimit(context)
    return [
        unique_and_groups(limit.check(iterate_side_groups(label_groups, has_all_workloads, scope_groups)))
        for scope_groups in scopes
    ]


def includes_all_workloads(actor: IlActor, scope_groups: ScopeGroups | None) -> bool:
    """Tell whether an actor stands for all workloads, managed and unmanaged: not if a scope restricts it to its labels."""
    if actor.actors != il_const.IL_ACTORS_ALL_WORKLOADS:
        return False
    return scope_groups is None or any(not scope_group for scope_group in scope_groups)


def get_workload_uids(actor: IlActor, scope_groups: ScopeGroups | None, context: str, ctx: IlRuleContext) -> list[str]:
    """Return the uid of a named workload; [] if it is outside the scope, as Illumio leaves it out then, too."""
    if actor.workload is None:
        return []
    href = actor.workload.href
    if scope_groups is not None and not ctx.collector.is_workload_in_scope(href, scope_groups):
        FWOLogger.warning(f"{context}: leaving out the workload {href}, it is outside the scope of the rule set")
        return []
    return [ctx.collector.add_workload_actor(href)]


def get_actor_uids(actor: IlActor, scope_groups: ScopeGroups | None, context: str, ctx: IlRuleContext) -> list[str]:
    """
    Return the uids of an actor that is no label: IP list, workload (filtered by the scope), or a placeholder for an
    unsupported kind, also for a label exclusion.
    """
    uids: list[str] = []
    if actor.ip_list is not None:
        uids.append(ctx.collector.add_ip_list_actor(actor.ip_list.href))
    uids += get_workload_uids(actor, scope_groups, context, ctx)
    unsupported = actor.get_unsupported_kinds()
    if actor.exclusion:
        unsupported.append("label exclusion")
    if actor.actors is not None and actor.actors != il_const.IL_ACTORS_ALL_WORKLOADS:
        unsupported.append(f"actors {actor.actors}")
    for kind in unsupported:
        FWOLogger.warning(f"{context}: importing the unsupported actor {kind} as placeholder")
        uids.append(ctx.collector.add_placeholder(kind))
    return uids


def to_rule_labels(groups: list[LabelAndGroup], resolver: IlLabelResolver) -> RuleLabels | None:
    """Return AND-groups as rule labels, deduplicated and sorted like the Guardicore rule labels; None without labels."""
    rule_groups = [resolver.to_rule_label_group(group) for group in groups if group]
    unique = {json.dumps(group, sort_keys=True): group for group in rule_groups}
    return [unique[key] for key in sorted(unique)] or None


def resolve_side(
    rule: IlRule, side: str, groups: list[LabelAndGroup], scope_groups: ScopeGroups | None, ctx: IlRuleContext
) -> SideResult:
    """
    Resolve a rule side: its AND-groups of labels (see get_side_groups), each becoming one network object, its IP lists,
    which the scope does not restrict, and its named workloads, which the scope filters.
    """
    context = get_side_context(rule, side)
    other_uids: list[str] = []
    for actor in get_side_actors(rule, side):
        if includes_all_workloads(actor, scope_groups):
            other_uids.append(ctx.collector.add_all_workloads())
        other_uids += get_actor_uids(actor, scope_groups, context, ctx)
    if resolves_workloads(rule, side):
        label_uids = [ctx.collector.add_and_group(group) for group in groups]
    else:
        label_uids = [ctx.collector.add_placeholder("labels resolved as virtual services")] if groups else []
    uids = list(dict.fromkeys([*label_uids, *sorted(other_uids)]))
    if not uids:
        FWOLogger.warning(f"{context} matches no workload in its scope")
        uids = [ctx.collector.add_placeholder("no matching workload")]
    return SideResult(uids, to_rule_labels(groups, ctx.resolver))


def get_rule_services(rule: IlRule, ctx: IlRuleContext) -> list[ServiceObject]:
    """Return the services of a rule: service objects by href and inline port entries; any service if it names none."""
    services: list[ServiceObject] = []
    for rule_service in rule.ingress_services or [IlRuleService(proto=il_const.IL_ANY_PROTOCOL)]:
        href = rule_service.href
        if href is None:
            service = build_port_entry_service(rule_service)
            services.append(ctx.service_objects.setdefault(service.svc_uid, service))
        elif href in ctx.service_objects:
            services.append(ctx.service_objects[href])
        else:
            FWOLogger.warning(f"Illumio rule {rule.href} references the unknown service {href}, importing it empty")
            empty = ServiceObject(
                svc_uid=href, svc_name=href, svc_color=fwo_const.DEFAULT_COLOR, svc_typ="group", svc_comment="unknown"
            )
            services.append(ctx.service_objects.setdefault(href, empty))
    return list({service.svc_uid: service for service in services}.values())


def get_rule_notes(rule: IlRule) -> list[str]:
    """Name the properties of a rule the normalized rule cannot express, e.g. "extra-scope" or "stateless"."""
    flags = {
        "extra-scope": rule.unscoped_consumers,
        "SecureConnect": rule.sec_connect,
        "stateless": rule.stateless,
        "machine authentication": rule.machine_auth,
        "egress services not imported": len(rule.egress_services) > 0,
        "user groups not imported": len(rule.consuming_security_principals) > 0,
    }
    notes = [note for note, is_set in flags.items() if is_set]
    if rule.network_type and rule.network_type != il_const.IL_DEFAULT_NETWORK_TYPE:
        notes.append(f"network type: {rule.network_type}")
    if rule.use_workload_subnets:
        notes.append(f"workload subnets: {', '.join(rule.use_workload_subnets)}")
    sides = (il_const.IL_SIDE_CONSUMERS, il_const.IL_SIDE_PROVIDERS)
    notes.extend(f"{side} labels resolved as virtual services" for side in sides if not resolves_workloads(rule, side))
    return notes


def get_rule_set_notes(rule_set: IlRuleSet) -> list[str]:
    """Name the properties of the scopes of a rule set the normalized rules cannot express: label exclusions."""
    has_exclusions = any(actor.exclusion for scope in rule_set.scopes for actor in scope)
    return [il_const.IL_SCOPE_EXCLUSIONS_NOTE] if has_exclusions else []


def get_rule_comment(rule: IlRule, scope_note: str | None, rule_set_notes: list[str] | None = None) -> str | None:
    """Return the description of a rule (it carries the FWO marker), followed by its notes in brackets."""
    description = (rule.description or "").strip()
    notes = get_rule_notes(rule) + (rule_set_notes or []) + ([scope_note] if scope_note else [])
    if not notes:
        return description or None
    return f"{description} [{'; '.join(notes)}]".strip()


@dataclass
class RuleInstance:
    """One FWO rule of an Illumio rule: the whole rule, or its part in one scope of an intra-scope rule."""

    uid: str
    consumer_scope: ScopeGroups | None
    provider_scope: ScopeGroups
    scope_note: str | None


def get_rule_instances(rule: IlRule, scopes: list[IlScope], resolver: IlLabelResolver) -> list[RuleInstance]:
    """
    Split a rule by the scopes of its rule set where needed.

    An intra-scope rule allows connections within each scope only, so with several scopes it becomes one FWO rule per
    scope (uid "<href>@scope:<scope key>", which stays when other scopes are added or removed); merging the scopes
    would also allow connections from one scope to another. An extra-scope rule restricts only its providers, to all
    scopes together, and stays one rule.
    """
    all_scope_groups = [group for scope in scopes for group in scope.groups]
    if rule.unscoped_consumers:
        return [RuleInstance(rule.href, None, all_scope_groups, None)]
    if len(scopes) == 1:
        return [RuleInstance(rule.href, scopes[0].groups, scopes[0].groups, None)]
    instances: list[RuleInstance] = []
    for scope in scopes:
        labels = to_rule_labels(scope.groups, resolver) or []
        scope_text = " | ".join(" & ".join(f"{key}: {value}" for key, value in group.items()) for group in labels)
        uid = f"{rule.href}{il_const.IL_SCOPE_RULE_UID_SEPARATOR}{scope.key}"
        instances.append(RuleInstance(uid, scope.groups, scope.groups, f"scope: {scope_text}"))
    return instances


def get_instance_groups(rule: IlRule, instances: list[RuleInstance], resolver: IlLabelResolver) -> list[InstanceGroups]:
    """
    Return the AND-groups of both sides of each instance of a rule.

    Raises:
        TooManyAndGroupsError: If a side expands to too many AND-groups, counted over all instances.

    """
    consumer_scopes = [instance.consumer_scope for instance in instances]
    provider_scopes: list[ScopeGroups | None] = [instance.provider_scope for instance in instances]
    consumers = get_side_groups(rule, il_const.IL_SIDE_CONSUMERS, consumer_scopes, resolver)
    providers = get_side_groups(rule, il_const.IL_SIDE_PROVIDERS, provider_scopes, resolver)
    return [InstanceGroups(*sides) for sides in zip(consumers, providers, strict=True)]


def normalize_rule_instance(
    rule: IlRule,
    rule_set: IlRuleSet,
    kind: il_const.IlRuleKind,
    instance: RuleInstance,
    groups: InstanceGroups,
    ctx: IlRuleContext,
) -> RuleNormalized:
    """Normalize one FWO rule of an Illumio rule: consumers are the source, providers the destination."""
    consumers = resolve_side(rule, il_const.IL_SIDE_CONSUMERS, groups.consumers, instance.consumer_scope, ctx)
    providers = resolve_side(rule, il_const.IL_SIDE_PROVIDERS, groups.providers, instance.provider_scope, ctx)
    services = get_rule_services(rule, ctx)
    return RuleNormalized(
        rule_num_numeric=0,  # set during import
        rule_disabled=not (rule.enabled and rule_set.enabled),
        rule_src_neg=False,
        rule_src=fwo_const.LIST_DELIMITER.join(ctx.collector.get_names(consumers.uids)),
        rule_src_refs=fwo_const.LIST_DELIMITER.join(consumers.uids),
        rule_dst_neg=False,
        rule_dst=fwo_const.LIST_DELIMITER.join(ctx.collector.get_names(providers.uids)),
        rule_dst_refs=fwo_const.LIST_DELIMITER.join(providers.uids),
        rule_svc_neg=False,
        rule_svc=fwo_const.LIST_DELIMITER.join(service.svc_name for service in services),
        rule_svc_refs=fwo_const.LIST_DELIMITER.join(service.svc_uid for service in services),
        rule_action=RuleAction.ACCEPT if kind == il_const.IL_RULE_KIND_ALLOW else RuleAction.DROP,
        rule_track=RuleTrack.LOG,
        rule_installon=ctx.rule_installon,
        rule_name=rule_set.name,
        rule_uid=instance.uid,
        rule_implied=False,
        rule_type=RuleType.ACCESS,
        last_change_admin=None,
        rule_comment=get_rule_comment(rule, instance.scope_note, get_rule_set_notes(rule_set)),
        rule_src_labels=consumers.labels,
        rule_dst_labels=providers.labels,
    )


def normalize_rule(
    rule: IlRule, rule_set: IlRuleSet, kind: il_const.IlRuleKind, scopes: list[IlScope], ctx: IlRuleContext
) -> dict[str, RuleNormalized]:
    """
    Return the FWO rules of an Illumio rule by uid; none, with a warning, if its labels expand too far. This is checked
    for the whole rule first, so that a rule left out adds no network objects.
    """
    instances = get_rule_instances(rule, scopes, ctx.resolver)
    try:
        instance_groups = get_instance_groups(rule, instances, ctx.resolver)
    except TooManyAndGroupsError as exc:
        FWOLogger.warning(f"leaving out Illumio rule: {exc}")
        return {}
    return {
        instance.uid: normalize_rule_instance(rule, rule_set, kind, instance, groups, ctx)
        for instance, groups in zip(instances, instance_groups, strict=True)
    }


def get_rules_by_kind(rule_set: IlRuleSet) -> list[tuple[il_const.IlRuleKind, list[IlRule]]]:
    """Return the rules of a rule set per kind, in evaluation order, each sorted by href (rules have no order)."""
    kinds = [
        (il_const.IL_RULE_KIND_OVERRIDE_DENY, [rule for rule in rule_set.deny_rules if rule.override]),
        (il_const.IL_RULE_KIND_DENY, [rule for rule in rule_set.deny_rules if not rule.override]),
        (il_const.IL_RULE_KIND_ALLOW, rule_set.rules),
    ]
    return [(kind, sorted(rules, key=lambda rule: get_natural_sort_key(rule.href))) for kind, rules in kinds if rules]


def get_scope_key(scope: list[IlActor]) -> str:
    """
    Return the key of a scope from its definition: its labels and label groups, sorted, each by the last two segments of
    its href (e.g. "labels/3&label_groups/7"); "all" for the global scope. Label exclusions, which are not imported, are
    left out. Unlike the position of the scope, the key stays when other scopes are added or removed.
    """
    refs = [ref.href for actor in scope if not actor.exclusion for ref in (actor.label, actor.label_group) if ref]
    short_refs = sorted("/".join(href.split("/")[-il_const.IL_SCOPE_KEY_PATH_SEGMENTS :]) for href in refs)
    return il_const.IL_AND_LABEL_UID_SEPARATOR.join(short_refs) or il_const.IL_GLOBAL_SCOPE_KEY


def get_scopes(rule_set: IlRuleSet, resolver: IlLabelResolver) -> list[IlScope]:
    """
    Return the scopes of a rule set, sorted by key; one global scope ([{}]) without scopes. Scopes with the same
    AND-groups are imported once, with the smallest key.
    """
    context = f"Illumio rule set {rule_set.name} ({rule_set.href}) scope"
    if get_rule_set_notes(rule_set):
        FWOLogger.warning(f"{context}: label exclusions are not imported, the scope is imported without them")
    scopes: dict[tuple[tuple[str, ...], ...], IlScope] = {}
    for actors in rule_set.scopes or [[]]:
        scope = IlScope(resolver.get_and_groups(actors, context), get_scope_key(actors))
        groups_key = tuple(get_and_group_key(group) for group in scope.groups)
        known = scopes.get(groups_key)
        if known is None or scope.key < known.key:
            scopes[groups_key] = scope
    return sorted(scopes.values(), key=lambda scope: scope.key)


def normalize_rule_set(rule_set: IlRuleSet, ctx: IlRuleContext) -> list[Rulebase]:
    """Normalize a rule set into one rulebase per rule kind; a rule that cannot be imported is left out with a warning."""
    if rule_set.ip_tables_rules:
        count = len(rule_set.ip_tables_rules)
        FWOLogger.warning(f"Illumio rule set {rule_set.name}: its {count} custom iptables rules are not imported")
    try:
        scopes = get_scopes(rule_set, ctx.resolver)
    except TooManyAndGroupsError as exc:
        FWOLogger.warning(f"leaving out Illumio rule set {rule_set.name}: {exc}")
        return []
    rulebases: list[Rulebase] = []
    for kind, rules in get_rules_by_kind(rule_set):
        name = f"{kind.prefix} {kind.name} {rule_set.name}"
        rulebase = Rulebase(uid=f"{kind.key}:{rule_set.href}", name=name, mgm_uid=ctx.mgm_uid, rules={})
        for rule in rules:
            rulebase.rules.update(normalize_rule(rule, rule_set, kind, scopes, ctx))
        rulebases.append(rulebase)
    return rulebases


def normalize_rule_sets(rule_sets: list[IlRuleSet], ctx: IlRuleContext) -> list[Rulebase]:
    """
    Normalize the rule sets into rulebases in evaluation order: the override deny rules of all rule sets, then the deny
    rules, then the allow rules, each by rule set name (e.g. "1 Override Deny Billing", "3 Allow Billing").
    """
    rulebases: list[Rulebase] = []
    for rule_set in rule_sets:
        rulebases += normalize_rule_set(rule_set, ctx)
    return sorted(rulebases, key=lambda rulebase: (rulebase.name.split(" ", 1)[0], rulebase.name, rulebase.uid))


def build_rulebase_links(rulebases: list[Rulebase]) -> list[RulebaseLinkUidBased]:
    """Chain the rulebases in their order, starting with the first one."""
    return [
        RulebaseLinkUidBased(
            from_rulebase_uid=rulebases[index - 1].uid if index > 0 else None,
            to_rulebase_uid=rulebase.uid,
            link_type="ordered",
            is_initial=index == 0,
            is_global=False,
            is_section=False,
        )
        for index, rulebase in enumerate(rulebases)
    ]
