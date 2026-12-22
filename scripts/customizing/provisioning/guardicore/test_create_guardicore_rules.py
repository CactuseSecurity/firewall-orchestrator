from __future__ import annotations

import logging
import sys
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from types import SimpleNamespace
from typing import TYPE_CHECKING, Any

import pytest

if TYPE_CHECKING:
    from collections.abc import Callable
    from types import ModuleType, TracebackType

    from _pytest.monkeypatch import MonkeyPatch
    from typing_extensions import Self

EXPECTED_PROTOCOL_PAYLOADS = 2
EXPECTED_PUBLISH_TIMEOUT = 15
REVISION_NUMBER = 21
EXPECTED_SECOND_OFFSET = 2
EXPECTED_PAGINATED_LABEL_COUNT = 3
TEST_GUARDICORE_TOKEN = (
    "guardicore_token_for_tests"  # This is a dummy token for testing purposes only. It does not grant any access.
)


class StaticJsonResponse:
    status_code: int = 200

    def __init__(self, payload: dict[str, Any] | None = None) -> None:
        self.payload = payload or {}

    def raise_for_status(self) -> None:
        return None

    def json(self) -> dict[str, Any]:
        return self.payload


class SessionStub:
    def __init__(
        self,
        get_handler: Callable[..., StaticJsonResponse] | None = None,
        post_handler: Callable[..., StaticJsonResponse] | None = None,
    ) -> None:
        self.headers: dict[str, Any] = {}
        self.verify = True
        self._get_handler = get_handler
        self._post_handler = post_handler

    def __enter__(self) -> Self:
        return self

    def __exit__(
        self,
        exc_type: type[BaseException] | None,
        exc: BaseException | None,
        tb: TracebackType | None,
    ) -> None:
        return None

    def get(self, _endpoint: str, **kwargs: Any) -> StaticJsonResponse:
        if self._get_handler is None:
            return StaticJsonResponse()
        return self._get_handler(kwargs)

    def post(self, endpoint: str, json: Any, timeout: int) -> StaticJsonResponse:
        if self._post_handler is None:
            return StaticJsonResponse()
        return self._post_handler(endpoint, json, timeout)


def load_module() -> ModuleType:
    module_path = Path(__file__).with_name("create_guardicore_rules.py")
    spec = spec_from_file_location("create_guardicore_rules", module_path)
    assert spec is not None
    assert spec.loader is not None
    module = module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def install_session_stub(
    monkeypatch: MonkeyPatch,
    module: ModuleType,
    *,
    get_handler: Any = None,
    post_handler: Any = None,
) -> SessionStub:
    session = SessionStub(get_handler=get_handler, post_handler=post_handler)
    monkeypatch.setattr(module.requests, "Session", lambda: session)
    return session


def build_guardicore_config(module: ModuleType, timeout_seconds: int = 5) -> Any:
    return module.GuardicoreConfig(
        base_url="https://gc.local",
        token=TEST_GUARDICORE_TOKEN,
        verify_ssl=True,
        timeout_seconds=timeout_seconds,
    )


def build_label_list_payload(*objects: dict[str, Any]) -> dict[str, Any]:
    return {"objects": list(objects), "total_count": len(objects)}


def assert_single_label_map_result(
    stats: Any,
    approle_map: dict[str, list[str]],
    *,
    full_value: str,
    role_id: str,
    role_name: str,
    label_id: str,
    include_full_value_key: bool = False,
) -> None:
    assert approle_map == {full_value: [label_id]}
    assert role_id not in approle_map
    assert role_name not in approle_map
    assert stats.total_approle_labels == 1
    assert stats.unique_role_name_keys == 1
    assert stats.unique_role_id_keys == 1
    assert stats.approle_candidates_seen == 1
    if include_full_value_key:
        assert stats.unique_full_value_keys == 1
        assert stats.pages_fetched == 1
        assert stats.raw_label_objects_seen == 1
        assert stats.label_candidates_seen == 1


