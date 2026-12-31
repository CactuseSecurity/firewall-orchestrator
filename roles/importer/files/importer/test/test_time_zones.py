from datetime import datetime
from unittest.mock import MagicMock

import pytest
from fw_modules.checkpointR8x.cp_network import convert_timestamp
from fw_modules.fortiadom5ff.fwcommon import to_time_object
from fwo_exceptions import ImportInterruptionError
from model_controllers.management_controller import ManagementController
from models.time_object import vendor_instant


@pytest.mark.parametrize(
    ("local", "expected"),
    [
        ("2026-03-29T02:30:00", "2026-03-29T01:00:00+00:00"),
        ("2026-10-25T02:30:00", "2026-10-25T00:30:00+00:00"),
        ("2026-07-14T12:00:00", "2026-07-14T10:00:00+00:00"),
    ],
)
def test_vendor_clock(local: str, expected: str) -> None:
    assert convert_timestamp(local, "Europe/Berlin") == expected
    schedule = {"name": "local", "start": datetime.fromisoformat(local).strftime("%H:%M %Y/%m/%d")}
    assert to_time_object(schedule, "Europe/Berlin").start_time == expected


def test_vendor_offset_wins_and_unknown_zone_fails() -> None:
    assert convert_timestamp("2026-07-14T12:00:00Z", "Europe/Berlin") == "2026-07-14T12:00:00+00:00"
    with pytest.raises(ImportInterruptionError):
        vendor_instant(datetime.fromisoformat("2026-01-01"), "Unknown/Zone")


@pytest.mark.parametrize("override", [None, "America/New_York"])
def test_management_zone_inherits_installation(override: str | None, monkeypatch: pytest.MonkeyPatch) -> None:
    api = MagicMock()

    def fake_graphql_code(_file_list: list[str]) -> str:
        return "query"

    monkeypatch.setattr("fwo_api.FwoApi.get_graphql_code", fake_graphql_code)
    api.call.return_value = {
        "data": {
            "config": [{"config_value": "Europe/Berlin"}],
            "device_specific_config_node": [
                {"node_type": "management", "values": [{"config_key": "managementTimeZone", "config_value": override}]}
            ],
        }
    }
    settings = ManagementController.get_importer_settings(api, 1, 2)
    assert settings["managementTimeZone"] == (override or "Europe/Berlin")
