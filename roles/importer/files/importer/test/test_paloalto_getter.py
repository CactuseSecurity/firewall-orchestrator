import json
from typing import Any
from unittest.mock import MagicMock

import pytest
import requests
from fw_modules.paloaltomanagement2023ff import palo_const, palo_getter
from fw_modules.paloaltomanagement2023ff.palo_getter import PaloRestClient
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError, FwoImporterError
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from models.management import Management
from pytest_mock import MockerFixture

BASE_URL = "https://pa.example.com:443"
API_KEY = "LUFRPT-secret-key"


class FakeResponse:
    def __init__(self, status_code: int = 200, body: Any = None, content: bytes | None = None) -> None:
        self.status_code = status_code
        self._body = body
        self.content = content if content is not None else json.dumps(body).encode()
        self.text = self.content.decode()
        self.headers: dict[str, str] = {}

    def json(self) -> Any:
        if self._body is None:
            raise requests.exceptions.JSONDecodeError("no json", "", 0)
        return self._body


def rest_answer(entries: list[dict[str, Any]] | None, total: int | None = None) -> dict[str, Any]:
    result: dict[str, Any] = {"@total-count": str(total if total is not None else len(entries or [])), "@count": "0"}
    if entries is not None:
        result["entry"] = entries
    return {"@status": "success", "@code": "19", "result": result}


def test_generate_api_key_posts_credentials_in_body_without_redirects() -> None:
    session = MagicMock()
    session.post.return_value = FakeResponse(
        content=b"<response status='success'><result><key>" + API_KEY.encode() + b"</key></result></response>"
    )

    assert palo_getter.generate_api_key(session, BASE_URL, "admin", "pw") == API_KEY

    _, kwargs = session.post.call_args
    assert kwargs["data"] == {"type": "keygen", "user": "admin", "password": "pw"}
    assert kwargs["allow_redirects"] is False
    assert "pw" not in session.post.call_args.args[0]


@pytest.mark.parametrize(
    "response",
    [
        FakeResponse(content=b"<response status='error'><result><msg>Invalid Credential</msg></result></response>"),
        FakeResponse(status_code=403, content=b"forbidden"),
        FakeResponse(content=b"not xml"),
        FakeResponse(content=b"<response status='success'><result></result></response>"),
        FakeResponse(content=b"<r status='success'>" + b"x" * (1024 * 1024 + 1) + b"</r>"),
    ],
)
def test_generate_api_key_failures(response: FakeResponse) -> None:
    session = MagicMock()
    session.post.return_value = response

    with pytest.raises(FwLoginFailedError) as error:
        palo_getter.generate_api_key(session, BASE_URL, "admin", "pw")
    assert "pw" not in str(error.value)


def test_generate_api_key_connection_error_hides_details() -> None:
    session = MagicMock()
    session.post.side_effect = requests.exceptions.ConnectionError("https://pa?password=pw")

    with pytest.raises(FwLoginFailedError) as error:
        palo_getter.generate_api_key(session, BASE_URL, "admin", "pw")
    assert "pw" not in str(error.value)
    assert "ConnectionError" in str(error.value)


@pytest.mark.parametrize(("sw_version", "expected"), [("10.2.4-h3", "v10.2"), ("11.1.0", "v11.1"), ("9.1.0", "v9.1")])
def test_parse_rest_api_version(sw_version: str, expected: str) -> None:
    assert palo_getter.parse_rest_api_version(sw_version) == expected


@pytest.mark.parametrize("sw_version", ["8.1.9", "9.0.16", "", "abc"])
def test_parse_rest_api_version_rejects_old_or_unknown(sw_version: str) -> None:
    with pytest.raises(FwApiCallFailedError):
        palo_getter.parse_rest_api_version(sw_version)


def test_get_rest_api_version() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(
        content=b"<response status='success'><result><sw-version>10.1.9</sw-version></result></response>"
    )

    assert palo_getter.get_rest_api_version(session, BASE_URL) == "v10.1"
    assert session.get.call_args.kwargs["allow_redirects"] is False


