from __future__ import annotations

from pathlib import Path
from types import SimpleNamespace
from typing import TYPE_CHECKING
from unittest.mock import MagicMock

import fwo_base
import pytest
from fw_modules.ciscoasa9.asa_acl_parser import AsaConfigParseError, parse_access_list_entry
from fw_modules.ciscoasa9.asa_models import (
    AccessListEntry,
    AsaProtocolGroup,
    AsaServiceObject,
    AsaServiceObjectGroup,
    EndpointKind,
    Names,
)
from fw_modules.ciscoasa9.asa_network import get_network_rule_endpoint, normalize_names
from fw_modules.ciscoasa9.asa_normalize import normalize_config
from fw_modules.ciscoasa9.asa_parser import parse_asa_config
from fw_modules.ciscoasa9.asa_rule import create_rule_from_acl_entry, resolve_network_reference_for_rule
from fwo_exceptions import FwoImporterError
from fwo_redaction import REDACTED_VALUE
from model_controllers.check_consistency import FwConfigImportCheckConsistency
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController

if TYPE_CHECKING:
    from models.fwconfig_normalized import FwConfigNormalized
    from models.networkobject import NetworkObject
    from models.serviceobject import ServiceObject
    from pytest_mock import MockerFixture

FIXTURE_CONFIG = Path(__file__).resolve().parents[1] / "fw_modules" / "ciscoasa9" / "test_asa.conf"
ASA_MGM_DETAILS = SimpleNamespace(
    uid="asa", name="asa", is_super_manager=False, sub_manager_ids=[], domain_name="", domain_uid=""
)
FIXTURE_ACL_LINES = 27
PROTOCOL_GROUPS: list[AsaProtocolGroup] = [AsaProtocolGroup(name="PROTO_TCP", protocols=["tcp"])]
SVC_OBJECTS: list[AsaServiceObject] = [
    AsaServiceObject(name="SVC_8443", protocol="tcp", dst_port_eq="8443"),
]
SVC_OBJ_GROUPS: list[AsaServiceObjectGroup] = [
    AsaServiceObjectGroup(
        name="SVC_PORTS",
        proto_mode="tcp",
        ports_eq={"tcp": ["135"]},
        ports_range={},
        nested_refs=[],
        protocols=[],
        description=None,
    ),
]
ACL_PREFIX = "access-list ACL extended permit"


def parse(line: str) -> AccessListEntry:
    return parse_access_list_entry(line, PROTOCOL_GROUPS, SVC_OBJECTS, SVC_OBJ_GROUPS)


def endpoint(kind: str, value: str, mask: str | None = None) -> EndpointKind:
    return EndpointKind.model_validate({"kind": kind, "value": value, "mask": mask})


# ───────────────────────── known forms keep their meaning ─────────────────────────


@pytest.mark.parametrize(
    ("address", "expected"),
    [
        ("any", endpoint("any", "any")),
        ("any4", endpoint("any", "any")),
        ("any6", endpoint("any6", "any6")),
        ("host 192.0.2.10", endpoint("host", "192.0.2.10")),
        ("host 2001:db8::1", endpoint("hostv6", "2001:db8::1")),
        ("host WEBSERVER", endpoint("host", "WEBSERVER")),
        ("object OBJ_NET", endpoint("object", "OBJ_NET")),
        ("object-group OG_NET", endpoint("object-group", "OG_NET")),
        ("10.0.0.0 255.255.255.128", endpoint("subnet", "10.0.0.0", "255.255.255.128")),
        ("INSIDE_NET 255.255.255.0", endpoint("subnet", "INSIDE_NET", "255.255.255.0")),
        ("2001:db8::/32", endpoint("subnetv6", "2001:db8::/32")),
    ],
)
def test_known_source_and_destination_forms_keep_their_meaning(address: str, expected: EndpointKind) -> None:
    as_source: AccessListEntry = parse(f"{ACL_PREFIX} ip {address} host 198.51.100.1")
    as_destination: AccessListEntry = parse(f"{ACL_PREFIX} ip host 198.51.100.1 {address}")

    assert as_source.src == expected
    assert as_destination.dst == expected


