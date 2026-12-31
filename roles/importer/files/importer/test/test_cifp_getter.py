import json
from typing import Any
from unittest.mock import MagicMock

import pytest
import requests
from fw_modules.ciscofirepowerdomain7ff import cifp_const, cifp_getter
from fw_modules.ciscofirepowerdomain7ff.cifp_getter import FmcClient
from fw_modules.ciscofirepowerdomain7ff.cifp_mapping import FmcDomainRef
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

API_URL = "https://fmc.example.com:443"
DOMAINS_HEADER = json.dumps([{"name": "Global", "uuid": "g"}, {"name": "Global/Branch", "uuid": "b"}])
TOKEN_HEADERS = {"X-auth-access-token": "access-1", "X-auth-refresh-token": "refresh-1", "DOMAINS": DOMAINS_HEADER}


class FakeResponse:
    def __init__(self, status_code: int = 200, body: Any = None, headers: dict[str, str] | None = None) -> None:
        self.status_code = status_code
        self._body = body
        self.headers = headers or {}
        self.text = json.dumps(body) if body is not None else "not json"

    def json(self) -> Any:
        if self._body is None:
            raise requests.exceptions.JSONDecodeError("no json", "", 0)
        return self._body


def make_client(session: MagicMock | None = None) -> FmcClient:
    client = FmcClient(session or MagicMock(), API_URL + "/api")
    client.access_token = "access-1"  # noqa: S105 - test value
    client.refresh_token = "refresh-1"  # noqa: S105 - test value
    return client


def make_management(
    uid: str,
    devices: list[dict[str, Any]],
    is_super_manager: bool = False,
    sub_managers: list[Management] | None = None,
    domain_name: str | None = None,
) -> ManagementController:
    return ManagementController(
        mgm_id=1,
        uid=uid,
        devices=devices,
        device_info=DeviceInfo(
            name=uid,
            type_name=cifp_const.FMC_SUPER_MANAGEMENT_TYPE if is_super_manager else cifp_const.FMC_SUB_MANAGEMENT_TYPE,
        ),
        connection_info=ConnectionInfo(hostname="fmc.example.com", port=443),
        importer_hostname="",
        credential_info=CredentialInfo(import_user="api", secret="pw"),  # noqa: S106 - test value
        manager_info=ManagerInfo(is_super_manager=is_super_manager, sub_managers=sub_managers or []),
        domain_info=DomainInfo(domain_name=domain_name),
    )


def test_build_api_url() -> None:
    assert cifp_getter.build_api_url("fmc", 8443) == "https://fmc:8443/api"
    assert cifp_getter.build_api_url("fmc", None) == "https://fmc/api"


def test_parse_domains_header() -> None:
    assert cifp_getter.parse_domains_header(DOMAINS_HEADER) == [
        FmcDomainRef("g", "Global"),
        FmcDomainRef("b", "Global/Branch"),
    ]


@pytest.mark.parametrize("header", [None, "not json", "{}", json.dumps([{"name": "x"}])])
def test_parse_domains_header_failures(header: str | None) -> None:
    with pytest.raises(FwLoginFailedError):
        cifp_getter.parse_domains_header(header)


@pytest.mark.parametrize(("retry_after", "expected"), [("2", 2.0), ("600", 60.0), ("soon", 5.0), (None, 5.0)])
def test_get_retry_seconds(retry_after: str | None, expected: float) -> None:
    headers = {"Retry-After": retry_after} if retry_after else {}
    assert cifp_getter.get_retry_seconds(FakeResponse(headers=headers)) == expected  # type: ignore[arg-type]


def test_login_stores_tokens_and_returns_domains() -> None:
    session = MagicMock()
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)
    client = FmcClient(session, API_URL + "/api")

    domains = client.login("api", "pw")

    assert [domain.uid for domain in domains] == ["g", "b"]
    assert (client.access_token, client.refresh_token) == ("access-1", "refresh-1")
    call = session.post.call_args
    assert call.args[0] == API_URL + "/api/fmc_platform/v1/auth/generatetoken"
    assert call.kwargs["auth"] == ("api", "pw")
    assert call.kwargs["allow_redirects"] is False


@pytest.mark.parametrize(
    "post_result",
    [
        FakeResponse(status_code=401),
        FakeResponse(status_code=204, headers={"DOMAINS": DOMAINS_HEADER}),
        requests.exceptions.ConnectionError("https://api:pw@fmc"),
    ],
)
def test_login_failures(post_result: Any) -> None:
    session = MagicMock()
    session.post.side_effect = [post_result]
    client = FmcClient(session, API_URL + "/api")

    with pytest.raises(FwLoginFailedError) as error:
        client.login("api", "pw")
    assert "pw" not in str(error.value)


