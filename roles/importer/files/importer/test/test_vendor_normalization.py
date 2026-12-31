from unittest.mock import MagicMock

import fwo_const
import pytest
from fwo_exceptions import FwoImporterError
from netaddr import IPNetwork
from utils.vendor_normalization import (
    build_ordered_rulebase_links,
    create_any_network_object,
    create_any_service_object,
    create_dynamic_network_object,
    create_fqdn_network_object,
    create_named_service_object,
    create_service_group,
    dict_list,
    format_url_host,
    get_gateway_uid,
    join_refs_and_names,
    network_object_from_ip_literal,
    parse_port_range,
    reject_super_manager_devices,
    require_manager_uids,
    require_super_manager_flag,
    require_unique_gateway_uids,
)


@pytest.mark.parametrize(
    ("literal", "obj_typ", "ip_start", "ip_end"),
    [
        ("10.0.0.1", "host", "10.0.0.1/32", "10.0.0.1/32"),
        ("10.0.0.1/32", "host", "10.0.0.1/32", "10.0.0.1/32"),
        ("10.0.0.0/24", "network", "10.0.0.0/32", "10.0.0.255/32"),
        ("10.0.0.0/255.255.255.0", "network", "10.0.0.0/32", "10.0.0.255/32"),
        ("10.0.0.1-10.0.0.9", "ip_range", "10.0.0.1/32", "10.0.0.9/32"),
        ("10.0.0.5 - 10.0.0.5", "host", "10.0.0.5/32", "10.0.0.5/32"),
        ("2001:db8::1", "host", "2001:db8::1/128", "2001:db8::1/128"),
        ("2001:db8::/64", "network", "2001:db8::/128", "2001:db8::ffff:ffff:ffff:ffff/128"),
    ],
)
def test_network_object_from_ip_literal(literal: str, obj_typ: str, ip_start: str, ip_end: str) -> None:
    nw_obj = network_object_from_ip_literal(literal)

    assert nw_obj is not None
    assert nw_obj.obj_uid == literal.strip()
    assert nw_obj.obj_name == literal.strip()
    assert nw_obj.obj_typ == obj_typ
    assert nw_obj.obj_ip == IPNetwork(ip_start)
    assert nw_obj.obj_ip_end == IPNetwork(ip_end)


@pytest.mark.parametrize(
    "literal",
    ["", "   ", "web-server", "10.0.0.9-10.0.0.1", "10.0.0.1-2001:db8::1", "10.0.0.1-foo", "300.1.1.1"],
)
def test_network_object_from_ip_literal_rejects_non_literals(literal: str) -> None:
    assert network_object_from_ip_literal(literal) is None


def test_network_object_from_ip_literal_keeps_given_uid_name_and_comment() -> None:
    nw_obj = network_object_from_ip_literal("10.1.1.1", uid="obj-1", name="server", comment="a server")

    assert nw_obj is not None
    assert (nw_obj.obj_uid, nw_obj.obj_name, nw_obj.obj_comment) == ("obj-1", "server", "a server")


def test_any_and_placeholder_objects() -> None:
    any_nw = create_any_network_object("any", "Any")
    any_svc = create_any_service_object("any", "Any")
    dynamic = create_dynamic_network_object("geo", "Germany", "country")
    named = create_named_service_object("app", "ssl", "application")

    assert any_nw.obj_ip == IPNetwork(fwo_const.ANY_IP_START)
    assert any_nw.obj_ip_end == IPNetwork(fwo_const.ANY_IP_END)
    assert any_svc.ip_proto == fwo_const.ANY_IP_PROTOCOL_ID
    assert any_svc.svc_port is None
    assert any_svc.svc_port_end is None
    assert dynamic.obj_typ == "dynamic_net_obj"
    assert dynamic.obj_ip is None
    assert named.ip_proto is None
    assert named.svc_typ == "simple"


def test_create_service_group() -> None:
    group = create_service_group("grp", "group", ["a", "b"])
    empty_group = create_service_group("empty", "empty", [])

    assert group.svc_typ == "group"
    assert group.svc_member_refs == "a|b"
    assert group.svc_member_names == "a|b"
    assert empty_group.svc_member_refs is None


