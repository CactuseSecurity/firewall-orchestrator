from __future__ import annotations

from typing import TYPE_CHECKING, Any

import pytest
import requests

from scripts.customizing.provisioning.guardicore import guardicore_publish
from scripts.customizing.provisioning.guardicore.guardicore_lib import GuardicoreConfig

if TYPE_CHECKING:
    from collections.abc import Callable

    from _pytest.monkeypatch import MonkeyPatch
    from typing_extensions import Self

TEST_GUARDICORE_TOKEN = (
    "guardicore_token_for_tests"  # This is a dummy token for testing purposes only. It does not grant any access.
)
HTTP_OK = 200
HTTP_BAD_REQUEST = 400
HTTP_SERVER_ERROR = 500
REVISION_NUMBER = 22
REVISIONS_URL = "https://gc.local/api/v4.0/visibility/policy/revisions"
RULES_URL = "https://gc.local/api/v4.0/visibility/policy/rules"
LABEL_GROUPS_URL = "https://gc.local/api/v4.0/label-groups"
UNKNOWN_RULESETS_FIELD: dict[str, Any] = {"message": {"json": {"rulesets": ["Unknown field."]}}}


class PublishTestError(Exception):
    """Raised by the code under test, as the scripts pass their own error class."""


class FakeResponse:
    def __init__(self, payload: Any = None, status_code: int = HTTP_OK) -> None:
        self.payload = payload
        self.status_code = status_code

    def raise_for_status(self) -> None:
        if self.status_code >= HTTP_BAD_REQUEST:
            raise requests.HTTPError(f"{self.status_code} error")

    def json(self) -> Any:
        if self.payload is None:
            raise ValueError("no JSON")
        return self.payload


class FakeSession:
    """Records the calls and answers the publishes with the given handler and the lists with the given objects."""

    def __init__(
        self,
        publish: Callable[[dict[str, Any]], FakeResponse],
        lists: dict[str, list[FakeResponse]] | None = None,
    ) -> None:
        self.headers: dict[str, Any] = {}
        self.verify: bool | str = True
        self.posts: list[dict[str, Any]] = []
        self.gets: list[tuple[str, dict[str, Any]]] = []
        self._publish = publish
        self._lists = lists or {}

    def __enter__(self) -> Self:
        return self

    def __exit__(self, *_: object) -> None:
        return None

    def post(self, endpoint: str, json: dict[str, Any], timeout: int) -> FakeResponse:
        del timeout
        assert endpoint == REVISIONS_URL
        self.posts.append(json)
        return self._publish(json)

    def get(self, url: str, params: dict[str, Any], timeout: int) -> FakeResponse:
        del timeout
        self.gets.append((url, params))
        pages = self._lists.get(url, [])
        page_index = sum(1 for called_url, _ in self.gets if called_url == url) - 1
        return pages[page_index] if page_index < len(pages) else FakeResponse({"objects": []})


def centra_v51(answer: Any = None) -> Callable[[dict[str, Any]], FakeResponse]:
    """A Centra that rejects the rulesets field and publishes all changes without it."""

    def publish(payload: dict[str, Any]) -> FakeResponse:
        if "rulesets" in payload:
            return FakeResponse(UNKNOWN_RULESETS_FIELD, HTTP_BAD_REQUEST)
        return FakeResponse(answer if answer is not None else {"revision": REVISION_NUMBER})

    return publish


def object_list(*objects: dict[str, Any]) -> list[FakeResponse]:
    return [FakeResponse({"objects": list(objects), "total_count": len(objects)})]


def rule(ruleset: str | None, state: str | None = "CREATED") -> dict[str, Any]:
    result: dict[str, Any] = {"id": f"r-{ruleset}"}
    if ruleset is not None:
        result["ruleset_name"] = ruleset
    if state is not None:
        result["state"] = state
    return result


def install(monkeypatch: MonkeyPatch, session: FakeSession) -> None:
    monkeypatch.setattr(guardicore_publish.requests, "Session", lambda: session)


def publish(rulesets: list[str] | None = None) -> guardicore_publish.GuardicoreRevision:
    config = GuardicoreConfig(
        base_url="https://gc.local/", token=TEST_GUARDICORE_TOKEN, verify_ssl=True, timeout_seconds=5
    )
    return guardicore_publish.publish_guardicore_revision(config, rulesets or ["APP-1"], "comment", PublishTestError)


def test_publish_restricts_the_revision_to_the_rulesets(monkeypatch: MonkeyPatch):
    session = FakeSession(lambda _payload: FakeResponse({"revision": REVISION_NUMBER}))
    install(monkeypatch, session)

    revision = publish(["APP-1", "APP-2"])

    assert revision == guardicore_publish.GuardicoreRevision(REVISION_NUMBER, published_all_changes=False)
    assert session.posts == [{"comments": "comment", "rulesets": ["APP-1", "APP-2"]}]
    assert session.headers["Authorization"] == f"Bearer {TEST_GUARDICORE_TOKEN}"
    assert session.gets == []


