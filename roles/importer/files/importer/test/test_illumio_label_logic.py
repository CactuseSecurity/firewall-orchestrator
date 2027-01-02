from __future__ import annotations

from typing import TYPE_CHECKING, Any

import pytest
from fw_modules.illumiomanagementREST import il_const
from fw_modules.illumiomanagementREST.il_label_logic import (
    AndGroupLimit,
    IlLabelResolver,
    TooManyAndGroupsError,
    get_and_group_key,
    merge_and_groups,
    unique_and_groups,
)
from fw_modules.illumiomanagementREST.il_models import IlActor, IlLabel, IlLabelGroup

if TYPE_CHECKING:
    from collections.abc import Iterator

    from fw_modules.illumiomanagementREST.il_label_logic import LabelAndGroup
    from pytest_mock import MockerFixture

GROUPS = "/orgs/1/sec_policy/active/label_groups"
WEB = "/orgs/1/labels/web"
API = "/orgs/1/labels/api"
DB = "/orgs/1/labels/db"
PROD = "/orgs/1/labels/prod"
TEST = "/orgs/1/labels/test"
DC1 = "/orgs/1/labels/dc1"


def make_label(href: str, key: str, value: str) -> IlLabel:
    return IlLabel.model_validate({"href": href, "key": key, "value": value})


def make_group(name: str, key: str, labels: list[str], sub_groups: list[str] | None = None) -> IlLabelGroup:
    return IlLabelGroup.model_validate(
        {
            "href": f"{GROUPS}/{name}",
            "name": name,
            "key": key,
            "labels": [{"href": href} for href in labels],
            "sub_groups": [{"href": f"{GROUPS}/{sub}"} for sub in sub_groups or []],
        }
    )


def label(href: str) -> IlActor:
    return IlActor.model_validate({"label": {"href": href}})


def label_group(name: str) -> IlActor:
    return IlActor.model_validate({"label_group": {"href": f"{GROUPS}/{name}"}})


def actor(**fields: Any) -> IlActor:
    return IlActor.model_validate(fields)


class CountingLookup(dict[str, IlLabelGroup]):
    """Label groups by href that count how often a label group is looked up."""

    def __init__(self, groups: dict[str, IlLabelGroup]) -> None:
        super().__init__(groups)
        self.count = 0

    def get(self, key: str, default: Any = None) -> Any:
        self.count += 1
        return super().get(key, default)


@pytest.fixture
def resolver() -> IlLabelResolver:
    labels = [
        make_label(WEB, "role", "Web"),
        make_label(API, "role", "API"),
        make_label(DB, "role", "Database"),
        make_label(PROD, "env", "Production"),
        make_label(TEST, "env", "Test"),
        make_label(DC1, "loc", "DC1"),
    ]
    groups = [
        make_group("front", "role", [WEB, API]),
        make_group("all", "role", [DB], ["front"]),
        make_group("loop", "role", [WEB], ["loop"]),
        make_group("ghost", "role", ["/orgs/1/labels/gone"]),
        make_group("broken", "role", [], ["missing"]),
    ]
    return IlLabelResolver(labels, groups)


class TestAndGroupHelpers:
    def test_key_is_sorted_hrefs(self) -> None:
        assert get_and_group_key({"role": WEB, "env": PROD}) == (PROD, WEB)

    def test_merge_of_compatible_groups(self) -> None:
        assert merge_and_groups({"env": PROD}, {"role": WEB, "env": PROD}) == {"env": PROD, "role": WEB}

    def test_merge_of_conflicting_dimension_matches_nothing(self) -> None:
        assert merge_and_groups({"env": PROD}, {"env": TEST}) is None

    def test_unique_groups_are_sorted_without_duplicates(self) -> None:
        groups = [{"role": WEB, "env": PROD}, {"role": API}, {"env": PROD, "role": WEB}]

        assert unique_and_groups(groups) == [{"role": API}, {"role": WEB, "env": PROD}]


