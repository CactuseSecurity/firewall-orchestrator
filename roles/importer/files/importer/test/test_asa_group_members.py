from __future__ import annotations

import pytest
from fw_modules.ciscoasa9.asa_acl_parser import AsaConfigParseError, parse_access_list_entry
from fw_modules.ciscoasa9.asa_models import AsaServiceObjectGroup, Names
from fw_modules.ciscoasa9.asa_network import normalize_names, normalize_network_object_groups
from fw_modules.ciscoasa9.asa_parser_functions import (
    parse_icmp_object_group_block,
    parse_network_object_group_block,
    parse_protocol_object_group_block,
    parse_service_object_block,
    parse_service_object_group_block,
)
from fw_modules.ciscoasa9.asa_service import normalize_service_object_groups


class TestNetworkGroupMembers:
    def test_name_alias_with_mask_is_resolved_through_the_names_table(self) -> None:
        group = parse_network_object_group_block(
            ["object-group network WEB", " description web servers", " network-object WEBNET 255.255.255.0"]
        )
        network_objects = normalize_names([Names(name="WEBNET", ip_address="192.0.2.0")])

        normalize_network_object_groups([group], network_objects)

        assert network_objects["WEB"].obj_member_refs == "192.0.2.0/255.255.255.0"
        assert network_objects["192.0.2.0/255.255.255.0"].obj_ip_end is not None

    def test_unsupported_member_line_stops_the_import(self) -> None:
        with pytest.raises(AsaConfigParseError, match="network object-group 'WEB'"):
            parse_network_object_group_block(["object-group network WEB", " network-object range 1 2 3"])

    def test_unresolvable_member_stops_the_import(self) -> None:
        group = parse_network_object_group_block(["object-group network WEB", " group-object UNKNOWN"])

        with pytest.raises(AsaConfigParseError, match="unresolvable member"):
            normalize_network_object_groups([group], {})


class TestServiceGroupMembers:
    def test_mixed_group_keeps_every_supported_member(self) -> None:
        group = parse_service_object_group_block(
            [
                "object-group service MIXED",
                " description mixed services",
                " service-object ip",
                " service-object esp",
                " service-object tcp-udp",
                " service-object icmp echo",
                " service-object tcp destination gt 1023",
                " service-object udp lt 100",
                " service-object tcp-udp range ftp-data ftp",
                " service-object object SVC",
                " group-object NESTED",
            ]
        )

        assert group.protocols == ["ip", "esp", "tcp", "udp"]
        assert group.ports_eq == {"icmp": ["echo"]}
        assert group.ports_range == {"tcp": [("1024", "65535")], "udp": [("0", "99")], "tcp-udp": [("ftp-data", "ftp")]}
        assert group.nested_refs == ["SVC", "NESTED"]

    def test_port_group_accepts_named_ranges(self) -> None:
        group = parse_service_object_group_block(
            ["object-group service PORTS tcp", " port-object range ftp-data ftp", " port-object eq www"]
        )

        assert group.ports_range == {"tcp": [("ftp-data", "ftp")]}
        assert group.ports_eq == {"tcp": ["www"]}

    @pytest.mark.parametrize(
        "block",
        [
            ["object-group service MIXED", " service-object tcp source eq 53"],
            ["object-group service MIXED", " service-object tcp destination neq 80"],
            ["object-group service MIXED", " service-object tcp destination eq no-such-port"],
            ["object-group service MIXED", " service-object icmp echo 3"],
            ["object-group service PORTS tcp", " port-object range ftp-data no-such-port"],
            ["object-group service PORTS tcp", " port-object neq 80"],
        ],
    )
    def test_unsupported_member_line_stops_the_import(self, block: list[str]) -> None:
        with pytest.raises(AsaConfigParseError, match="service object-group"):
            parse_service_object_group_block(block)

    def test_tcp_udp_range_covers_both_protocols(self) -> None:
        group = parse_service_object_group_block(["object-group service MIXED", " service-object tcp-udp range 10 20"])

        service_objects = normalize_service_object_groups([group], {})

        assert service_objects["MIXED"].svc_member_refs is not None
        assert set(service_objects["MIXED"].svc_member_refs.split("|")) == {"10-20-tcp", "10-20-udp"}

    def test_protocol_and_icmp_groups_reject_unknown_lines(self) -> None:
        with pytest.raises(AsaConfigParseError, match="protocol object-group"):
            parse_protocol_object_group_block(["object-group protocol P", " protocol-object tcp", " unknown line"])
        with pytest.raises(AsaConfigParseError, match="icmp-type object-group"):
            parse_icmp_object_group_block(["object-group icmp-type I", " icmp-object no-such-type"])


class TestIcmpTypes:
    ICMP_GROUP = AsaServiceObjectGroup(
        name="ICMP_TYPES",
        proto_mode=None,
        ports_eq={"icmp": ["echo"]},
        ports_range={},
        nested_refs=[],
        protocols=[],
        description=None,
    )
    NESTING_GROUP = AsaServiceObjectGroup(
        name="OUTER",
        proto_mode=None,
        ports_eq={},
        ports_range={},
        nested_refs=["ICMP_TYPES"],
        protocols=[],
        description=None,
    )

    def test_deny_with_icmp_type_stops_the_import(self) -> None:
        with pytest.raises(AsaConfigParseError, match="icmp type in deny entry"):
            parse_access_list_entry("access-list A extended deny icmp any any echo", [], [], [])

    def test_permit_with_icmp_type_is_imported_for_all_icmp_types(self) -> None:
        entry = parse_access_list_entry("access-list A extended permit icmp any any echo", [], [], [])

        assert entry.action == "permit"

    def test_deny_of_all_icmp_is_imported(self) -> None:
        entry = parse_access_list_entry("access-list A extended deny icmp any any", [], [], [])

        assert entry.action == "deny"

    def test_deny_through_nested_icmp_type_group_stops_the_import(self) -> None:
        groups = [self.ICMP_GROUP, self.NESTING_GROUP]

        with pytest.raises(AsaConfigParseError, match="icmp type in deny entry"):
            parse_access_list_entry("access-list A extended deny icmp any any object-group OUTER", [], [], groups)

    def test_deny_through_icmp_service_object_stops_the_import(self) -> None:
        svc_object = parse_service_object_block(["object service PING", " service icmp echo"])
        assert svc_object is not None

        with pytest.raises(AsaConfigParseError, match="icmp type in deny entry"):
            parse_access_list_entry("access-list A extended deny object PING any any", [], [svc_object], [])

    def test_icmp6_service_object_keeps_its_protocol(self) -> None:
        svc_object = parse_service_object_block(["object service PING6", " service icmp6"])

        assert svc_object is not None
        assert svc_object.protocol == "icmp6"
        assert svc_object.icmp_type is None
