import unittest.mock
from typing import Any

import pytest
import requests
from fw_modules.guardicoremanagementREST import gc_const, gc_getter
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from pytest_mock import MockerFixture

HTTP_REDIRECT_MIN = 300
HTTP_REDIRECT_MAX = 399
REDIRECT_LOCATION = "https://user:pw@elsewhere.example/api"


def build_response(
    payload: object, status_code: int = 200, headers: dict[str, str] | None = None
) -> unittest.mock.MagicMock:
    response = unittest.mock.MagicMock()
    response.json.return_value = payload
    response.status_code = status_code
    response.headers = headers or {}
    response.is_redirect = HTTP_REDIRECT_MIN <= status_code <= HTTP_REDIRECT_MAX
    if status_code >= 400:
        response.raise_for_status.side_effect = requests.exceptions.HTTPError(f"status {status_code}")
    return response


class TestLogin:
    def test_returns_access_token(self) -> None:
        session = unittest.mock.MagicMock()
        session.post.return_value = build_response({"access_token": "tok", "username": "u"})
        assert gc_getter.login(session, "https://gc", "u", "p") == "tok"
        assert session.post.call_args.args[0] == "https://gc" + gc_const.GC_AUTH_ENDPOINT

    def test_rejected_login_raises(self) -> None:
        session = unittest.mock.MagicMock()
        session.post.return_value = build_response({}, status_code=403)
        with pytest.raises(FwLoginFailedError):
            gc_getter.login(session, "https://gc", "u", "p")

    def test_redirect_is_not_followed(self) -> None:
        session = unittest.mock.MagicMock()
        session.post.return_value = build_response({}, status_code=302, headers={"Location": REDIRECT_LOCATION})

        with pytest.raises(
            FwLoginFailedError, match=r"HTTP 302 redirect to .*elsewhere\.example.* is not followed"
        ) as exc:
            gc_getter.login(session, "https://gc", "u", "p")

        assert "user:pw" not in str(exc.value)
        assert session.post.call_args.kwargs["allow_redirects"] is False

    def test_transport_error_hides_url_credentials(self) -> None:
        session = unittest.mock.MagicMock()
        session.post.side_effect = requests.exceptions.ProxyError("Cannot connect to proxy http://pu:pp@proxy:3128")

        with pytest.raises(FwLoginFailedError, match="Cannot connect to proxy") as exc:
            gc_getter.login(session, "https://gc", "u", "p")

        assert "pu:pp" not in str(exc.value)

    def test_missing_token_raises(self) -> None:
        session = unittest.mock.MagicMock()
        session.post.return_value = build_response({"id": "x"})
        with pytest.raises(FwLoginFailedError):
            gc_getter.login(session, "https://gc", "u", "p")


