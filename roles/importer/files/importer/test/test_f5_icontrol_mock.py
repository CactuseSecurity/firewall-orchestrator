from __future__ import annotations

import json
import socket
import threading
from typing import TYPE_CHECKING, Any

import pytest
import requests
from fw_modules.f5bigip15ff import f5_getter
from fw_modules.f5bigip15ff.f5_getter import F5RestClient
from fw_modules.f5bigip15ff.fwcommon import F5BigIp15ffCommon
from fwo_exceptions import FwLoginFailedError, FwoGenericConfigError, FwoImporterError
from test.mock_servers.f5_icontrol_mock import (
    DEFAULT_PORT,
    MOCK,
    SAMPLE_DATA_DIR,
    TOKEN_HEADER,
    IControlState,
    main,
    read_collections,
    start_mock_server,
)
from test.mock_servers.https_mock import MockServerConfig, MockServerHandle, parse_mock_args
from utils.secret_redaction import SecretRegistry

if TYPE_CHECKING:
    from collections.abc import Iterator
    from pathlib import Path

    from model_controllers.import_state_controller import ImportStateController
    from models.generic_config import GenericConfigItem
    from pytest_mock import MockerFixture

USER = "mockadmin"
PASSWORD = "mock-secret"  # noqa: S105 - test credential of the mock
MOCK_HOST = "127.0.0.1"
ENCRYPTED_PREFIX = "$M$"


@pytest.fixture
def mock_server(tmp_path: Path) -> Iterator[MockServerHandle[IControlState]]:
    handle = start_mock_server(MockServerConfig(password=PASSWORD, user=USER, port=0, certificate_dir=tmp_path))
    yield handle
    handle.stop()


@pytest.fixture
def mock_import_state(
    mock_server: MockServerHandle[IControlState], import_state_controller: ImportStateController
) -> ImportStateController:
    mgm_details = import_state_controller.state.mgm_details
    mgm_details.hostname = MOCK_HOST
    mgm_details.port = mock_server.port
    mgm_details.import_user = USER
    mgm_details.secret = PASSWORD
    import_state_controller.state.verify_certs = str(mock_server.certificate_file)
    return import_state_controller


def _client(handle: MockServerHandle[IControlState]) -> F5RestClient:
    return F5RestClient(handle.base_url, str(handle.certificate_file), SecretRegistry())


def _by_uid(items: list[GenericConfigItem]) -> dict[str, GenericConfigItem]:
    return {item.uid: item for item in items}