def test_get_refreshes_expired_token() -> None:
    session = MagicMock()
    session.get.side_effect = [FakeResponse(status_code=401), FakeResponse(body={"ok": True})]
    session.post.return_value = FakeResponse(
        status_code=204, headers={"X-auth-access-token": "access-2", "X-auth-refresh-token": "refresh-2"}
    )
    client = make_client(session)

    assert client.get_json(API_URL + "/x", {}) == {"ok": True}
    assert session.post.call_args.kwargs["headers"] == {
        "X-auth-access-token": "access-1",
        "X-auth-refresh-token": "refresh-1",
    }
    assert session.get.call_args.kwargs["headers"] == {"X-auth-access-token": "access-2"}


def test_refresh_is_limited() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(status_code=401)
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)

    with pytest.raises(FwLoginFailedError, match="refreshed"):
        make_client(session).get(API_URL + "/x", {})
    assert session.post.call_count == 3


@pytest.mark.parametrize("post_result", [FakeResponse(status_code=400), requests.exceptions.Timeout()])
def test_refresh_failures(post_result: Any) -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(status_code=401)
    session.post.side_effect = [post_result]

    with pytest.raises(FwLoginFailedError, match="refresh"):
        make_client(session).get(API_URL + "/x", {})


def test_get_waits_on_rate_limit(mocker: MockerFixture) -> None:
    sleep = mocker.patch.object(cifp_getter.time, "sleep")
    session = MagicMock()
    session.get.side_effect = [FakeResponse(status_code=429, headers={"Retry-After": "1"}), FakeResponse(body={})]

    assert make_client(session).get(API_URL + "/x", {}).status_code == 200
    sleep.assert_called_once_with(1.0)


def test_get_gives_up_after_rate_limit_retries(mocker: MockerFixture) -> None:
    mocker.patch.object(cifp_getter.time, "sleep")
    session = MagicMock()
    session.get.return_value = FakeResponse(status_code=429)

    with pytest.raises(FwApiCallFailedError, match="429"):
        make_client(session).get_json(API_URL + "/x", {})
    assert session.get.call_count == 6


@pytest.mark.parametrize(
    "get_result",
    [
        FakeResponse(status_code=500, body={}),
        FakeResponse(body=None),
        FakeResponse(body=[]),
        requests.exceptions.Timeout(),
    ],
)
def test_get_json_failures(get_result: Any) -> None:
    session = MagicMock()
    session.get.side_effect = [get_result]

    with pytest.raises(FwApiCallFailedError):
        make_client(session).get_json(API_URL + "/x", {})


def test_logout_revokes_token_and_ignores_errors() -> None:
    session = MagicMock()
    session.post.side_effect = requests.exceptions.ConnectionError()
    client = make_client(session)

    client.logout()
    client.logout()

    assert client.access_token == ""
    assert session.post.call_count == 1
    assert session.post.call_args.args[0] == API_URL + "/api/fmc_platform/v1/auth/revokeaccess"


def test_get_all_reads_pages() -> None:
    session = MagicMock()
    session.get.side_effect = [
        FakeResponse(body={"items": [{"id": "1"}, {"id": "2"}], "paging": {"count": 3}}),
        FakeResponse(body={"items": [{"id": "3"}], "paging": {"count": 3}}),
    ]

    items = make_client(session).get_all("dom/1", "object/hosts")

    assert [item["id"] for item in items] == ["1", "2", "3"]
    assert session.get.call_args_list[0].args[0] == API_URL + "/api/fmc_config/v1/domain/dom%2F1/object/hosts"
    assert session.get.call_args_list[1].kwargs["params"] == {"offset": 2, "limit": 1000, "expanded": "true"}


def test_get_all_accepts_an_empty_list_without_items() -> None:
    session = MagicMock()
    # the FMC leaves the items out of an empty list
    session.get.return_value = FakeResponse(body={"links": {}, "paging": {"offset": 0, "limit": 0, "count": 0}})

    assert make_client(session).get_all("g", "object/hosts") == []


