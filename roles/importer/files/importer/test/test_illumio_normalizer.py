from __future__ import annotations

import json
from pathlib import Path
from typing import TYPE_CHECKING, Any
from unittest.mock import MagicMock

import pytest
from fw_modules.illumiomanagementREST.il_models import IllumioConfig
from fw_modules.illumiomanagementREST.il_normalizer import describe_pending_changes, normalize_config
from model_controllers.check_consistency import FwConfigImportCheckConsistency
from models.rule import RuleAction, RuleTrack
from netaddr import IPNetwork

if TYPE_CHECKING:
    from model_controllers.management_controller import ManagementController
    from models.fwconfig_normalized import FwConfigNormalized
    from pytest_mock import MockerFixture

FIXTURE_FILE = Path(__file__).parent / "data" / "illumio_native_config.json"
ACTIVE = "/orgs/1/sec_policy/active"


def load_native_config() -> dict[str, Any]:
    with FIXTURE_FILE.open(encoding="utf-8") as fixture:
        return json.load(fixture)


@pytest.fixture
def normalized(management_controller: ManagementController) -> FwConfigNormalized:
    return normalize_config(IllumioConfig.model_validate(load_native_config()), management_controller)


def members(config: FwConfigNormalized, uid: str) -> list[str]:
    refs = config.network_objects[uid].obj_member_refs
    return refs.split("|") if refs else []


def service_members(config: FwConfigNormalized, uid: str) -> list[str]:
    refs = config.service_objects[uid].svc_member_refs
    return refs.split("|") if refs else []


class TestConsistency:
    def test_normalized_config_passes_the_import_consistency_checks(self, normalized: FwConfigNormalized) -> None:
        import_state = MagicMock()
        import_state.network_obj_type_map = dict.fromkeys(["host", "network", "ip_range", "group", "domain"], 1)
        import_state.service_obj_type_map = dict.fromkeys(["simple", "group"], 1)
        import_state.tracks = dict.fromkeys([track.value for track in RuleTrack], 1)
        import_state.actions = dict.fromkeys([action.value for action in RuleAction], 1)
        checker = FwConfigImportCheckConsistency(import_state)

        checker.check_network_object_consistency(normalized, None, fix_unresolvable_refs=False)
        checker.check_service_object_consistency(normalized, None, fix_inconsistencies=False)
        checker.check_rulebase_consistency(normalized, fix_inconsistencies=False)
        checker.check_rulebase_link_consistency(normalized, None)
        checker.check_gateway_consistency(normalized)

        assert checker.issues == {}

    def test_import_of_unchanged_config_is_stable(self, management_controller: ManagementController) -> None:
        native_config = load_native_config()
        reordered = load_native_config()
        reordered["labels"].reverse()
        reordered["rule_sets"].reverse()
        for rule_set in reordered["rule_sets"]:
            rule_set["scopes"].reverse()
            for rule in rule_set["rules"] + rule_set["deny_rules"]:
                rule["consumers"].reverse()
                rule["providers"].reverse()
            rule_set["rules"].reverse()
            rule_set["deny_rules"].reverse()

        first = normalize_config(IllumioConfig.model_validate(native_config), management_controller)
        second = normalize_config(IllumioConfig.model_validate(reordered), management_controller)

        assert first.network_objects == second.network_objects
        assert first.service_objects == second.service_objects
        assert first.labels == second.labels
        assert first.rulebases == second.rulebases
        assert [list(rulebase.rules) for rulebase in first.rulebases] == [
            list(rulebase.rules) for rulebase in second.rulebases
        ]
        assert first.gateways == second.gateways


