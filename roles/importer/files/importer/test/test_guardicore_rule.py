from typing import TYPE_CHECKING

import pytest
from fw_modules.guardicoremanagementREST.gc_models import GcRule, GcRuleSide, GuardicoreConfig
from fw_modules.guardicoremanagementREST.gc_network import GcNetworkObjectCollector
from fw_modules.guardicoremanagementREST.gc_rule import (
    build_rulebase_links,
    convert_last_hit,
    get_rule_action,
    get_rule_comment,
    get_rule_installon,
    get_rule_track,
    get_rulebase_name,
    get_rules_to_import,
    get_ruleset_pattern,
    get_side_labels,
    normalize_rules,
)
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger
from model_controllers.management_controller import ManagementController
from models.rule import RuleAction, RuleTrack
from models.rulebase import Rulebase
from pytest_mock import MockerFixture

if TYPE_CHECKING:
    from models.serviceobject import ServiceObject


def build_rule(**fields: object) -> GcRule:
    return GcRule.model_validate({"id": "r1", "action": "ALLOW", "section_position": "ALLOW", **fields})


def build_label_side(and_groups: list[list[str]]) -> GcRuleSide:
    or_labels = [{"and_labels": [{"id": label_id} for label_id in and_group]} for and_group in and_groups]
    return GcRuleSide.model_validate({"labels": {"or_labels": or_labels}})


@pytest.fixture
def label_collector() -> GcNetworkObjectCollector:
    labels = [
        {"id": "l-web", "key": "AppRole", "value": "AR-web"},
        {"id": "l-db", "key": "AppRole", "value": "AR-db"},
        {"id": "l-prod", "key": "Stage", "value": "Prod"},
        {"id": "l-test", "key": "Stage", "value": "Test"},
    ]
    return GcNetworkObjectCollector(GuardicoreConfig.model_validate({"labels": labels}))


class TestRuleAttributes:
    def test_rulebase_name_orders_sections_and_adds_ruleset(self) -> None:
        # the prefixes of the sections before FWO 10.0.1 are rulebase uids and must never change
        assert get_rulebase_name(build_rule(section_position="OVERRIDE_ALLOW")) == "01 Override Allow"
        assert get_rulebase_name(build_rule(section_position="OVERRIDE_AUTHENTICATE")) == "01a Override Authenticate"
        assert get_rulebase_name(build_rule(section_position="OVERRIDE_ALERT")) == "02 Override Alert"
        assert get_rulebase_name(build_rule(section_position="OVERRIDE_BLOCK", ruleset_name="")) == "03 Override Block"
        assert get_rulebase_name(build_rule(ruleset_name="APP-2")) == "04 Allow APP-2"
        assert get_rulebase_name(build_rule(section_position="AUTHENTICATE")) == "04a Authenticate"
        assert get_rulebase_name(build_rule(section_position="ALERT")) == "05 Alert"
        assert get_rulebase_name(build_rule(section_position="block", ruleset_name=" APP-1 ")) == "06 Block APP-1"
        with pytest.raises(FwoImporterError):
            get_rulebase_name(build_rule(section_position="SOMEWHERE"))

    def test_action_and_track(self) -> None:
        assert get_rule_action(build_rule(action="ALLOW_AND_ENCRYPT")) == RuleAction.ACCEPT
        assert get_rule_action(build_rule(action="ALERT")) == RuleAction.INFORM
        assert get_rule_action(build_rule(action="block_and_alert")) == RuleAction.DROP
        with pytest.raises(FwoImporterError):
            get_rule_action(build_rule(action="MAYBE"))
        assert get_rule_track(build_rule(action="BLOCK_AND_ALERT")) == RuleTrack.ALERT
        assert get_rule_track(build_rule(action="BLOCK")) == RuleTrack.LOG

    def test_last_hit_is_converted_from_epoch_milliseconds(self) -> None:
        assert convert_last_hit(None) is None
        assert convert_last_hit(1772087969150) == "2026-02-26T06:39:29+00:00"

    def test_rule_installon(self, management_controller: ManagementController) -> None:
        assert get_rule_installon(management_controller) == "Mock Management"
        management_controller.devices = [{"name": "gw-1"}]
        assert get_rule_installon(management_controller) == "gw-1"
        management_controller.devices = []
        management_controller.name = ""
        assert get_rule_installon(management_controller) == "mock.example.com"
        management_controller.hostname = ""
        with pytest.raises(FwoImporterError):
            get_rule_installon(management_controller)


