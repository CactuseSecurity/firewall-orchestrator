import base64
import json
from typing import Any
from unittest.mock import MagicMock

import pytest
import requests
from fw_modules.nsx4ff import nsx_getter
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from pytest_mock import MockerFixture

API_URL = "https://nsx.example.com:443/policy/api/v1"


class FakeResponse:
    def __init__(self, status_code: int = 200, body: Any = None) -> None:
        self.status_code = status_code
        self._body = body
        self.text = json.dumps(body) if body is not None else "not json"

    def json(self) -> Any:
        if self._body is None:
            raise requests.exceptions.JSONDecodeError("no json", "", 0)
        return self._body


def make_management(domain_name: str | None) -> ManagementController:
    return ManagementController(
        mgm_id=1,
        uid="nsx",
        devices=[],
        device_info=DeviceInfo(name="nsx"),
        connection_info=ConnectionInfo(hostname="nsx.example.com", port=443),
        importer_hostname="",
        credential_info=CredentialInfo(import_user="admin", secret="pw"),  # noqa: S106 - test value
        manager_info=ManagerInfo(),
        domain_info=DomainInfo(domain_name=domain_name),
    )


def test_build_api_url_and_domain() -> None:
    assert nsx_getter.build_api_url("nsx", 443) == "https://nsx:443/policy/api/v1"
    assert nsx_getter.build_api_url("nsx", None) == "https://nsx/policy/api/v1"
    assert nsx_getter.get_domain(make_management(None)) == "default"
    assert nsx_getter.get_domain(make_management("prod")) == "prod"


def test_get_all_results_follows_cursor() -> None:
    session = MagicMock()
    session.get.side_effect = [
        FakeResponse(body={"results": [{"id": "a"}], "result_count": 2, "cursor": "c1"}),
        FakeResponse(body={"results": [{"id": "b"}]}),
    ]

    assert nsx_getter.get_all_results(session, API_URL + "/infra/services") == [{"id": "a"}, {"id": "b"}]
    assert session.get.call_args_list[1].kwargs["params"] == {"page_size": 1000, "cursor": "c1"}
    assert all(call.kwargs["allow_redirects"] is False for call in session.get.call_args_list)


def test_get_all_results_accepts_an_empty_list() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(body={"results": [], "result_count": 0})

    assert nsx_getter.get_all_results(session, API_URL) == []


def test_get_all_results_takes_a_null_count_as_none() -> None:
    session = MagicMock()
    session.get.side_effect = [
        FakeResponse(body={"results": [{"id": "a"}], "result_count": None, "cursor": "c1"}),
        FakeResponse(body={"results": [{"id": "b"}], "result_count": 2}),
    ]

    assert nsx_getter.get_all_results(session, API_URL) == [{"id": "a"}, {"id": "b"}]


def test_get_all_results_rejects_repeated_cursor() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(body={"results": [], "cursor": "same"})

    with pytest.raises(FwApiCallFailedError, match="cursor"):
        nsx_getter.get_all_results(session, API_URL)


@pytest.mark.parametrize(
    ("pages", "message"),
    [
        ([{"results": [{"id": "a"}], "result_count": 2}], "returned 1 of 2 results"),
        ([{"result_count": 2}], "no or a malformed result list"),
        ([{"results": [{"id": "a"}, "skip-me"]}], "no or a malformed result list"),
        ([{"results": {"id": "a"}}], "no or a malformed result list"),
        ([{"results": [{"id": "a"}], "cursor": "c1"}, {"results": [{"id": "a"}]}], "entry 'a' twice"),
        ([{"results": [{"path": "/p/a", "id": "a"}, {"path": "/p/a", "id": "a"}]}], "entry '/p/a' twice"),
        ([{"results": [{"id": "a"}], "result_count": "2"}], "invalid result count"),
        ([{"results": [{"id": "a"}], "result_count": -1}], "invalid result count"),
        ([{"results": [{"id": "a"}], "result_count": True}], "invalid result count"),
        (
            [
                {"results": [{"id": "a"}], "result_count": 2, "cursor": "c1"},
                {"results": [{"id": "b"}], "result_count": 1},
            ],
            "changed its result count from 2 to 1",
        ),
    ],
)
def test_get_all_results_rejects_incomplete_lists(pages: list[dict[str, Any]], message: str) -> None:
    session = MagicMock()
    session.get.side_effect = [FakeResponse(body=page) for page in pages]

    with pytest.raises(FwApiCallFailedError, match=message):
        nsx_getter.get_all_results(session, API_URL)


def test_get_all_results_stops_after_max_pages(mocker: MockerFixture) -> None:
    mocker.patch.object(nsx_getter.nsx_const, "NSX_MAX_PAGES", 2)
    session = MagicMock()
    session.get.side_effect = [
        FakeResponse(body={"results": [], "cursor": "c1"}),
        FakeResponse(body={"results": [], "cursor": "c2"}),
    ]

    with pytest.raises(FwApiCallFailedError, match="exceeded"):
        nsx_getter.get_all_results(session, API_URL)


