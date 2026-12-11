from __future__ import annotations

import io
import json
from typing import TYPE_CHECKING, Any

import pytest
import requests
from fw_modules.illumiomanagementREST import il_const, il_getter
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError

if TYPE_CHECKING:
    from pytest_mock import MockerFixture

API_KEY = il_getter.IllumioApiKey(key_id="api_1234", secret="s3cr3t-key")  # noqa: S106
BASE_URL = "https://pce.example.com:8443/api/v2"
PRODUCT_VERSION: dict[str, Any] = {
    "version": "26.2.20",
    "build": 3028,
    "product_name": "core",
    "long_display": "26.2.20-3028",
}


ORG_URL = BASE_URL + "/orgs/7"
ACTIVE_URL = ORG_URL + "/sec_policy/active"
SERVICE = {"href": "/orgs/7/sec_policy/active/services/1", "name": "All Services", "service_ports": [{"proto": -1}]}
WORKLOAD = {"href": "/orgs/7/workloads/w1", "name": "web01", "interfaces": [{"name": "eth0", "address": "10.0.0.5"}]}
RULE_SET: dict[str, Any] = {
    "href": "/orgs/7/sec_policy/active/rule_sets/1",
    "name": "Default",
    "scopes": [[]],
    "rules": [],
}


def make_response(
    status_code: int, body: str | dict[str, Any] | list[Any] = "", headers: dict[str, str] | None = None
) -> requests.Response:
    response = requests.Response()
    response.status_code = status_code
    response.headers.update(headers or {})
    response.raw = io.BytesIO((body if isinstance(body, str) else json.dumps(body)).encode())
    return response


def patch_get(mocker: MockerFixture, *results: requests.Response | Exception) -> Any:
    return mocker.patch.object(requests.Session, "get", side_effect=list(results))


def make_list_response(objects: list[dict[str, Any]], total: int | None = None) -> requests.Response:
    headers = {"X-Total-Count": str(len(objects) if total is None else total)}
    return make_response(200, objects, headers)


def patch_routes(mocker: MockerFixture, routes: dict[str, list[requests.Response]]) -> list[tuple[str, Any, Any]]:
    """Answer each GET by its url from the responses listed for it, in order; return the calls made."""
    calls: list[tuple[str, Any, Any]] = []

    def fake_get(
        url: str, params: Any = None, headers: Any = None, timeout: Any = None, allow_redirects: bool = True
    ) -> requests.Response:
        assert timeout is not None
        assert allow_redirects is False
        calls.append((url, params, headers))
        return routes[url].pop(0)

    mocker.patch.object(requests.Session, "get", side_effect=fake_get)
    return calls


def native_config_routes() -> dict[str, list[requests.Response]]:
    label = {"href": "/orgs/7/labels/1", "key": "env", "value": "Production"}
    return {
        BASE_URL + "/product_version": [make_response(200, PRODUCT_VERSION)],
        ORG_URL + "/labels": [make_list_response([label]), make_list_response([label])],
        ORG_URL + "/sec_policy": [make_list_response([{"version": 3}, {"version": 12}, {"href": "no version"}])],
        ORG_URL + "/sec_policy/pending": [make_response(200, {})],
        ORG_URL + "/label_dimensions": [make_list_response([{"href": "/orgs/7/label_dimensions/a", "key": "env"}])],
        ACTIVE_URL + "/label_groups": [make_list_response([])],
        ACTIVE_URL + "/ip_lists": [make_list_response([])],
        ACTIVE_URL + "/services": [make_list_response([SERVICE])],
        ORG_URL + "/workloads": [make_list_response([WORKLOAD])],
        ACTIVE_URL + "/rule_sets": [make_list_response([RULE_SET])],
    }


def async_routes(
    objects: list[dict[str, Any]], total: int, datafile_total: int | None
) -> dict[str, list[requests.Response]]:
    """Routes of a collection that is read as job: sync page, job start, pending and done job, datafile."""
    datafile_headers = {} if datafile_total is None else {"X-Total-Count": str(datafile_total)}
    return {
        ACTIVE_URL + "/services": [
            make_list_response(objects[: il_const.IL_SYNC_MAX_RESULTS], total),
            make_response(202, "", {"Location": "/orgs/7/jobs/j1", "Retry-After": "5"}),
        ],
        ORG_URL + "/jobs/j1": [
            make_response(200, {"status": "pending"}, {"Retry-After": "30"}),
            make_response(200, {"status": "done", "result": {"href": "/orgs/7/datafiles/d1"}}),
        ],
        ORG_URL + "/datafiles/d1": [make_response(200, objects, datafile_headers)],
    }


