from __future__ import annotations

from datetime import datetime, timedelta, timezone
from types import SimpleNamespace
from typing import TYPE_CHECKING, Any, cast
from unittest.mock import MagicMock, patch

import pytest
from fw_modules.checkpointR8x import cp_change_detection, cp_getter, fwcommon
from fwo_exceptions import FwoImporterError

if TYPE_CHECKING:
    from fwo_api_call import FwoApiCall
    from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
    from model_controllers.import_state_controller import ImportStateController
    from model_controllers.management_controller import ManagementController

NOW = datetime(2026, 12, 18, 12, 0, 0, tzinfo=timezone.utc)
LAST_IMPORT_START = "2026-12-18T10:00:00.12345+00:00"
LAST_IMPORT_START_INSTANT = datetime(2026, 12, 18, 10, 0, 0, 123450, tzinfo=timezone.utc)


def manager_mock(
    mgm_id: int, is_super_manager: bool = False, domain_uid: str = "", import_disabled: bool = False
) -> ManagementController:
    mock = SimpleNamespace(
        mgm_id=mgm_id,
        name=f"mgm-{mgm_id}",
        is_super_manager=is_super_manager,
        import_disabled=import_disabled,
        domain_uid=domain_uid,
        domain_name=domain_uid,
        hostname="mds.invalid",
        port=443,
        get_domain_string=lambda: domain_uid,
        build_fw_api_string=lambda: "https://mds.invalid:443/web_api/",
    )
    return cast("ManagementController", mock)


def device(mgm_id: int, do_not_import: bool, active_links: int) -> dict[str, Any]:
    return {
        "dev_id": mgm_id * 10,
        "dev_name": f"gw-{mgm_id}",
        "mgm_id": mgm_id,
        "do_not_import": do_not_import,
        "active_rulebase_links": {"aggregate": {"count": active_links}},
    }


class ApiStub:
    """Answers the two change detection queries; the import with id 7 started at LAST_IMPORT_START."""

    def __init__(
        self,
        mgm_ids: list[int],
        devices: list[dict[str, Any]] | None = None,
        successful_imports: list[dict[str, Any]] | None = None,
    ) -> None:
        self.latest_configs = [{"mgm_id": mgm_id, "import_id": 7} for mgm_id in mgm_ids]
        self.devices = devices if devices is not None else [device(mgm_id, False, 3) for mgm_id in mgm_ids]
        self.successful_imports = (
            successful_imports
            if successful_imports is not None
            else [{"control_id": 7, "start_time": LAST_IMPORT_START}]
        )
        self.variables: list[dict[str, Any]] = []

    def call(self, query: str, query_variables: dict[str, Any]) -> dict[str, Any]:
        self.variables.append(query_variables)
        if "getChangeDetectionState" in query:
            return {"data": {"latest_config": self.latest_configs, "device": self.devices}}
        if "getSuccessfulImportStartTimes" in query:
            return {"data": {"import_control": self.successful_imports}}
        raise AssertionError(f"unexpected query {query}")

    def as_api_call(self) -> FwoApiCall:
        return cast("FwoApiCall", self)


class FirewallStub:
    """Records the domains of the change checks and reports the given result per domain."""

    def __init__(self, results: dict[str, int] | None = None) -> None:
        self.results = results or {}
        self.checks: list[tuple[str, datetime]] = []

    def login(self, login_details: Any) -> str:
        return f"sid-{login_details.domain_uid}"

    def get_changes(self, sid: str, _host: str, _port: str, from_time: datetime) -> int:
        domain = sid.removeprefix("sid-")
        self.checks.append((domain, from_time))
        return self.results.get(domain, 0)


def run_change_detection(
    managers: list[ManagementController], api: ApiStub, firewall: FirewallStub, now: datetime = NOW
) -> bool:
    with (
        patch.object(cp_getter, "login", side_effect=firewall.login),
        patch.object(cp_getter, "logout"),
        patch.object(cp_getter, "get_changes", side_effect=firewall.get_changes),
    ):
        return cp_change_detection.has_changes_since_last_import(managers, api.as_api_call(), now=now)


