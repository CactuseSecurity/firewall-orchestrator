"""
Addresses, ports and paths as written by a BIG-IP.

Destinations are '<folder>/<address or name of a virtual address><separator><port>'. The separator is ':', but '.' after
an IPv6 address; an address may have a route domain ('10.1.2.3%2'). Port 0 and the addresses 0.0.0.0 and :: mean any.
"""

from __future__ import annotations

import ipaddress
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    from collections.abc import Mapping

ANY = "any"
ANY_IPV6 = "any6"
ANY_IPV4_ADDRESSES = {ANY, "0.0.0.0"}
ANY_IPV6_ADDRESSES = {ANY_IPV6, "::"}
ANY_PORTS = {"", "0", ANY}
PORT_SEPARATOR = ":"
IPV6_PORT_SEPARATOR = "."
MIN_IPV6_COLONS = 2
IPV4_BITS = 32
IPV6_BITS = 128


def get_folder(full_path: str) -> str:
    """The folder of an object with leading slash, '/Common/app' for '/Common/app/web'."""
    return full_path.rpartition("/")[0]


def get_name(full_path: str) -> str:
    return full_path.rpartition("/")[2]


def split_port(endpoint: str) -> tuple[str, str]:
    """Split '<address><separator><port>' (without folder) into address and port, which is empty if missing."""
    is_ipv6 = endpoint.count(PORT_SEPARATOR) >= MIN_IPV6_COLONS or endpoint.startswith(ANY_IPV6)
    address, separator, port = endpoint.rpartition(IPV6_PORT_SEPARATOR if is_ipv6 else PORT_SEPARATOR)
    return (address, port) if separator else (endpoint, "")


def split_destination(
    destination: str, virtual_addresses: Mapping[str, dict[str, Any]]
) -> tuple[dict[str, Any] | None, str, str]:
    """
    Split the destination of a virtual server.

    Returns:
        tuple: The virtual address object (None if unknown), its address and the port.

    """
    folder, endpoint = get_folder(destination), get_name(destination)
    for separator in (PORT_SEPARATOR, IPV6_PORT_SEPARATOR):
        name, _, port = endpoint.rpartition(separator)
        virtual_address = virtual_addresses.get(f"{folder}/{name}")
        if virtual_address is not None:
            return virtual_address, str(virtual_address.get("address") or name), port
    address, port = split_port(endpoint)
    return None, address, port


def get_prefix_length(mask: str) -> int | None:
    """Prefix length of a netmask (which may already be written as one), None if it is missing or no netmask."""
    if mask.isdigit():
        return int(mask)
    if mask in (ANY, ANY_IPV6):
        return 0
    try:
        return int(ipaddress.ip_address(mask)).bit_count()
    except ValueError:
        return None


def format_address(address: str, mask: str = "") -> str:
    """Write an address with its prefix length, unless it is a single address, or as 'any'."""
    plain_address, percent, route_domain = address.partition("%")
    suffix = percent + route_domain
    prefix_length = get_prefix_length(mask)
    if plain_address in ANY_IPV4_ADDRESSES:
        return ANY + suffix
    if plain_address in ANY_IPV6_ADDRESSES:
        return ANY_IPV6 + suffix
    address_bits = IPV6_BITS if PORT_SEPARATOR in plain_address else IPV4_BITS
    if prefix_length in (None, address_bits):
        return address
    return f"{address}/{prefix_length}"


def format_port(port: str) -> str:
    return ANY if port in ANY_PORTS else port


def format_endpoint(address: str, port: str) -> str:
    """Write '<address>:<port>', an IPv6 address in brackets."""
    host = f"[{address}]" if PORT_SEPARATOR in address else address
    return f"{host}{PORT_SEPARATOR}{format_port(port)}"


def is_any_source(source: str) -> bool:
    """
    Whether a source restriction ('0.0.0.0/0', '::%2/0', 'any/any', none) allows every address; it may also be the path
    of an address list.
    """
    if not source:
        return True
    network, _, mask = source.partition("/")
    is_any_address = network.partition("%")[0] in ANY_IPV4_ADDRESSES | ANY_IPV6_ADDRESSES
    return is_any_address and get_prefix_length(mask) in (None, 0)