@pytest.mark.parametrize(
    ("port_text", "expected"), [("80", (80, 80)), (" 1000-2000 ", (1000, 2000)), ("0-65535", (0, 65535))]
)
def test_parse_port_range(port_text: str, expected: tuple[int, int]) -> None:
    assert parse_port_range(port_text) == expected


@pytest.mark.parametrize("port_text", ["", "http", "90-80", "70000", "-1", "1-2-3"])
def test_parse_port_range_rejects_invalid_ports(port_text: str) -> None:
    with pytest.raises(FwoImporterError):
        parse_port_range(port_text)


def test_build_ordered_rulebase_links() -> None:
    links = build_ordered_rulebase_links([("first", True), ("second", False), ("third", True)])

    assert [(link.from_rulebase_uid, link.to_rulebase_uid) for link in links] == [
        (None, "first"),
        ("first", "second"),
        ("second", "third"),
    ]
    assert [link.is_initial for link in links] == [True, False, False]
    assert [link.is_global for link in links] == [True, False, True]
    assert all(link.link_type == "ordered" and not link.is_section for link in links)


def test_build_ordered_rulebase_links_without_rulebases() -> None:
    assert build_ordered_rulebase_links([]) == []


def test_join_refs_and_names_sorts_by_name_and_drops_duplicate_uids() -> None:
    refs, names = join_refs_and_names([("uid-b", "beta"), ("uid-a", "alpha"), ("uid-b", "beta"), ("uid-c", "alpha")])

    assert refs == "uid-a|uid-c|uid-b"
    assert names == "alpha|alpha|beta"


def test_join_refs_and_names_empty() -> None:
    assert join_refs_and_names([]) == ("", "")


def test_dict_list() -> None:
    assert dict_list([{"a": 1}, "skip", 3, {"b": 2}]) == [{"a": 1}, {"b": 2}]
    assert dict_list({"a": 1}) == [{"a": 1}]
    assert dict_list(None) == []
    assert dict_list("text") == []


def test_get_gateway_uid_requires_the_device_uid() -> None:
    assert get_gateway_uid({"uid": " fw-1 ", "name": "fw"}) == " fw-1 "
    with pytest.raises(FwoImporterError, match="gateway 'fw' has no uid"):
        get_gateway_uid({"uid": " ", "name": "fw"})


@pytest.mark.parametrize(
    ("hostname", "expected"),
    [
        ("fd00::1", "[fd00::1]"),
        ("fe80::1%eth0", "[fe80::1%25eth0]"),
        ("[fd00::1]", "[fd00::1]"),
        ("10.0.0.1", "10.0.0.1"),
        ("fmc.example.com", "fmc.example.com"),
        ("fmc.example.com:8443", "fmc.example.com:8443"),
    ],
)
def test_format_url_host(hostname: str, expected: str) -> None:
    assert format_url_host(hostname) == expected


def test_reject_super_manager_devices() -> None:
    management = MagicMock()
    management.name = "fmc"

    reject_super_manager_devices(management, [], "Cisco Firepower Domain")
    with pytest.raises(FwoImporterError, match="use the type 'Cisco Firepower Domain'"):
        reject_super_manager_devices(management, [{"name": "ftd"}], "Cisco Firepower Domain")


def make_named_manager(name: str, uid: str) -> MagicMock:
    manager = MagicMock()
    manager.name = name
    manager.uid = uid
    return manager


def make_super_manager(uid: str, sub_managers: list[MagicMock]) -> MagicMock:
    manager = make_named_manager("fmc", uid)
    manager.sub_managers = sub_managers
    return manager


def test_require_manager_uids_accepts_unique_uids() -> None:
    branch = make_named_manager("branch", "u2")

    require_manager_uids(make_super_manager("u1", [branch]), [branch])


def test_require_manager_uids_ignores_blank_and_shared_uids_of_disabled_sub_managers() -> None:
    branch = make_named_manager("branch", "u2")
    disabled = [make_named_manager("old", ""), make_named_manager("old-1", "x"), make_named_manager("old-2", "x")]

    require_manager_uids(make_super_manager("u1", [branch, *disabled]), [branch])


