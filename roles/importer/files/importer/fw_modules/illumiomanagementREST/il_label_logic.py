from __future__ import annotations

import itertools
from typing import TYPE_CHECKING, TypeAlias

from fw_modules.illumiomanagementREST import il_const
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger

if TYPE_CHECKING:
    from fw_modules.illumiomanagementREST.il_models import IlActor, IlLabel, IlLabelGroup
    from models.rule import RuleLabelGroup

# AND-group of labels: label href per label dimension key; a workload carries at most one label per dimension
LabelAndGroup: TypeAlias = dict[str, str]


class TooManyAndGroupsError(FwoImporterError):
    """Raised when the labels of a rule side expand to more AND-groups than the importer takes."""


def get_and_group_key(group: LabelAndGroup) -> tuple[str, ...]:
    """Return a sort key of an AND-group: its label hrefs, sorted."""
    return tuple(sorted(group.values()))


def merge_and_groups(first: LabelAndGroup, second: LabelAndGroup) -> LabelAndGroup | None:
    """
    Return the AND of two AND-groups; None if they need different labels of one dimension, which no workload carries.
    """
    merged = dict(first)
    for key, href in second.items():
        if merged.setdefault(key, href) != href:
            return None
    return merged


def unique_and_groups(groups: list[LabelAndGroup]) -> list[LabelAndGroup]:
    """Return the AND-groups without duplicates, sorted, so that another order in the PCE is no rule change."""
    groups_by_key = {get_and_group_key(group): group for group in groups}
    return [groups_by_key[key] for key in sorted(groups_by_key)]


class IlLabelResolver:
    """
    Expands the labels of Illumio rule sides and scopes into ORed AND-groups of single labels.

    Within one actor list or scope, labels of the same dimension are ORed and labels of different dimensions ANDed; a
    label group stands for its labels (ORed, also those of nested label groups). So the side role=Web, role=API,
    env=Prod is (role=Web AND env=Prod) OR (role=API AND env=Prod).
    """

    def __init__(self, labels: list[IlLabel], label_groups: list[IlLabelGroup]) -> None:
        self.labels_by_href: dict[str, IlLabel] = {label.href: label for label in labels}
        self.label_groups_by_href: dict[str, IlLabelGroup] = {group.href: group for group in label_groups}

    def expand_label_group(self, href: str, depth: int = 0) -> list[str]:
        """Return the hrefs of the labels of a label group and of its nested label groups."""
        group = self.label_groups_by_href.get(href)
        if group is None:
            FWOLogger.warning(f"Illumio label group {href} is referenced but unknown, it matches no workload")
            return []
        if depth >= il_const.IL_MAX_LABEL_GROUP_DEPTH:
            FWOLogger.warning(f"Illumio label group {href} nests too deep, leaving out its label groups")
            return [label.href for label in group.labels]
        hrefs = [label.href for label in group.labels]
        for sub_group in group.sub_groups:
            hrefs += self.expand_label_group(sub_group.href, depth + 1)
        return hrefs

    def get_label_hrefs(self, actor: IlActor) -> list[str]:
        """
        Return the hrefs of the labels an actor or scope entry names, a label group expanded; [] for other actors and
        for label exclusions, which the caller handles.
        """
        if actor.exclusion:
            return []
        if actor.label is not None:
            return [actor.label.href]
        if actor.label_group is not None:
            return self.expand_label_group(actor.label_group.href)
        return []

    def has_labels(self, actors: list[IlActor]) -> bool:
        return any(
            (actor.label is not None or actor.label_group is not None) and not actor.exclusion for actor in actors
        )

    def get_values_by_key(self, actors: list[IlActor], context: str) -> dict[str, list[str]]:
        """
        Return the label hrefs of the actors per dimension key. An unknown or deleted label is left out with a warning;
        a label group without known labels keeps its dimension without values, so that it matches no workload.
        """
        hrefs_by_key: dict[str, list[str]] = {}
        for actor in actors:
            hrefs = self.get_label_hrefs(actor)
            if actor.label_group is not None and not actor.exclusion:
                group = self.label_groups_by_href.get(actor.label_group.href)
                if group is not None and group.key:
                    hrefs_by_key.setdefault(group.key, [])
            self.add_label_hrefs(hrefs, hrefs_by_key, context)
        return hrefs_by_key

    def add_label_hrefs(self, hrefs: list[str], hrefs_by_key: dict[str, list[str]], context: str) -> None:
        """Add label hrefs to the values of their dimension key, leaving out unknown or deleted labels with a warning."""
        for href in hrefs:
            label = self.labels_by_href.get(href)
            if label is None:
                FWOLogger.warning(f"{context} references the unknown or deleted label {href}, leaving it out")
                continue
            values = hrefs_by_key.setdefault(label.key, [])
            if href not in values:
                values.append(href)

    def get_and_groups(self, actors: list[IlActor], context: str) -> list[LabelAndGroup]:
        """
        Return the labels of an actor list or scope as ORed AND-groups; [{}] if the list names no labels, [] if its
        labels match no workload (no known label, or a dimension without values).

        Raises:
            TooManyAndGroupsError: If the labels expand to more than IL_MAX_AND_GROUPS AND-groups.

        """
        if not self.has_labels(actors):
            return [{}]
        hrefs_by_key = self.get_values_by_key(actors, context)
        keys = sorted(hrefs_by_key)
        group_count = 1 if keys else 0
        for key in keys:
            group_count *= len(hrefs_by_key[key])
        if group_count == 0:
            FWOLogger.warning(f"{context} names labels that match no workload")
            return []
        if group_count > il_const.IL_MAX_AND_GROUPS:
            raise TooManyAndGroupsError(
                f"{context}: its labels expand to {group_count} AND-groups, more than {il_const.IL_MAX_AND_GROUPS}"
            )
        combinations = itertools.product(*(hrefs_by_key[key] for key in keys))
        return unique_and_groups([dict(zip(keys, combination, strict=True)) for combination in combinations])

    @staticmethod
    def restrict(groups: list[LabelAndGroup], scope_groups: list[LabelAndGroup]) -> list[LabelAndGroup]:
        """Return the AND-groups ANDed with the scope groups, leaving out combinations no workload can match."""
        restricted: list[LabelAndGroup] = []
        for scope_group in scope_groups:
            for group in groups:
                merged = merge_and_groups(scope_group, group)
                if merged is not None:
                    restricted.append(merged)
        return unique_and_groups(restricted)

    def to_rule_label_group(self, group: LabelAndGroup) -> RuleLabelGroup:
        """Return an AND-group as the rule labels store it: {"env": "Production", "role": "Web"}."""
        return {key: self.labels_by_href[href].value for key, href in sorted(group.items())}
