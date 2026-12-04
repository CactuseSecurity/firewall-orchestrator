import json
from pathlib import Path
from typing import Any

import pytest
from common import get_module, get_module_package_name
from fw_modules.guardicoremanagementREST import fwcommon, gc_const, gc_getter
from fw_modules.guardicoremanagementREST.fwcommon import GuardicoreManagementRESTCommon
from fw_modules.guardicoremanagementREST.gc_models import GuardicoreConfig
from fw_modules.guardicoremanagementREST.gc_normalizer import normalize_config
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers.fwconfig_import_rule import FwConfigImportRule
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from model_controllers.management_controller import ManagementController
from models.fwconfig_normalized import FwConfigNormalized
from models.rule import RuleAction, RuleNormalized, RuleTrack
from pytest_mock import MockerFixture

FIXTURE_FILE = Path(__file__).parent / "data" / "guardicore_native_config.json"


def load_native_config() -> dict[str, Any]:
    with FIXTURE_FILE.open(encoding="utf-8") as fixture:
        return json.load(fixture)


def reverse_label_expression(expression: dict[str, Any] | None) -> None:
    """Reverses the AND-groups of an or_labels expression and the labels within each group."""
    if not expression:
        return
    or_labels: list[dict[str, Any]] = expression.get("or_labels", [])
    for and_group in or_labels:
        and_group.get("and_labels", []).reverse()
    or_labels.reverse()


def with_second_and_group(native_config: dict[str, Any]) -> dict[str, Any]:
    """Adds a second AND-group to the destination of the Allow rule, so that it is an OR of AND-groups."""
    allow_rule = next(rule for rule in native_config["rules"] if rule["id"] == "rule-allow-web-db")
    allow_rule["destination"]["labels"]["or_labels"].append(
        {"and_labels": [{"id": "label-approle-web", "key": "AppRole", "value": "AR1001"}]}
    )
    return native_config


def reorder_native_config(native_config: dict[str, Any]) -> dict[str, Any]:
    """
    The same Guardicore config as the API may return it at the next import: labels, label groups and assets in another
    order, and the label expressions of rules and label groups reversed. The order of the rules is kept, as it is
    the order of the policy.
    """
    for key in ("labels", "label_groups", "assets"):
        native_config[key].reverse()
    for asset in native_config["assets"]:
        asset.get("labels", []).reverse()
    for label_group in native_config["label_groups"]:
        reverse_label_expression(label_group.get("include_labels"))
        reverse_label_expression(label_group.get("exclude_labels"))
    for rule in native_config["rules"]:
        for side in ("source", "destination"):
            reverse_label_expression(rule[side].get("labels"))
    return native_config


def stored_rules(config: FwConfigNormalized) -> dict[str, RuleNormalized]:
    """The rules of a normalized config as they are read back after being stored as JSON."""
    return {
        rule_uid: RuleNormalized.model_validate(json.loads(rule.model_dump_json()))
        for rulebase in config.rulebases
        for rule_uid, rule in rulebase.rules.items()
    }


def rule_to_rulebase(config: FwConfigNormalized) -> dict[str, str]:
    return {rule_uid: rulebase.uid for rulebase in config.rulebases for rule_uid in rulebase.rules}