INCOMPLETE_LISTS: list[tuple[list[dict[str, Any]], str]] = [
    ([{"items": [{"id": "1"}]}], "without item count"),
    ([{"items": [{"id": "1"}], "paging": {"count": "2"}}], "without item count"),
    ([{"links": {}}], "without item count"),
    ([{"items": [{"id": "1"}], "paging": {"count": 2}}, {"paging": {"count": 2}}], "ended after 1 of 2 items"),
    ([{"items": [{"id": "1"}, {"id": "2"}], "paging": {"count": 1}}], "more items than its count"),
    (
        [
            {"items": [{"id": "1"}], "paging": {"count": 3}},
            {"items": [{"id": "1"}, {"id": "2"}], "paging": {"count": 3}},
        ],
        "returned the item '1' twice",
    ),
    ([{"items": [{"id": "1"}, {"id": "1"}], "paging": {"count": 2}}], "returned the item '1' twice"),
    (
        [{"items": [{"id": "1"}], "paging": {"count": 2}}, {"paging": {"count": 1}}],
        "changed its item count from 2 to 1",
    ),
    (
        [{"items": [{"id": "1"}], "paging": {"count": 2}}, {"items": [{"id": "2"}], "paging": {"count": 3}}],
        "changed its item count from 2 to 3",
    ),
    ([{"items": {"id": "1"}, "paging": {"count": 1}}], "malformed items"),
    ([{"items": ["1"], "paging": {"count": 1}}], "malformed items"),
]


@pytest.mark.parametrize(("pages", "message"), INCOMPLETE_LISTS)
def test_get_all_rejects_incomplete_lists(pages: list[dict[str, Any]], message: str) -> None:
    session = MagicMock()
    session.get.side_effect = [FakeResponse(body=page) for page in pages]

    with pytest.raises(FwApiCallFailedError, match=message):
        make_client(session).get_all("g", "object/hosts")


def test_get_all_rejects_repeated_page() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(body={"items": [{"id": "1"}], "paging": {"count": 5}})

    with pytest.raises(FwApiCallFailedError, match="returned the item '1' twice"):
        make_client(session).get_all("g", "object/hosts")


def test_get_all_stops_after_max_pages(mocker: MockerFixture) -> None:
    mocker.patch.object(cifp_getter.cifp_const, "FMC_MAX_PAGES", 2)
    session = MagicMock()
    session.get.side_effect = [
        FakeResponse(body={"items": [{"id": "1"}], "paging": {"count": 5}}),
        FakeResponse(body={"items": [{"id": "2"}], "paging": {"count": 5}}),
    ]

    with pytest.raises(FwApiCallFailedError, match="exceeded"):
        make_client(session).get_all("g", "object/hosts")


def test_get_all_optional_resource_not_found() -> None:
    session = MagicMock()
    session.get.return_value = FakeResponse(status_code=404, body={})
    client = make_client(session)

    assert client.get_all("g", "object/fqdns", optional=True) == []
    with pytest.raises(FwApiCallFailedError, match="404"):
        client.get_all("g", "object/hosts")


def test_parse_items_rejects_unexpected_data() -> None:
    with pytest.raises(FwApiCallFailedError, match="unexpected FMC hosts"):
        cifp_getter.parse_items(cifp_getter.FmcNetworkObject, [{"id": "1"}], "hosts")


class FakeFmc:
    """Answers FMC GET calls from a resource map keyed by the url below the domain path."""

    def __init__(self, resources: dict[str, Any]) -> None:
        self.resources = resources
        self.requested: list[str] = []

    def get(self, url: str, **_: Any) -> FakeResponse:
        resource = url.split("/fmc_config/v1/domain/", 1)[1]
        self.requested.append(resource)
        answer = self.resources.get(resource, [])
        if isinstance(answer, dict):
            return FakeResponse(body=answer)
        return FakeResponse(body={"items": answer, "paging": {"count": len(answer)}})


BRANCH_RESOURCES: dict[str, Any] = {
    "b/object/hosts": [{"id": "h1", "name": "web", "type": "Host", "value": "10.0.0.1"}],
    "b/object/protocolportobjects": [
        {"id": "p1", "name": "HTTPS", "type": "ProtocolPortObject", "protocol": "TCP", "port": "443"}
    ],
    "b/object/securityzones": [{"id": "z1", "name": "inside", "type": "SecurityZone"}],
    "b/devices/devicerecords": [
        {"id": "d1", "name": "ftd-1", "accessPolicy": {"id": "pol-1", "name": "P1", "type": "AccessPolicy"}},
        {"id": "d2", "name": "ftd-2", "accessPolicy": {"id": "pol-1", "name": "P1", "type": "AccessPolicy"}},
        {"id": "d3", "name": "ftd-3"},
    ],
    "b/policy/accesspolicies/pol-1": {
        "id": "pol-1",
        "name": "P1",
        "type": "AccessPolicy",
        "metadata": {"domain": {"id": "g"}},
    },
    "b/policy/accesspolicies/pol-1/accessrules": [
        {"id": "r2", "name": "second", "action": "BLOCK", "metadata": {"ruleIndex": 2}},
        {"id": "r1", "name": "first", "action": "ALLOW", "metadata": {"ruleIndex": 1}},
    ],
}