@pytest.mark.parametrize(
    ("super_uid", "sub_uid", "disabled_uid", "message"),
    [
        ("", "u2", "u3", "management 'fmc' has no uid"),
        ("u1", "  ", "u3", "management 'branch' has no uid"),
        ("u1", "u1", "u3", "managements 'fmc' and 'branch' share the uid 'u1'"),
        ("u1", "u2", "u2", "managements 'branch' and 'old' share the uid 'u2'"),
    ],
)
def test_require_manager_uids_rejects_blank_and_shared_uids(
    super_uid: str, sub_uid: str, disabled_uid: str, message: str
) -> None:
    branch = make_named_manager("branch", sub_uid)
    disabled = make_named_manager("old", disabled_uid)

    with pytest.raises(FwoImporterError, match=message):
        require_manager_uids(make_super_manager(super_uid, [branch, disabled]), [branch])


def make_management_with_devices(name: str, devices: list[dict[str, object]]) -> MagicMock:
    management = MagicMock()
    management.name = name
    management.devices = devices
    return management


def test_unique_gateway_uids_pass_and_other_managements_may_reuse_them() -> None:
    devices: list[dict[str, object]] = [{"name": "fw-a", "uid": "u1"}, {"name": "fw-b", "uid": "u2"}, {"name": "x"}]

    require_unique_gateway_uids(make_management_with_devices("pa-1", devices))
    require_unique_gateway_uids(make_management_with_devices("pa-2", [{"name": "fw-c", "uid": "u1"}]))


@pytest.mark.parametrize(
    "second_device",
    [{"name": "fw-b", "uid": "u1"}, {"name": "fw-b", "uid": "u1", "importDisabled": True}],
)
def test_gateway_uids_shared_within_a_management_fail(second_device: dict[str, object]) -> None:
    management = make_management_with_devices("pa-1", [{"name": "fw-a", "uid": "u1"}, second_device])

    with pytest.raises(FwoImporterError, match="gateways 'fw-a' and 'fw-b' of management 'pa-1' share the uid 'u1'"):
        require_unique_gateway_uids(management)


def test_fqdn_object_without_fqdn_or_comment() -> None:
    assert create_fqdn_network_object("u", "n", None).obj_comment is None
    assert create_fqdn_network_object("u", "n", "", "c").obj_comment == "c"


PANORAMA_TYPE = "Palo Alto Panorama"


def make_typed_manager(type_name: str, is_super_manager: bool, sub_managers: list[MagicMock]) -> MagicMock:
    manager = make_super_manager("u1", sub_managers)
    manager.device_type_name = type_name
    manager.is_super_manager = is_super_manager
    return manager


@pytest.mark.parametrize(
    ("type_name", "is_super_manager", "has_sub_managers"),
    [
        (PANORAMA_TYPE, True, True),
        (PANORAMA_TYPE, True, False),
        ("Palo Alto Management", False, False),
    ],
)
def test_require_super_manager_flag_accepts_a_flag_that_matches_the_type(
    type_name: str, is_super_manager: bool, has_sub_managers: bool
) -> None:
    sub_managers = [make_named_manager("dg", "u2")] if has_sub_managers else []

    require_super_manager_flag(make_typed_manager(type_name, is_super_manager, sub_managers), PANORAMA_TYPE)


@pytest.mark.parametrize(
    ("type_name", "is_super_manager", "has_sub_managers", "message"),
    [
        # a record saved before the type could be a super manager
        (PANORAMA_TYPE, False, False, "is not stored as super management; save it again"),
        (PANORAMA_TYPE, False, True, "is not stored as super management; save it again"),
        ("Palo Alto Management", True, False, "cannot be one; save it again"),
        ("Palo Alto Firewall", False, True, "only the type 'Palo Alto Panorama' can have them"),
    ],
)
def test_require_super_manager_flag_rejects_a_flag_that_does_not_match_the_type(
    type_name: str, is_super_manager: bool, has_sub_managers: bool, message: str
) -> None:
    sub_managers = [make_named_manager("dg", "u2")] if has_sub_managers else []

    with pytest.raises(FwoImporterError, match=message):
        require_super_manager_flag(make_typed_manager(type_name, is_super_manager, sub_managers), PANORAMA_TYPE)