def mds_managers() -> list[ManagementController]:
    return [manager_mock(1, is_super_manager=True), manager_mock(2, domain_uid="domain-a")]


class TestHasChangesSinceLastImport:
    def test_no_changes_anywhere_skips_the_import(self) -> None:
        firewall = FirewallStub()

        assert run_change_detection(mds_managers(), ApiStub([1, 2]), firewall) is False

        expected_from = LAST_IMPORT_START_INSTANT - cp_change_detection.CLOCK_SKEW_MARGIN
        assert firewall.checks == [("", expected_from), ("Global", expected_from), ("domain-a", expected_from)]

    @pytest.mark.parametrize("changed_domain", ["", "Global", "domain-a"])
    def test_a_change_in_any_domain_leads_to_an_import(self, changed_domain: str) -> None:
        firewall = FirewallStub({changed_domain: 1})

        assert run_change_detection(mds_managers(), ApiStub([1, 2]), firewall) is True

    def test_undetermined_change_check_leads_to_an_import(self) -> None:
        assert run_change_detection(mds_managers(), ApiStub([1, 2]), FirewallStub({"domain-a": -1})) is True

    def test_management_without_latest_config_is_imported_without_change_check(self) -> None:
        api = ApiStub([1])  # domain 2 was never imported, e.g. newly discovered or never imported while paused
        firewall = FirewallStub()

        assert run_change_detection(mds_managers(), api, firewall) is True
        assert firewall.checks == []

    def test_last_import_that_did_not_complete_successfully_leads_to_an_import(self) -> None:
        api = ApiStub([1, 2], successful_imports=[])
        firewall = FirewallStub()

        assert run_change_detection(mds_managers(), api, firewall) is True
        assert firewall.checks == []

    @pytest.mark.parametrize(
        ("do_not_import", "active_links"),
        [(False, 0), (True, 2)],
        ids=["enabled gateway without links", "disabled gateway with links"],
    )
    def test_gateway_changed_in_fwo_leads_to_an_import(self, do_not_import: bool, active_links: int) -> None:
        api = ApiStub([1, 2], devices=[device(2, do_not_import, active_links)])
        firewall = FirewallStub()

        assert run_change_detection(mds_managers(), api, firewall) is True
        assert firewall.checks == []

    def test_changed_gateway_of_a_stand_alone_management_skips_the_import_state_query(self) -> None:
        api = ApiStub([5], devices=[device(5, False, 0)])
        firewall = FirewallStub()

        assert run_change_detection([manager_mock(5)], api, firewall) is True
        assert api.variables == [{"mgmIds": [5]}]
        assert firewall.checks == []

    def test_disabled_gateway_without_links_needs_no_import(self) -> None:
        api = ApiStub([1, 2], devices=[device(2, False, 1), device(2, True, 0)])

        assert run_change_detection(mds_managers(), api, FirewallStub()) is False

    def test_last_import_older_than_the_full_import_interval_leads_to_an_import(self) -> None:
        late = LAST_IMPORT_START_INSTANT + cp_change_detection.FULL_IMPORT_INTERVAL + timedelta(seconds=1)
        firewall = FirewallStub()

        assert run_change_detection(mds_managers(), ApiStub([1, 2]), firewall, now=late) is True
        assert firewall.checks == []

    @pytest.mark.parametrize("result", [{"errors": [{"message": "denied"}]}, {}])
    def test_unreadable_import_state_leads_to_an_import(self, result: dict[str, Any]) -> None:
        api_call = MagicMock()
        api_call.call.return_value = result
        firewall = FirewallStub()

        with patch.object(cp_getter, "login", side_effect=firewall.login):
            assert cp_change_detection.has_changes_since_last_import(mds_managers(), api_call, now=NOW) is True
        assert firewall.checks == []

    def test_failing_api_call_leads_to_an_import(self) -> None:
        api_call = MagicMock()
        api_call.call.side_effect = ConnectionError("down")

        assert cp_change_detection.has_changes_since_last_import(mds_managers(), api_call, now=NOW) is True

    def test_stand_alone_management_is_checked_in_its_own_domain_only(self) -> None:
        firewall = FirewallStub()
        api = ApiStub([5])

        assert run_change_detection([manager_mock(5)], api, firewall) is False
        assert [domain for domain, _ in firewall.checks] == [""]
        assert api.variables == [{"mgmIds": [5]}, {"importIds": [7]}]