@pytest.mark.parametrize(
    ("service", "expected"),
    [
        ("eq 443", endpoint("eq", "443")),
        ("eq https", endpoint("eq", "https")),
        ("range 2000 2005", endpoint("range", "2000 2005")),
        ("lt 1024", endpoint("range", "0 1023")),
        ("gt 1023", endpoint("range", "1024 65535")),
        ("lt www", endpoint("range", "0 79")),
        ("object-group SVC_PORTS", endpoint("service-group", "SVC_PORTS")),
        ("object SVC_8443", endpoint("service", "SVC_8443")),
        ("", endpoint("any", "any")),
    ],
)
def test_destination_ports_keep_their_meaning(service: str, expected: EndpointKind) -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} tcp any host 198.51.100.1 {service}".rstrip())

    assert entry.dst_port == expected


@pytest.mark.parametrize(
    ("line", "expected_src", "expected_dst", "expected_dst_port"),
    [
        (
            "access-list dmz1_access_in extended permit tcp object H-DMZ1-SDASI1 range 7937 10000 object H-DMZ2-Netz",
            endpoint("object", "H-DMZ1-SDASI1"),
            endpoint("object", "H-DMZ2-Netz"),
            endpoint("any", "any"),
        ),
        (f"{ACL_PREFIX} tcp any eq 1024 any", endpoint("any", "any"), endpoint("any", "any"), endpoint("any", "any")),
        (
            f"{ACL_PREFIX} udp any neq ntp host 198.51.100.1 eq ntp",
            endpoint("any", "any"),
            endpoint("host", "198.51.100.1"),
            endpoint("eq", "ntp"),
        ),
        (
            f"{ACL_PREFIX} tcp any object-group SVC_PORTS object-group OG_NET eq 443",
            endpoint("any", "any"),
            endpoint("object-group", "OG_NET"),
            endpoint("eq", "443"),
        ),
    ],
)
def test_source_ports_are_ignored(
    line: str, expected_src: EndpointKind, expected_dst: EndpointKind, expected_dst_port: EndpointKind
) -> None:
    entry: AccessListEntry = parse(line)

    assert entry.src == expected_src
    assert entry.dst == expected_dst
    assert entry.dst_port == expected_dst_port


def test_source_port_is_kept_as_written() -> None:
    assert parse(f"{ACL_PREFIX} tcp any range 7937 10000 any").src_port == "range 7937 10000"
    assert parse(f"{ACL_PREFIX} tcp any object-group SVC_PORTS any").src_port == "object-group SVC_PORTS"
    assert parse(f"{ACL_PREFIX} tcp any any eq 22").src_port is None
    assert parse(f"{ACL_PREFIX} object-group PROTO_TCP any lt 1024 any").src_port == "lt 1024"


@pytest.mark.parametrize(
    "source_port",
    ["eq 1024", "neq ntp", "range 7937 10000", "object-group SVC_PORTS"],
)
def test_skipped_source_port_is_logged_as_warning(mocker: MockerFixture, source_port: str) -> None:
    # the warning is the only signal that the imported rule is wider than the rule on the device
    warning = mocker.patch("fw_modules.ciscoasa9.asa_acl_parser.FWOLogger.warning")
    line = f"{ACL_PREFIX} tcp any {source_port} any"

    parse(line)

    warning.assert_called_once()
    message: str = warning.call_args.args[0]
    assert f"'{source_port}'" in message
    assert f"'{line}'" in message


def test_entry_without_source_port_logs_no_warning(mocker: MockerFixture) -> None:
    warning = mocker.patch("fw_modules.ciscoasa9.asa_acl_parser.FWOLogger.warning")

    parse(f"{ACL_PREFIX} tcp any any eq 22")

    warning.assert_not_called()


@pytest.mark.parametrize(
    "source_port",
    ["eq 1024", "neq ntp", "range 7937 10000", "object-group SVC_PORTS"],
)
def test_source_ports_in_deny_entries_fail_closed(source_port: str) -> None:
    # a deny widened to all source ports would hide traffic the firewall permits
    with pytest.raises(AsaConfigParseError) as raised:
        parse(f"access-list ACL extended deny tcp any {source_port} any")

    assert raised.value.token_position == 6
    assert f"unsupported source port '{source_port}' in deny entry" in raised.value.reason


