from __future__ import annotations

import json
from pathlib import Path
from typing import TYPE_CHECKING, Any

import pytest
from fw_modules.illumiomanagementREST import il_const
from fw_modules.illumiomanagementREST.il_models import IllumioConfig, IlRule
from fw_modules.illumiomanagementREST.il_normalizer import normalize_config
from fw_modules.illumiomanagementREST.il_rule import (
    get_natural_sort_key,
    get_rule_comment,
    get_rule_notes,
    resolves_workloads,
)
from models.rule import RuleAction, RuleNormalized, RuleTrack

if TYPE_CHECKING:
    from model_controllers.management_controller import ManagementController
    from models.fwconfig_normalized import FwConfigNormalized
    from pytest_mock import MockerFixture

FIXTURE_FILE = Path(__file__).parent / "data" / "illumio_native_config.json"
ACTIVE = "/orgs/1/sec_policy/active"
BILLING = f"{ACTIVE}/rule_sets/1"
DEFAULT = f"{ACTIVE}/rule_sets/2"
MULTI = f"{ACTIVE}/rule_sets/3"
WEB = "/orgs/1/labels/1"
DB = "/orgs/1/labels/2"
PROD = "/orgs/1/labels/3"
BILLING_APP = "/orgs/1/labels/4"
DC1 = "/orgs/1/labels/5"
API = "/orgs/1/labels/8"
BILLING_SCOPE = {"app": "Billing (APP-4711)", "env": "Production"}


def load_native_config() -> dict[str, Any]:
    with FIXTURE_FILE.open(encoding="utf-8") as fixture:
        return json.load(fixture)


def normalize(native_config: dict[str, Any], management_controller: ManagementController) -> FwConfigNormalized:
    return normalize_config(IllumioConfig.model_validate(native_config), management_controller)


def with_rule_set(rule: dict[str, Any], scopes: list[list[dict[str, Any]]] | None = None) -> dict[str, Any]:
    """The fixture with only one rule set, holding the one allow rule."""
    native_config = load_native_config()
    rule_set = {"href": f"{ACTIVE}/rule_sets/7", "name": "RS-Test", "scopes": scopes or [[]], "rules": [rule]}
    native_config["rule_sets"] = [rule_set]
    return native_config


def only_rule(config: FwConfigNormalized) -> RuleNormalized:
    assert len(config.rulebases) == 1
    return next(iter(config.rulebases[0].rules.values()))


def label(href: str) -> dict[str, Any]:
    return {"label": {"href": href}}


def get_rule(config: FwConfigNormalized, uid: str) -> RuleNormalized:
    return next(rulebase.rules[uid] for rulebase in config.rulebases if uid in rulebase.rules)


@pytest.fixture
def normalized(management_controller: ManagementController) -> FwConfigNormalized:
    return normalize(load_native_config(), management_controller)


