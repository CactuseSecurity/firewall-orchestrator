from typing import Any

import pytest
from fw_modules.fortiadom5ff.fmgr_network import (
    normalize_network_object,
    normalize_vip_object,
    normalize_vip_object_nat_ip,
)
from fwo_const import ANY_IP_END, ANY_IP_START


def test_normalize_vip_object_with_mappedip_creates_nat_object():
    obj_orig = {"name": "vip1", "extip": ["203.0.113.5"], "mappedip": ["10.0.0.5"]}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert obj["obj_nat_ip"] == "10.0.0.5"
    assert obj["obj_nat_ip_end"] == "10.0.0.5"
    assert len(nw_objects) == 1
    nat_obj = nw_objects[0]
    assert nat_obj["obj_ip"] == "10.0.0.5"
    assert nat_obj["obj_name"] == "10.0.0.5_NatNwObj"
    assert nat_obj["obj_uid"] == "10.0.0.5_NatNwObj"


def test_normalize_vip_object_with_empty_mappedip_does_not_crash():
    obj_orig = {"name": "LB-SSMTP", "extip": ["203.0.113.5"], "mappedip": []}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert "obj_nat_ip" not in obj
    assert nw_objects == []


def test_normalize_vip_object_with_missing_mappedip_key_does_not_crash():
    obj_orig = {"name": "LB-SSMTP", "extip": ["203.0.113.5"]}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert "obj_nat_ip" not in obj
    assert nw_objects == []


def test_normalize_vip_object_nat_ip_leaves_obj_untouched_when_mappedip_missing():
    obj_orig = {"name": "LB-SSMTP"}
    obj: dict[str, Any] = {}
    nat_obj: dict[str, Any] = {}

    normalize_vip_object_nat_ip(obj_orig, obj, nat_obj)

    assert "obj_nat_ip" not in obj
    assert nat_obj == {}


def test_normalize_vip_object_without_extip_field_skips_nat_handling():
    obj_orig = {"name": "vip_no_extip", "mappedip": ["10.0.0.5"]}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert obj["obj_typ"] == "host"
    assert "obj_nat_ip" not in obj
    assert nw_objects == []


def test_normalize_vip_object_with_multiple_extip_uses_first():
    obj_orig = {"name": "vip_multi_extip", "extip": ["203.0.113.7", "203.0.113.8"], "mappedip": ["10.0.0.7"]}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert obj["obj_ip"] == "203.0.113.7"


def test_normalize_vip_object_with_extip_range_sets_obj_ip_end():
    obj_orig = {"name": "vip_range", "extip": ["203.0.113.1-203.0.113.10"], "mappedip": []}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert obj["obj_ip"] == "203.0.113.1"
    assert obj["obj_ip_end"] == "203.0.113.10"


def test_normalize_vip_object_with_extip_range_and_host_mappedip_does_not_leak_extip_end():
    obj_orig = {"name": "vip_range_host_nat", "extip": ["1.1.1.1-1.1.1.5"], "mappedip": ["10.0.0.1"]}
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    assert obj["obj_nat_ip_end"] == "10.0.0.1"
    [nat_obj] = nw_objects
    assert nat_obj["obj_ip_end"] == "10.0.0.1"
    assert nat_obj["obj_name"] == "10.0.0.1_NatNwObj"


def test_normalize_vip_object_with_associated_interface_sets_nat_obj_zone():
    obj_orig = {
        "name": "vip_zone",
        "extip": ["203.0.113.9"],
        "mappedip": ["10.0.0.9"],
        "associated-interface": ["port1"],
    }
    obj: dict[str, Any] = {}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, obj, nw_objects)

    [nat_obj] = nw_objects
    assert nat_obj["obj_zone"] == "port1"