def test_icmp_type_is_kept_instead_of_widening_to_any_icmp() -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} icmp any object-group OG_DMZ echo-reply")

    assert entry.dst_port == endpoint("eq", "echo-reply")


def test_service_protocol_argument_defines_the_service_without_port() -> None:
    by_group: AccessListEntry = parse(f"{ACL_PREFIX} object-group SVC_PORTS any any")
    by_object: AccessListEntry = parse(f"{ACL_PREFIX} object SVC_8443 any any")
    by_protocol_group: AccessListEntry = parse(f"{ACL_PREFIX} object-group PROTO_TCP any any eq 22")

    assert by_group.dst_port == endpoint("service-group", "SVC_PORTS")
    assert by_object.dst_port == endpoint("service", "SVC_8443")
    assert by_protocol_group.protocol == endpoint("protocol-group", "PROTO_TCP")
    assert by_protocol_group.dst_port == endpoint("eq", "22")


@pytest.mark.parametrize(
    "options",
    [
        "log",
        "log disable",
        "log default",
        "log 6",
        "log informational interval 300",
        "log interval 60",
        "log 4 inactive",
    ],
)
def test_log_options_are_accepted(options: str) -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} tcp any any eq 22 {options}")

    assert entry.dst_port == endpoint("eq", "22")
    assert entry.inactive == options.endswith("inactive")


def test_time_range_and_inactive_are_kept() -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} tcp any any eq 22 log time-range WORKHOURS inactive")

    assert entry.time_range == "WORKHOURS"
    assert entry.inactive


def test_line_number_and_deny_are_parsed() -> None:
    entry: AccessListEntry = parse("access-list ACL line 3 extended deny ip any any")

    assert entry.acl_name == "ACL"
    assert entry.action == "deny"


# ───────────────────────── everything else fails closed ─────────────────────────