def fetch_approle_map_for_payload(
    monkeypatch: MonkeyPatch,
    module: ModuleType,
    *objects: dict[str, Any],
) -> tuple[dict[str, list[str]], Any]:
    def get_handler(_kwargs: dict[str, Any]) -> StaticJsonResponse:
        return StaticJsonResponse(build_label_list_payload(*objects))

    install_session_stub(
        monkeypatch,
        module,
        get_handler=get_handler,
    )
    return module.fetch_guardicore_approle_map(build_guardicore_config(module), module.GuardicoreRuleProvisioningError)


def test_resolve_approle_labels_returns_ids_and_missing_labels():
    module = load_module()
    connection_approles = [
        {"nwgroup": {"name": "Role-A", "id_string": "AR-001", "owner": {"name": "App", "app_id_external": "APP-1"}}},
        {"nwgroup": {"name": "Role-B", "id_string": "AR-002", "owner": None}},
        {"nwgroup": {"name": "Role-Missing", "id_string": "AR-404"}},
        {"nwgroup": {"name": "", "id_string": "AR-405"}},
    ]
    approle_map = {
        "App (APP-1) - Role-A (AR-001)": ["id-a1"],
        "Role-B (AR-002)": ["id-b1", "id-b1"],
        "AR-404": ["id-by-id-string"],
        "Role-Missing": ["id-by-name"],
    }

    result = module.resolve_approle_labels(connection_approles, approle_map)

    assert result.label_ids == ["id-a1", "id-b1"]
    assert result.missing_labels == ["(id: AR-405)", "Role-Missing (AR-404)"]
    assert result.ambiguous_labels == []


def build_payments_and_attacker_label_map() -> dict[str, list[str]]:
    return {
        "Payments (APP-1001) - DB (AR1001-001)": ["gc-B"],
        "Attacker (APP-2002) - AR1001-001 (AR2002-001)": ["gc-A"],
        "Attacker (APP-2002) - NA1001-001 (AR2002-002)": ["gc-A2"],
        "Attacker (APP-2002) - Payments only (AR2002-003)": ["gc-A3"],
        "Common Area (NA1001-001)": ["gc-area"],
    }


PAYMENTS_OWNER = {"name": "Payments", "app_id_external": "APP-1001"}


@pytest.mark.parametrize(
    ("nwgroup", "expected_label_ids"),
    [
        ({"name": "DB", "id_string": "AR1001-001", "owner": PAYMENTS_OWNER}, ["gc-B"]),
        ({"name": "Common Area", "id_string": "NA1001-001", "owner": None}, ["gc-area"]),
    ],
)
def test_resolve_approle_labels_ignores_labels_of_other_owners_named_like_the_group(
    nwgroup: dict[str, Any], expected_label_ids: list[str]
):
    module = load_module()

    result = module.resolve_approle_labels([{"nwgroup": nwgroup}], build_payments_and_attacker_label_map())

    assert result.label_ids == expected_label_ids
    assert result.missing_labels == []


def test_resolve_approle_labels_does_not_fall_back_to_a_name_of_another_owner():
    module = load_module()
    nwgroup = {"name": "Payments only", "id_string": "AR1001-999", "owner": PAYMENTS_OWNER}

    result = module.resolve_approle_labels([{"nwgroup": nwgroup}], build_payments_and_attacker_label_map())

    assert result.label_ids == []
    assert result.missing_labels == ["Payments (APP-1001) - Payments only (AR1001-999)"]


def test_build_rule_payload_skips_a_connection_with_an_ambiguous_label():
    module = load_module()
    connection = {
        "id": 160,
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "services": [{"service": {"port": 443, "port_end": 443, "protocol": {"name": "tcp"}}}],
        "service_groups": [],
    }
    approle_map = {"SrcRole (AR-SRC)": ["src-id"], "DstRole (AR-DST)": ["dst-id-1", "dst-id-2"]}

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.payloads == []
    assert result.skip_reason is not None
    assert "ambiguous" in result.skip_reason
    assert "DstRole (AR-DST)" in result.skip_reason