class TestNormalizeConfig:
    def test_normalizes_fixture(self, management_controller: ManagementController) -> None:
        normalized = normalize_config(GuardicoreConfig.model_validate(load_native_config()), management_controller)

        assert [rulebase.name for rulebase in normalized.rulebases] == ["04 Override Block", "05 Allow APP-1001"]
        links = normalized.gateways[0].RulebaseLinks
        assert [link.to_rulebase_uid for link in links] == ["04 Override Block", "05 Allow APP-1001"]
        assert normalized.gateways[0].Uid == "Mock Management"

        web_label = normalized.network_objects["label-approle-web"]
        assert web_label.obj_name == "AppRole: AR1001"
        assert web_label.obj_member_refs == "10.0.1.5/32|10.0.1.6/32"
        assert normalized.network_objects["label-approle-empty"].obj_member_refs is None
        assert normalized.network_objects["label-os-windows"].obj_member_refs == "10.0.1.5/32|10.0.1.6/32"
        # every asset is imported as group, also if no rule references it, so that FWO can assign App labels to it
        asset_group = normalized.network_objects[gc_const.GC_ASSET_UID_PREFIX + "asset-web-1"]
        assert (asset_group.obj_name, asset_group.obj_member_refs) == ("web-1", "10.0.1.5/32|10.0.1.6/32")

        allow_rule = normalized.rulebases[1].rules["rule-allow-web-db"]
        assert allow_rule.rule_src_refs == "label-approle-web"
        assert allow_rule.rule_dst_refs == "label-approle-db&label-stage-prod"
        assert allow_rule.rule_dst == "AppRole: AR1002 & Stage: Prod"
        assert normalized.network_objects["label-approle-db&label-stage-prod"].obj_member_refs == ("10.0.2.10/31")
        assert allow_rule.rule_svc == "tcp/5432"
        assert (allow_rule.rule_name, allow_rule.rule_comment) == ("APP-1001", "FWOC1")
        # the author is not taken over, the database does not store it (no spurious rule changes)
        assert allow_rule.last_change_admin is None
        assert allow_rule.rule_src_labels == [{"AppRole": "AR1001"}]
        assert allow_rule.rule_dst_labels == [{"AppRole": "AR1002", "Stage": "Prod"}]

        override_rule = normalized.rulebases[0].rules["rule-override-block"]
        assert override_rule.rule_disabled
        assert (override_rule.rule_src_labels, override_rule.rule_dst_labels) == (None, None)
        assert (override_rule.rule_action, override_rule.rule_track) == (RuleAction.DROP, RuleTrack.ALERT)
        assert (override_rule.rule_src, override_rule.rule_dst, override_rule.rule_svc) == (
            "Any",
            "192.0.2.0/24|Unsupported: processes",
            "Any",
        )

        ping_rule = normalized.rulebases[1].rules["rule-allow-ping"]
        assert ping_rule.rule_src == "Apps: all"
        assert ping_rule.rule_dst == "Private"
        assert ping_rule.rule_svc == "icmp type 8 code 0"

        assert [(label.key_name, label.value) for label in normalized.labels][:2] == [
            ("AppRole", "AR1001"),
            ("AppRole", "AR1002"),
        ]
        assert len(normalized.labels) == 5

    def test_reimport_with_reordered_labels_keeps_rule_labels(
        self, management_controller: ManagementController
    ) -> None:
        native_config = load_native_config()
        allow_rule = next(rule for rule in native_config["rules"] if rule["id"] == "rule-allow-web-db")
        allow_rule["destination"]["labels"]["or_labels"].append(
            {"and_labels": [{"id": "label-approle-web", "key": "AppRole", "value": "AR1001"}]}
        )
        first = normalize_config(GuardicoreConfig.model_validate(native_config), management_controller)
        for or_label in allow_rule["destination"]["labels"]["or_labels"]:
            or_label["and_labels"].reverse()
        allow_rule["destination"]["labels"]["or_labels"].reverse()
        second = normalize_config(GuardicoreConfig.model_validate(native_config), management_controller)

        first_labels = first.rulebases[1].rules["rule-allow-web-db"].rule_dst_labels
        stored_labels = json.loads(json.dumps(first_labels))
        second_labels = second.rulebases[1].rules["rule-allow-web-db"].rule_dst_labels
        assert first_labels == [{"AppRole": "AR1001"}, {"AppRole": "AR1002", "Stage": "Prod"}]
        assert stored_labels == second_labels

    def test_reimport_of_unchanged_config_creates_no_rule_changes(
        self, management_controller: ManagementController, fwconfig_import_rule: FwConfigImportRule
    ) -> None:
        native_config = with_second_and_group(load_native_config())
        previous = normalize_config(GuardicoreConfig.model_validate(native_config), management_controller)
        reordered_config = reorder_native_config(with_second_and_group(load_native_config()))
        current = normalize_config(GuardicoreConfig.model_validate(reordered_config), management_controller)
        fwconfig_import_rule.normalized_config = current

        previous_rules = stored_rules(previous)
        added, removed, changed = fwconfig_import_rule.get_all_rule_diffs(
            previous_rules, stored_rules(current), rule_to_rulebase(previous), rule_to_rulebase(current)
        )

        assert any(rule.rule_src_labels or rule.rule_dst_labels for rule in previous_rules.values())
        assert (added, removed, changed) == (set(), set(), set())