@pytest.mark.parametrize(
    ("line", "token_position", "reason_part"),
    [
        (f"{ACL_PREFIX} ip", 5, "address is expected"),
        (f"{ACL_PREFIX} ip any", 6, "address is expected"),
        (f"{ACL_PREFIX} ip host", 6, "host name or address is expected"),
        (f"{ACL_PREFIX} ip any object-group", 7, "object-group name or address is expected"),
        (f"{ACL_PREFIX} tcp any any eq", 8, "port after 'eq' is expected"),
        (f"{ACL_PREFIX} tcp any any range 1000", 9, "end port of range is expected"),
        (f"{ACL_PREFIX} ip interface inside any", 5, "unsupported address 'interface inside'"),
        (f"{ACL_PREFIX} ip any interface inside", 6, "unsupported address 'interface inside'"),
        (f"{ACL_PREFIX} ip user LOCAL\\alice any any", 5, "unsupported address 'user LOCAL\\alice'"),
        (f"{ACL_PREFIX} ip object-group-security SG any any", 5, "unsupported address"),
        (f"{ACL_PREFIX} ip somethingunknown any", 5, "unsupported address 'somethingunknown'"),
        (f"{ACL_PREFIX} ip 10.0.0.0 0.0.0.255 any", 5, "unsupported address '10.0.0.0'"),
        (f"{ACL_PREFIX} ip 10.0.0.0 any", 5, "unsupported address '10.0.0.0'"),
        (f"{ACL_PREFIX} tcp any range 1000", 8, "end port of range is expected"),
        (f"{ACL_PREFIX} tcp any eq", 7, "port after 'eq' is expected"),
        (f"{ACL_PREFIX} tcp any eq nosuchport any", 7, "unknown port 'nosuchport'"),
        (f"{ACL_PREFIX} tcp any neq nosuchport any", 7, "unknown port 'nosuchport'"),
        (f"{ACL_PREFIX} tcp any eq 99999 any", 7, "port '99999' out of range"),
        (f"{ACL_PREFIX} tcp any range 2000 1000 any", 6, "port range '2000 1000' ends before it starts"),
        (f"{ACL_PREFIX} tcp any lt 0 any", 6, "port range 'lt 0' is empty"),
        (f"{ACL_PREFIX} tcp any gt 65535 any", 6, "port range 'gt 65535' is empty"),
        (f"{ACL_PREFIX} ip any eq 80 any", 6, "source port 'eq 80' requires protocol tcp or udp"),
        (f"{ACL_PREFIX} icmp any eq 80 any", 6, "source port 'eq 80' requires protocol tcp or udp"),
        (f"{ACL_PREFIX} ip any object-group SVC_PORTS any", 6, "requires protocol tcp or udp"),
        (f"{ACL_PREFIX} tcp any any neq 80", 7, "unsupported port operator 'neq 80'"),
        (f"{ACL_PREFIX} tcp any any lt 0", 7, "is empty"),
        (f"{ACL_PREFIX} tcp any any gt 65535", 7, "is empty"),
        (f"{ACL_PREFIX} tcp any any lt nosuchport", 8, "unknown port 'nosuchport'"),
        (f"{ACL_PREFIX} tcp any any eq nosuchport", 8, "unknown port 'nosuchport'"),
        (f"{ACL_PREFIX} tcp any any eq 99999", 8, "port '99999' out of range"),
        (f"{ACL_PREFIX} tcp any any range 1 99999", 9, "port '99999' out of range"),
        (f"{ACL_PREFIX} tcp any any range nosuchport 80", 8, "unknown port 'nosuchport'"),
        (f"{ACL_PREFIX} tcp any any range 100 10", 7, "port range '100 10' ends before it starts"),
        (f"{ACL_PREFIX} icmp any any unreachable 3", 8, "unsupported icmp code"),
        (f"{ACL_PREFIX} icmp any any nosuchtype", 7, "unknown icmp type"),
        (f"{ACL_PREFIX} tcp any any eq 22 garbage", 9, "unexpected token 'garbage'"),
        (f"{ACL_PREFIX} ip any any 22", 7, "unexpected token '22'"),
        (f"{ACL_PREFIX} tcp any any eq 22 log interval soon", 11, "invalid log interval"),
        (f"{ACL_PREFIX} tcp any any eq 22 time-range", 10, "time-range name is expected"),
        (f"{ACL_PREFIX} object-group NO_SUCH_GROUP any any", 5, "unknown protocol or service object-group"),
        (f"{ACL_PREFIX} object NO_SUCH_SERVICE any any", 5, "unknown service object"),
        ("access-list ACL extended allow ip any any", 3, "unknown action 'allow'"),
        ("access-list ACL standard permit host 10.0.0.1", 2, "unsupported access-list type 'standard'"),
        ("access-list ACL extended", 3, "action is expected"),
    ],
)
def test_unknown_truncated_and_unsupported_syntax_fails_closed(
    line: str, token_position: int, reason_part: str
) -> None:
    with pytest.raises(AsaConfigParseError) as raised:
        parse(line)

    assert raised.value.token_position == token_position
    assert reason_part in raised.value.reason


def test_parse_error_is_an_importer_error_that_stops_the_import() -> None:
    assert issubclass(AsaConfigParseError, FwoImporterError)


def test_interface_inside_entry_stops_the_config_parse_with_its_line_number() -> None:
    config: str = (
        ": Saved\n"
        ": Serial Number: DEMO\n"
        "ASA Version 9.16(4)\n"
        "hostname demo\n"
        "access-list OUTSIDE_IN extended permit tcp any any eq 22\n"
        "access-list OUTSIDE_IN extended permit ip interface inside any\n"
        "access-list OUTSIDE_IN extended deny ip any any\n"
    )

    with pytest.raises(AsaConfigParseError) as raised:
        parse_asa_config(config)

    error: AsaConfigParseError = raised.value
    assert error.line_number == 6
    assert error.token_position == 5
    assert error.line == "access-list OUTSIDE_IN extended permit ip interface inside any"
    assert "line 6 token 6: unsupported address 'interface inside'" in str(error)


def test_no_entry_is_silently_dropped() -> None:
    config: str = (
        "access-list OUTSIDE_IN extended deny tcp any eq 1024 any\naccess-list OUTSIDE_IN extended permit ip any any\n"
    )

    with pytest.raises(AsaConfigParseError):
        parse_asa_config(config)