def test_build_rule_payload_collects_ports_ranges_and_protocols():
    module = load_module()
    connection = {
        "id": 101,
        "owner": {"app_id_external": "APP-101", "name": "NeMo"},
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "services": [
            {
                "service": {
                    "port": 80,
                    "port_end": 80,
                    "protocol": {"name": "tcp"},
                }
            },
            {
                "service": {
                    "port": 53,
                    "port_end": 53,
                    "protocol": {"name": "udp"},
                }
            },
        ],
        "service_groups": [
            {
                "service_group": {
                    "services": [
                        {
                            "service": {
                                "port": 2000,
                                "port_end": 3000,
                                "protocol": {"name": "tcp"},
                            }
                        }
                    ]
                }
            }
        ],
    }
    approle_map = {
        "SrcRole (AR-SRC)": ["src-id"],
        "DstRole (AR-DST)": ["dst-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.skip_reason is None
    assert len(result.payloads) == EXPECTED_PROTOCOL_PAYLOADS
    payload_by_protocol = {payload["ip_protocols"][0]: payload for payload in result.payloads}
    tcp_payload = payload_by_protocol["TCP"]
    udp_payload = payload_by_protocol["UDP"]

    assert tcp_payload["ruleset_name"] == "FWOA101 FWOC101"
    assert udp_payload["ruleset_name"] == "FWOA101 FWOC101"
    assert tcp_payload["ports"] == [80]
    assert tcp_payload["port_ranges"] == [{"start": 2000, "end": 3000}]
    assert udp_payload["ports"] == [53]
    assert udp_payload["port_ranges"] == []
    assert tcp_payload["source"]["labels"]["or_labels"] == [{"and_labels": ["src-id"]}]
    assert tcp_payload["destination"]["labels"]["or_labels"] == [{"and_labels": ["dst-id"]}]


def test_build_rule_payload_omits_ports_for_icmp():
    module = load_module()
    connection = {
        "id": 150,
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "services": [
            {
                "service": {
                    "port": None,
                    "port_end": None,
                    "proto_id": 1,
                    "protocol": {"name": None},
                }
            }
        ],
        "service_groups": [],
    }
    approle_map = {
        "SrcRole (AR-SRC)": ["src-id"],
        "DstRole (AR-DST)": ["dst-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.skip_reason is None
    assert len(result.payloads) == 1
    payload = result.payloads[0]
    assert payload["ip_protocols"] == ["ICMP"]
    assert "ports" not in payload
    assert "port_ranges" not in payload


def test_build_guardicore_ruleset_name_falls_back_without_owner():
    module = load_module()

    ruleset_name = module.build_guardicore_ruleset_name({"id": 42})

    assert ruleset_name == "FWOC42"


def test_strip_app_id_prefix_removes_leading_prefix_until_first_digit():
    module = load_module()

    assert module.strip_app_id_prefix("APP-5630") == "5630"
    assert module.strip_app_id_prefix("A_42") == "42"
    assert module.strip_app_id_prefix("5630") == "5630"


def test_build_rule_payload_uses_used_interface_for_empty_connection_objects():
    module = load_module()
    connection = {
        "id": 301,
        "source_approles": [],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "services": [],
        "service_groups": [],
        "used_interface": {
            "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
            "services": [{"service": {"port": 443, "port_end": 443, "protocol": {"name": "tcp"}}}],
            "service_groups": [],
        },
    }
    approle_map = {
        "SrcRole (AR-SRC)": ["src-id"],
        "DstRole (AR-DST)": ["dst-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.skip_reason is None
    assert len(result.payloads) == 1
    payload = result.payloads[0]
    assert payload["ip_protocols"] == ["TCP"]
    assert payload["ports"] == [443]
    assert payload["source"]["labels"]["or_labels"] == [{"and_labels": ["src-id"]}]
    assert payload["destination"]["labels"]["or_labels"] == [{"and_labels": ["dst-id"]}]


def test_build_rule_payload_uses_source_areas_for_networkarea_labels():
    module = load_module()
    connection = {
        "id": 302,
        "source_approles": [],
        "source_areas": [{"nwgroup": {"name": "Area Src", "id_string": "NA-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "destination_areas": [],
        "services": [{"service": {"port": 443, "port_end": 443, "protocol": {"name": "tcp"}}}],
        "service_groups": [],
    }
    approle_map = {
        "Area Src (NA-SRC)": ["src-na-id"],
        "DstRole (AR-DST)": ["dst-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.skip_reason is None
    assert len(result.payloads) == 1
    payload = result.payloads[0]
    assert payload["source"]["labels"]["or_labels"] == [{"and_labels": ["src-na-id"]}]
    assert payload["destination"]["labels"]["or_labels"] == [{"and_labels": ["dst-id"]}]


def test_build_rule_payload_skips_esp_protocol():
    module = load_module()
    connection = {
        "id": 151,
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "DstRole", "id_string": "AR-DST"}}],
        "services": [
            {
                "service": {
                    "port": None,
                    "port_end": None,
                    "protocol": {"name": "esp"},
                }
            }
        ],
        "service_groups": [],
    }
    approle_map = {
        "SrcRole (AR-SRC)": ["src-id"],
        "DstRole (AR-DST)": ["dst-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.payloads == []
    assert result.skip_reason == "unsupported Guardicore ip_protocols: ['ESP']"


def test_build_rule_payload_skips_when_approle_label_is_missing():
    module = load_module()
    connection = {
        "id": 202,
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "MissingRole", "id_string": "AR-MISSING"}}],
        "services": [],
        "service_groups": [],
    }
    approle_map = {
        "SrcRole (AR-SRC)": ["src-id"],
    }

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.payloads == []
    assert (
        result.skip_reason
        == "missing Guardicore AppRole/NetworkArea labels: source=[], destination=['MissingRole (AR-MISSING)']"
    )


def test_build_rule_payload_skips_with_source_destination_identifiers_when_label_sets_empty():
    module = load_module()
    connection = {
        "id": 203,
        "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
        "destination_approles": [],
        "services": [],
        "service_groups": [],
    }
    approle_map: dict[str, list[str]] = {}

    result = module.build_rule_payload(
        connection=connection,
        approle_id_map=approle_map,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
    )

    assert result.payloads == []
    assert (
        result.skip_reason
        == "missing Guardicore AppRole/NetworkArea labels: source=['SrcRole (AR-SRC)'], destination=[]"
    )


def test_build_missing_approle_warning_details_contains_all_approles_and_connection_json():
    module = load_module()
    connection = {
        "id": 4475,
        "name": "DEV - Admin Zugriff to NeMo Entwicklungsumgebung",
        "source_approles": [
            {"nwgroup": {"name": "Admin Role", "id_string": "AR-ADMIN-1"}},
            {"nwgroup": {"name": "Admin Role 2", "id_string": "AR-ADMIN-2"}},
        ],
        "destination_approles": [
            {"nwgroup": {"name": "NeMo Entwicklung", "id_string": "AR5005630-006"}},
        ],
    }

    details = module.build_missing_approle_warning_details(connection)

    assert "all_source_approles=['Admin Role (AR-ADMIN-1)', 'Admin Role 2 (AR-ADMIN-2)']" in details
    assert "all_destination_approles=['NeMo Entwicklung (AR5005630-006)']" in details
    assert '"id": 4475' in details
    assert '"name": "DEV - Admin Zugriff to NeMo Entwicklungsumgebung"' in details


def test_fetch_guardicore_approle_map_maps_only_the_full_value(monkeypatch: MonkeyPatch):
    module = load_module()
    approle_map, stats = fetch_approle_map_for_payload(
        monkeypatch,
        module,
        {
            "id": "label-1",
            "key": "AppRole",
            "value": "My App (APP-1) - NeMo-All_Nemo_Servers (AR-1234)",
        },
    )

    assert_single_label_map_result(
        stats,
        approle_map,
        full_value="My App (APP-1) - NeMo-All_Nemo_Servers (AR-1234)",
        role_id="AR-1234",
        role_name="NeMo-All_Nemo_Servers",
        label_id="label-1",
        include_full_value_key=True,
    )


def test_fetch_guardicore_approle_map_reads_nested_label_shape(monkeypatch: MonkeyPatch):
    module = load_module()
    approle_map, stats = fetch_approle_map_for_payload(
        monkeypatch,
        module,
        {
            "label": {
                "id": "label-2",
                "key": "AppRole:",
                "value": "NeMo (APP-5630) - NeMo Entwicklung (AR5005630-006)",
            }
        },
    )

    assert_single_label_map_result(
        stats,
        approle_map,
        full_value="NeMo (APP-5630) - NeMo Entwicklung (AR5005630-006)",
        role_id="AR5005630-006",
        role_name="NeMo Entwicklung",
        label_id="label-2",
    )


def test_fetch_guardicore_approle_map_accepts_spaced_approle_key(monkeypatch: MonkeyPatch):
    module = load_module()
    approle_map, stats = fetch_approle_map_for_payload(
        monkeypatch,
        module,
        {
            "id": "label-3",
            "key": "App Role",
            "value": "NeMo (APP-5630) - NeMo Entwicklung (AR5005630-006)",
        },
    )

    assert_single_label_map_result(
        stats,
        approle_map,
        full_value="NeMo (APP-5630) - NeMo Entwicklung (AR5005630-006)",
        role_id="AR5005630-006",
        role_name="NeMo Entwicklung",
        label_id="label-3",
    )


def test_fetch_guardicore_approle_map_accepts_networkarea_key(monkeypatch: MonkeyPatch):
    module = load_module()
    approle_map, stats = fetch_approle_map_for_payload(
        monkeypatch,
        module,
        {
            "id": "label-na-1",
            "key": "NetworkArea",
            "value": "NeMo (APP-5630) - NeMo Entwicklung (NA5005630-006)",
        },
    )

    assert_single_label_map_result(
        stats,
        approle_map,
        full_value="NeMo (APP-5630) - NeMo Entwicklung (NA5005630-006)",
        role_id="NA5005630-006",
        role_name="NeMo Entwicklung",
        label_id="label-na-1",
    )


def test_fetch_guardicore_approle_map_raises_the_given_error_on_a_failed_label_query(monkeypatch: MonkeyPatch):
    module = load_module()

    def get_handler(_kwargs: dict[str, Any]) -> StaticJsonResponse:
        raise module.requests.exceptions.ConnectionError("unreachable")

    install_session_stub(monkeypatch, module, get_handler=get_handler)
    with pytest.raises(module.GuardicoreRuleProvisioningError, match="Guardicore label query failed: unreachable"):
        module.fetch_guardicore_approle_map(build_guardicore_config(module), module.GuardicoreRuleProvisioningError)


def test_fetch_guardicore_approle_map_paginates_without_total_count(monkeypatch: MonkeyPatch):
    module = load_module()

    def get_handler(kwargs: dict[str, Any]) -> StaticJsonResponse:
        params = kwargs["params"]
        offset = params["start_at"]
        if offset == 0:
            return StaticJsonResponse(
                {
                    "objects": [
                        {"id": "label-1", "key": "AppRole", "value": "App A (APP-1) - Role A (AR-1)"},
                        {"id": "label-2", "key": "AppRole", "value": "App B (APP-2) - Role B (AR-2)"},
                    ]
                }
            )
        if offset == EXPECTED_SECOND_OFFSET:
            return StaticJsonResponse(
                {
                    "objects": [
                        {"id": "label-3", "key": "AppRole", "value": "App C (APP-3) - Role C (AR-3)"},
                    ]
                }
            )
        return StaticJsonResponse({"objects": []})

    install_session_stub(monkeypatch, module, get_handler=get_handler)
    approle_map, stats = module.fetch_guardicore_approle_map(
        build_guardicore_config(module), module.GuardicoreRuleProvisioningError
    )

    assert approle_map == {
        "App A (APP-1) - Role A (AR-1)": ["label-1"],
        "App B (APP-2) - Role B (AR-2)": ["label-2"],
        "App C (APP-3) - Role C (AR-3)": ["label-3"],
    }
    assert stats.total_approle_labels == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.unique_role_name_keys == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.unique_role_id_keys == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.pages_fetched == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.raw_label_objects_seen == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.label_candidates_seen == EXPECTED_PAGINATED_LABEL_COUNT
    assert stats.approle_candidates_seen == EXPECTED_PAGINATED_LABEL_COUNT


def test_post_guardicore_revision_skips_http_call_for_empty_rulesets(monkeypatch: MonkeyPatch):
    module = load_module()

    class FailingSessionFactory:
        def __call__(self) -> None:
            raise AssertionError("requests.Session() must not be called for empty rulesets")

    monkeypatch.setattr(module.requests, "Session", FailingSessionFactory())
    module.post_guardicore_revision(build_guardicore_config(module), [], "comment")


def test_post_guardicore_revision_posts_once_with_the_created_rulesets(monkeypatch: MonkeyPatch):
    module = load_module()
    captured_calls: list[dict[str, Any]] = []

    def post_handler(endpoint: str, json: dict[str, Any], timeout: int) -> StaticJsonResponse:
        captured_calls.append({"endpoint": endpoint, "json": json, "timeout": timeout})
        return StaticJsonResponse()

    install_session_stub(monkeypatch, module, post_handler=post_handler)
    module.post_guardicore_revision(
        build_guardicore_config(module, timeout_seconds=EXPECTED_PUBLISH_TIMEOUT),
        ["FWOC3", "FWOC4"],
        "published rules by NeMo",
    )

    assert len(captured_calls) == 1
    assert captured_calls[0]["endpoint"] == "https://gc.local/api/v4.0/visibility/policy/revisions"
    assert captured_calls[0]["timeout"] == EXPECTED_PUBLISH_TIMEOUT
    assert captured_calls[0]["json"] == {"comments": "published rules by NeMo", "rulesets": ["FWOC3", "FWOC4"]}


def test_post_guardicore_revision_returns_the_revision_number(monkeypatch: MonkeyPatch):
    module = load_module()

    def post_handler(endpoint: str, json: dict[str, Any], timeout: int) -> StaticJsonResponse:
        del endpoint, json, timeout
        return StaticJsonResponse({"revision": REVISION_NUMBER})

    install_session_stub(monkeypatch, module, post_handler=post_handler)

    revision = module.post_guardicore_revision(build_guardicore_config(module), ["FWOC3"], "c")

    assert revision.number == REVISION_NUMBER
    assert revision.published_all_changes is False


@pytest.mark.parametrize(
    ("published_all_changes", "expected_level", "expected_text"),
    [
        (False, logging.INFO, "Published revision 7 of the rulesets FWOC3."),
        (True, logging.WARNING, "published revision 7 of all unpublished changes, which only the rulesets FWOC3 had."),
    ],
)
def test_publish_revision_if_needed_logs_what_was_published(
    monkeypatch: MonkeyPatch,
    caplog: pytest.LogCaptureFixture,
    published_all_changes: bool,
    expected_level: int,
    expected_text: str,
):
    module = load_module()
    published = module.GuardicoreRevision(7, published_all_changes)

    def fake_post_guardicore_revision(config: Any, rulesets: list[str], comments: str) -> Any:
        del config, rulesets, comments
        return published

    monkeypatch.setattr(module, "post_guardicore_revision", fake_post_guardicore_revision)
    args = SimpleNamespace(dry_run=False, publish_comments="c")

    with caplog.at_level(logging.INFO):
        module.publish_revision_if_needed(args, logging.getLogger("test"), build_guardicore_config(module), ["FWOC3"])

    last_record = caplog.records[-1]
    assert last_record.levelno == expected_level
    assert expected_text in last_record.getMessage()


def test_auth_validation_and_token_helpers(monkeypatch: MonkeyPatch):
    module = load_module()
    args = SimpleNamespace(
        fwo_jwt=None,
        fwo_user=None,
        fwo_password=None,
        fwo_middleware_url=None,
        guardicore_token=None,
        guardicore_user=None,
        guardicore_password=None,
        guardicore_url="https://gc",
        timeout=5,
    )

    with pytest.raises(module.GuardicoreRuleProvisioningError, match="--fwo-user"):
        module.require_login_fields(args)
    args.fwo_jwt = "jwt"
    module.require_login_fields(args)
    with pytest.raises(module.GuardicoreRuleProvisioningError, match="--guardicore-user"):
        module.require_guardicore_fields(args)
    args.guardicore_token = "gc-token"
    module.require_guardicore_fields(args)

    assert module.get_fwo_jwt(args, True) == "jwt"
    assert module.get_guardicore_token(args, True) == "gc-token"

    args.fwo_jwt = None
    args.fwo_user = "user"
    args.fwo_password = "password"
    args.fwo_middleware_url = "https://middleware"
    args.guardicore_token = None
    args.guardicore_user = "user"
    args.guardicore_password = "password"

    seen_identities: list[tuple[str, str] | None] = []

    def fake_login_fwo(
        user: str,
        password: str,
        middleware_url: str,
        verify_ssl: bool | str,
        timeout: int,
        error_cls: type[Exception],
        client_identity: tuple[str, str] | None = None,
    ) -> str:
        del user, password, middleware_url, verify_ssl, timeout, error_cls
        seen_identities.append(client_identity)
        return "login-jwt"

    def fake_login_guardicore(
        user: str,
        password: str,
        base_url: str,
        verify_ssl: bool | str,
        timeout: int,
        error_cls: type[Exception],
    ) -> str:
        del user, password, base_url, verify_ssl, timeout, error_cls
        return "login-gc-token"

    monkeypatch.setattr(module, "login_fwo", fake_login_fwo)
    monkeypatch.setattr(module, "login_guardicore", fake_login_guardicore)

    assert module.get_fwo_jwt(args, False) == "login-jwt"
    assert module.get_guardicore_token(args, False) == "login-gc-token"
    assert module.get_fwo_jwt(args, False, ("cert.pem", "key.pem")) == "login-jwt"
    assert seen_identities == [None, ("cert.pem", "key.pem")]


def test_fetch_connections_from_fwo_filters_invalid_payloads(monkeypatch: MonkeyPatch):
    module = load_module()
    config = module.FwoConfig("https://fwo/graphql", "jwt", True, 5, "reporter")
    responses = [
        {},
        {"data": {"modelling_connection": "bad"}},
        {"data": {"modelling_connection": [{"id": 1}, "ignored"]}},
    ]

    def fake_run_graphql_query(
        config: Any,
        query: str,
        variables: dict[str, Any],
        error_cls: type[Exception],
    ) -> dict[str, Any]:
        del config, query, variables, error_cls
        return responses.pop(0)

    monkeypatch.setattr(module, "run_graphql_query", fake_run_graphql_query)

    assert module.fetch_connections_from_fwo(config, None) == []
    assert module.fetch_connections_from_fwo(config, None) == []
    assert module.fetch_connections_from_fwo(config, ["APP-1"]) == [{"id": 1}]


def test_runtime_config_logging_and_processing_helpers(monkeypatch: MonkeyPatch):
    module = load_module()
    args = SimpleNamespace(
        fwo_graphql_url="https://fwo/graphql",
        fwo_role="reporter",
        guardicore_url="https://gc",
        timeout=5,
        dry_run=True,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
        publish_comments="publish",
        include_unrequested=False,
    )

    class FakeLogger:
        def info(self, message: str, *args: Any, **kwargs: Any) -> None:
            del message, args, kwargs

        def warning(self, message: str, *args: Any, **kwargs: Any) -> None:
            del message, args, kwargs

    logger = FakeLogger()
    fwo_config, guardicore_config = module.build_runtime_configs(args, True, False, "jwt", "gc-token")

    assert fwo_config.jwt == "jwt"
    assert guardicore_config.verify_ssl is False

    module.log_fetch_summary(logger, [], None)
    module.log_fetch_summary(logger, [{"id": 1}], ["APP-1"])
    module.log_skipped_connection(logger, {"id": 1, "name": "Conn"}, "missing AppRole")
    module.log_skipped_connection(logger, {"id": 2, "name": "Conn"}, "other")

    payload = {"ruleset_name": "ruleset", "ip_protocols": ["TCP"]}
    assert module.apply_rule_payloads(args, logger, guardicore_config, {"id": 1}, [payload]) == {"ruleset"}

    def fake_post_guardicore_revision(config: Any, rulesets: list[str], comments: str) -> None:
        del config, rulesets, comments

    monkeypatch.setattr(module, "post_guardicore_revision", fake_post_guardicore_revision)
    module.publish_revision_if_needed(args, logger, guardicore_config, ["ruleset"])
    args.dry_run = False
    module.publish_revision_if_needed(args, logger, guardicore_config, ["ruleset"])
    args.dry_run = True

    connection = {
        "id": 1,
        "requested_on_fw": True,
        "source_approles": [{"nwgroup": {"name": "Src", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "Dst", "id_string": "AR-DST"}}],
        "services": [{"service": {"port": 443, "port_end": 443, "protocol": {"name": "tcp"}}}],
        "service_groups": [],
    }
    created, skipped, rulesets = module.process_connections(
        args,
        logger,
        [
            connection,
            {
                "id": 2,
                "requested_on_fw": True,
                "source_approles": [],
                "destination_approles": [],
                "services": [],
                "service_groups": [],
            },
        ],
        {"Src (AR-SRC)": ["src"], "Dst (AR-DST)": ["dst"]},
        guardicore_config,
    )

    assert created == 1
    assert skipped == 1
    assert rulesets == ["FWOC1"]


def build_requested_connection(connection_id: int, **extra: Any) -> dict[str, Any]:
    return {
        "id": connection_id,
        "requested_on_fw": True,
        "source_approles": [{"nwgroup": {"name": "Src", "id_string": "AR-SRC"}}],
        "destination_approles": [{"nwgroup": {"name": "Dst", "id_string": "AR-DST"}}],
        "services": [{"service": {"port": 443, "port_end": 443, "protocol": {"name": "tcp"}}}],
        "service_groups": [],
        **extra,
    }


def run_process_connections(
    connections: list[dict[str, Any]], include_unrequested: bool
) -> tuple[int, int, list[str], list[str]]:
    module = load_module()
    args = SimpleNamespace(
        dry_run=True,
        default_ip_protocol="TCP",
        action="ALLOW",
        section_position="ALLOW",
        include_unrequested=include_unrequested,
    )
    skip_reasons: list[str] = []

    class RecordingLogger:
        def info(self, message: str, *args: Any, **kwargs: Any) -> None:
            del message, args, kwargs

        def warning(self, message: str, *args: Any, **kwargs: Any) -> None:
            del message, kwargs
            skip_reasons.append(str(args[2]))

    created, skipped, rulesets = module.process_connections(
        args,
        RecordingLogger(),
        connections,
        {"Src (AR-SRC)": ["src"], "Dst (AR-DST)": ["dst"]},
        SimpleNamespace(),
    )
    return created, skipped, rulesets, skip_reasons


def test_process_connections_skips_connections_not_requested_on_firewalls():
    unrequested = build_requested_connection(2, requested_on_fw=False)

    created, skipped, rulesets, skip_reasons = run_process_connections(
        [build_requested_connection(1), unrequested], include_unrequested=False
    )

    assert (created, skipped, rulesets) == (1, 1, ["FWOC1"])
    assert "not requested" in skip_reasons[0]


def test_process_connections_include_unrequested_restores_previous_behaviour():
    unrequested = build_requested_connection(2, requested_on_fw=False)

    created, skipped, rulesets, _ = run_process_connections([unrequested], include_unrequested=True)

    assert (created, skipped, rulesets) == (1, 0, ["FWOC2"])


@pytest.mark.parametrize(
    ("used_interface", "expected_reason"),
    [
        ({"removed": True, "conn_prop": None}, "removed"),
        ({"removed": False, "conn_prop": '{"Decommissioned": ""}'}, "decommissioned"),
    ],
)
def test_process_connections_skips_connections_using_withdrawn_interfaces(
    used_interface: dict[str, Any], expected_reason: str
):
    connection = build_requested_connection(3, used_interface=used_interface)

    created, skipped, _, skip_reasons = run_process_connections([connection], include_unrequested=True)

    assert (created, skipped) == (0, 1)
    assert expected_reason in skip_reasons[0]
