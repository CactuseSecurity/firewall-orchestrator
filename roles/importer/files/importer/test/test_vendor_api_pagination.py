from __future__ import annotations

from typing import TYPE_CHECKING, Any, cast
from unittest.mock import patch

import pytest
from fw_modules.checkpointR8x import cp_getter
from fw_modules.checkpointR8x import fwcommon as cp_fwcommon
from fw_modules.fortiadom5ff import fmgr_getter
from fwo_exceptions import FwApiError, FwoImporterError

if TYPE_CHECKING:
    from model_controllers.management_controller import ManagementController

# the listings below return no packages, so the manager is never consulted
NO_MANAGER = cast("ManagementController", object())


class OffsetRecorder:
    """Returns the given pages in order and records the offset sent with each call."""

    def __init__(self, pages: list[dict[str, Any]]) -> None:
        self.pages = pages
        self.offsets: list[int] = []

    def __call__(self, _url: str, _command: str, payload: dict[str, Any], _sid: str | None) -> dict[str, Any]:
        self.offsets.append(payload["offset"])
        return self.pages[len(self.offsets) - 1]


class TestNextPageOffset:
    def test_returns_the_reported_end_of_the_page(self) -> None:
        assert cp_getter.next_page_offset("show-hosts", 0, 50, 120, 1) == 50

    @pytest.mark.parametrize("reported_to", [0, 50])
    def test_refuses_a_page_that_does_not_advance(self, reported_to: int) -> None:
        with pytest.raises(FwApiError, match="did not advance"):
            cp_getter.next_page_offset("show-hosts", 50, reported_to, 120, 2)

    def test_refuses_more_pages_than_the_limit(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(cp_getter.fwo_const, "MAX_PAGINATION_PAGES", 2)

        with pytest.raises(FwApiError, match="exceeded 2 pages"):
            cp_getter.next_page_offset("show-hosts", 50, 100, 120, 2)

    def test_accepts_the_last_page_at_the_limit(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(cp_getter.fwo_const, "MAX_PAGINATION_PAGES", 2)

        assert cp_getter.next_page_offset("show-hosts", 50, 120, 120, 2) == 120


class TestCheckPointListings:
    def test_policy_structure_requests_each_page_at_its_offset(self) -> None:
        recorder = OffsetRecorder(
            [
                {"packages": [], "total": 3, "to": 2},
                {"packages": [], "total": 3, "to": 3},
            ]
        )
        with patch.object(cp_getter, "cp_api_call", side_effect=recorder):
            cp_getter.get_policy_structure("https://mgm.invalid/", "sid", {"limit": 2}, NO_MANAGER)

        assert recorder.offsets == [0, 2]

    def test_policy_structure_stops_when_the_api_repeats_a_page(self) -> None:
        recorder = OffsetRecorder([{"packages": [], "total": 3, "to": 2}] * 3)
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=recorder),
            pytest.raises(FwApiError, match="show-packages"),
        ):
            cp_getter.get_policy_structure("https://mgm.invalid/", "sid", {"limit": 2}, NO_MANAGER)

        assert recorder.offsets == [0, 2]

    def test_global_assignments_request_each_page_at_its_offset(self) -> None:
        recorder = OffsetRecorder(
            [
                {"objects": [], "total": 4, "to": 2},
                {"objects": [], "total": 4, "to": 4},
            ]
        )
        with patch.object(cp_getter, "cp_api_call", side_effect=recorder):
            cp_getter.get_global_assignments("https://mgm.invalid/", "sid", {"limit": 2})

        assert recorder.offsets == [0, 2]

    def test_nat_rulebase_stops_when_the_api_does_not_advance(self) -> None:
        recorder = OffsetRecorder([{"total": 5, "to": 0}])
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=recorder),
            patch.object(cp_getter, "resolve_ref_list_from_object_dictionary"),
            pytest.raises(FwApiError, match="show-nat-rulebase"),
        ):
            cp_getter.get_nat_rules_from_api_as_dict("https://mgm.invalid/", "sid", {"limit": 2})

    def test_nat_rulebase_with_no_rules_reads_one_page(self) -> None:
        recorder = OffsetRecorder([{"total": 0}])
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=recorder),
            patch.object(cp_getter, "resolve_ref_list_from_object_dictionary"),
        ):
            nat_rules = cp_getter.get_nat_rules_from_api_as_dict("https://mgm.invalid/", "sid", {"limit": 2})

        assert recorder.offsets == [0]
        assert nat_rules == {"nat_rule_chunks": [{"total": 0}]}

    def test_access_rulebase_stops_when_the_api_does_not_advance(self) -> None:
        recorder = OffsetRecorder([{"name": "layer", "total": 5, "to": 2, "rulebase": []}] * 2)
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=recorder),
            patch.object(cp_getter, "resolve_ref_list_from_object_dictionary"),
            pytest.raises(FwApiError, match="show-access-rulebase"),
        ):
            cp_getter.get_rulebases_in_chunks("rb-uid", {"limit": 2}, "https://mgm.invalid/", "access", "sid", {})

        assert recorder.offsets == [0, 2]

    def test_objects_are_requested_page_by_page(self) -> None:
        recorder = OffsetRecorder(
            [
                {"objects": [], "total": 3, "to": 2},
                {"objects": [], "total": 3, "to": 3},
            ]
        )
        with patch.object(cp_getter, "cp_api_call", side_effect=recorder):
            object_table = cp_fwcommon.get_objects_per_type("hosts", {"limit": 2}, "sid", "https://mgm.invalid/")

        assert recorder.offsets == [0, 2]
        assert len(object_table["chunks"]) == 2

    def test_objects_stop_when_the_api_does_not_advance(self) -> None:
        recorder = OffsetRecorder([{"objects": [], "total": 3, "to": 0}])
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=recorder),
            pytest.raises(FwApiError, match="show-hosts"),
        ):
            cp_fwcommon.get_objects_per_type("hosts", {"limit": 2}, "sid", "https://mgm.invalid/")