class TestHasConfigChanged:
    @staticmethod
    def import_state(managers: list[ManagementController]) -> ImportStateController:
        state = SimpleNamespace(mgm_details=managers[0])
        return cast("ImportStateController", SimpleNamespace(state=state, api_call=MagicMock()))

    @staticmethod
    def config(is_empty: bool) -> FwConfigManagerListController:
        return cast("FwConfigManagerListController", SimpleNamespace(has_empty_config=lambda: is_empty))

    def test_config_read_from_file_is_always_imported(self) -> None:
        with patch.object(cp_change_detection, "has_changes_since_last_import") as detection:
            changed = fwcommon.CheckpointR8xCommon().has_config_changed(
                self.config(is_empty=False), self.import_state(mds_managers())
            )

        assert changed is True
        detection.assert_not_called()

    def test_forced_import_is_always_imported(self) -> None:
        with patch.object(cp_change_detection, "has_changes_since_last_import") as detection:
            changed = fwcommon.CheckpointR8xCommon().has_config_changed(
                self.config(is_empty=True), self.import_state(mds_managers()), force=True
            )

        assert changed is True
        detection.assert_not_called()

    @pytest.mark.parametrize("detected", [True, False])
    def test_api_import_checks_the_managements_whose_import_is_enabled(self, detected: bool) -> None:
        managers = [*mds_managers(), manager_mock(3, domain_uid="paused", import_disabled=True)]
        import_state = self.import_state(managers)
        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=managers),
            patch.object(cp_change_detection, "has_changes_since_last_import", return_value=detected) as detection,
        ):
            changed = fwcommon.CheckpointR8xCommon().has_config_changed(self.config(is_empty=True), import_state)

        assert changed is detected
        assert [manager.mgm_id for manager in detection.call_args.args[0]] == [1, 2]
        assert detection.call_args.args[1] is import_state.api_call


class TestParseDbInstant:
    @pytest.mark.parametrize(
        ("value", "expected"),
        [
            ("2026-12-18T10:00:00.12345+00:00", datetime(2026, 12, 18, 10, 0, 0, 123450, tzinfo=timezone.utc)),
            ("2026-12-18T10:00:00.1234567+00:00", datetime(2026, 12, 18, 10, 0, 0, 123456, tzinfo=timezone.utc)),
            ("2026-12-18T10:00:00Z", datetime(2026, 12, 18, 10, 0, 0, tzinfo=timezone.utc)),
            ("2026-12-18T11:00:00+01:00", datetime(2026, 12, 18, 10, 0, 0, tzinfo=timezone.utc)),
            ("2026-12-18T10:00:00", datetime(2026, 12, 18, 10, 0, 0, tzinfo=timezone.utc)),
        ],
    )
    def test_parses_api_timestamps(self, value: str, expected: datetime) -> None:
        assert cp_change_detection.parse_db_instant(value) == expected

    @pytest.mark.parametrize("value", ["yesterday", "2026-13-45T10:00:00+00:00"])
    def test_rejects_unexpected_formats(self, value: str) -> None:
        with pytest.raises(FwoImporterError):
            cp_change_detection.parse_db_instant(value)