class TestPaging:
    def test_build_api_base_url(self) -> None:
        assert gc_getter.build_api_base_url("gc.example.com", 8443) == "https://gc.example.com:8443"
        assert gc_getter.build_api_base_url("gc.example.com", None) == "https://gc.example.com"

    def test_reads_all_pages(self, mocker: MockerFixture) -> None:
        mocker.patch.object(gc_const, "GC_PAGE_SIZE", 2)
        session = unittest.mock.MagicMock()
        session.get.side_effect = [
            build_response({"objects": [{"id": 1}, {"id": 2}], "total_count": 3}),
            build_response({"objects": [{"id": 3}, "noise"], "total_count": 3}),
        ]
        objects = gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_ASSETS, {"expand": "labels"})
        assert [obj["id"] for obj in objects] == [1, 2, 3]
        second_params: dict[str, Any] = session.get.call_args_list[1].kwargs["params"]
        assert second_params == {"start_at": 2, "max_results": 2, "expand": "labels"}

    def test_labels_and_rules_send_the_documented_and_the_legacy_paging_parameters(self, mocker: MockerFixture) -> None:
        mocker.patch.object(gc_const, "GC_PAGE_SIZE", 2)
        session = unittest.mock.MagicMock()
        session.get.side_effect = [
            build_response({"objects": [{"id": 1}, {"id": 2}], "total_count": 3}),
            build_response({"objects": [{"id": 3}], "total_count": 3}),
        ]
        gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABELS_AND_RULES)
        second_params: dict[str, Any] = session.get.call_args_list[1].kwargs["params"]
        assert second_params == {"start_at": 2, "offset": 2, "max_results": 2, "limit": 2}

    def test_page_of_objects_read_before_raises(self, mocker: MockerFixture) -> None:
        mocker.patch.object(gc_const, "GC_PAGE_SIZE", 2)
        session = unittest.mock.MagicMock()
        session.get.return_value = build_response({"objects": [{"id": 1}, {"id": 2}], "total_count": 5})
        with pytest.raises(FwApiCallFailedError, match="ignores the paging parameters"):
            gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABELS_AND_RULES)
        assert session.get.call_count == 2

    def test_objects_without_id_are_not_checked_for_repetition(self) -> None:
        seen_ids: set[str] = set()
        assert gc_getter.has_new_objects([{"name": "x"}], seen_ids)
        assert gc_getter.has_new_objects([{"name": "x"}], seen_ids)
        assert gc_getter.has_new_objects([{"id": "a"}], seen_ids)
        assert not gc_getter.has_new_objects([{"id": "a"}, {"name": "x"}], seen_ids)

    def test_stops_on_short_page_without_total(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.return_value = build_response({"objects": [{"id": 1}]})
        assert gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABEL_GROUPS) == [{"id": 1}]

    def test_short_page_does_not_end_paging_before_total(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.side_effect = [
            build_response({"objects": [{"id": 1}, {"id": 2}], "total": 3}),
            build_response({"objects": [{"id": 3}], "total": 3}),
        ]
        objects = gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABEL_GROUPS)
        assert [obj["id"] for obj in objects] == [1, 2, 3]
        assert session.get.call_args_list[1].kwargs["params"]["offset"] == 2

    def test_empty_page_ends_paging_below_total(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.side_effect = [
            build_response({"objects": [{"id": 1}], "total": 5}),
            build_response({"objects": [], "total": 5}),
        ]
        assert gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABEL_GROUPS) == [{"id": 1}]

    def test_endless_paging_is_stopped(self, mocker: MockerFixture) -> None:
        mocker.patch.object(gc_const, "GC_PAGE_SIZE", 1)
        mocker.patch.object(gc_const, "GC_MAX_PAGES", 3)
        session = unittest.mock.MagicMock()
        session.get.side_effect = [build_response({"objects": [{"id": page}]}) for page in range(3)]
        with pytest.raises(FwApiCallFailedError, match="exceeded 3 pages"):
            gc_getter.get_all_objects(session, "https://gc/x", gc_const.GC_PAGING_LABEL_GROUPS)

    def test_invalid_page_raises(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.return_value = build_response({"error": "x"})
        with pytest.raises(FwApiCallFailedError):
            gc_getter.get_page(session, "https://gc/x", {})
        session.get.return_value = build_response({}, status_code=500)
        with pytest.raises(FwApiCallFailedError):
            gc_getter.get_page(session, "https://gc/x", {})

    def test_redirect_of_page_is_not_followed(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.return_value = build_response({}, status_code=307, headers={"Location": REDIRECT_LOCATION})

        with pytest.raises(FwApiCallFailedError, match=r"HTTP 307 redirect to .*elsewhere\.example") as exc:
            gc_getter.get_page(session, "https://gc/x", {})

        assert "user:pw" not in str(exc.value)
        assert session.get.call_args.kwargs["allow_redirects"] is False

    def test_transport_error_of_page_hides_url_credentials(self) -> None:
        session = unittest.mock.MagicMock()
        session.get.side_effect = requests.exceptions.ProxyError("Cannot connect to proxy http://pu:pp@proxy:3128")

        with pytest.raises(FwApiCallFailedError, match="Cannot connect to proxy") as exc:
            gc_getter.get_page(session, "https://gc/x", {})

        assert "pu:pp" not in str(exc.value)

    def test_get_total(self) -> None:
        assert gc_getter.get_total({"total": 4}) == 4
        assert gc_getter.get_total({"total": "4"}) is None


class TestGetNativeConfig:
    def test_fetches_all_object_types(self, mocker: MockerFixture) -> None:
        session = unittest.mock.MagicMock()
        session.__enter__.return_value = session
        session.headers = {}
        mocker.patch.object(gc_getter.requests, "Session", return_value=session)
        mocker.patch.object(gc_getter, "login", return_value="tok")
        get_all = mocker.patch.object(gc_getter, "get_all_objects", side_effect=[[{"id": "l"}], [], [{"id": "a"}], []])

        native_config = gc_getter.get_native_config("https://gc", "u", "p")

        assert native_config == {"labels": [{"id": "l"}], "label_groups": [], "assets": [{"id": "a"}], "rules": []}
        assert session.headers["Authorization"] == "Bearer tok"
        paging_per_call = [call.args[2] for call in get_all.call_args_list]
        assert paging_per_call == [
            gc_const.GC_PAGING_LABELS_AND_RULES,
            gc_const.GC_PAGING_LABEL_GROUPS,
            gc_const.GC_PAGING_ASSETS,
            gc_const.GC_PAGING_LABELS_AND_RULES,
        ]
        assert get_all.call_args_list[0].kwargs == {
            "extra_params": {"criteria_limit": gc_const.GC_LABEL_CRITERIA_LIMIT}
        }
        assert get_all.call_args_list[2].kwargs == {"extra_params": {"expand": "labels"}}

    def test_warns_about_labels_read_without_all_their_criteria(self, mocker: MockerFixture) -> None:
        session = unittest.mock.MagicMock()
        session.__enter__.return_value = session
        session.headers = {}
        mocker.patch.object(gc_getter.requests, "Session", return_value=session)
        mocker.patch.object(gc_getter, "login", return_value="tok")
        cut_off_label: dict[str, Any] = {
            "id": "l",
            "key": "AppRole",
            "value": "AR1",
            "dynamic_criteria": [{"field": "numeric_ip_addresses", "op": "SUBNET", "argument": "10.0.0.0/24"}],
            "dynamic_criteria_counter": 1500,
        }
        mocker.patch.object(gc_getter, "get_all_objects", side_effect=[[cut_off_label], [], [], []])
        warning = mocker.patch.object(gc_getter.FWOLogger, "warning")

        gc_getter.get_native_config("https://gc", "u", "p")

        warning.assert_called_once()
        assert "1 of 1500 dynamic_criteria" in warning.call_args.args[0]
        assert "'AppRole: AR1'" in warning.call_args.args[0]


COMPLETE_OR_UNCOUNTED_LABELS: list[dict[str, Any]] = [
    {"dynamic_criteria": [{}, {}]},
    {"dynamic_criteria": [{}, {}], "dynamic_criteria_counter": 2},
    {"dynamic_criteria": [{}, {}], "dynamic_criteria_counter": 1},
    {"dynamic_criteria": [], "dynamic_criteria_counter": "many"},
    {"dynamic_criteria": [], "dynamic_criteria_counter": True},
]


class TestGetIncompleteCriteria:
    def test_names_the_lists_with_fewer_criteria_than_their_counter(self) -> None:
        label: dict[str, Any] = {
            "dynamic_criteria": [{}, {}],
            "dynamic_criteria_counter": 128,
            "static_criteria": [{}],
            "static_criteria_counter": 1,
            "implicit_criteria_counter": 3,
        }

        assert gc_getter.get_incomplete_criteria(label) == ["2 of 128 dynamic_criteria", "0 of 3 implicit_criteria"]

    @pytest.mark.parametrize("label", COMPLETE_OR_UNCOUNTED_LABELS)
    def test_complete_or_uncounted_lists_are_not_named(self, label: dict[str, Any]) -> None:
        assert gc_getter.get_incomplete_criteria(label) == []

    def test_complete_labels_raise_no_warning(self, mocker: MockerFixture) -> None:
        warning = mocker.patch.object(gc_getter.FWOLogger, "warning")

        gc_getter.warn_on_incomplete_criteria(
            [{"key": "k", "value": "v", "dynamic_criteria": [], "dynamic_criteria_counter": 0}]
        )

        warning.assert_not_called()

    @pytest.mark.parametrize(
        ("verify_certs", "expected"),
        [
            ("/etc/ssl/certs/ca-certificates.crt", "/etc/ssl/certs/ca-certificates.crt"),
            (True, True),
            (None, True),
            (False, False),
        ],
    )
    def test_session_keeps_the_certificate_setting(
        self, mocker: MockerFixture, verify_certs: bool | str | None, expected: bool | str
    ) -> None:
        session = unittest.mock.MagicMock()
        session.__enter__.return_value = session
        session.headers = {}
        mocker.patch.object(gc_getter.requests, "Session", return_value=session)
        mocker.patch.object(gc_getter.fwo_globals, "verify_certs", verify_certs)
        mocker.patch.object(gc_getter, "login", return_value="tok")
        mocker.patch.object(gc_getter, "get_all_objects", return_value=[])

        gc_getter.get_native_config("https://gc", "u", "p")

        assert session.verify == expected