def read_services(mocker: MockerFixture) -> list[dict[str, Any]]:
    mocker.patch("time.sleep")
    with il_getter.create_session(API_KEY) as session:
        return il_getter.get_collection(session, BASE_URL, ORG_URL, "/sec_policy/active/services", API_KEY)


class TestConnectionSettings:
    @pytest.mark.parametrize(
        ("hostname", "port", "expected"),
        [
            ("pce.example.com", 8443, "https://pce.example.com:8443/api/v2"),
            ("pce.example.com", "443", "https://pce.example.com:443/api/v2"),
            ("pce.example.com", None, "https://pce.example.com/api/v2"),
        ],
    )
    def test_builds_api_base_url(self, hostname: str, port: int | str | None, expected: str) -> None:
        assert il_getter.build_api_base_url(hostname, port) == expected

    @pytest.mark.parametrize(("config_path", "expected"), [(None, 1), ("", 1), ("  ", 1), ("7", 7), (" 3 ", 3)])
    def test_reads_org_id_from_config_path(self, config_path: str | None, expected: int) -> None:
        assert il_getter.get_org_id(config_path) == expected

    @pytest.mark.parametrize("config_path", ["0", "-1", "org1", "1.5", "/orgs/1", str(il_const.IL_MAX_ORG_ID + 1)])
    def test_rejects_invalid_org_id(self, config_path: str) -> None:
        with pytest.raises(FwLoginFailedError, match="not a positive whole number"):
            il_getter.get_org_id(config_path)

    def test_session_authenticates_with_api_key(self, mocker: MockerFixture) -> None:
        mocker.patch("fwo_globals.verify_certs", "/etc/ssl/ca.pem")

        with il_getter.create_session(API_KEY) as session:
            assert session.auth == ("api_1234", "s3cr3t-key")
            assert session.verify == "/etc/ssl/ca.pem"
            assert session.headers["Accept"] == "application/json"

    def test_session_verifies_certificates_by_default(self, mocker: MockerFixture) -> None:
        mocker.patch("fwo_globals.verify_certs", None)

        with il_getter.create_session(API_KEY) as session:
            assert session.verify is True