class TestFortiManagerRangeListing:
    def test_reads_ranges_until_a_short_page(self) -> None:
        ranges: list[list[int]] = []

        def fake_call(_sid: str, _url: str, _path: str, payload: dict[str, Any], method: str) -> list[Any]:
            del method
            ranges.append(list(payload["params"][0]["range"]))
            return [{"name": "obj"}] * (2 if len(ranges) == 1 else 1)

        config_json: list[dict[str, Any]] = []
        with patch.object(fmgr_getter, "fortinet_api_call", side_effect=fake_call):
            fmgr_getter.update_config_with_fortinet_api_call(
                config_json, "sid", "https://fmg.invalid/", "/pm/config/adom/a/obj", "nw_obj", limit=2
            )

        assert ranges == [[0, 2], [2, 2]]
        assert len(config_json[0]["data"]) == 3

    def test_refuses_a_page_larger_than_the_requested_range(self) -> None:
        with (
            patch.object(fmgr_getter, "fortinet_api_call", return_value=[{"name": "obj"}] * 3),
            pytest.raises(FwoImporterError, match="range was ignored"),
        ):
            fmgr_getter.update_config_with_fortinet_api_call(
                [], "sid", "https://fmg.invalid/", "/obj", "nw_obj", limit=2
            )

    def test_stops_after_the_page_limit(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(fmgr_getter, "MAX_PAGINATION_PAGES", 3)

        with (
            patch.object(fmgr_getter, "fortinet_api_call", return_value=[{"name": "obj"}] * 2) as api_call,
            pytest.raises(FwoImporterError, match="exceeded 3 pages"),
        ):
            fmgr_getter.update_config_with_fortinet_api_call(
                [], "sid", "https://fmg.invalid/", "/obj", "nw_obj", limit=2
            )

        assert api_call.call_count == 3

    @pytest.mark.parametrize("limit", [0, -1])
    def test_refuses_an_empty_page_size(self, limit: int) -> None:
        with (
            patch.object(fmgr_getter, "fortinet_api_call") as api_call,
            pytest.raises(FwoImporterError, match="invalid page size"),
        ):
            fmgr_getter.update_config_with_fortinet_api_call(
                [], "sid", "https://fmg.invalid/", "/obj", "nw_obj", limit=limit
            )

        api_call.assert_not_called()


class TestSetPageInPayload:
    def test_builds_params_for_an_empty_payload(self) -> None:
        payload = fmgr_getter.set_page_in_payload({}, [0, 50], [])

        assert payload == {"params": [{"range": [0, 50]}]}

    def test_updates_the_range_and_keeps_the_other_params(self) -> None:
        payload: dict[str, Any] = {"params": [{"filter": ["name", "==", "x"], "range": [0, 50]}]}

        result = fmgr_getter.set_page_in_payload(payload, [50, 50], [])

        assert result is payload
        assert result["params"][0] == {"filter": ["name", "==", "x"], "range": [50, 50]}

    def test_adds_the_options(self) -> None:
        payload = fmgr_getter.set_page_in_payload({}, [0, 50], ["scope member"])

        assert payload["params"][0] == {"range": [0, 50], "option": ["scope member"]}

    def test_leaves_a_payload_without_params_unchanged(self) -> None:
        payload = fmgr_getter.set_page_in_payload({"data": {"x": 1}}, [0, 50], [])

        assert payload == {"data": {"x": 1}}