def test_fetch_single_domain() -> None:
    fake_fmc = FakeFmc(BRANCH_RESOURCES)
    client = make_client(MagicMock(get=fake_fmc.get))
    management = make_management(
        "branch", [{"name": "ftd-1"}, {"name": "ftd-2"}, {"name": "ftd-3"}], domain_name="Branch"
    )

    native_config = cifp_getter.fetch_native_config(
        client, [FmcDomainRef("g", "Global"), FmcDomainRef("b", "Global/Branch")], management, False
    )

    assert not native_config.is_multi_domain
    domain = native_config.domains[0]
    assert (domain.domain_uid, [obj.id for obj in domain.network_objects]) == ("b", ["h1"])
    assert [zone.name for zone in domain.security_zones] == ["inside"]
    assert len(domain.access_policies) == 1
    policy = domain.access_policies[0]
    assert (policy.owner_domain_uid, [rule.id for rule in policy.rules]) == ("g", ["r1", "r2"])
    assert fake_fmc.requested.count("b/policy/accesspolicies/pol-1") == 1


def test_fetch_multi_domain_reads_global_objects_and_sub_domains() -> None:
    fake_fmc = FakeFmc(
        {**BRANCH_RESOURCES, "g/object/hosts": [{"id": "gh", "name": "g", "type": "Host", "value": "1.1.1.1"}]}
    )
    client = make_client(MagicMock(get=fake_fmc.get))
    branch = make_management("branch", [{"name": "ftd-1"}], domain_name="Global/Branch")
    fmc = make_management("fmc", [], is_super_manager=True, sub_managers=[branch])

    native_config = cifp_getter.fetch_native_config(
        client, [FmcDomainRef("g", "Global"), FmcDomainRef("b", "Global/Branch")], fmc, False
    )

    assert native_config.is_multi_domain
    assert [domain.domain_uid for domain in native_config.domains] == ["g", "b"]
    assert native_config.domains[0].devices == []
    assert "g/devices/devicerecords" not in fake_fmc.requested


def test_get_native_config_logs_out_after_failure(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)
    session.get.return_value = FakeResponse(status_code=500, body={})
    mocker.patch.object(cifp_getter.requests, "Session", return_value=session)

    with pytest.raises(FwApiCallFailedError):
        cifp_getter.get_native_config(make_management("branch", [], domain_name="Branch"), False)

    assert session.verify is True
    assert session.post.call_args.args[0].endswith("/auth/revokeaccess")


def test_new_token_after_refreshes_are_used_up() -> None:
    session = MagicMock()
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)
    session.get.side_effect = [FakeResponse(status_code=401)] * 4 + [FakeResponse(body={"ok": True})]
    client = FmcClient(session, API_URL + "/api")
    client.login("api", "pw")

    assert client.get_json(API_URL + "/x", {}) == {"ok": True}

    posted_urls = [call.args[0] for call in session.post.call_args_list]
    assert [url.rsplit("/", 1)[1] for url in posted_urls] == [
        "generatetoken",
        "refreshtoken",
        "refreshtoken",
        "refreshtoken",
        "generatetoken",
    ]
    assert (client.login_count, client.refresh_count) == (2, 0)


def test_new_tokens_are_limited() -> None:
    session = MagicMock()
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)
    session.get.return_value = FakeResponse(status_code=401)
    client = FmcClient(session, API_URL + "/api")
    client.login("api", "pw")

    with pytest.raises(FwLoginFailedError, match="refreshed"):
        client.get(API_URL + "/x", {})
    assert client.login_count == 4