def test_rest_client_uses_the_path_of_the_oldest_supported_version() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(body=rest_answer([]))
    rest_api_version = palo_getter.parse_rest_api_version("9.1.0")

    PaloRestClient(session, BASE_URL, rest_api_version).get_entries("Policies/SecurityRules", {"location": "vsys"})

    assert session.get.call_args.args[0] == f"{BASE_URL}/restapi/v9.1/Policies/SecurityRules"


def test_pan_os_9_0_is_rejected_with_the_required_version() -> None:
    with pytest.raises(FwApiCallFailedError, match=r"version 9\.1 or newer is required"):
        palo_getter.parse_rest_api_version("9.0.16")


def test_get_rest_api_version_connection_error() -> None:
    session = MagicMock()
    session.get.side_effect = requests.exceptions.Timeout()

    with pytest.raises(FwApiCallFailedError, match="Timeout"):
        palo_getter.get_rest_api_version(session, BASE_URL)


def test_build_location_params() -> None:
    assert palo_getter.build_location_params("shared", "shared") == {"location": "shared"}
    assert palo_getter.build_location_params("vsys", "vsys2") == {"location": "vsys", "vsys": "vsys2"}
    assert palo_getter.build_location_params("device-group", "DG") == {
        "location": "device-group",
        "device-group": "DG",
    }


def test_rest_client_reads_entries() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(body=rest_answer([{"@name": "a"}, {"@name": "b"}]))
    client = PaloRestClient(session, BASE_URL, "v10.2")

    entries = client.get_entries("Objects/Addresses", {"location": "shared"})

    assert entries == [{"@name": "a"}, {"@name": "b"}]
    assert session.get.call_args.args[0] == f"{BASE_URL}/restapi/v10.2/Objects/Addresses"
    assert session.get.call_args.kwargs["allow_redirects"] is False


def test_rest_client_reads_single_entry_and_empty_results() -> None:
    session = MagicMock()
    client = PaloRestClient(session, BASE_URL, "v10.2")

    session.get.return_value = FakeResponse(body=rest_answer(None))
    assert client.get_entries("Objects/Addresses", {}) == []
    session.get.return_value = FakeResponse(body={"@status": "success", "result": {"entry": {"@name": "x"}}})
    assert client.get_entries("Objects/Addresses", {}) == [{"@name": "x"}]
    session.get.return_value = FakeResponse(body={"@status": "success"})
    assert client.get_entries("Objects/Addresses", {}) == []


@pytest.mark.parametrize(
    "response",
    [
        FakeResponse(status_code=400, body={"@status": "error", "@code": "3", "message": "Invalid vsys"}),
        FakeResponse(body={"@status": "error", "@code": "7"}),
        FakeResponse(body=rest_answer([{"@name": "a"}], total=5)),
        FakeResponse(body=["not", "an", "object"]),
        FakeResponse(status_code=502, body=None, content=b"bad gateway"),
    ],
)
def test_rest_client_failures(response: FakeResponse) -> None:
    session = MagicMock()
    session.get.return_value = response

    with pytest.raises(FwApiCallFailedError):
        PaloRestClient(session, BASE_URL, "v10.2").get_entries("Objects/Addresses", {})


def test_rest_client_connection_error() -> None:
    session = MagicMock()
    session.get.side_effect = requests.exceptions.ConnectionError()

    with pytest.raises(FwApiCallFailedError, match="ConnectionError"):
        PaloRestClient(session, BASE_URL, "v10.2").get_entries("Objects/Addresses", {})


def test_parse_entries_rejects_unexpected_entries() -> None:
    with pytest.raises(FwApiCallFailedError, match="unexpected"):
        palo_getter.parse_entries(palo_getter.PaloSecurityRule, [{"@name": "r", "action": "teleport"}], "rules")