@pytest.mark.parametrize("status_code", [401, 403])
def test_get_page_rejected_credentials(status_code: int) -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(status_code=status_code, body={})

    with pytest.raises(FwLoginFailedError):
        nsx_getter.get_page(session, API_URL, {})


@pytest.mark.parametrize(
    "response",
    [FakeResponse(status_code=500, body={"error_message": "boom"}), FakeResponse(body=None), FakeResponse(body=[1])],
)
def test_get_page_failures(response: FakeResponse) -> None:
    session = MagicMock()
    session.get.return_value = response

    with pytest.raises(FwApiCallFailedError):
        nsx_getter.get_page(session, API_URL, {})


def test_get_page_connection_error() -> None:
    session = MagicMock()
    session.get.side_effect = requests.exceptions.ConnectionError("https://admin:pw@nsx")

    with pytest.raises(FwApiCallFailedError) as error:
        nsx_getter.get_page(session, API_URL, {})
    assert "pw" not in str(error.value)


def test_parse_results_rejects_unexpected_rules() -> None:
    with pytest.raises(FwApiCallFailedError, match="unexpected"):
        nsx_getter.parse_results(nsx_getter.NsxRule, [{"id": "r"}], "rules")


def test_fetch_native_config_reads_rules_per_policy() -> None:
    answers = {
        API_URL + "/infra/domains/my%2Fdomain/groups": [{"id": "g", "path": "/g", "display_name": "g"}],
        API_URL + "/infra/services": [{"id": "s", "path": "/s", "display_name": "s"}],
        API_URL + "/infra/domains/my%2Fdomain/security-policies": [
            {"id": "p 1", "path": "/p1", "display_name": "p1", "category": "Application"}
        ],
        API_URL + "/infra/domains/my%2Fdomain/security-policies/p%201/rules": [
            {"id": "r", "path": "/p1/r", "display_name": "r", "action": "ALLOW"}
        ],
    }

    def answer(url: str, **_: Any) -> FakeResponse:
        return FakeResponse(body={"results": answers[url]})

    session = MagicMock()
    session.get.side_effect = answer

    native_config = nsx_getter.fetch_native_config(session, API_URL, "my/domain")

    assert native_config.domain == "my/domain"
    assert [group.id for group in native_config.groups] == ["g"]
    assert native_config.security_policies[0].rules[0].action == "ALLOW"


def test_get_native_config_uses_basic_auth(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.headers = {}
    mocker.patch.object(nsx_getter.requests, "Session", return_value=session)
    fetch = mocker.patch.object(nsx_getter, "fetch_native_config", return_value="config")

    assert nsx_getter.get_native_config(make_management("prod")) == "config"
    assert session.auth == ("admin", "pw")
    assert session.verify is True
    fetch.assert_called_once_with(session, API_URL, "prod")


def test_build_api_url_brackets_ipv6_hosts() -> None:
    assert nsx_getter.build_api_url("fd00::1", 443) == "https://[fd00::1]:443/policy/api/v1"


def test_errors_of_nsx_do_not_reveal_the_credentials(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.headers = {}
    basic_auth = base64.b64encode(b"admin:Pw-SECRET").decode()
    echoing_answer = FakeResponse(status_code=500)
    echoing_answer.text = f"invalid credentials Pw-SECRET in Basic {basic_auth}"
    session.get.return_value = echoing_answer
    mocker.patch.object(nsx_getter.requests, "Session", return_value=session)
    management = make_management("prod")
    management.secret = "Pw-SECRET"  # noqa: S105 - test value

    with pytest.raises(FwApiCallFailedError) as raised:
        nsx_getter.get_native_config(management)

    assert "SECRET" not in str(raised.value)
    assert basic_auth not in str(raised.value)
    assert "invalid credentials *** in Basic ***" in str(raised.value)


def test_errors_of_nsx_do_not_reveal_an_escaped_password(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.headers = {}
    echoing_answer = FakeResponse(status_code=400, body={"error_code": 99, "error_message": "bad password Pw/SECRET"})
    echoing_answer.text = '{"error_code":99,"error_message":"bad password Pw\\/SECRET"}'
    session.get.return_value = echoing_answer
    mocker.patch.object(nsx_getter.requests, "Session", return_value=session)
    management = make_management("prod")
    management.secret = "Pw/SECRET"  # noqa: S105 - test value

    with pytest.raises(FwApiCallFailedError) as raised:
        nsx_getter.get_native_config(management)

    assert "SECRET" not in str(raised.value)
    assert str(raised.value).endswith("HTTP status 400: 99; bad password ***")
