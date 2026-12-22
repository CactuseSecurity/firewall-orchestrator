from __future__ import annotations

import sys
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    from types import ModuleType

# each of the 4 network group lists of a connection and of its used interface
EXPECTED_NWGROUP_SELECTIONS = 8


def load_module() -> ModuleType:
    module_path = Path(__file__).with_name("guardicore_connection_data.py")
    spec = spec_from_file_location("guardicore_connection_data", module_path)
    assert spec is not None
    assert spec.loader is not None
    module = module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def test_extract_connection_policy_groups_uses_used_interface_when_direct_lists_are_empty():
    module = load_module()
    connection: dict[str, Any] = {
        "source_approles": [],
        "source_areas": [],
        "used_interface": {
            "source_approles": [{"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}}],
            "source_areas": [{"nwgroup": {"name": "Area A", "id_string": "NA-1"}}],
        },
    }

    source_groups = module.extract_connection_policy_groups(connection, "source")

    assert source_groups == [
        {"nwgroup": {"name": "SrcRole", "id_string": "AR-SRC"}},
        {"nwgroup": {"name": "Area A", "id_string": "NA-1"}},
    ]


def test_extract_services_uses_used_interface_when_direct_lists_are_empty():
    module = load_module()
    connection: dict[str, Any] = {
        "services": [],
        "service_groups": [],
        "used_interface": {
            "services": [{"service": {"name": "HTTPS", "port": 443, "port_end": 443}}],
            "service_groups": [
                {"service_group": {"services": [{"service": {"name": "DNS", "port": 53, "port_end": 53}}]}}
            ],
        },
    }

    services = module.extract_services(connection)

    assert services == [
        {"name": "HTTPS", "port": 443, "port_end": 443},
        {"name": "DNS", "port": 53, "port_end": 53},
    ]


def test_collect_ports_and_protocols_uses_default_protocol_for_empty_services():
    module = load_module()

    ports, port_ranges, protocols = module.collect_ports_and_protocols([], "TCP")

    assert ports == []
    assert port_ranges == []
    assert protocols == ["TCP"]


def test_build_graphql_query_hardcodes_filters_and_uses_appids_variable():
    module = load_module()

    query = module.build_graphql_query(filter_by_app_ids=True)
    variables = module.build_graphql_variables(app_ids=["APP-1"])

    assert "removed: { _eq: false }" in query
    assert "is_interface: { _eq: false }" in query
    assert "source_areas: nwgroup_connections" in query
    assert "destination_areas: nwgroup_connections" in query
    assert "group_type: { _eq: 20 }" in query
    assert "group_type: { _eq: 23 }" in query
    assert "used_interface: connection" in query
    assert "$appIds" in query
    assert "owner: { app_id_external: { _in: $appIds } }" in query
    assert "id_string" in query
    assert " ".join(query.split()).count("id_string owner { name app_id_external }") == EXPECTED_NWGROUP_SELECTIONS
    assert variables == {"appIds": ["APP-1"]}


def test_build_graphql_query_omits_owner_filter_when_no_app_ids_provided():
    module = load_module()

    query = module.build_graphql_query(filter_by_app_ids=False)
    variables = module.build_graphql_variables(app_ids=None)

    assert "removed: { _eq: false }" in query
    assert "is_interface: { _eq: false }" in query
    assert "source_areas: nwgroup_connections" in query
    assert "destination_areas: nwgroup_connections" in query
    assert "group_type: { _eq: 20 }" in query
    assert "group_type: { _eq: 23 }" in query
    assert "used_interface: connection" in query
    assert "$appIds" not in query
    assert "owner: { app_id_external: { _in: $appIds } }" not in query
    assert variables == {}


def test_collect_ports_and_protocols_by_protocol_uses_proto_id_fallback_for_udp():
    module = load_module()
    services = [
        {"port": 53, "port_end": 53, "proto_id": 17, "protocol": None},
        {"port": 80, "port_end": 80, "proto_id": 6, "protocol": None},
    ]

    by_protocol = module.collect_ports_and_protocols_by_protocol(services, "TCP")

    assert by_protocol["UDP"] == ([53], [])
    assert by_protocol["TCP"] == ([80], [])


def test_collect_ports_and_protocols_by_protocol_uses_string_proto_id_fallback():
    module = load_module()
    services = [
        {"port": 53, "port_end": 53, "proto_id": "17", "protocol": None},
    ]

    by_protocol = module.collect_ports_and_protocols_by_protocol(services, "TCP")

    assert by_protocol["UDP"] == ([53], [])


def test_collect_ports_and_protocols_by_protocol_uses_protocol_object_id_fallback():
    module = load_module()
    services = [
        {"port": 53, "port_end": 53, "proto_id": None, "protocol": {"id": "17", "name": None}},
    ]

    by_protocol = module.collect_ports_and_protocols_by_protocol(services, "TCP")

    assert by_protocol["UDP"] == ([53], [])


def test_is_decommissioned_reads_conn_prop_json():
    module = load_module()

    assert module.is_decommissioned('{"Decommissioned": ""}') is True
    assert module.is_decommissioned('{"Rejected": ""}') is False
    assert module.is_decommissioned("not json") is False
    assert module.is_decommissioned("[]") is False
    assert module.is_decommissioned("") is False
    assert module.is_decommissioned(None) is False


def test_get_provisioning_skip_reason_allows_requested_connection_with_active_interface():
    module = load_module()
    connection: dict[str, Any] = {"requested_on_fw": True, "used_interface": {"removed": False, "conn_prop": "{}"}}

    assert module.get_provisioning_skip_reason(connection, include_unrequested=False) is None


def test_get_provisioning_skip_reason_requires_request_unless_included():
    module = load_module()
    connection: dict[str, Any] = {"requested_on_fw": False, "used_interface": None}

    assert "not requested" in module.get_provisioning_skip_reason(connection, include_unrequested=False)
    assert module.get_provisioning_skip_reason(connection, include_unrequested=True) is None


def test_build_graphql_query_selects_used_interface_state():
    module = load_module()
    query: str = module.build_graphql_query(filter_by_app_ids=False)

    assert "used_interface: connection { removed conn_prop" in " ".join(query.split())