def test_fetch_global_policies_reads_all_policies_of_the_global_domain() -> None:
    fake_fmc = FakeFmc(
        {
            "g/policy/accesspolicies": [
                {"id": "pol-g", "name": "G", "type": "AccessPolicy", "metadata": {"domain": {"id": "g"}}},
                {"id": "pol-x", "name": "X", "type": "AccessPolicy", "metadata": {"domain": {"id": "b"}}},
            ],
            "g/policy/accesspolicies/pol-g": {
                "id": "pol-g",
                "name": "G",
                "type": "AccessPolicy",
                "metadata": {"domain": {"id": "g"}},
            },
            "g/policy/accesspolicies/pol-x": {
                "id": "pol-x",
                "name": "X",
                "type": "AccessPolicy",
                "metadata": {"domain": {"id": "b"}},
            },
            "g/policy/accesspolicies/pol-g/accessrules": [{"id": "r1", "name": "r1", "action": "ALLOW"}],
        }
    )
    domain_config = cifp_getter.FmcDomainConfig(domain_uid="g", domain_name="Global")

    cifp_getter.fetch_global_policies(make_client(MagicMock(get=fake_fmc.get)), domain_config)

    assert [(policy.id, len(policy.rules)) for policy in domain_config.access_policies] == [("pol-g", 1)]
    # the policy of another domain is skipped before its rules are read
    assert "g/policy/accesspolicies/pol-x/accessrules" not in fake_fmc.requested


def test_build_api_url_brackets_ipv6_hosts() -> None:
    assert cifp_getter.build_api_url("fd00::1", 443) == "https://[fd00::1]:443/api"
    assert cifp_getter.build_api_url("[fd00::1]", None) == "https://[fd00::1]/api"


def test_refresh_rejected_with_401_generates_a_new_token() -> None:
    session = MagicMock()
    session.post.side_effect = [
        FakeResponse(status_code=204, headers=TOKEN_HEADERS),
        FakeResponse(status_code=401),
        FakeResponse(status_code=204, headers=TOKEN_HEADERS),
    ]
    session.get.side_effect = [FakeResponse(status_code=401), FakeResponse(body={"ok": True})]
    client = FmcClient(session, API_URL + "/api")
    client.login("api", "pw")

    assert client.get_json(API_URL + "/x", {}) == {"ok": True}
    assert client.login_count == 2


def test_logout_forgets_the_credentials() -> None:
    session = MagicMock()
    session.post.return_value = FakeResponse(status_code=204, headers=TOKEN_HEADERS)
    client = FmcClient(session, API_URL + "/api")
    client.login("api", "pw")
    client.logout()
    client.access_token = "still-set"  # noqa: S105 - test value
    client.refresh_count = 3
    session.get.return_value = FakeResponse(status_code=401)

    # without the credentials an expired token cannot be replaced by a new login
    with pytest.raises(FwLoginFailedError, match="refreshed"):
        client.get(API_URL + "/x", {})
    assert [call.args[0].rsplit("/", 1)[1] for call in session.post.call_args_list] == ["generatetoken", "revokeaccess"]


def test_sub_domain_skips_policies_read_for_the_global_domain() -> None:
    fake_fmc = FakeFmc(BRANCH_RESOURCES)
    client = make_client(MagicMock(get=fake_fmc.get))

    domain_config = cifp_getter.fetch_domain(
        client, FmcDomainRef("b", "Global/Branch"), [{"name": "ftd-1"}], frozenset({"pol-1"})
    )

    assert domain_config.access_policies == []
    assert "b/policy/accesspolicies/pol-1" not in fake_fmc.requested


@pytest.mark.parametrize(
    ("devices", "sub_manager_uid", "message"),
    [
        ([{"name": "ftd-1", "uid": "d1"}], "branch", "Cisco Firepower Domain"),
        ([], " ", "management 'branch' has no uid"),
        ([], "fmc", "share the uid 'fmc'"),
    ],
)
def test_wrong_super_manager_setup_fails_before_the_login(
    mocker: MockerFixture, devices: list[dict[str, Any]], sub_manager_uid: str, message: str
) -> None:
    session_class = mocker.patch.object(cifp_getter.requests, "Session")
    branch = make_management(sub_manager_uid, [], domain_name="Global/Branch")
    branch.name = "branch"
    fmc = make_management("fmc", devices, is_super_manager=True, sub_managers=[branch])

    with pytest.raises(FwoImporterError, match=message):
        cifp_getter.get_native_config(fmc, False)
    session_class.assert_not_called()


