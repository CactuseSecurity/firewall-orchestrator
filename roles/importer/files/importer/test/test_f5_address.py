from __future__ import annotations

import pytest
from fw_modules.f5bigip15ff.f5_address import (
    format_address,
    format_endpoint,
    get_folder,
    get_name,
    get_prefix_length,
    is_any_source,
    split_destination,
    split_port,
)


def test_folder_and_name() -> None:
    assert get_folder("/Common/app.app/web") == "/Common/app.app"
    assert get_name("/Common/app.app/web") == "web"


@pytest.mark.parametrize(
    ("endpoint", "expected"),
    [
        ("10.0.0.1:80", ("10.0.0.1", "80")),
        ("10.0.0.1%2:80", ("10.0.0.1%2", "80")),
        ("web01:https", ("web01", "https")),
        ("10.0.0.1", ("10.0.0.1", "")),
        ("2001:db8::1.443", ("2001:db8::1", "443")),
        ("2001:db8::1%6.any", ("2001:db8::1%6", "any")),
        ("2001:db8::1", ("2001:db8::1", "")),
        ("any6.0", ("any6", "0")),
        ("", ("", "")),
    ],
)
def test_split_port(endpoint: str, expected: tuple[str, str]) -> None:
    assert split_port(endpoint) == expected


class TestSplitDestination:
    def test_address_without_object(self) -> None:
        assert split_destination("/Common/10.1.2.3%2:443", {}) == (None, "10.1.2.3%2", "443")

    @pytest.mark.parametrize("destination", ["/T/app/shop_address:443", "/T/app/shop_address.443"])
    def test_named_virtual_address(self, destination: str) -> None:
        virtual_address = {"name": "shop_address", "address": "10.1.2.3"}

        result = split_destination(destination, {"/T/app/shop_address": virtual_address})

        assert result == (virtual_address, "10.1.2.3", "443")

    def test_name_is_used_if_the_object_has_no_address(self) -> None:
        assert split_destination("/Common/x:1", {"/Common/x": {"name": "x"}})[1] == "x"


@pytest.mark.parametrize(
    ("mask", "expected"),
    [
        ("255.255.255.255", 32),
        ("255.255.255.0", 24),
        ("ffff:ffff::", 32),
        ("any", 0),
        ("any6", 0),
        ("18", 18),
        ("", None),
        ("x", None),
    ],
)
def test_prefix_length(mask: str, expected: int | None) -> None:
    assert get_prefix_length(mask) == expected


@pytest.mark.parametrize(
    ("address", "mask", "expected"),
    [
        ("10.1.2.3", "255.255.255.255", "10.1.2.3"),
        ("10.1.2.3%2", "", "10.1.2.3%2"),
        ("10.1.0.0%2", "255.255.0.0", "10.1.0.0%2/16"),
        ("192.0.2.0", "24", "192.0.2.0/24"),
        ("0.0.0.0", "any", "any"),
        ("any%3", "any", "any%3"),
        ("::", "any6", "any6"),
        ("any6", "", "any6"),
        ("2001:db8::", "ffff:ffff::", "2001:db8::/32"),
        ("2001:db8::1", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", "2001:db8::1"),
    ],
)
def test_format_address(address: str, mask: str, expected: str) -> None:
    assert format_address(address, mask) == expected


@pytest.mark.parametrize(
    ("address", "port", "expected"),
    [
        ("10.1.2.3", "443", "10.1.2.3:443"),
        ("any", "0", "any:any"),
        ("10.1.2.3", "", "10.1.2.3:any"),
        ("2001:db8::1%2", "80", "[2001:db8::1%2]:80"),
    ],
)
def test_format_endpoint(address: str, port: str, expected: str) -> None:
    assert format_endpoint(address, port) == expected


@pytest.mark.parametrize(
    ("source", "expected"),
    [
        ("", True),
        ("0.0.0.0/0", True),
        ("0.0.0.0%2/0", True),
        ("::/0", True),
        ("any/any", True),
        ("any6%1/0", True),
        ("0.0.0.0", True),
        ("0.0.0.0/8", False),
        ("10.0.0.0/8", False),
        ("/Common/clients", False),
    ],
)
def test_is_any_source(source: str, expected: bool) -> None:
    assert is_any_source(source) is expected