class TestNormalizeRules:
    def test_common_service_rulesets_come_first_in_their_section(
        self, management_controller: ManagementController
    ) -> None:
        rulesets = [
            "Speiseplan (COM-1613)",
            "ComSvc COM-1613",
            "Adressbuch (COM-1600)",
            "ComSvc COM-1611",
        ]
        rules = [
            {"id": f"r{index}", "action": "ALLOW", "section_position": "ALLOW", "ruleset_name": ruleset}
            for index, ruleset in enumerate(rulesets)
        ]
        rules.append({"id": "b1", "action": "BLOCK", "section_position": "BLOCK", "ruleset_name": "ComSvc Late"})
        native_config = GuardicoreConfig.model_validate({"rules": rules})

        rulebases = normalize_rules(native_config, GcNetworkObjectCollector(native_config), management_controller, {})
        other_format = normalize_rules(
            native_config,
            GcNetworkObjectCollector(native_config),
            management_controller,
            {},
            common_service_ruleset_format="{name} ({id})",
        )

        assert [rulebase.name for rulebase in rulebases] == [
            "04 Allow ComSvc COM-1611",
            "04 Allow ComSvc COM-1613",
            "04 Allow Adressbuch (COM-1600)",
            "04 Allow Speiseplan (COM-1613)",
            "06 Block ComSvc Late",
        ]
        assert [rulebase.name for rulebase in other_format][:2] == [
            "04 Allow Adressbuch (COM-1600)",
            "04 Allow Speiseplan (COM-1613)",
        ], "the configured format decides which rulesets are common services"
        assert [link.to_rulebase_uid for link in build_rulebase_links(rulebases)][:2] == [
            "04 Allow ComSvc COM-1611",
            "04 Allow ComSvc COM-1613",
        ]

    @pytest.mark.parametrize(
        ("ruleset_format", "ruleset_name", "expected"),
        [
            ("ComSvc {id}", "ComSvc COM-1611", True),
            ("ComSvc {id}", "ComSvcX COM-1611", False),
            ("ComSvc {id}", "Exchange (COM-1611)", False),
            ("CS {name} [{id}]", "CS Exchange [COM-1611]", True),
            ("CS {name} [{id}]", "CS COM-1611", False),
            ("{id} (C.S.)", "COM-1611 (C.S.)", True),
            ("{id} (C.S.)", "COM-1611 (CxS.)", False),
            ("", "ComSvc COM-1611", True),
            ("no id", "ComSvc COM-1611", True),
            ("{id} {id}", "ComSvc COM-1611", True),
        ],
    )
    def test_ruleset_pattern_matches_the_names_of_the_format(
        self, ruleset_format: str, ruleset_name: str, expected: bool
    ) -> None:
        assert (get_ruleset_pattern(ruleset_format).fullmatch(ruleset_name) is not None) is expected

    def test_rules_are_split_into_sorted_rulebases(self, management_controller: ManagementController) -> None:
        native_config = GuardicoreConfig.model_validate(
            {
                "rules": [
                    {"id": "a1", "action": "ALLOW", "section_position": "ALLOW", "ruleset_name": "B"},
                    {"id": "o1", "action": "BLOCK", "section_position": "OVERRIDE_BLOCK", "ip_protocols": ["TCP"]},
                    {"id": "a2", "action": "ALLOW", "section_position": "ALLOW", "ruleset_name": "A"},
                    {"id": "a3", "action": "ALLOW", "section_position": "ALLOW", "ruleset_name": "B"},
                    {
                        "id": "x1",
                        "action": "ALLOW",
                        "section_position": "ALLOW",
                        "ip_protocols": ["TCP"],
                        "ports": [22],
                        "exclude_ports": [22],
                    },
                    {"id": "g1", "action": "ALLOW", "section_position": "ALLOW", "ip_protocols": ["GRE"]},
                ]
            }
        )
        services: dict[str, ServiceObject] = {}
        rulebases = normalize_rules(
            native_config, GcNetworkObjectCollector(native_config), management_controller, services
        )
        assert [rulebase.name for rulebase in rulebases] == [
            "03 Override Block",
            "04 Allow",
            "04 Allow A",
            "04 Allow B",
        ]
        assert list(rulebases[1].rules) == ["g1"]
        assert list(rulebases[3].rules) == ["a1", "a3"]
        assert set(services) == {"tcp", "udp", "gre"}, "rules without the protocols field have TCP and UDP"
        rule = rulebases[0].rules["o1"]
        assert (rule.rule_src, rule.rule_dst, rule.rule_svc) == ("Any", "Any", "tcp")
        assert rule.rule_action == RuleAction.DROP
        assert rule.rule_name is None

    def test_unpublished_rules_are_reported_and_created_ones_left_out(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        native_config = GuardicoreConfig.model_validate(
            {
                "rules": [
                    {"id": "new", "action": "ALLOW", "section_position": "ALLOW", "state": "CREATED"},
                    {"id": "changed", "action": "ALLOW", "section_position": "ALLOW", "state": "MODIFIED"},
                    {"id": "gone", "action": "ALLOW", "section_position": "ALLOW", "state": "DELETED"},
                    {"id": "kept", "action": "ALLOW", "section_position": "ALLOW", "state": "UNCHANGED"},
                ]
            }
        )
        warning = mocker.patch.object(FWOLogger, "warning")

        rulebases = normalize_rules(native_config, GcNetworkObjectCollector(native_config), management_controller, {})

        assert set(rulebases[0].rules) == {"changed", "gone", "kept"}
        messages = [call.args[0] for call in warning.call_args_list]
        assert any("new are created but not yet published, leaving them out" in message for message in messages)
        assert any("changed are modified but not yet published" in message for message in messages)
        assert any("gone are deleted but not yet published" in message for message in messages)
        assert not any("kept" in message for message in messages)

    def test_authenticate_sections_are_ordered_after_the_section_they_follow(
        self, management_controller: ManagementController
    ) -> None:
        sections = ["ALERT", "AUTHENTICATE", "ALLOW", "OVERRIDE_BLOCK", "OVERRIDE_AUTHENTICATE", "OVERRIDE_ALLOW"]
        native_config = GuardicoreConfig.model_validate(
            {
                "rules": [
                    {"id": section, "action": "ALLOW", "section_position": section, "ip_protocols": ["TCP"]}
                    for section in sections
                ]
            }
        )

        rulebases = normalize_rules(native_config, GcNetworkObjectCollector(native_config), management_controller, {})

        assert [rulebase.name for rulebase in rulebases] == [
            "01 Override Allow",
            "01a Override Authenticate",
            "03 Override Block",
            "04 Allow",
            "04a Authenticate",
            "05 Alert",
        ]

    def test_rules_are_ordered_by_creation_time_then_id(self) -> None:
        rules = [
            build_rule(id="late", creation_time=1796077532724),
            build_rule(id="b", creation_time="1700000000000"),
            build_rule(id="a", creation_time=1700000000000),
            build_rule(id="unknown", creation_time="2026-12-04T07:51:24"),
            build_rule(id="none"),
        ]
        assert [rule.id for rule in get_rules_to_import(rules)] == ["none", "unknown", "a", "b", "late"]

    @pytest.mark.parametrize(
        ("fields", "expected"),
        [
            ({"comments": "FWOC6"}, "FWOC6"),
            ({"comments": " "}, None),
            ({"comments": "FWOC6", "network_profile": "CORPORATE", "attributes": {}}, "FWOC6"),
            ({"comments": "FWOC6", "network_profile": "BOTH_NETWORKS"}, "FWOC6 [network profile: BOTH_NETWORKS]"),
            (
                {"network_profile": "OFF_CORPORATE", "attributes": {"worksite": "ws-1"}},
                "[network profile: OFF_CORPORATE; worksite: ws-1]",
            ),
            ({"comments": "x", "attributes": {"worksite": ""}}, "x"),
        ],
    )
    def test_rule_comment_names_the_scope_restrictions(self, fields: dict[str, object], expected: str | None) -> None:
        assert get_rule_comment(build_rule(**fields)) == expected

    def test_side_labels_keep_a_single_and_group(self, label_collector: GcNetworkObjectCollector) -> None:
        side = build_label_side([["l-web", "l-prod"]])

        assert get_side_labels(side, label_collector) == [{"AppRole": "AR-web", "Stage": "Prod"}]

    def test_side_labels_keep_ored_and_groups_apart(self, label_collector: GcNetworkObjectCollector) -> None:
        side = build_label_side([["l-web", "l-prod"], ["l-db", "l-test"]])

        assert get_side_labels(side, label_collector) == [
            {"AppRole": "AR-db", "Stage": "Test"},
            {"AppRole": "AR-web", "Stage": "Prod"},
        ]

    def test_side_labels_keep_a_label_used_in_two_groups(self, label_collector: GcNetworkObjectCollector) -> None:
        side = build_label_side([["l-web", "l-prod"], ["l-web", "l-test"]])

        assert get_side_labels(side, label_collector) == [
            {"AppRole": "AR-web", "Stage": "Prod"},
            {"AppRole": "AR-web", "Stage": "Test"},
        ]

    def test_side_labels_list_several_values_of_a_key_within_a_group(
        self, label_collector: GcNetworkObjectCollector
    ) -> None:
        side = build_label_side([["l-web", "l-db", "l-web"]])

        assert get_side_labels(side, label_collector) == [{"AppRole": ["AR-db", "AR-web"]}]

    def test_side_labels_ignore_group_order_and_duplicates(self, label_collector: GcNetworkObjectCollector) -> None:
        side = build_label_side([["l-web", "l-prod"], ["l-db", "l-test"], ["l-prod", "l-web"]])
        reordered_side = build_label_side([["l-test", "l-db"], ["l-prod", "l-web"]])

        assert get_side_labels(side, label_collector) == get_side_labels(reordered_side, label_collector)

    def test_side_labels_use_label_references_without_full_label(
        self, label_collector: GcNetworkObjectCollector
    ) -> None:
        side = GcRuleSide.model_validate(
            {"labels": {"or_labels": [{"and_labels": [{"id": "x", "key": "AppRole", "value": "AR-ext"}]}]}}
        )

        assert get_side_labels(side, label_collector) == [{"AppRole": "AR-ext"}]

    def test_side_labels_drop_groups_with_unknown_labels(self, label_collector: GcNetworkObjectCollector) -> None:
        side = build_label_side([["l-web", "broken"], ["l-db"], []])

        assert get_side_labels(side, label_collector) == [{"AppRole": "AR-db"}]
        assert get_side_labels(build_label_side([["broken"]]), label_collector) is None

    def test_side_labels_leave_out_label_groups(self, label_collector: GcNetworkObjectCollector) -> None:
        side = GcRuleSide.model_validate(
            {
                "labels": {"or_labels": [{"and_labels": [{"id": "l-web"}]}]},
                "label_groups": [{"id": "lg-1"}],
                "label_group_ids": ["lg-2"],
            }
        )

        assert get_side_labels(side, label_collector) == [{"AppRole": "AR-web"}]
        assert get_side_labels(GcRuleSide.model_validate({"label_group_ids": ["lg-2"]}), label_collector) is None

    def test_side_labels_are_none_without_labels(self, label_collector: GcNetworkObjectCollector) -> None:
        assert get_side_labels(GcRuleSide(), label_collector) is None
        assert get_side_labels(GcRuleSide.model_validate({"subnets": ["10.0.0.0/8"]}), label_collector) is None
        assert get_side_labels(build_label_side([]), label_collector) is None

    def test_rulebase_links_chain_rulebases(self) -> None:
        rulebases = [Rulebase(uid=uid, name=uid, mgm_uid="m") for uid in ["01 Override Allow", "04 Allow"]]
        links = build_rulebase_links(rulebases)
        assert [(link.from_rulebase_uid, link.to_rulebase_uid, link.is_initial) for link in links] == [
            (None, "01 Override Allow", True),
            ("01 Override Allow", "04 Allow", False),
        ]
        assert all(link.link_type == "ordered" for link in links)
        assert build_rulebase_links([]) == []