class TestFwCommon:
    def test_get_config_registers_policy_gateway(
        self, import_state_controller: ImportStateController, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(fwcommon, "write_native_config_to_file")
        mocker.patch.object(
            import_state_controller.api_call,
            "call",
            side_effect=[
                {"data": {"stm_dev_typ": [{"dev_typ_id": 34}]}},
                {"data": {"insert_device": {"returning": [{"newId": 42}]}}},
            ],
        )
        config_in = FwConfigManagerListController()
        config_in.native_config = load_native_config()

        _, config_out = GuardicoreManagementRESTCommon().get_config(config_in, import_state_controller)

        normalized = config_out.ManagerSet[0].configs[0]
        gateway_uid = normalized.gateways[0].Uid
        assert gateway_uid is not None
        assert import_state_controller.state.lookup_gateway_id(gateway_uid) == 42
        assert normalized.gateways[0].RulebaseLinks
        assert all(
            rule.rule_installon == gateway_uid for rulebase in normalized.rulebases for rule in rulebase.rules.values()
        )

    def test_get_config_uses_given_native_config(
        self, import_state_controller: ImportStateController, mocker: MockerFixture
    ) -> None:
        write_native = mocker.patch.object(fwcommon, "write_native_config_to_file")
        fetch = mocker.patch.object(gc_getter, "get_native_config")
        config_in = FwConfigManagerListController()
        config_in.native_config = load_native_config()
        import_state_controller.state.gateway_map = {3: {"Mock Management": 42}}

        result, config_out = GuardicoreManagementRESTCommon().get_config(config_in, import_state_controller)

        assert result == 0
        fetch.assert_not_called()
        write_native.assert_called_once()
        assert config_out.ManagerSet[0].manager_uid == "mock-uid"
        assert len(config_out.ManagerSet[0].configs[0].rulebases) == 2

    def test_get_config_fetches_from_api(
        self, import_state_controller: ImportStateController, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(fwcommon, "write_native_config_to_file")
        fetch = mocker.patch.object(gc_getter, "get_native_config", return_value=load_native_config())
        config_in = FwConfigManagerListController()

        import_state_controller.state.gateway_map = {3: {"Mock Management": 42}}
        GuardicoreManagementRESTCommon().get_config(config_in, import_state_controller)

        fetch.assert_called_once_with("https://mock.example.com:443", "mock-user", "mock-secret")

    @pytest.mark.parametrize(
        ("configured", "expected"),
        [
            ("CS {name} ({id})", "CS {name} ({id})"),
            (" Shared {id} ", "Shared {id}"),
            ("", "ComSvc {id}"),
            (None, "ComSvc {id}"),
            (42, "ComSvc {id}"),
            ("without id", "ComSvc {id}"),
        ],
    )
    def test_common_service_ruleset_format_comes_from_the_device_specific_settings(
        self,
        import_state_controller: ImportStateController,
        mocker: MockerFixture,
        configured: object,
        expected: str,
    ) -> None:
        settings = {} if configured is None else {"commonServiceRulesetNameFormat": configured}
        get_settings = mocker.patch.object(ManagementController, "get_importer_settings", return_value=settings)

        assert fwcommon.get_common_service_ruleset_format(import_state_controller) == expected
        get_settings.assert_called_once_with(
            import_state_controller.api_connection, import_state_controller.state.mgm_details.mgm_id, 33
        )

    def test_get_config_rejects_invalid_native_config(
        self, import_state_controller: ImportStateController, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(fwcommon, "write_native_config_to_file")
        config_in = FwConfigManagerListController()
        config_in.native_config = {"rules": [{"id": "r1"}]}

        with pytest.raises(FwoNativeConfigParseError):
            GuardicoreManagementRESTCommon().get_config(config_in, import_state_controller)


class TestDispatch:
    def test_device_type_resolves_to_guardicore_module(self, import_state_controller: ImportStateController) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = "Guardicore Management"
        mgm_details.device_type_version = "REST"

        assert get_module_package_name(import_state_controller.state) == "guardicoremanagementREST"
        assert isinstance(get_module(import_state_controller.state), GuardicoreManagementRESTCommon)