def test_fixture_config_parses_every_entry() -> None:
    config = parse_asa_config(FIXTURE_CONFIG.read_text())

    entries: list[AccessListEntry] = [entry for acl in config.access_lists for entry in acl.entries]
    assert len(entries) == FIXTURE_ACL_LINES
    assert endpoint("eq", "echo-reply") in [entry.dst_port for entry in entries]


# ───────────────────────── normalization of the new endpoint kinds ─────────────────────────


def test_ipv6_endpoints_are_normalized_as_ipv6_objects() -> None:
    network_objects: dict[str, NetworkObject] = {}

    any6: NetworkObject = get_network_rule_endpoint(endpoint("any6", "any6"), network_objects)
    host6: NetworkObject = get_network_rule_endpoint(endpoint("hostv6", "2001:db8::1"), network_objects)
    prefix6: NetworkObject = get_network_rule_endpoint(endpoint("subnetv6", "2001:db8::/32"), network_objects)

    assert (str(any6.obj_ip), str(any6.obj_ip_end)) == ("::/128", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128")
    assert (str(host6.obj_ip), str(host6.obj_ip_end)) == ("2001:db8::1/128", "2001:db8::1/128")
    assert (str(prefix6.obj_ip), str(prefix6.obj_ip_end)) == (
        "2001:db8::/128",
        "2001:db8:ffff:ffff:ffff:ffff:ffff:ffff/128",
    )
    assert get_network_rule_endpoint(endpoint("any6", "any6"), network_objects) is any6


def test_name_aliases_resolve_to_their_address() -> None:
    network_objects: dict[str, NetworkObject] = normalize_names(
        [Names(name="WEBSERVER", ip_address="192.0.2.10"), Names(name="INSIDE_NET", ip_address="10.1.0.0")]
    )
    subnet: EndpointKind = endpoint("subnet", "INSIDE_NET", "255.255.0.0")

    host: NetworkObject = get_network_rule_endpoint(endpoint("host", "WEBSERVER"), network_objects)
    alias_subnet: NetworkObject = get_network_rule_endpoint(subnet, network_objects)

    assert str(host.obj_ip) == "192.0.2.10/32"
    assert (str(alias_subnet.obj_ip), str(alias_subnet.obj_ip_end)) == ("10.1.0.0/32", "10.1.255.255/32")
    assert resolve_network_reference_for_rule(subnet, network_objects) == "10.1.0.0/16"


@pytest.mark.parametrize("unknown", [endpoint("host", "NO_SUCH_NAME"), endpoint("subnet", "NO_SUCH_NET", "255.0.0.0")])
def test_unknown_name_aliases_fail(unknown: EndpointKind) -> None:
    with pytest.raises(ValueError, match="neither an IPv4 address nor a defined name"):
        get_network_rule_endpoint(unknown, {})


# ───────────────────────── rule uids and time-range ─────────────────────────


def test_rule_uid_of_entries_without_time_range_and_source_port_is_unchanged() -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} tcp any host 198.51.100.1 eq 22")
    dump_before_the_fields_existed: dict[str, object] = entry.model_dump()
    del dump_before_the_fields_existed["time_range"]
    del dump_before_the_fields_existed["src_port"]

    rule = create_rule_from_acl_entry("ACL", entry, PROTOCOL_GROUPS, {}, {})

    assert rule.rule_uid == fwo_base.generate_hash_from_dict(dump_before_the_fields_existed)
    assert rule.rule_time is None


def test_entries_differing_only_in_source_port_are_all_imported() -> None:
    normalized: FwConfigNormalized = normalize_fixture_with(
        "access-list SRCPORT extended permit tcp any eq 1024 host 10.0.0.1 eq 80\n"
        "access-list SRCPORT extended permit tcp any eq 2048 host 10.0.0.1 eq 80\n"
        "access-group SRCPORT in interface inside\n"
    )

    rulebase = next(rulebase for rulebase in normalized.rulebases if rulebase.uid == "SRCPORT")
    rule_uids: list[str | None] = [rule.rule_uid for rule in rulebase.rules.values()]
    assert len(rule_uids) == len(set(rule_uids)) == len(["eq 1024", "eq 2048"])