class TestLabelGroups:
    def test_nested_label_groups_are_expanded(self, resolver: IlLabelResolver) -> None:
        assert resolver.expand_label_group(f"{GROUPS}/all") == [DB, WEB, API]

    def test_unknown_label_group_matches_nothing(self, resolver: IlLabelResolver, mocker: MockerFixture) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        assert resolver.expand_label_group(f"{GROUPS}/missing") == []
        assert "unknown" in warning.call_args.args[0]

    def test_label_group_nested_in_itself_is_expanded_once(
        self, resolver: IlLabelResolver, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        assert resolver.expand_label_group(f"{GROUPS}/loop") == [WEB]
        warning.assert_not_called()

    def test_cycle_of_label_groups_yields_the_labels_of_all_its_groups(self) -> None:
        groups = [make_group("a", "role", [WEB], ["b"]), make_group("b", "role", [API], ["a"])]
        cyclic = IlLabelResolver([], groups)

        assert cyclic.expand_label_group(f"{GROUPS}/a") == [WEB, API]
        assert cyclic.expand_label_group(f"{GROUPS}/b") == [API, WEB]

    def test_branching_cycles_and_diamonds_are_expanded_in_linear_time(self) -> None:
        # each group references the next one twice and itself twice: without a visited set about 4^n expansions
        chain_length = 60
        groups = [
            make_group(f"g{index}", "role", [f"/orgs/1/labels/l{index}"], [f"g{index + 1}"] * 2 + [f"g{index}"] * 2)
            for index in range(chain_length - 1)
        ]
        groups.append(make_group(f"g{chain_length - 1}", "role", [f"/orgs/1/labels/l{chain_length - 1}"], ["g0"]))
        branching = IlLabelResolver([], groups)
        lookups = CountingLookup(branching.label_groups_by_href)
        branching.label_groups_by_href = lookups

        hrefs = branching.expand_label_group(f"{GROUPS}/g0")

        assert hrefs == [f"/orgs/1/labels/l{index}" for index in range(chain_length)]
        assert lookups.count == chain_length

    def test_expansion_is_kept_and_returned_as_copy(self, resolver: IlLabelResolver) -> None:
        first = resolver.expand_label_group(f"{GROUPS}/all")
        first.append(TEST)

        assert resolver.expand_label_group(f"{GROUPS}/all") == [DB, WEB, API]
        assert list(resolver.expanded_label_groups) == [f"{GROUPS}/all"]

    def test_nesting_is_cut_at_the_depth_limit(self, mocker: MockerFixture) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        chain_length = il_const.IL_MAX_LABEL_GROUP_DEPTH + 2
        groups = [
            make_group(f"g{index}", "role", [f"/orgs/1/labels/l{index}"], [f"g{index + 1}"])
            for index in range(chain_length)
        ]
        deep = IlLabelResolver([], groups)

        hrefs = deep.expand_label_group(f"{GROUPS}/g0")

        assert hrefs == [f"/orgs/1/labels/l{index}" for index in range(il_const.IL_MAX_LABEL_GROUP_DEPTH + 1)]
        assert "nests too deep" in warning.call_args.args[0]


class TestAndGroups:
    def test_side_without_labels_is_unrestricted(self, resolver: IlLabelResolver) -> None:
        assert resolver.get_and_groups([actor(actors="ams")], "ctx") == [{}]
        assert resolver.get_and_groups([], "ctx") == [{}]

    def test_one_label(self, resolver: IlLabelResolver) -> None:
        assert resolver.get_and_groups([label(WEB)], "ctx") == [{"role": WEB}]

    def test_same_dimension_is_ored_and_other_dimensions_anded(self, resolver: IlLabelResolver) -> None:
        groups = resolver.get_and_groups([label(WEB), label(API), label(PROD)], "ctx")

        assert groups == [{"env": PROD, "role": API}, {"env": PROD, "role": WEB}]

    def test_label_group_stands_for_its_labels(self, resolver: IlLabelResolver) -> None:
        groups = resolver.get_and_groups([label_group("front"), label(WEB), label(DC1)], "ctx")

        assert groups == [{"loc": DC1, "role": API}, {"loc": DC1, "role": WEB}]

    def test_unknown_label_is_left_out(self, resolver: IlLabelResolver, mocker: MockerFixture) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        groups = resolver.get_and_groups([label("/orgs/1/labels/gone"), label(PROD)], "ctx")

        assert groups == [{"env": PROD}]
        assert "unknown or deleted label /orgs/1/labels/gone" in warning.call_args.args[0]

    def test_only_unknown_labels_match_nothing(self, resolver: IlLabelResolver, mocker: MockerFixture) -> None:
        mocker.patch("fwo_log.FWOLogger.warning")

        assert resolver.get_and_groups([label("/orgs/1/labels/gone")], "ctx") == []

    def test_label_exclusions_are_no_positive_labels(self, resolver: IlLabelResolver) -> None:
        excluded_label = actor(label={"href": TEST}, exclusion=True)
        excluded_group = actor(label_group={"href": f"{GROUPS}/front"}, exclusion=True)

        assert not resolver.has_labels([excluded_label, excluded_group])
        assert resolver.get_and_groups([label(PROD), excluded_label, excluded_group], "ctx") == [{"env": PROD}]

    def test_label_group_without_known_labels_matches_nothing(
        self, resolver: IlLabelResolver, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        assert resolver.get_and_groups([label_group("ghost"), label(PROD)], "ctx") == []
        assert "match no workload" in warning.call_args.args[0]

    def test_too_many_and_groups(self, mocker: MockerFixture) -> None:
        dimensions = ["a", "b", "c"]
        labels = [make_label(f"/l/{key}{index}", key, str(index)) for key in dimensions for index in range(11)]
        many = IlLabelResolver(labels, [])
        mocker.patch("fwo_log.FWOLogger.warning")

        with pytest.raises(TooManyAndGroupsError, match="1331 AND-groups"):
            many.get_and_groups([label(item.href) for item in labels], "ctx")

    def test_and_groups_at_the_limit(self) -> None:
        labels = [make_label(f"/l/{key}{index}", key, str(index)) for key in ["a", "b", "c"] for index in range(10)]
        limited = IlLabelResolver(labels, [])

        assert len(limited.get_and_groups([label(item.href) for item in labels], "ctx")) == il_const.IL_MAX_AND_GROUPS


class TestAndGroupLimit:
    def test_stops_at_the_first_group_above_the_limit(self) -> None:
        generated: list[int] = []

        def generate() -> Iterator[LabelAndGroup]:
            for index in range(il_const.IL_MAX_AND_GROUPS * 10):
                generated.append(index)
                yield {"role": f"/l/{index}"}

        with pytest.raises(TooManyAndGroupsError, match=r"ctx: .* more than 1000 AND-groups"):
            unique_and_groups(AndGroupLimit("ctx").check(generate()))

        assert len(generated) == il_const.IL_MAX_AND_GROUPS + 1

    def test_counts_distinct_groups_over_all_calls(self) -> None:
        groups: list[LabelAndGroup] = [{"role": f"/l/{index}"} for index in range(il_const.IL_MAX_AND_GROUPS)]
        limit = AndGroupLimit("ctx")

        assert list(limit.check(groups + groups)) == groups + groups
        assert list(limit.check(groups[:1])) == groups[:1]
        with pytest.raises(TooManyAndGroupsError):
            list(limit.check([{"role": WEB}]))


class TestRestrict:
    def test_side_is_anded_with_each_scope_group(self) -> None:
        groups = [{"role": WEB}, {"role": API}]
        scope = [{"env": PROD}, {"loc": DC1}]

        # sorted by the label hrefs of each group
        assert unique_and_groups(IlLabelResolver.restrict(groups, scope)) == [
            {"loc": DC1, "role": API},
            {"env": PROD, "role": API},
            {"loc": DC1, "role": WEB},
            {"env": PROD, "role": WEB},
        ]

    def test_conflicting_scope_drops_the_group(self) -> None:
        restricted = IlLabelResolver.restrict([{"env": TEST}, {"env": PROD, "role": WEB}], [{"env": PROD}])

        assert list(restricted) == [{"env": PROD, "role": WEB}]

    def test_global_scope_keeps_the_groups(self) -> None:
        assert list(IlLabelResolver.restrict([{"role": WEB}], [{}])) == [{"role": WEB}]

    def test_rule_label_group_uses_label_values(self, resolver: IlLabelResolver) -> None:
        assert resolver.to_rule_label_group({"role": WEB, "env": PROD}) == {"env": "Production", "role": "Web"}