class TestNativeConfig:
    def test_reads_org_objects_and_active_policy(self, mocker: MockerFixture) -> None:
        calls = patch_routes(mocker, native_config_routes())

        native_config = il_getter.get_native_config(BASE_URL, API_KEY, 7)

        assert native_config["org_id"] == 7
        assert native_config["product_version"] == PRODUCT_VERSION
        assert native_config["active_policy_version"] == 12
        assert native_config["pending_changes"] == {}
        assert [label["value"] for label in native_config["labels"]] == ["Production"]
        assert [dimension["key"] for dimension in native_config["label_dimensions"]] == ["env"]
        assert native_config["label_groups"] == []
        assert native_config["ip_lists"] == []
        assert native_config["services"] == [SERVICE]
        assert native_config["workloads"] == [WORKLOAD]
        assert native_config["rule_sets"] == [RULE_SET]
        assert calls[0][0] == BASE_URL + "/product_version"
        assert calls[1] == (ORG_URL + "/labels", {"max_results": 1}, None)
        collection_calls = [call for call in calls[2:] if call[0] != ORG_URL + "/sec_policy/pending"]
        assert all(call[1] == {"max_results": 500} for call in collection_calls)
        assert all("/sec_policy/draft/" not in call[0] for call in calls)

    def test_unreachable_pce(self, mocker: MockerFixture) -> None:
        patch_get(mocker, requests.exceptions.ConnectTimeout("connect timeout"))

        with pytest.raises(FwLoginFailedError, match="is unreachable: ConnectTimeout: connect timeout") as exc_info:
            il_getter.get_native_config(BASE_URL, API_KEY, 1)
        assert API_KEY.secret not in str(exc_info.value)

    def test_transport_error_hides_url_credentials(self, mocker: MockerFixture) -> None:
        error = requests.exceptions.ProxyError("Cannot connect to proxy http://proxyuser:proxypass@proxy.example:3128")
        patch_get(mocker, error)

        with pytest.raises(FwLoginFailedError, match="is unreachable: ProxyError") as exc_info:
            il_getter.get_native_config(BASE_URL, API_KEY, 1)
        assert "proxypass" not in str(exc_info.value)
        assert "proxyuser" not in str(exc_info.value)

    @pytest.mark.parametrize("status_code", [301, 302, 307, 308])
    def test_redirect_is_not_followed(self, status_code: int, mocker: MockerFixture) -> None:
        location = f"https://user:pw@elsewhere.example/api/v2/product_version?key={API_KEY.secret}"
        get = patch_get(mocker, make_response(status_code, "moved", {"Location": location}))

        with pytest.raises(
            FwLoginFailedError, match=rf"HTTP {status_code} redirect to .*elsewhere.example"
        ) as exc_info:
            il_getter.get_native_config(BASE_URL, API_KEY, 1)

        message = str(exc_info.value)
        assert "user:pw" not in message
        assert API_KEY.secret not in message
        assert get.call_count == 1
        assert get.call_args.kwargs["allow_redirects"] is False

    def test_wrong_api_key(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(401))

        with pytest.raises(FwLoginFailedError, match=r"rejected the API key \(HTTP 401\)"):
            il_getter.get_native_config(BASE_URL, API_KEY, 1)

    def test_wrong_org(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(200, PRODUCT_VERSION), make_response(403))

        with pytest.raises(FwLoginFailedError, match=r"denied access to org 2 \(HTTP 403\)"):
            il_getter.get_native_config(BASE_URL, API_KEY, 2)

    def test_unknown_org(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(200, PRODUCT_VERSION), make_response(404, {"error": "not found"}))

        with pytest.raises(FwLoginFailedError, match=r'denied access to org 9 \(HTTP 404: \{"error": "not found"\}\)'):
            il_getter.get_native_config(BASE_URL, API_KEY, 9)

    def test_api_key_rejected_on_org_call(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(200, PRODUCT_VERSION), make_response(401))

        with pytest.raises(FwLoginFailedError, match="rejected the API key"):
            il_getter.get_native_config(BASE_URL, API_KEY, 1)

    def test_other_error_of_org_call(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(200, PRODUCT_VERSION), make_response(500, "internal error"))

        with pytest.raises(FwApiCallFailedError, match=r"failed \(HTTP 500: internal error\)"):
            il_getter.get_native_config(BASE_URL, API_KEY, 1)


class TestErrorAnswers:
    def test_error_names_status_and_shortened_body_without_secret(self, mocker: MockerFixture) -> None:
        body = f"key {API_KEY.secret} expired " + "x" * 2 * il_const.IL_MAX_ERROR_BODY_LENGTH
        patch_get(mocker, make_response(401, body))

        with pytest.raises(FwLoginFailedError) as exc_info:
            il_getter.get_native_config(BASE_URL, API_KEY, 1)

        message = str(exc_info.value)
        assert "HTTP 401: key <redacted> expired" in message
        assert API_KEY.secret not in message
        assert "x" * il_const.IL_MAX_ERROR_BODY_LENGTH not in message

    def test_failed_product_version_call(self, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(503, "maintenance"))

        with pytest.raises(FwApiCallFailedError, match=r"product_version failed \(HTTP 503: maintenance\)"):
            il_getter.get_native_config(BASE_URL, API_KEY, 1)

    @pytest.mark.parametrize("body", ["<html>login</html>", "[]"])
    def test_product_version_must_be_json_object(self, body: str, mocker: MockerFixture) -> None:
        patch_get(mocker, make_response(200, body))

        with pytest.raises(FwApiCallFailedError, match="returned no JSON"):
            il_getter.get_native_config(BASE_URL, API_KEY, 1)