class TestAgainstTheModule:
    def test_module_reads_all_items_and_logs_out(
        self, mock_server: MockServerHandle[IControlState], mock_import_state: ImportStateController
    ) -> None:
        items = _by_uid(F5BigIp15ffCommon().get_config_items(mock_import_state))

        assert {uid: item.owner for uid, item in items.items()} == {
            "virtual:/Common/intranet": "999",
            "virtual:/Common/legacy_ftp": None,
            "virtual:/Common/outbound": None,
            "virtual:/Common/payroll.app/payroll_http": "234",
            "virtual:/Common/web_shop_https": "123",
            "virtual:/partner/partner_api": "234",
            "self-ip:/Common/external_self": None,
            "self-ip:/Common/ha_self": None,
            "self-ip:/Common/internal_self": "123",
            "route:/Common/blocked": None,
            "route:/Common/default": None,
            "route:/Common/to_partner": None,
            "snat:/Common/mail_out": "123",
            "snat:/Common/servers_out": None,
            "nat:/Common/backup_server": "234",
        }
        assert items["virtual:/Common/legacy_ftp"].enabled is False
        assert items["virtual:/partner/partner_api"].match == "[2001:db8::10%2]:8443 tcp"
        assert items["virtual:/partner/partner_api"].attributes["members"] == ["api.partner.example:443"]
        shop = items["virtual:/Common/web_shop_https"]
        assert (shop.match, shop.action) == ("10.1.2.3:443 tcp", "pool /Common/web_shop_pool")
        assert [group["name"] for group in shop.raw["datagroups"]] == ["blocked_networks"]
        assert [pool["name"] for pool in shop.raw["further_pools"]] == ["static_content_pool"]
        payroll = items["virtual:/Common/payroll.app/payroll_http"]
        assert [pool["name"] for pool in payroll.raw["further_pools"]] == ["payroll_pool"]
        assert mock_server.server.state.sessions == set()

    def test_second_read_of_an_unchanged_configuration_is_equal(self, mock_import_state: ImportStateController) -> None:
        first, second = (F5BigIp15ffCommon().get_config_items(mock_import_state) for _ in range(2))

        assert [item.model_dump() for item in first] == [item.model_dump() for item in second]

    def test_no_secret_and_no_volatile_value_is_left(self, mock_import_state: ImportStateController) -> None:
        text = json.dumps([item.to_config_line() for item in F5BigIp15ffCommon().get_config_items(mock_import_state)])

        assert ENCRYPTED_PREFIX not in text
        assert not [secret for secret in ("bW9jazptb2Nr", "mock-key-value", "mock-token-value") if secret in text]
        assert not [key for key in ("generation", "selfLink", "Reference", "lastModifiedTime") if f'{key}"' in text]

    def test_profile_types_missing_in_the_references_are_read_from_the_device(
        self, mock_server: MockServerHandle[IControlState], mock_import_state: ImportStateController
    ) -> None:
        expected = F5BigIp15ffCommon().get_config_items(mock_import_state)
        for virtual in mock_server.server.state.collections["ltm/virtual"]:
            for profile in virtual["profilesReference"]["items"]:
                del profile["nameReference"]

        items = F5BigIp15ffCommon().get_config_items(mock_import_state)

        assert [item.raw["profiles"] for item in items if "profiles" in item.raw] == [
            item.raw["profiles"] for item in expected if "profiles" in item.raw
        ]

    def test_reading_in_small_pages_gives_the_same_objects(
        self, mock_server: MockServerHandle[IControlState], mocker: MockerFixture
    ) -> None:
        client = _client(mock_server)
        client.login(USER, PASSWORD)
        paths = [entry["fullPath"] for entry in client.get_collection("ltm/virtual")]
        mocker.patch.object(f5_getter, "PAGE_SIZE", 2)

        assert [entry["fullPath"] for entry in client.get_collection("ltm/virtual")] == paths
        client.logout()

    def test_wrong_password_is_rejected(self, mock_server: MockServerHandle[IControlState]) -> None:
        with pytest.raises(FwLoginFailedError, match="401"):
            _client(mock_server).login(USER, "wrong")

    def test_error_answers_do_not_show_the_password(
        self, mock_import_state: ImportStateController, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(f5_getter, "answer_text", return_value=f"bad password {PASSWORD}")
        mock_import_state.state.mgm_details.import_user = "unknown"

        with pytest.raises(FwLoginFailedError) as error:
            F5BigIp15ffCommon().get_config_items(mock_import_state)

        assert PASSWORD not in str(error.value)

    def test_unknown_collection(self, mock_server: MockServerHandle[IControlState]) -> None:
        client = _client(mock_server)
        client.login(USER, PASSWORD)

        assert client.get_collection("ltm/unknown", optional=True) == []
        with pytest.raises(FwoGenericConfigError, match="does not know"):
            client.get_collection("ltm/unknown")
        client.logout()


class TestMockAnswers:
    def _get(self, handle: MockServerHandle[IControlState], path: str, **arguments: Any) -> requests.Response:
        return requests.get(handle.base_url + path, verify=str(handle.certificate_file), timeout=10, **arguments)

    def test_calls_need_a_token(self, mock_server: MockServerHandle[IControlState]) -> None:
        assert self._get(mock_server, "/mgmt/tm/ltm/pool").status_code == 401

    def test_unknown_paths(self, mock_server: MockServerHandle[IControlState]) -> None:
        headers = {TOKEN_HEADER: mock_server.server.state.open_session()}

        assert self._get(mock_server, "/other").status_code == 404
        assert self._get(mock_server, "/mgmt/shared/x", headers=headers).status_code == 404

    def test_subcollections_are_only_links_without_expansion(
        self, mock_server: MockServerHandle[IControlState]
    ) -> None:
        headers = {TOKEN_HEADER: mock_server.server.state.open_session()}

        plain, expanded = (
            self._get(mock_server, "/mgmt/tm/ltm/pool", headers=headers, params=params).json()["items"][0]
            for params in ({}, {"expandSubcollections": "true"})
        )

        assert plain["membersReference"]["isSubcollection"] is True
        assert "items" not in plain["membersReference"]
        assert len(expanded["membersReference"]["items"]) == 2

    def test_login_without_json_is_rejected(self, mock_server: MockServerHandle[IControlState]) -> None:
        url = mock_server.base_url + "/mgmt/shared/authn/login"

        answer = requests.post(url, data="no json", verify=str(mock_server.certificate_file), timeout=10)

        assert answer.status_code == 401


class TestMockData:
    def test_sample_data_holds_the_unwanted_objects_the_importer_must_leave_out(self) -> None:
        collections = read_collections(SAMPLE_DATA_DIR)

        assert [policy["status"] for policy in collections["ltm/policy"]] == ["published", "draft"]
        assert "unused_pool" in [pool["name"] for pool in collections["ltm/pool"]]

    @pytest.mark.parametrize("content", ["no json", "{}", '["x"]', '[{"partition": "Common"}]'])
    def test_invalid_files_are_rejected(self, tmp_path: Path, content: str) -> None:
        (tmp_path / "broken.json").write_text(content, encoding="utf-8")

        with pytest.raises(FwoImporterError, match=r"broken\.json"):
            read_collections(tmp_path)


def test_command_line_defaults(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("F5_MOCK_PASSWORD", PASSWORD)

    config = parse_mock_args(MOCK, [])

    assert (config.port, config.password, config.data_dir) == (DEFAULT_PORT, PASSWORD, SAMPLE_DATA_DIR)


def test_main_serves_until_stopped() -> None:
    with socket.socket() as probe:
        probe.bind((MOCK_HOST, 0))
        port = probe.getsockname()[1]
    stop_event = threading.Event()
    stop_event.set()

    assert main(["--port", str(port), "--password", PASSWORD], stop_event) == 0