def test_normalize_vip_object_does_not_append_duplicate_nat_object():
    obj_orig = {"name": "vip_dup", "extip": ["203.0.113.11"], "mappedip": ["10.0.0.11"]}
    nw_objects: list[dict[str, Any]] = []

    normalize_vip_object(obj_orig, {}, nw_objects)
    normalize_vip_object(obj_orig, {}, nw_objects)

    assert len(nw_objects) == 1


def test_normalize_vip_object_nat_ip_with_multiple_mappedip_uses_first():
    obj_orig = {"name": "vip_multi_mappedip", "mappedip": ["10.0.0.1", "10.0.0.2"]}
    obj: dict[str, Any] = {}
    nat_obj: dict[str, Any] = {}

    normalize_vip_object_nat_ip(obj_orig, obj, nat_obj)

    assert obj["obj_nat_ip"] == "10.0.0.1"


def test_normalize_vip_object_nat_ip_with_range_mappedip_sets_range_fields():
    obj_orig = {"name": "vip_range_mappedip", "mappedip": ["10.0.0.5-10.0.0.10"]}
    obj: dict[str, Any] = {}
    nat_obj: dict[str, Any] = {}

    normalize_vip_object_nat_ip(obj_orig, obj, nat_obj)

    assert obj["obj_nat_ip"] == "10.0.0.5"
    assert obj["obj_nat_ip_end"] == "10.0.0.10"
    assert nat_obj["obj_name"] == "10.0.0.5-10.0.0.10_NatNwObj"


def normalize_address(obj_orig: dict[str, Any]) -> dict[str, Any]:
    nw_objects: list[dict[str, Any]] = []
    normalize_network_object(obj_orig, nw_objects, {}, {}, {}, "/pm/config/adom/a/obj/firewall/address")
    [nw_object] = nw_objects
    return nw_object


@pytest.mark.parametrize(
    "obj_orig",
    [
        {"name": "geo", "type": "geography", "country": "CN", "subnet": ["0.0.0.0", "0.0.0.0"]},
        {"name": "wc", "type": "wildcard", "wildcard": ["10.0.0.0", "255.0.255.0"], "subnet": ["0.0.0.0", "0.0.0.0"]},
        {"name": "sdn", "type": "dynamic", "sdn": "aws"},
        {"name": "mac", "type": "mac", "macaddr": ["00:11:22:33:44:55"]},
        {"name": "if", "type": "interface-subnet", "subnet": ["10.1.0.1", "255.255.255.0"]},
        {"name": "geo-numeric", "type": 4, "country": "CN", "subnet": ["0.0.0.0", "0.0.0.0"]},
        {"name": "mac-numeric", "type": 9, "macaddr": ["00:11:22:33:44:55"], "subnet": ["0.0.0.0", "0.0.0.0"]},
        {"name": "sdn-numeric", "type": 7, "sdn": "aws", "subnet": ["0.0.0.0", "0.0.0.0"]},
    ],
)
def test_normalize_network_object_imports_dynamic_addresses_without_ip(obj_orig: dict[str, Any]) -> None:
    obj = normalize_address(obj_orig)

    assert obj["obj_typ"] == "dynamic_net_obj"
    assert obj["obj_ip"] is None
    assert obj["obj_ip_end"] is None


def test_normalize_network_object_does_not_widen_an_unknown_type_to_any() -> None:
    obj = normalize_address({"name": "odd", "type": "route-tag", "route-tag": 7})

    assert obj["obj_typ"] == "dynamic_net_obj"
    assert obj["obj_ip"] != ANY_IP_START
    assert obj["obj_ip_end"] != ANY_IP_END


@pytest.mark.parametrize("address_type", ["ipmask", 0])
def test_normalize_network_object_keeps_subnet_addresses(address_type: str | int) -> None:
    obj = normalize_address(
        {"name": "net", "type": address_type, "country": "", "subnet": ["10.0.0.0", "255.255.255.0"]}
    )

    assert obj["obj_typ"] == "network"
    assert obj["obj_ip"] == "10.0.0.0"
    assert obj["obj_ip_end"] == "10.0.0.255"