class TestCollections:
    def test_reads_small_collection_synchronously(self, mocker: MockerFixture) -> None:
        calls = patch_routes(mocker, {ACTIVE_URL + "/services": [make_list_response([SERVICE])]})

        assert read_services(mocker) == [SERVICE]
        assert len(calls) == 1

    @pytest.mark.parametrize(("total", "datafile_total"), [(600, 600), (None, 600), (600, None)])
    def test_reads_collection_above_sync_limit_as_job(
        self, total: int | None, datafile_total: int | None, mocker: MockerFixture
    ) -> None:
        objects = [{"href": f"/orgs/7/sec_policy/active/services/{index}", "name": f"S{index}"} for index in range(600)]
        routes = async_routes(objects, total or 0, datafile_total)
        if total is None:
            routes[ACTIVE_URL + "/services"][0] = make_response(200, objects[:500])
        calls = patch_routes(mocker, routes)
        sleep = mocker.patch("time.sleep")

        with il_getter.create_session(API_KEY) as session:
            result = il_getter.get_collection(session, BASE_URL, ORG_URL, "/sec_policy/active/services", API_KEY)

        assert len(result) == 600
        assert calls[1] == (ACTIVE_URL + "/services", None, {"Prefer": "respond-async"})
        sleep.assert_called_once_with(il_const.IL_JOB_MAX_POLL_SECONDS)

    def test_job_result_must_hold_all_objects(self, mocker: MockerFixture) -> None:
        objects = [{"href": f"/s/{index}"} for index in range(599)]
        patch_routes(mocker, async_routes(objects, 600, 600))

        with pytest.raises(FwApiCallFailedError, match="holds 599 of 600 objects"):
            read_services(mocker)

    def test_job_must_start(self, mocker: MockerFixture) -> None:
        patch_routes(
            mocker,
            {ACTIVE_URL + "/services": [make_list_response([SERVICE], 900), make_response(200, [SERVICE])]},
        )

        with pytest.raises(FwApiCallFailedError, match="did not start an asynchronous job"):
            read_services(mocker)

    @pytest.mark.parametrize(
        "job",
        [
            {"status": "failed", "result": None},
            {"status": "done", "result": None},
            {"status": "done", "result": {"href": "https://other.example.com/orgs/7/datafiles/d1"}},
        ],
    )
    def test_failed_job(self, job: dict[str, Any], mocker: MockerFixture) -> None:
        routes = async_routes([SERVICE], 900, 1)
        routes[ORG_URL + "/jobs/j1"] = [make_response(200, job)]
        patch_routes(mocker, routes)

        with pytest.raises(FwApiCallFailedError, match=r"Illumio (job|PCE named)"):
            read_services(mocker)

    @pytest.mark.parametrize(
        "location", ["/orgs/8/jobs/j1", "https://other.example.com/orgs/7/jobs/j1", "/orgs/7/../x"]
    )
    def test_does_not_follow_foreign_job_location(self, location: str, mocker: MockerFixture) -> None:
        routes = async_routes([SERVICE], 900, 1)
        routes[ACTIVE_URL + "/services"][1] = make_response(202, "", {"Location": location})
        patch_routes(mocker, routes)

        with pytest.raises(FwApiCallFailedError, match="unexpected location"):
            read_services(mocker)

    def test_job_that_does_not_finish(self, mocker: MockerFixture) -> None:
        routes = async_routes([SERVICE], 900, 1)
        routes[ORG_URL + "/jobs/j1"] = [make_response(200, {"status": "running"})]
        patch_routes(mocker, routes)
        mocker.patch("time.monotonic", side_effect=[0, 1, il_const.IL_JOB_TIMEOUT_SECONDS + 1])

        with pytest.raises(FwApiCallFailedError, match="did not finish"):
            read_services(mocker)

    @pytest.mark.parametrize(
        ("response", "message"),
        [
            (make_response(403), r"failed \(HTTP 403\)"),
            (make_response(200, {"a": 1}), "returned no list"),
            (make_response(200, "<html>"), "returned no JSON"),
        ],
    )
    def test_rejects_invalid_collection_answer(
        self, response: requests.Response, message: str, mocker: MockerFixture
    ) -> None:
        patch_routes(mocker, {ACTIVE_URL + "/services": [response]})

        with pytest.raises(FwApiCallFailedError, match=message):
            read_services(mocker)

    @pytest.mark.parametrize(("retry_after", "expected"), [(None, 1), ("0", 1), ("3", 3), ("30", 5), ("soon", 1)])
    def test_poll_interval(self, retry_after: str | None, expected: int) -> None:
        headers = {} if retry_after is None else {"Retry-After": retry_after}

        assert il_getter.get_poll_seconds(make_response(200, {}, headers)) == expected

    def test_policy_version_before_first_provisioning(self, mocker: MockerFixture) -> None:
        patch_routes(mocker, {ORG_URL + "/sec_policy": [make_list_response([])]})

        with il_getter.create_session(API_KEY) as session:
            assert il_getter.get_active_policy_version(session, BASE_URL, ORG_URL, API_KEY) is None