def test_global_policy_without_owner_in_the_list_is_read_before_its_rules() -> None:
    fake_fmc = FakeFmc(
        {
            "g/policy/accesspolicies": [
                {"id": "pol-g", "name": "G", "type": "AccessPolicy"},
                {"id": "pol-x", "name": "X", "type": "AccessPolicy"},
            ],
            "g/policy/accesspolicies/pol-g": {"id": "pol-g", "name": "G", "type": "AccessPolicy"},
            "g/policy/accesspolicies/pol-x": {
                "id": "pol-x",
                "name": "X",
                "type": "AccessPolicy",
                "metadata": {"domain": {"id": "b"}},
            },
            "g/policy/accesspolicies/pol-g/accessrules": [{"id": "r1", "name": "r1", "action": "ALLOW"}],
        }
    )
    domain_config = cifp_getter.FmcDomainConfig(domain_uid="g", domain_name="Global")

    cifp_getter.fetch_global_policies(make_client(MagicMock(get=fake_fmc.get)), domain_config)

    # a policy whose owner stays unknown counts as Global; one owned by a sub-domain is skipped without its rules
    assert [(policy.id, len(policy.rules)) for policy in domain_config.access_policies] == [("pol-g", 1)]
    assert "g/policy/accesspolicies/pol-x/accessrules" not in fake_fmc.requested


def test_errors_of_the_fmc_do_not_reveal_the_password_or_tokens(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    secret_headers = {
        "X-auth-access-token": "acc-SECRET",
        "X-auth-refresh-token": "ref-SECRET",
        "DOMAINS": DOMAINS_HEADER,
    }
    session.post.return_value = FakeResponse(status_code=204, headers=secret_headers)
    echoing_answer = FakeResponse(status_code=500)
    echoing_answer.text = "bad request: token acc-SECRET / refresh ref-SECRET / password Pw-SECRET"
    session.get.return_value = echoing_answer
    mocker.patch.object(cifp_getter.requests, "Session", return_value=session)
    management = make_management("branch", [], domain_name="Branch")
    management.secret = "Pw-SECRET"  # noqa: S105 - test value

    with pytest.raises(FwApiCallFailedError) as raised:
        cifp_getter.get_native_config(management, False)

    assert "SECRET" not in str(raised.value)
    assert "token *** / refresh *** / password ***" in str(raised.value)


def test_errors_of_the_fmc_do_not_reveal_an_escaped_password(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    session.post.return_value = FakeResponse(
        status_code=204, headers={"X-auth-access-token": "acc-1", "DOMAINS": DOMAINS_HEADER}
    )
    echoing_answer = FakeResponse(
        status_code=400, body={"error": {"messages": [{"description": "invalid password Pw&<SECRET>"}]}}
    )
    echoing_answer.text = '{"error":{"messages":[{"description":"invalid password Pw\\u0026\\u003cSECRET\\u003e"}]}}'
    session.get.return_value = echoing_answer
    mocker.patch.object(cifp_getter.requests, "Session", return_value=session)
    management = make_management("branch", [], domain_name="Branch")
    management.secret = "Pw&<SECRET>"  # noqa: S105 - test value

    with pytest.raises(FwApiCallFailedError) as raised:
        cifp_getter.get_native_config(management, False)

    assert "SECRET" not in str(raised.value)
    assert str(raised.value).endswith("HTTP status 400: invalid password ***")


def test_a_token_of_a_failed_login_is_revoked(mocker: MockerFixture) -> None:
    session = MagicMock()
    session.__enter__.return_value = session
    # a token, but no domains header
    session.post.return_value = FakeResponse(status_code=204, headers={"X-auth-access-token": "acc-1"})
    mocker.patch.object(cifp_getter.requests, "Session", return_value=session)

    with pytest.raises(FwLoginFailedError):
        cifp_getter.get_native_config(make_management("branch", [], domain_name="Branch"), False)

    assert [call.args[0].rsplit("/", 1)[1] for call in session.post.call_args_list] == ["generatetoken", "revokeaccess"]


def test_fmc_saved_without_super_manager_flag_fails_before_the_login(mocker: MockerFixture) -> None:
    session_class = mocker.patch.object(cifp_getter.requests, "Session")
    branch = make_management("branch", [], domain_name="Global/Branch")
    fmc = make_management("fmc", [], sub_managers=[branch])
    fmc.device_type_name = cifp_const.FMC_SUPER_MANAGEMENT_TYPE

    with pytest.raises(FwoImporterError, match="is not stored as super management"):
        cifp_getter.get_native_config(fmc, False)

    session_class.assert_not_called()