class FakePaloClient:
    """Answers REST calls from a dict (resource, location, scope name) -> entries."""

    def __init__(self, entries: dict[tuple[str, str, str], list[dict[str, Any]]]) -> None:
        self.entries = entries
        self.calls: list[tuple[str, dict[str, str]]] = []

    def get_entries(self, resource: str, params: dict[str, str]) -> list[dict[str, Any]]:
        self.calls.append((resource, params))
        location = params["location"]
        return self.entries.get((resource, location, params.get(location, "shared")), [])


def make_management(
    is_super_manager: bool, devices: list[dict[str, Any]], subs: list[Management]
) -> ManagementController:
    return ManagementController(
        mgm_id=1,
        uid="mgm",
        devices=devices,
        device_info=DeviceInfo(
            name="pa",
            type_name=palo_const.PALO_SUPER_MANAGEMENT_TYPE
            if is_super_manager
            else palo_const.PALO_SUB_MANAGEMENT_TYPE,
        ),
        connection_info=ConnectionInfo(hostname="pa.example.com", port=443),
        importer_hostname="",
        credential_info=CredentialInfo(import_user="admin", secret="pw"),  # noqa: S106 - test value
        manager_info=ManagerInfo(is_super_manager=is_super_manager, sub_managers=subs),
        domain_info=DomainInfo(),
    )


def test_fetch_firewall_config_reads_shared_and_vsys_of_devices() -> None:
    client = FakePaloClient(
        {
            ("Objects/Addresses", "shared", "shared"): [{"@name": "s1", "ip-netmask": "10.0.0.1"}],
            ("Objects/Addresses", "vsys", "vsys2"): [{"@name": "v1", "ip-netmask": "10.0.0.2"}],
            ("Network/Zones", "vsys", "vsys2"): [{"@name": "trust"}],
            ("Policies/SecurityRules", "vsys", "vsys2"): [{"@name": "r1", "@uuid": "u1", "action": "allow"}],
        }
    )
    devices = [
        {"name": "fw-a", "local_rulebase_name": "vsys2"},
        {"name": "fw-b", "local_rulebase_name": "vsys2"},
        {"name": "fw-c", "local_rulebase_name": "vsys3", "importDisabled": True},
    ]

    native_config = palo_getter.fetch_firewall_config(
        client,  # type: ignore[arg-type]
        make_management(False, devices, []),
        force_import=False,
    )

    assert not native_config.is_panorama
    assert [address.name for address in native_config.shared.addresses] == ["s1"]
    assert [scope.name for scope in native_config.scopes] == ["vsys2"]
    assert native_config.scopes[0].zones[0].name == "trust"
    assert native_config.scopes[0].rulebases["security"][0].uuid == "u1"
    assert ("Network/Zones", {"location": "shared"}) not in client.calls


def test_fetch_panorama_config_reads_shared_and_device_groups() -> None:
    client = FakePaloClient(
        {
            ("Policies/SecurityPreRules", "shared", "shared"): [{"@name": "pre", "@uuid": "p1", "action": "allow"}],
            ("Policies/SecurityPostRules", "device-group", "DG1"): [{"@name": "post", "@uuid": "p2", "action": "deny"}],
        }
    )
    sub_manager = make_management(False, [], [])
    sub_manager.domain_name = "DG1"
    disabled_sub = make_management(False, [], [])
    disabled_sub.domain_name = "DG2"
    disabled_sub.import_disabled = True

    native_config = palo_getter.fetch_panorama_config(
        client,  # type: ignore[arg-type]
        make_management(True, [], [sub_manager, disabled_sub]),
        force_import=False,
    )

    assert native_config.is_panorama
    assert native_config.shared.rulebases["pre"][0].uuid == "p1"
    assert [scope.name for scope in native_config.scopes] == ["DG1"]
    assert native_config.scopes[0].rulebases["post"][0].action == "deny"