def test_time_range_is_imported_as_rule_time() -> None:
    entry: AccessListEntry = parse(f"{ACL_PREFIX} tcp any host 198.51.100.1 eq 22 time-range WORKHOURS")
    service_objects: dict[str, ServiceObject] = {}

    rule = create_rule_from_acl_entry("ACL", entry, PROTOCOL_GROUPS, {}, service_objects)
    rule_without_time_range = create_rule_from_acl_entry(
        "ACL", entry.model_copy(update={"time_range": None}), PROTOCOL_GROUPS, {}, service_objects
    )

    assert rule.rule_time == "WORKHOURS"
    assert rule.rule_uid != rule_without_time_range.rule_uid


def normalize_fixture_with(extra_lines: str) -> FwConfigNormalized:
    """Parse and normalize the fixture config with additional lines, as the import does."""
    config_in = FwConfigManagerListController.generate_empty_config()
    config_in.native_config = parse_asa_config(
        FIXTURE_CONFIG.read_text().rstrip("\n") + "\n" + extra_lines
    ).model_dump()
    import_state = MagicMock()
    import_state.mgm_details = ASA_MGM_DETAILS
    return normalize_config(config_in, import_state).ManagerSet[0].configs[0]


def test_time_range_is_imported_as_time_object_and_passes_the_consistency_check() -> None:
    normalized: FwConfigNormalized = normalize_fixture_with(
        "access-list TIMED extended permit tcp any any eq 22 time-range WORKHOURS\n"
        "access-group TIMED in interface inside\n"
    )
    checker = FwConfigImportCheckConsistency(MagicMock())

    checker.check_time_object_consistency(normalized, None)

    assert "WORKHOURS" in [rule.rule_time for rulebase in normalized.rulebases for rule in rulebase.rules.values()]
    assert normalized.time_objects["WORKHOURS"].time_obj_name == "WORKHOURS"
    assert checker.issues == {}


def test_config_without_time_range_has_no_time_objects() -> None:
    assert normalize_fixture_with("").time_objects == {}


def test_native_config_without_manager_gets_the_manager_of_the_management() -> None:
    config_in = FwConfigManagerListController.generate_empty_config()
    config_in.native_config = parse_asa_config(FIXTURE_CONFIG.read_text()).model_dump()
    import_state = MagicMock()
    import_state.mgm_details = ASA_MGM_DETAILS

    [manager] = normalize_config(config_in, import_state).ManagerSet

    assert manager.manager_uid == "asa"
    assert manager.manager_name == "asa"
    assert not manager.is_super_manager
    assert len(manager.configs) == 1


def test_consecutive_service_group_members_are_all_kept() -> None:
    config = parse_asa_config(
        "object service S1\n service tcp destination eq 81\n"
        "object service S2\n service tcp destination eq 82\n"
        "object service S3\n service tcp destination eq 83\n"
        "object-group service G1 tcp\n port-object eq 91\n"
        "object-group service G2 tcp\n port-object eq 92\n"
        "object-group service G3 tcp\n port-object eq 93\n"
        "object-group service ALL_GROUPS\n group-object G1\n group-object G2\n group-object G3\n"
        "object-group service ALL_OBJECTS\n service-object object S1\n service-object object S2\n"
        " service-object object S3\n"
    )

    nested_refs: dict[str, list[str]] = {group.name: group.nested_refs for group in config.service_object_groups}
    assert nested_refs["ALL_GROUPS"] == ["G1", "G2", "G3"]
    assert nested_refs["ALL_OBJECTS"] == ["S1", "S2", "S3"]


def test_enable_password_hash_is_not_kept_in_the_native_config() -> None:
    password_hash = "fwoSweepEnableHash123"  # noqa: S105
    config = parse_asa_config(f"hostname fw1\nenable password {password_hash} pbkdf2\n")

    assert config.enable_password.password == REDACTED_VALUE
    assert config.enable_password.encryption_function == "pbkdf2"
    assert password_hash not in config.model_dump_json()
