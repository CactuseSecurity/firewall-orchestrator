# pyright: reportPrivateUsage=false
from __future__ import annotations

from typing import TYPE_CHECKING, Any
from unittest.mock import MagicMock

import pytest
import requests
from fw_modules.f5bigip15ff import f5_getter
from fw_modules.f5bigip15ff.f5_getter import F5RestClient, build_base_url, get_used_profile_types, type_name_from_link
from fwo_exceptions import FwLoginFailedError, FwoGenericConfigError
from utils.secret_redaction import SecretRegistry

if TYPE_CHECKING:
    from pytest_mock import MockerFixture

BASE_URL = "https://f5.example"
PASSWORD = "import-secret"  # noqa: S105 - test credential
TOKEN = "token-1"  # noqa: S105 - test credential


def _answer(body: Any = None, status: int = 200) -> MagicMock:
    response = MagicMock(status_code=status, text="no json")
    if body is None:
        response.json.side_effect = ValueError("no json")
    else:
        response.json.return_value = body
    return response


def _token_answer(token: str = TOKEN) -> MagicMock:
    return _answer({"username": "u", "token": {"token": token, "timeout": 1200}})


class Device:
    """Client with a replaced HTTP call, which returns the prepared answers in turn."""

    def __init__(self, mocker: MockerFixture) -> None:
        self.secrets = SecretRegistry()
        self.client = F5RestClient(BASE_URL, True, self.secrets)
        self.request = mocker.patch.object(self.client.session, "request")

    def answer_with(self, *answers: Any) -> F5RestClient:
        self.request.side_effect = list(answers)
        return self.client

    def calls(self) -> list[tuple[str, str]]:
        return [(call.args[0], call.args[1]) for call in self.request.call_args_list]


@pytest.fixture
def device(mocker: MockerFixture) -> Device:
    return Device(mocker)


@pytest.mark.parametrize(
    ("host", "port", "expected"),
    [
        ("f5.example", 443, "https://f5.example:443"),
        ("f5.example", None, "https://f5.example"),
        ("2001:db8::1", 8443, "https://[2001:db8::1]:8443"),
    ],
)
def test_base_url(host: str, port: int | None, expected: str) -> None:
    assert build_base_url(host, port) == expected


class TestToken:
    def test_login_uses_the_token_for_all_calls_and_logout_deletes_it(self, device: Device) -> None:
        client = device.answer_with(_token_answer(), _answer({"totalItems": 0}), _answer({}))

        client.login("importer", PASSWORD)
        assert client.session.headers["X-F5-Auth-Token"] == TOKEN
        client.get_collection("ltm/pool")
        client.logout()

        assert device.calls() == [
            ("POST", f"{BASE_URL}/mgmt/shared/authn/login"),
            ("GET", f"{BASE_URL}/mgmt/tm/ltm/pool"),
            ("DELETE", f"{BASE_URL}/mgmt/shared/authz/tokens/{TOKEN}"),
        ]
        login_arguments = device.request.call_args_list[0].kwargs
        assert login_arguments["json"] == {
            "username": "importer",
            "password": PASSWORD,
            "loginProviderName": "tmos",
        }
        assert all(call.kwargs["allow_redirects"] is False for call in device.request.call_args_list)
        assert "X-F5-Auth-Token" not in client.session.headers

    def test_password_and_token_are_registered_as_secrets(self, device: Device) -> None:
        device.answer_with(_token_answer()).login("importer", PASSWORD)

        assert device.secrets.redact(f"{PASSWORD} {TOKEN}") == "*** ***"

    @pytest.mark.parametrize(
        ("answer", "message"),
        [
            (_answer({"message": "Authentication failed."}, 401), "status 401: Authentication failed"),
            (_answer(), "no token"),
            (_answer({"token": {}}), "no token"),
            (_answer(["x"]), "no token"),
            (requests.exceptions.ConnectTimeout("x"), "ConnectTimeout"),
        ],
    )
    def test_failed_login(self, device: Device, answer: Any, message: str) -> None:
        with pytest.raises(FwLoginFailedError, match=message):
            device.answer_with(answer).login("importer", PASSWORD)

    @pytest.mark.parametrize("answer", [_answer({}, 500), requests.exceptions.ConnectionError("x")])
    def test_failed_logout_is_only_logged(self, device: Device, mocker: MockerFixture, answer: Any) -> None:
        warning = mocker.patch.object(f5_getter.FWOLogger, "warning")
        client = device.answer_with(_token_answer(), answer)
        client.login("importer", PASSWORD)

        client.logout()

        assert "deleting the login token failed" in warning.call_args.args[0]
        assert TOKEN not in warning.call_args.args[0]

    def test_logout_without_login_sends_nothing(self, device: Device) -> None:
        device.client.logout()

        assert device.calls() == []

    def test_old_token_is_replaced(self, device: Device, mocker: MockerFixture) -> None:
        clock = mocker.patch.object(f5_getter.time, "monotonic", return_value=1000.0)
        client = device.answer_with(
            _token_answer(), _answer({}), _answer({}), _answer({}), _token_answer("token-2"), _answer({})
        )
        client.login("importer", PASSWORD)
        client.get_collection("ltm/pool")
        clock.return_value = 1000.0 + f5_getter.TOKEN_RENEWAL_SECONDS
        client.get_collection("ltm/node")
        clock.return_value += 1

        client.get_collection("ltm/rule")

        assert [method for method, _ in device.calls()] == ["POST", "GET", "GET", "DELETE", "POST", "GET"]
        assert client.session.headers["X-F5-Auth-Token"] == "token-2"