def test_get_native_config_logs_in_and_dispatches(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.headers = {}
    mocker.patch.object(palo_getter.requests, "Session", return_value=session)
    mocker.patch.object(palo_getter, "generate_api_key", return_value=API_KEY)
    mocker.patch.object(palo_getter, "get_rest_api_version", return_value="v10.2")
    fetch_firewall = mocker.patch.object(palo_getter, "fetch_firewall_config", return_value="firewall")
    fetch_panorama = mocker.patch.object(palo_getter, "fetch_panorama_config", return_value="panorama")

    assert palo_getter.get_native_config(make_management(False, [], []), False) == "firewall"
    assert palo_getter.get_native_config(make_management(True, [], []), False) == "panorama"
    assert session.headers[palo_getter.palo_const.PALO_API_KEY_HEADER] == API_KEY
    assert session.verify is True
    fetch_firewall.assert_called_once()
    fetch_panorama.assert_called_once()


def test_build_base_url_brackets_ipv6_hosts() -> None:
    assert palo_getter.build_base_url("fd00::1", 443) == "https://[fd00::1]:443"


@pytest.mark.parametrize(
    ("devices", "sub_manager_uid", "message"),
    [
        ([{"name": "fw-a", "local_rulebase_name": "vsys1"}], "dg", "Palo Alto Management"),
        ([], "", "has no uid"),
        ([], "mgm", "share the uid 'mgm'"),
    ],
)
def test_wrong_panorama_setup_fails_before_the_key_is_generated(
    mocker: MockerFixture, devices: list[dict[str, Any]], sub_manager_uid: str, message: str
) -> None:
    session_class = mocker.patch.object(palo_getter.requests, "Session")
    sub_manager = make_management(False, [], [])
    sub_manager.uid = sub_manager_uid
    panorama = make_management(True, devices, [sub_manager])

    with pytest.raises(FwoImporterError, match=message):
        palo_getter.get_native_config(panorama, False)
    session_class.assert_not_called()


def test_a_failed_key_generation_does_not_reveal_the_password(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.post.return_value = FakeResponse(
        content=b'<response status="error"><msg>Invalid credentials for password Pw-SECRET</msg></response>'
    )
    mocker.patch.object(palo_getter.requests, "Session", return_value=session)
    management = make_management(False, [], [])
    management.secret = "Pw-SECRET"  # noqa: S105 - test value

    with pytest.raises(FwLoginFailedError) as raised:
        palo_getter.get_native_config(management, False)

    assert "SECRET" not in str(raised.value)
    assert "password ***" in str(raised.value)


def test_a_long_answer_is_shortened_only_after_redaction(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    # the password starts shortly before the 500th character of the answer text
    padding = "x" * 495
    session.post.return_value = FakeResponse(
        content=f'<response status="error"><msg>{padding} Pw-SECRET rejected</msg></response>'.encode()
    )
    mocker.patch.object(palo_getter.requests, "Session", return_value=session)
    management = make_management(False, [], [])
    management.secret = "Pw-SECRET"  # noqa: S105 - test value

    with pytest.raises(FwLoginFailedError) as raised:
        palo_getter.get_native_config(management, False)

    assert "Pw-S" not in str(raised.value)
    assert str(raised.value).endswith(f"{padding} *** rejected")


def test_errors_after_the_login_do_not_reveal_the_api_key(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.headers = {}
    mocker.patch.object(palo_getter.requests, "Session", return_value=session)
    mocker.patch.object(palo_getter, "generate_api_key", return_value="KEY-SECRET")
    mocker.patch.object(palo_getter, "get_rest_api_version", return_value="v10.2")
    mocker.patch.object(
        palo_getter, "fetch_firewall_config", side_effect=FwApiCallFailedError("rejected key KEY-SECRET")
    )

    with pytest.raises(FwApiCallFailedError, match=r"rejected key \*\*\*$"):
        palo_getter.get_native_config(make_management(False, [], []), False)


def test_panorama_saved_without_super_manager_flag_fails_before_the_login(mocker: MockerFixture) -> None:
    session_class = mocker.patch.object(palo_getter.requests, "Session")
    panorama = make_management(False, [], [])
    panorama.device_type_name = palo_const.PALO_SUPER_MANAGEMENT_TYPE

    with pytest.raises(FwoImporterError, match="is not stored as super management"):
        palo_getter.get_native_config(panorama, False)

    session_class.assert_not_called()