class TestRulebases:
    def test_one_rulebase_per_rule_kind_and_rule_set_in_evaluation_order(self, normalized: FwConfigNormalized) -> None:
        assert [(rulebase.uid, rulebase.name) for rulebase in normalized.rulebases] == [
            (f"override_deny:{BILLING}", "1 Override Deny RS-Billing"),
            (f"deny:{BILLING}", "2 Deny RS-Billing"),
            (f"allow:{DEFAULT}", "3 Allow Default"),
            (f"allow:{BILLING}", "3 Allow RS-Billing"),
            (f"allow:{MULTI}", "3 Allow RS-Multi"),
        ]
        assert all(rulebase.mgm_uid == "mock-uid" for rulebase in normalized.rulebases)

    def test_rules_are_sorted_by_href_numerically(self, normalized: FwConfigNormalized) -> None:
        allow_billing = normalized.rulebases[3]

        assert list(allow_billing.rules) == [
            f"{BILLING}/sec_rules/1",
            f"{BILLING}/sec_rules/2",
            f"{BILLING}/sec_rules/10",
        ]

    def test_gateway_chains_the_rulebases(self, normalized: FwConfigNormalized) -> None:
        links = normalized.gateways[0].RulebaseLinks
        uids = [rulebase.uid for rulebase in normalized.rulebases]

        assert [link.to_rulebase_uid for link in links] == uids
        assert [link.from_rulebase_uid for link in links] == [None, *uids[:-1]]
        assert [link.is_initial for link in links] == [True, False, False, False, False]
        assert all(link.link_type == "ordered" and not link.is_section for link in links)

    def test_rules_are_installed_on_the_policy_gateway(self, normalized: FwConfigNormalized) -> None:
        gateway_uid = normalized.gateways[0].Uid
        rules = [rule for rulebase in normalized.rulebases for rule in rulebase.rules.values()]

        assert {rule.rule_installon for rule in rules} == {gateway_uid}
        assert {rule.rule_track for rule in rules} == {RuleTrack.LOG}

    def test_iptables_rules_are_not_imported(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize(load_native_config(), management_controller)

        assert any("1 custom iptables rules are not imported" in call.args[0] for call in warning.call_args_list)

    def test_no_rule_sets(self, management_controller: ManagementController) -> None:
        native_config = load_native_config()
        native_config["rule_sets"] = []

        config = normalize(native_config, management_controller)

        assert config.rulebases == []
        assert config.gateways[0].RulebaseLinks == []


class TestRuleKinds:
    def test_allow_rule(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/1")

        assert rule.rule_action == RuleAction.ACCEPT
        assert rule.rule_name == "RS-Billing"
        assert rule.rule_comment == "web to db"
        assert not rule.rule_disabled

    def test_deny_and_override_deny_rules_drop(self, normalized: FwConfigNormalized) -> None:
        assert get_rule(normalized, f"{BILLING}/deny_rules/1").rule_action == RuleAction.DROP
        assert get_rule(normalized, f"{BILLING}/deny_rules/2").rule_action == RuleAction.DROP

    def test_disabled_rule_and_disabled_rule_set(self, normalized: FwConfigNormalized) -> None:
        assert get_rule(normalized, f"{BILLING}/sec_rules/10").rule_disabled
        assert get_rule(normalized, f"{MULTI}/sec_rules/1{il_const.IL_SCOPE_RULE_UID_SEPARATOR}labels/3").rule_disabled


class TestIntraScopeRules:
    def test_both_sides_are_anded_with_the_scope(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/1")

        assert rule.rule_src_labels == [{**BILLING_SCOPE, "role": "Web"}]
        assert rule.rule_dst_labels == [{**BILLING_SCOPE, "role": "Database"}]
        assert rule.rule_src_refs == f"{WEB}&{PROD}&{BILLING_APP}"
        assert rule.rule_dst_refs == f"{DB}&{PROD}&{BILLING_APP}"
        assert rule.rule_src == "app: Billing (APP-4711) & env: Production & role: Web"

    def test_and_group_object_holds_the_workloads_with_all_labels(self, normalized: FwConfigNormalized) -> None:
        web_in_billing = normalized.network_objects[f"{WEB}&{PROD}&{BILLING_APP}"]
        db_in_billing = normalized.network_objects[f"{DB}&{PROD}&{BILLING_APP}"]

        assert web_in_billing.obj_typ == "group"
        assert web_in_billing.obj_member_refs == "workload:w-web01"
        # db01 carries role and env, but not the app label
        assert db_in_billing.obj_member_refs is None or db_in_billing.obj_member_refs == ""

    def test_all_workloads_become_the_scope(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/deny_rules/1")

        assert rule.rule_dst_refs == f"{PROD}&{BILLING_APP}"
        assert rule.rule_dst_labels == [BILLING_SCOPE]
        assert rule.rule_src_refs == f"{ACTIVE}/ip_lists/3"
        assert rule.rule_src_labels is None

    def test_named_workload_outside_the_scope_is_left_out(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        rule = get_rule(normalize(load_native_config(), management_controller), f"{BILLING}/sec_rules/10")

        # db01 does not carry the app label of the scope (lab: the PCE does not match such a rule)
        assert rule.rule_dst_refs == f"{il_const.IL_UNSUPPORTED_UID_PREFIX}no matching workload"
        assert rule.rule_dst_labels is None
        assert any("outside the scope" in call.args[0] for call in warning.call_args_list)

    def test_named_workload_in_the_scope_is_kept(self, management_controller: ManagementController) -> None:
        rule = {
            "href": "r/1",
            "consumers": [label(WEB)],
            "providers": [{"workload": {"href": "/orgs/1/workloads/w-web01"}}],
        }

        normalized_rule = only_rule(normalize(with_rule_set(rule, [[label(PROD)]]), management_controller))

        assert normalized_rule.rule_dst_refs == "workload:w-web01"
        assert normalized_rule.rule_dst == "web01"
        assert normalized_rule.rule_dst_labels is None

    def test_named_workload_of_extra_scope_consumers_is_not_filtered(
        self, management_controller: ManagementController
    ) -> None:
        rule = {
            "href": "r/1",
            "consumers": [{"workload": {"href": "/orgs/1/workloads/w-db01"}}],
            "providers": [label(WEB)],
            "unscoped_consumers": True,
        }

        normalized_rule = only_rule(normalize(with_rule_set(rule, [[label(DC1)]]), management_controller))

        assert normalized_rule.rule_src_refs == "workload:w-db01"

    def test_rule_with_several_scopes_becomes_one_rule_per_scope(self, normalized: FwConfigNormalized) -> None:
        rulebase = normalized.rulebases[4]
        separator = il_const.IL_SCOPE_RULE_UID_SEPARATOR

        assert list(rulebase.rules) == [
            f"{MULTI}/sec_rules/1{separator}labels/3",
            f"{MULTI}/sec_rules/1{separator}labels/5",
        ]
        first, second = rulebase.rules.values()
        assert first.rule_src_labels == [
            {"env": "Production", "role": "Database"},
            {"env": "Production", "role": "Web"},
        ]
        assert second.rule_src_labels == [{"loc": "DC1", "role": "Database"}, {"loc": "DC1", "role": "Web"}]
        assert first.rule_src_refs == f"{WEB}&{PROD}|{DB}&{PROD}"
        assert first.rule_comment is not None
        assert "scope: env: Production" in first.rule_comment
        assert second.rule_comment is not None
        assert "scope: loc: DC1" in second.rule_comment

    def test_scope_rule_uids_stay_when_a_scope_is_added(self, management_controller: ManagementController) -> None:
        rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        separator = il_const.IL_SCOPE_RULE_UID_SEPARATOR

        before = normalize(with_rule_set(rule, [[label(PROD)], [label(DC1)]]), management_controller)
        after = normalize(
            with_rule_set(rule, [[label(BILLING_APP)], [label(PROD)], [label(DC1)]]), management_controller
        )

        before_rules = before.rulebases[0].rules
        after_rules = after.rulebases[0].rules
        assert list(before_rules) == [f"r/1{separator}labels/3", f"r/1{separator}labels/5"]
        assert list(after_rules) == [f"r/1{separator}labels/3", f"r/1{separator}labels/4", f"r/1{separator}labels/5"]
        for uid, rule_before in before_rules.items():
            assert after_rules[uid] == rule_before

    def test_scope_key_names_labels_and_label_groups_without_exclusions(
        self, management_controller: ManagementController
    ) -> None:
        rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        group_scope = [{"label_group": {"href": "/orgs/1/sec_policy/active/label_groups/7"}}, label(PROD)]
        excluding_scope = [label(DC1), {"label": {"href": PROD}, "exclusion": True}]

        config = normalize(with_rule_set(rule, [group_scope, excluding_scope]), management_controller)

        separator = il_const.IL_SCOPE_RULE_UID_SEPARATOR
        assert list(config.rulebases[0].rules) == [
            f"r/1{separator}label_groups/7&labels/3",
            f"r/1{separator}labels/5",
        ]

    def test_scopes_with_the_same_labels_are_imported_once_with_the_smallest_key(
        self, management_controller: ManagementController
    ) -> None:
        rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        excluding_scope = [label(DC1), {"label": {"href": PROD}, "exclusion": True}]

        config = normalize(with_rule_set(rule, [excluding_scope, [label(DC1)], [label(PROD)]]), management_controller)

        separator = il_const.IL_SCOPE_RULE_UID_SEPARATOR
        assert list(config.rulebases[0].rules) == [f"r/1{separator}labels/3", f"r/1{separator}labels/5"]

    def test_global_scope_does_not_restrict(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{DEFAULT}/sec_rules/1")

        assert rule.rule_src_refs == il_const.IL_ALL_WORKLOADS_UID
        assert rule.rule_src == il_const.IL_ALL_WORKLOADS_NAME
        assert rule.rule_dst_refs == f"{ACTIVE}/ip_lists/1"
        assert rule.rule_svc_refs == f"{ACTIVE}/services/1"
        assert rule.rule_src_labels is None

    def test_all_workloads_group_holds_managed_and_unmanaged_workloads(self, normalized: FwConfigNormalized) -> None:
        all_workloads = normalized.network_objects[il_const.IL_ALL_WORKLOADS_UID]

        # lab: the PCE matches an unmanaged workload as consumer of All Workloads; deleted workloads are left out
        assert all_workloads.obj_member_refs == "workload:w-api01|workload:w-bare|workload:w-db01|workload:w-web01"


class TestExtraScopeRules:
    def test_only_providers_are_restricted(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/2")

        assert rule.rule_src_refs == f"{ACTIVE}/ip_lists/2"
        assert rule.rule_src_labels is None
        assert rule.rule_dst_labels == [{**BILLING_SCOPE, "role": "API"}, {**BILLING_SCOPE, "role": "Web"}]
        assert rule.rule_dst_refs == f"{WEB}&{PROD}&{BILLING_APP}|{PROD}&{BILLING_APP}&{API}"

    def test_extra_scope_rule_with_several_scopes_stays_one_rule(
        self, management_controller: ManagementController
    ) -> None:
        rule = {"href": "r/1", "consumers": [{"actors": "ams"}], "providers": [label(WEB)], "unscoped_consumers": True}

        config = normalize(with_rule_set(rule, [[label(PROD)], [label(DC1)]]), management_controller)

        normalized_rule = only_rule(config)
        assert normalized_rule.rule_uid == "r/1"
        assert normalized_rule.rule_src_refs == il_const.IL_ALL_WORKLOADS_UID
        assert normalized_rule.rule_dst_labels == [
            {"env": "Production", "role": "Web"},
            {"loc": "DC1", "role": "Web"},
        ]


class TestSides:
    def test_label_exclusion_becomes_placeholder(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        excluded = {"label": {"href": PROD}, "exclusion": True}
        rule = {"href": "r/1", "consumers": [label(WEB), excluded], "providers": [label(DB)]}

        normalized_rule = only_rule(normalize(with_rule_set(rule), management_controller))

        assert normalized_rule.rule_src_refs == f"{WEB}|{il_const.IL_UNSUPPORTED_UID_PREFIX}label exclusion"
        assert normalized_rule.rule_src_labels == [{"role": "Web"}]
        assert any("label exclusion" in call.args[0] for call in warning.call_args_list)

    def test_scope_label_exclusion_is_left_out_with_warning(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        scope = [label(PROD), {"label": {"href": DC1}, "exclusion": True}]

        normalized_rule = only_rule(normalize(with_rule_set(rule, [scope]), management_controller))

        assert normalized_rule.rule_src_labels == [{"env": "Production", "role": "Web"}]
        assert normalized_rule.rule_comment == f"[{il_const.IL_SCOPE_EXCLUSIONS_NOTE}]"
        assert any("label exclusions are not imported" in call.args[0] for call in warning.call_args_list)

    def test_scope_of_only_label_exclusions_is_global_with_a_note(
        self, management_controller: ManagementController
    ) -> None:
        rule = {"href": "r/1", "description": "web to db", "consumers": [label(WEB)], "providers": [label(DB)]}
        scope = [{"label": {"href": DC1}, "exclusion": True}]

        normalized_rule = only_rule(normalize(with_rule_set(rule, [scope]), management_controller))

        assert normalized_rule.rule_src_labels == [{"role": "Web"}]
        assert normalized_rule.rule_comment == f"web to db [{il_const.IL_SCOPE_EXCLUSIONS_NOTE}]"

    def test_unsupported_actor_becomes_placeholder(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/deny_rules/2")

        assert rule.rule_src_refs == f"{il_const.IL_UNSUPPORTED_UID_PREFIX}virtual_service"
        assert rule.rule_src == "virtual_service (not imported)"
        assert normalized.network_objects[rule.rule_src_refs].obj_member_refs in (None, "")

    def test_unknown_actors_value_becomes_placeholder(self, management_controller: ManagementController) -> None:
        rule = {"href": "r/1", "consumers": [{"actors": "container_hosts"}], "providers": [label(WEB)]}

        normalized_rule = only_rule(normalize(with_rule_set(rule), management_controller))

        assert normalized_rule.rule_src_refs == f"{il_const.IL_UNSUPPORTED_UID_PREFIX}actors container_hosts"

    def test_unknown_ip_list_and_workload_become_empty_groups(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        rule = {
            "href": "r/1",
            "consumers": [{"ip_list": {"href": f"{ACTIVE}/ip_lists/99"}}],
            "providers": [{"workload": {"href": "/orgs/1/workloads/w-gone"}}],
        }

        config = normalize(with_rule_set(rule), management_controller)

        normalized_rule = only_rule(config)
        assert normalized_rule.rule_src_refs == f"{ACTIVE}/ip_lists/99"
        assert normalized_rule.rule_dst_refs == "workload:w-gone"
        assert config.network_objects["workload:w-gone"].obj_name == "/orgs/1/workloads/w-gone"
        messages = [call.args[0] for call in warning.call_args_list]
        assert any("IP list" in message and "unknown" in message for message in messages)
        assert any("workload" in message and "unknown" in message for message in messages)

    def test_side_matching_no_workload_becomes_placeholder(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        # a scope of env Production cannot hold workloads labelled env Retired (deleted label) only
        rule = {"href": "r/1", "consumers": [label("/orgs/1/labels/7")], "providers": [label(WEB)]}

        normalized_rule = only_rule(normalize(with_rule_set(rule, [[label(PROD)]]), management_controller))

        assert normalized_rule.rule_src_refs == f"{il_const.IL_UNSUPPORTED_UID_PREFIX}no matching workload"
        assert normalized_rule.rule_src_labels is None
        assert any("matches no workload" in call.args[0] for call in warning.call_args_list)

    def test_labels_and_ip_lists_on_one_side_are_ored(self, management_controller: ManagementController) -> None:
        rule = {
            "href": "r/1",
            "consumers": [label(WEB), {"ip_list": {"href": f"{ACTIVE}/ip_lists/3"}}],
            "providers": [label(DB)],
        }

        normalized_rule = only_rule(normalize(with_rule_set(rule), management_controller))

        assert normalized_rule.rule_src_refs == f"{WEB}|{ACTIVE}/ip_lists/3"
        assert normalized_rule.rule_src == "role: Web|IPL-Host"
        assert normalized_rule.rule_src_labels == [{"role": "Web"}]

    def test_labels_resolved_as_virtual_services(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{MULTI}/sec_rules/1{il_const.IL_SCOPE_RULE_UID_SEPARATOR}labels/3")

        assert rule.rule_dst_refs == f"{il_const.IL_UNSUPPORTED_UID_PREFIX}labels resolved as virtual services"
        assert rule.rule_dst_labels is not None

    def test_rule_with_too_many_and_groups_is_left_out(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        native_config = load_native_config()
        keys = ["a", "b", "c"]
        native_config["labels"] += [
            {"href": f"/orgs/1/labels/{key}{index}", "key": key, "value": str(index)}
            for key in keys
            for index in range(11)
        ]
        many = [label(f"/orgs/1/labels/{key}{index}") for key in keys for index in range(11)]
        ok_rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        too_big = {"href": "r/2", "consumers": many, "providers": [label(DB)]}
        native_config["rule_sets"] = [{"href": "rs/1", "name": "RS", "scopes": [[]], "rules": [ok_rule, too_big]}]
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        config = normalize(native_config, management_controller)

        assert list(config.rulebases[0].rules) == ["r/1"]
        assert any("leaving out Illumio rule" in call.args[0] for call in warning.call_args_list)

    def test_rule_set_with_too_many_scope_groups_is_left_out(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        native_config = load_native_config()
        keys = ["a", "b", "c"]
        native_config["labels"] += [
            {"href": f"/orgs/1/labels/{key}{index}", "key": key, "value": str(index)}
            for key in keys
            for index in range(11)
        ]
        scope = [label(f"/orgs/1/labels/{key}{index}") for key in keys for index in range(11)]
        rule = {"href": "r/1", "consumers": [label(WEB)], "providers": [label(DB)]}
        native_config["rule_sets"] = [{"href": "rs/1", "name": "RS", "scopes": [scope], "rules": [rule]}]
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        config = normalize(native_config, management_controller)

        assert config.rulebases == []
        assert any("leaving out Illumio rule set RS" in call.args[0] for call in warning.call_args_list)


APPS = [f"/orgs/1/labels/app{index}" for index in range(41)]
ROLES = [f"/orgs/1/labels/role{index}" for index in range(41)]
AMS = {"actors": "ams"}


def labels(hrefs: list[str]) -> list[dict[str, Any]]:
    return [label(href) for href in hrefs]


class TestAndGroupLimit:
    """
    The limit of AND-groups counts what the labels of a rule side expand to together with the scopes of the rule set: 25
    apps x 40 roles are at the limit, 31 apps x 33 roles (1023) above it, though each of them alone is far below.
    """

    @staticmethod
    def normalize_with_rule(
        rule: dict[str, Any], scopes: list[list[dict[str, Any]]], management_controller: ManagementController
    ) -> tuple[dict[str, RuleNormalized], set[str]]:
        """Return the imported rules of the rule by uid, and the uids of the network objects only the rule added."""
        native_config = with_rule_set({"href": "r/1", "consumers": [AMS], "providers": [AMS], **rule}, scopes)
        native_config["labels"] += [
            {"href": href, "key": key, "value": href.rsplit("/", 1)[-1]}
            for key, hrefs in (("app", APPS), ("role", ROLES))
            for href in hrefs
        ]
        config = normalize(native_config, management_controller)
        native_config["rule_sets"][0]["rules"] = []
        without_rule = normalize(native_config, management_controller)
        return config.rulebases[0].rules, set(config.network_objects) - set(without_rule.network_objects)

    @pytest.mark.parametrize("side", ["consumers", "providers"])
    def test_scope_and_side_at_the_limit_are_imported(
        self, side: str, management_controller: ManagementController
    ) -> None:
        rules, objects = self.normalize_with_rule(
            {side: labels(ROLES[:40])}, [labels(APPS[:25])], management_controller
        )

        refs = rules["r/1"].rule_src_refs if side == "consumers" else rules["r/1"].rule_dst_refs
        assert len(refs.split("|")) == il_const.IL_MAX_AND_GROUPS
        assert len(objects) == il_const.IL_MAX_AND_GROUPS

    @pytest.mark.parametrize("side", ["consumers", "providers"])
    def test_scope_and_side_above_the_limit_leave_the_rule_out_without_objects(
        self, side: str, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")
        other_side = "providers" if side == "consumers" else "consumers"

        rules, objects = self.normalize_with_rule(
            {side: labels(ROLES[:33]), other_side: [label(ROLES[0]), {"workload": {"href": "/orgs/1/workloads/gone"}}]},
            [labels(APPS[:31])],
            management_controller,
        )

        assert rules == {}
        assert objects == set()
        assert any(
            f"leaving out Illumio rule: Illumio rule r/1 {side}" in call.args[0] for call in warning.call_args_list
        )

    @pytest.mark.parametrize(("app_count", "role_count", "expected"), [(25, 40, 1000), (31, 33, 0)])
    def test_extra_scope_providers_count_over_all_scopes(
        self, app_count: int, role_count: int, expected: int, management_controller: ManagementController
    ) -> None:
        rule = {"providers": labels(ROLES[:role_count]), "unscoped_consumers": True}

        rules, objects = self.normalize_with_rule(
            rule, [[label(app)] for app in APPS[:app_count]], management_controller
        )

        assert len(rules) == (1 if expected else 0)
        # with the group of all workloads as unrestricted source
        assert len(objects) == (expected + 1 if expected else 0)

    @pytest.mark.parametrize(("app_count", "role_count", "expected"), [(25, 40, 1000), (31, 33, 0)])
    def test_intra_scope_rule_counts_over_its_rules_per_scope(
        self, app_count: int, role_count: int, expected: int, management_controller: ManagementController
    ) -> None:
        rule = {"consumers": labels(ROLES[:role_count])}

        rules, objects = self.normalize_with_rule(
            rule, [[label(app)] for app in APPS[:app_count]], management_controller
        )

        assert len(rules) == (app_count if expected else 0)
        assert len(objects) == expected

    @pytest.mark.parametrize(("role_count", "is_imported"), [(39, True), (40, False)])
    def test_all_workloads_of_the_scope_count_as_well(
        self, role_count: int, is_imported: bool, management_controller: ManagementController
    ) -> None:
        # 25 apps x 39 roles and the 25 apps themselves are at the limit
        rule = {"consumers": [AMS, *labels(ROLES[:role_count])]}

        rules, _ = self.normalize_with_rule(rule, [labels(APPS[:25])], management_controller)

        assert list(rules) == (["r/1"] if is_imported else [])

    def test_groups_of_overlapping_scopes_count_once(self, management_controller: ManagementController) -> None:
        # 25 and 24 of the same apps with 40 roles: 1960 pairs, but 1000 different AND-groups
        rule = {"providers": labels(ROLES[:40]), "unscoped_consumers": True}

        rules, _ = self.normalize_with_rule(rule, [labels(APPS[:25]), labels(APPS[:24])], management_controller)

        assert len(rules["r/1"].rule_dst_refs.split("|")) == il_const.IL_MAX_AND_GROUPS

    def test_conflicting_labels_do_not_count(self, management_controller: ManagementController) -> None:
        # each of the 40 apps of the scope matches only its own 25 of the 1000 AND-groups of the side
        rule = {"consumers": labels(APPS[:40] + ROLES[:25])}

        rules, _ = self.normalize_with_rule(rule, [labels(APPS[:40])], management_controller)

        assert len(rules["r/1"].rule_src_refs.split("|")) == il_const.IL_MAX_AND_GROUPS


class TestServices:
    def test_service_objects_by_href(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/1")

        assert rule.rule_svc_refs == f"{ACTIVE}/services/2"
        assert rule.rule_svc == "S-HTTP"

    def test_inline_port_entries_and_service_objects(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/2")

        assert rule.rule_svc == "tcp/443|S-App"
        inline_uid = rule.rule_svc_refs.split("|")[0]
        assert normalized.service_objects[inline_uid].svc_port == 443

    def test_no_services_means_any(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/sec_rules/10")

        assert rule.rule_svc == il_const.IL_ANY_SERVICE_NAME
        assert rule.rule_svc_refs in normalized.service_objects

    def test_unknown_service_becomes_an_empty_group(self, normalized: FwConfigNormalized) -> None:
        rule = get_rule(normalized, f"{BILLING}/deny_rules/2")

        assert rule.rule_svc_refs == f"{ACTIVE}/services/99"
        unknown = normalized.service_objects[rule.rule_svc_refs]
        assert unknown.svc_typ == "group"
        assert unknown.svc_member_refs is None

    def test_same_service_twice_is_listed_once(self, management_controller: ManagementController) -> None:
        service = {"href": f"{ACTIVE}/services/2"}
        rule = {
            "href": "r/1",
            "consumers": [label(WEB)],
            "providers": [label(DB)],
            "ingress_services": [service, service],
        }

        assert only_rule(normalize(with_rule_set(rule), management_controller)).rule_svc == "S-HTTP"


class TestComments:
    def test_notes_name_what_the_rule_cannot_express(self) -> None:
        rule = IlRule.model_validate(
            {
                "href": "r/1",
                "unscoped_consumers": True,
                "sec_connect": True,
                "stateless": True,
                "machine_auth": True,
                "egress_services": [{"proto": 6, "port": 53}],
                "consuming_security_principals": [{"href": "/orgs/1/security_principals/1"}],
                "network_type": "all",
                "use_workload_subnets": ["consumers", "providers"],
                "resolve_labels_as": {"consumers": ["virtual_services"], "providers": ["workloads"]},
            }
        )

        assert get_rule_notes(rule) == [
            "extra-scope",
            "SecureConnect",
            "stateless",
            "machine authentication",
            "egress services not imported",
            "user groups not imported",
            "network type: all",
            "workload subnets: consumers, providers",
            "consumers labels resolved as virtual services",
        ]

    def test_plain_rule_has_no_notes(self) -> None:
        rule = IlRule.model_validate({"href": "r/1", "network_type": "brn"})

        assert get_rule_notes(rule) == []
        assert get_rule_comment(rule, None) is None

    def test_comment_is_description_and_notes(self) -> None:
        rule = IlRule.model_validate({"href": "r/1", "description": " web ", "stateless": True})

        assert get_rule_comment(rule, None) == "web [stateless]"
        assert get_rule_comment(rule, "scope: env: Production") == "web [stateless; scope: env: Production]"
        assert (
            get_rule_comment(rule, "scope: env: Production", [il_const.IL_SCOPE_EXCLUSIONS_NOTE])
            == f"web [stateless; {il_const.IL_SCOPE_EXCLUSIONS_NOTE}; scope: env: Production]"
        )

    def test_comment_without_description(self) -> None:
        rule = IlRule.model_validate({"href": "r/1", "stateless": True})

        assert get_rule_comment(rule, None) == "[stateless]"


class TestHelpers:
    def test_natural_sort_key_orders_numbers_by_value(self) -> None:
        hrefs = ["rs/1/sec_rules/10", "rs/1/sec_rules/2", "rs/1/sec_rules/1"]

        assert sorted(hrefs, key=get_natural_sort_key) == ["rs/1/sec_rules/1", "rs/1/sec_rules/2", "rs/1/sec_rules/10"]

    @pytest.mark.parametrize(
        ("resolve_labels_as", "expected"),
        [
            (None, True),
            ({}, True),
            ({"providers": ["workloads"]}, True),
            ({"providers": ["workloads", "virtual_services"]}, True),
            ({"providers": ["virtual_services"]}, False),
            ({"providers": []}, False),
        ],
    )
    def test_resolves_workloads(self, resolve_labels_as: dict[str, list[str]] | None, expected: bool) -> None:
        rule = IlRule.model_validate({"href": "r/1", "resolve_labels_as": resolve_labels_as})

        assert resolves_workloads(rule, il_const.IL_SIDE_PROVIDERS) is expected