class TestCollections:
    def test_reads_all_pages(self, device: Device, mocker: MockerFixture) -> None:
        mocker.patch.object(f5_getter, "PAGE_SIZE", 2)
        first = {"items": [{"fullPath": "/Common/a"}, {"fullPath": "/Common/b"}], "totalItems": 3, "nextLink": "x"}
        client = device.answer_with(_answer(first), _answer({"items": [{"name": "c"}], "totalItems": 3}))

        objects = client.get_collection("ltm/pool", expand=True)

        assert [entry.get("fullPath") or entry["name"] for entry in objects] == ["/Common/a", "/Common/b", "c"]
        assert [call.kwargs["params"] for call in device.request.call_args_list] == [
            {"$top": "2", "$skip": "0", "expandSubcollections": "true"},
            {"$top": "2", "$skip": "2", "expandSubcollections": "true"},
        ]

    def test_full_page_without_count_and_link_is_followed_by_another_request(
        self, device: Device, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(f5_getter, "PAGE_SIZE", 1)
        client = device.answer_with(_answer({"items": [{"name": "a"}]}), _answer({}))

        assert client.get_collection("ltm/pool") == [{"name": "a"}]
        assert len(device.calls()) == 2

    @pytest.mark.parametrize("page", [{}, {"items": []}, {"items": [], "totalItems": 0}])
    def test_empty_collection(self, device: Device, page: dict[str, Any]) -> None:
        assert device.answer_with(_answer(page)).get_collection("ltm/nat") == []

    def test_missing_optional_collection_is_empty(self, device: Device) -> None:
        answer = _answer({"message": "Public URI path not registered"}, 404)

        assert device.answer_with(answer).get_collection("net/port-list", optional=True) == []

    @pytest.mark.parametrize(
        ("answers", "message"),
        [
            ([_answer({}, 404)], "does not know ltm/pool"),
            ([_answer({"message": "busy"}, 503)], "status 503: busy"),
            ([_answer({}, 302)], "status 302"),
            ([_answer()], "no JSON object"),
            ([_answer(["x"])], "no JSON object"),
            ([_answer({"items": "x"})], "malformed"),
            ([_answer({"items": ["x"]})], "malformed"),
            ([_answer({"items": [{"x": 1}]})], "without name"),
            ([_answer({"items": [{"name": "a"}, {"name": "a"}]})], "twice"),
            ([_answer({"items": [{"name": "a"}], "totalItems": 2})], "1 of 2"),
            (
                [
                    _answer({"items": [{"name": "a"}], "totalItems": 2, "nextLink": "x"}),
                    _answer({"items": [{"name": "b"}], "totalItems": 3}),
                ],
                "changed from 2 to 3",
            ),
            ([requests.exceptions.SSLError("x")], "SSLError"),
        ],
    )
    def test_incomplete_or_broken_answers_fail(self, device: Device, answers: list[Any], message: str) -> None:
        with pytest.raises(FwoGenericConfigError, match=message):
            device.answer_with(*answers).get_collection("ltm/pool")

    def test_optional_collection_vanishing_between_pages_fails(self, device: Device) -> None:
        answers = [_answer({"items": [{"name": "a"}], "nextLink": "x"}), _answer({}, 404)]

        with pytest.raises(FwoGenericConfigError, match="does not know"):
            device.answer_with(*answers).get_collection("net/port-list", optional=True)

    def test_endless_paging_fails(self, device: Device, mocker: MockerFixture) -> None:
        mocker.patch.object(f5_getter, "MAX_PAGES", 1)

        with pytest.raises(FwoGenericConfigError, match="exceeded 1 pages"):
            device.answer_with(_answer({"items": [{"name": "a"}], "nextLink": "x"})).get_collection("ltm/pool")

    @pytest.mark.parametrize("status", [401, 403])
    def test_missing_permission(self, device: Device, status: int) -> None:
        with pytest.raises(FwLoginFailedError, match=f"rejected with status {status}"):
            device.answer_with(_answer({}, status)).get_collection("ltm/pool")


class TestTypes:
    def test_types_of_monitors(self, device: Device) -> None:
        names = ["https", "http", "none"]
        links = [{"reference": {"link": f"https://localhost/mgmt/tm/ltm/monitor/{name}?ver=15.1.10"}} for name in names]
        client = device.answer_with(_answer({"items": [*links, {"reference": {"link": "https://localhost/x"}}, {}]}))

        assert client.get_types("ltm/monitor") == ["http", "https"]

    def test_unknown_type_list_fails(self, device: Device) -> None:
        with pytest.raises(FwoGenericConfigError, match="does not know ltm/monitor"):
            device.answer_with(_answer({}, 404)).get_types("ltm/monitor")

    @pytest.mark.parametrize(
        ("link", "expected"),
        [
            ("https://localhost/mgmt/tm/ltm/profile/client-ssl/~Common~clientssl?ver=15.1.10", "client-ssl"),
            ("https://localhost/mgmt/tm/ltm/profile/http2", "http2"),
            ("https://localhost/mgmt/tm/ltm/profile/../../sys/x", None),
            (None, None),
        ],
    )
    def test_type_name_from_link(self, link: object, expected: str | None) -> None:
        assert type_name_from_link(link) == expected

    def test_used_profile_types(self) -> None:
        def virtual(link: str | None) -> dict[str, Any]:
            return {"profilesReference": {"items": [{"name": "p", "nameReference": {"link": link}}]}}

        http, tcp = (f"https://localhost/mgmt/tm/ltm/profile/{name}/~Common~{name}" for name in ("http", "tcp"))

        assert get_used_profile_types([virtual(tcp), virtual(http), virtual(tcp), {}]) == ["http", "tcp"]
        assert get_used_profile_types([virtual(tcp), virtual(None)]) is None