def test_publish_without_rulesets_field_publishes_all_if_only_own_rulesets_have_changes(monkeypatch: MonkeyPatch):
    session = FakeSession(
        centra_v51(),
        {
            RULES_URL: object_list(rule("app-1", "MODIFIED"), rule("OTHER", "UNCHANGED")),
            LABEL_GROUPS_URL: object_list({"id": "lg-1", "name": "Web", "state": "UNCHANGED"}),
        },
    )
    install(monkeypatch, session)

    revision = publish()

    assert revision == guardicore_publish.GuardicoreRevision(REVISION_NUMBER, published_all_changes=True)
    assert session.posts == [{"comments": "comment", "rulesets": ["APP-1"]}, {"comments": "comment"}]
    assert session.gets == [
        (RULES_URL, {"start_at": 0, "offset": 0, "max_results": 1000, "limit": 1000}),
        (LABEL_GROUPS_URL, {"offset": 0, "limit": 1000}),
    ]


@pytest.mark.parametrize("state", ["CREATED", "MODIFIED", "DELETED", None])
def test_publish_without_rulesets_field_fails_on_changes_in_other_rulesets(monkeypatch: MonkeyPatch, state: str | None):
    session = FakeSession(centra_v51(), {RULES_URL: object_list(rule("APP-1"), rule("OTHER", state))})
    install(monkeypatch, session)

    with pytest.raises(PublishTestError, match=r"unpublished changes in the rulesets OTHER\. Publish or discard"):
        publish()

    assert len(session.posts) == 1


def test_publish_without_rulesets_field_names_rules_without_ruleset_and_label_groups(monkeypatch: MonkeyPatch):
    session = FakeSession(
        centra_v51(),
        {
            RULES_URL: object_list(rule(None)),
            LABEL_GROUPS_URL: object_list(
                {"id": "lg-1", "state": "CREATED"}, {"id": "lg-2", "name": "Db", "state": "MODIFIED"}
            ),
        },
    )
    install(monkeypatch, session)

    with pytest.raises(PublishTestError, match=r"in the rulesets \(no ruleset\) and the label groups Db, lg-1\."):
        publish()


def test_publish_rejected_for_another_reason_fails_without_fallback(monkeypatch: MonkeyPatch):
    session = FakeSession(
        lambda _payload: FakeResponse({"message": {"json": {"comments": ["Too long."]}}}, HTTP_BAD_REQUEST)
    )
    install(monkeypatch, session)

    with pytest.raises(PublishTestError, match="Guardicore publish failed"):
        publish()

    assert len(session.posts) == 1
    assert session.gets == []


@pytest.mark.parametrize("answer", ["no json", [], {"message": "text"}, {"message": {"json": "text"}}])
def test_rejects_rulesets_field_reads_only_validation_errors_of_the_field(answer: Any):
    response = FakeResponse(None if answer == "no json" else answer, HTTP_BAD_REQUEST)

    assert guardicore_publish.rejects_rulesets_field(response) is False  # pyright: ignore[reportArgumentType]


def test_publish_fails_on_a_failed_list(monkeypatch: MonkeyPatch):
    session = FakeSession(centra_v51(), {RULES_URL: [FakeResponse({}, HTTP_SERVER_ERROR)]})
    install(monkeypatch, session)

    with pytest.raises(PublishTestError, match=r"Reading /api/v4\.0/visibility/policy/rules failed"):
        publish()


def test_publish_fails_on_a_failed_call(monkeypatch: MonkeyPatch):
    def broken(_payload: dict[str, Any]) -> FakeResponse:
        raise requests.ConnectionError("unreachable")

    install(monkeypatch, FakeSession(broken))

    with pytest.raises(PublishTestError, match="unreachable"):
        publish()


def test_list_is_paged_until_the_total(monkeypatch: MonkeyPatch):
    first_page = FakeResponse({"objects": [rule("APP-1", "UNCHANGED")], "total": 2})
    second_page = FakeResponse({"objects": [rule("OTHER", "UNCHANGED")], "total": 2})
    session = FakeSession(centra_v51(answer={}), {RULES_URL: [first_page, second_page]})
    install(monkeypatch, session)

    revision = publish()

    assert revision == guardicore_publish.GuardicoreRevision(None, published_all_changes=True)
    assert [params["start_at"] for url, params in session.gets if url == RULES_URL] == [0, 1]


def test_list_stops_after_the_page_limit(monkeypatch: MonkeyPatch):
    endless = [
        FakeResponse({"objects": [rule("APP-1", "UNCHANGED")], "total": 10**9})
    ] * guardicore_publish.GUARDICORE_MAX_PAGES
    install(monkeypatch, FakeSession(centra_v51(), {RULES_URL: endless}))

    with pytest.raises(PublishTestError, match="did not end after 100 pages"):
        publish()


@pytest.mark.parametrize(
    ("page", "expected"),
    [(None, None), ({"total": True}, None), ({"total_count": 3, "total": 5}, 3), ({"total": 5}, 5)],
)
def test_total_of(page: Any, expected: int | None):
    assert guardicore_publish.total_of(page) == expected


@pytest.mark.parametrize(
    ("page_count", "read_count", "total", "expected"),
    [(0, 0, None, True), (1, 1, 2, False), (1, 2, 2, True), (999, 999, None, True), (1000, 1000, None, False)],
)
def test_is_last_page(page_count: int, read_count: int, total: int | None, expected: bool):
    assert guardicore_publish.is_last_page(page_count, read_count, total) is expected


def test_page_objects_of_ignores_other_shapes():
    assert guardicore_publish.page_objects_of({"objects": {"id": 1}}) == []
    assert guardicore_publish.page_objects_of([]) == []