class TestLabels:
    def test_labels_go_to_labelling_without_deleted_ones(self, normalized: FwConfigNormalized) -> None:
        assert [(label.key_name, label.value) for label in normalized.labels] == [
            ("app", "Billing (APP-4711)"),
            ("env", "Production"),
            ("loc", "DC1"),
            ("role", "API"),
            ("role", "Database"),
            ("role", "Web"),
        ]

    def test_labels_become_groups_named_by_key_and_value(self, normalized: FwConfigNormalized) -> None:
        label = normalized.network_objects["/orgs/1/labels/3"]

        assert label.obj_name == "env: Production"
        assert label.obj_typ == "group"
        assert label.obj_comment == "Illumio label"
        assert normalized.network_objects["/orgs/1/labels/5"].obj_member_refs is None
        assert "/orgs/1/labels/6" not in normalized.network_objects
        assert "/orgs/1/labels/7" not in normalized.network_objects

    def test_label_groups_hold_their_labels_and_label_groups(self, normalized: FwConfigNormalized) -> None:
        frontend = normalized.network_objects[ACTIVE + "/label_groups/a1"]
        all_roles = normalized.network_objects[ACTIVE + "/label_groups/a2"]

        assert members(normalized, ACTIVE + "/label_groups/a1") == ["/orgs/1/labels/1", "/orgs/1/labels/8"]
        assert frontend.obj_member_names == "role: Web|role: API"
        assert frontend.obj_comment == "Illumio label group of role"
        assert members(normalized, ACTIVE + "/label_groups/a2") == ["/orgs/1/labels/2", ACTIVE + "/label_groups/a1"]
        assert all_roles.obj_member_names == "role: Database|LG-Frontend"

    def test_unknown_label_of_label_group_is_left_out_with_warning(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize_config(IllumioConfig.model_validate(load_native_config()), management_controller)

        assert any("/orgs/1/labels/99" in call.args[0] for call in warning.call_args_list)


class TestWorkloads:
    def test_workloads_become_groups_of_their_addresses(self, normalized: FwConfigNormalized) -> None:
        web = normalized.network_objects["workload:w-web01"]

        assert web.obj_name == "web01"
        assert members(normalized, "workload:w-web01") == ["10.0.0.5/32", "2001:db8::5/128"]
        assert web.obj_member_names == "10.0.0.5|2001:db8::5"
        assert web.obj_comment == "Illumio workload, managed, VEN active, enforcement full, online"
        assert normalized.network_objects["2001:db8::5/128"].obj_typ == "host"

    def test_unmanaged_workload_named_by_hostname(self, normalized: FwConfigNormalized) -> None:
        db = normalized.network_objects["workload:w-db01"]

        assert db.obj_name == "db01.example.com"
        assert members(normalized, "workload:w-db01") == ["10.0.1.7/32"]
        assert db.obj_comment == "Illumio workload, unmanaged, enforcement idle"

    def test_offline_workload_with_suspended_ven_keeps_its_addresses(self, normalized: FwConfigNormalized) -> None:
        api = normalized.network_objects["workload:w-api01"]

        assert members(normalized, "workload:w-api01") == ["10.0.0.5/32"]
        assert api.obj_comment == "Illumio workload, managed, VEN suspended, enforcement visibility_only, offline"

    def test_deleted_workload_is_left_out(self, normalized: FwConfigNormalized) -> None:
        assert "workload:w-old01" not in normalized.network_objects
        assert "10.0.9.9/32" not in normalized.network_objects
        assert "workload:w-old01" not in members(normalized, "/orgs/1/labels/1")

    def test_workload_without_name_and_addresses(self, normalized: FwConfigNormalized) -> None:
        bare = normalized.network_objects["workload:w-bare"]

        assert (bare.obj_name, bare.obj_member_refs) == ("w-bare", None)

    def test_labels_hold_the_workloads_carrying_them(self, normalized: FwConfigNormalized) -> None:
        assert members(normalized, "/orgs/1/labels/3") == ["workload:w-api01", "workload:w-db01", "workload:w-web01"]
        assert normalized.network_objects["/orgs/1/labels/3"].obj_member_names == "api01|db01.example.com|web01"
        assert members(normalized, "/orgs/1/labels/1") == ["workload:w-web01"]
        assert members(normalized, "/orgs/1/labels/8") == ["workload:w-api01"]

    def test_label_groups_resolve_through_labels_to_workloads(self, normalized: FwConfigNormalized) -> None:
        assert members(normalized, ACTIVE + "/label_groups/a1") == ["/orgs/1/labels/1", "/orgs/1/labels/8"]
        assert members(normalized, "/orgs/1/labels/8") == ["workload:w-api01"]

    def test_unknown_label_and_bad_address_are_left_out_with_warning(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize_config(IllumioConfig.model_validate(load_native_config()), management_controller)

        messages = [call.args[0] for call in warning.call_args_list]
        assert any("w-db01 carries the unknown or deleted label /orgs/1/labels/99" in message for message in messages)
        assert any("unparsable address 'bad-address'" in message for message in messages)

    def test_reordered_workloads_give_the_same_label_members(self, management_controller: ManagementController) -> None:
        native_config = load_native_config()
        native_config["workloads"].reverse()

        reordered = normalize_config(IllumioConfig.model_validate(native_config), management_controller)

        assert members(reordered, "/orgs/1/labels/3") == ["workload:w-api01", "workload:w-db01", "workload:w-web01"]


class TestIpLists:
    def test_any_ip_list(self, normalized: FwConfigNormalized) -> None:
        assert members(normalized, ACTIVE + "/ip_lists/1") == ["0.0.0.0/0", "::/0"]
        ipv4 = normalized.network_objects["0.0.0.0/0"]
        ipv6 = normalized.network_objects["::/0"]
        assert (ipv4.obj_typ, ipv4.obj_ip, ipv4.obj_ip_end) == (
            "network",
            IPNetwork("0.0.0.0/32"),
            IPNetwork("255.255.255.255/32"),
        )
        assert (ipv6.obj_typ, ipv6.obj_ip) == ("network", IPNetwork("::/128"))

    def test_excluded_addresses_are_no_members(self, normalized: FwConfigNormalized) -> None:
        assert members(normalized, ACTIVE + "/ip_lists/2") == [
            "10.0.0.0/16",
            "10.2.0.0-10.255.255.255",
            "172.16.0.5/32",
            "192.168.1.10-192.168.1.20",
            "fqdn:api.example.com",
        ]
        ip_list = normalized.network_objects[ACTIVE + "/ip_lists/2"]
        assert ip_list.obj_name == "IPL-Internal"
        assert ip_list.obj_comment == "corporate networks; excluding 10.1.0.0/16"

    def test_member_objects(self, normalized: FwConfigNormalized) -> None:
        ip_range = normalized.network_objects["192.168.1.10-192.168.1.20"]
        host = normalized.network_objects["172.16.0.5/32"]
        fqdn = normalized.network_objects["fqdn:api.example.com"]

        assert (ip_range.obj_typ, ip_range.obj_ip, ip_range.obj_ip_end) == (
            "ip_range",
            IPNetwork("192.168.1.10/32"),
            IPNetwork("192.168.1.20/32"),
        )
        assert (host.obj_typ, host.obj_name) == ("host", "172.16.0.5")
        assert (fqdn.obj_typ, fqdn.obj_name, fqdn.obj_ip, fqdn.obj_comment) == (
            "domain",
            "api.example.com",
            None,
            "partner api",
        )

    def test_ip_lists_share_members(self, normalized: FwConfigNormalized) -> None:
        assert members(normalized, ACTIVE + "/ip_lists/3") == ["172.16.0.5/32"]
        assert normalized.network_objects[ACTIVE + "/ip_lists/3"].obj_comment is None


class TestServices:
    @pytest.mark.parametrize(
        ("service", "expected_members"),
        [
            ("1", ["any"]),
            ("2", ["tcp/80"]),
            ("3", ["tcp/8000-8100", "udp/53", "tcp/80", "tcp"]),
            ("4", ["icmp", "icmpv6"]),
            ("5", ["icmp type 8 code 0", "icmp type 3"]),
            ("6", ["proto 47"]),
            ("7", ["tcp/445 (LanmanServer)", "process (svchost.exe)"]),
        ],
    )
    def test_services_are_groups_of_their_ports(
        self, service: str, expected_members: list[str], normalized: FwConfigNormalized
    ) -> None:
        group = normalized.service_objects[f"{ACTIVE}/services/{service}"]

        assert group.svc_typ == "group"
        assert service_members(normalized, f"{ACTIVE}/services/{service}") == expected_members
        assert group.svc_member_names == "|".join(expected_members)

    @pytest.mark.parametrize(
        ("uid", "ip_proto", "port", "port_end"),
        [
            ("any", -1, None, None),
            ("tcp/80", 6, 80, 80),
            ("tcp/8000-8100", 6, 8000, 8100),
            ("tcp", 6, 0, 65535),
            ("udp/53", 17, 53, 53),
            ("icmp type 8 code 0", 1, None, None),
            ("proto 47", 47, None, None),
            ("tcp/445 (LanmanServer)", 6, 445, 445),
            ("process (svchost.exe)", None, None, None),
        ],
    )
    def test_port_entries(
        self, uid: str, ip_proto: int | None, port: int | None, port_end: int | None, normalized: FwConfigNormalized
    ) -> None:
        service = normalized.service_objects[uid]

        assert (service.svc_typ, service.ip_proto, service.svc_port, service.svc_port_end) == (
            "simple",
            ip_proto,
            port,
            port_end,
        )

    def test_service_comments(self, normalized: FwConfigNormalized) -> None:
        assert normalized.service_objects[ACTIVE + "/services/3"].svc_comment == "application ports"
        assert normalized.service_objects[ACTIVE + "/services/8"].svc_comment == "process java"
        assert normalized.service_objects["tcp/445 (LanmanServer)"].svc_comment == "Windows service LanmanServer"
        assert normalized.service_objects["process (svchost.exe)"].svc_comment == "process svchost.exe"

    def test_service_without_ports_is_an_empty_group(self, management_controller: ManagementController) -> None:
        native_config = load_native_config()
        native_config["services"] = [{"href": ACTIVE + "/services/9", "name": "S-Empty"}]

        normalized = normalize_config(IllumioConfig.model_validate(native_config), management_controller)

        assert normalized.service_objects[ACTIVE + "/services/9"].svc_member_refs is None


class TestPendingChanges:
    def test_pending_changes_are_named(self) -> None:
        native_config = IllumioConfig.model_validate(load_native_config())

        assert describe_pending_changes(native_config) == [
            "ip_lists: IPL-Internal (/orgs/1/sec_policy/draft/ip_lists/2)",
            "rule_sets: RS-New (/orgs/1/sec_policy/draft/rule_sets/9)",
        ]

    def test_pending_changes_are_logged_as_warning(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize_config(IllumioConfig.model_validate(load_native_config()), management_controller)

        messages = [call.args[0] for call in warning.call_args_list if "not provisioned" in call.args[0]]
        assert len(messages) == 1
        assert "2 changes not provisioned yet" in messages[0]
        assert "active policy (version 4)" in messages[0]

    def test_many_pending_changes_are_cut_short(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        native_config = load_native_config()
        native_config["pending_changes"] = {"services": [{"href": f"/s/{index}"} for index in range(60)], "x": "y"}
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize_config(IllumioConfig.model_validate(native_config), management_controller)

        message = next(call.args[0] for call in warning.call_args_list if "not provisioned" in call.args[0])
        assert "61 changes" in message
        assert message.endswith("and 11 more")

    def test_no_warning_without_pending_changes(
        self, management_controller: ManagementController, mocker: MockerFixture
    ) -> None:
        native_config = load_native_config()
        native_config["pending_changes"] = {}
        warning = mocker.patch("fwo_log.FWOLogger.warning")

        normalize_config(IllumioConfig.model_validate(native_config), management_controller)

        assert not any("not provisioned" in call.args[0] for call in warning.call_args_list)
