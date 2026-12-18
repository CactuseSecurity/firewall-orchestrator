"""
ASA Network Object Management

This module handles the normalization of network objects from ASA configurations.
It manages both explicit network objects/groups and implicit network objects created from
inline ACL or group definitions.
"""

from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_base
import fwo_const
from fw_modules.ciscoasa9.asa_acl_parser import AsaConfigParseError
from fw_modules.ciscoasa9.asa_models import AsaNetworkObjectGroupMember, EndpointKind

if TYPE_CHECKING:
    from fw_modules.ciscoasa9.asa_models import (
        AsaNetworkObject,
        AsaNetworkObjectGroup,
        Names,
    )
from models.networkobject import NetworkObject
from netaddr import AddrFormatError, IPAddress, IPNetwork


def create_network_host(name: str, ip_address: str, comment: str | None, ip_version: int) -> NetworkObject:
    """
    Create a normalized host network object.

    Args:
        name: Object name/UID
        ip_address: IP address
        comment: Optional description
        ip_version: IP version (4 or 6)

    Returns:
        Normalized NetworkObject instance

    """
    obj_ip = IPNetwork(f"{ip_address}/128", version=6) if ip_version == 6 else IPNetwork(f"{ip_address}/32")  # noqa: PLR2004
    return NetworkObject(
        obj_uid=name,
        obj_name=name,
        obj_typ="host",
        obj_ip=obj_ip,
        obj_ip_end=obj_ip,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_network_subnet(
    name: str, ip_address: str, subnet_mask: str | None, comment: str | None, ip_version: int
) -> NetworkObject:
    """
    Create a normalized network object.

    Args:
        name: Object name/UID
        ip_address: Network address
        subnet_mask: Subnet mask
        comment: Optional description
        ip_version: IP version (4 or 6)

    Returns:
        Normalized NetworkObject instance

    """
    if ip_version == 6:  # noqa: PLR2004
        # ip_address is expected to be in CIDR notation for IPv6
        network = IPNetwork(ip_address, version=6)
        ip_start = IPNetwork(f"{IPAddress(network.first, version=6)}/128", version=6)
        ip_end = IPNetwork(f"{IPAddress(network.last, version=6)}/128", version=6)
    else:
        if subnet_mask is None:
            raise ValueError("Subnet mask is required for IPv4 subnet objects.")
        network = IPNetwork(f"{ip_address}/{subnet_mask}")
        ip_start = IPNetwork(f"{ip_address}/32")
        ip_end = IPNetwork(f"{IPAddress(network.first + network.size - 1)}/32")

    return NetworkObject(
        obj_uid=name,
        obj_name=name,
        obj_typ="network",
        obj_ip=ip_start,
        obj_ip_end=ip_end,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_network_range(name: str, ip_start: str, ip_end: str, comment: str | None) -> NetworkObject:
    """
    Create a normalized range network object.

    Args:
        name: Object name/UID
        ip_start: Start IP address
        ip_end: End IP address
        comment: Optional description

    Returns:
        Normalized NetworkObject instance

    """
    return NetworkObject(
        obj_uid=name,
        obj_name=name,
        obj_typ="ip_range",
        obj_ip=IPNetwork(f"{ip_start}/32"),
        obj_ip_end=IPNetwork(f"{ip_end}/32"),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_network_group_object(name: str, member_refs: list[str], comment: str | None = None) -> NetworkObject:
    """
    Create a network group object.

    Args:
        name: Group name/UID
        member_refs: List of member network object references
        comment: Optional description

    Returns:
        Normalized NetworkObject group instance

    """
    return NetworkObject(
        obj_uid=name,
        obj_name=name,
        obj_typ="group",
        obj_member_names=fwo_base.sort_and_join(member_refs),
        obj_member_refs=fwo_base.sort_and_join(member_refs),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment=comment,
    )


def create_any_network_object() -> NetworkObject:
    """
    Create the special 'any' network object representing all addresses.

    Returns:
        Normalized NetworkObject for 'any'

    """
    return NetworkObject(
        obj_uid="any",
        obj_name="any",
        obj_typ="network",
        obj_member_names="",
        obj_member_refs="",
        obj_ip=IPNetwork("0.0.0.0/32"),
        obj_ip_end=IPNetwork("255.255.255.255/32"),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_comment="network object created during import",
    )


def normalize_names(names: list[Names]) -> dict[str, NetworkObject]:
    """
    Normalize 'names' entries (simple IP-to-name mappings).

    Args:
        names: List of Names objects from ASA configuration

    Returns:
        Dictionary of normalized network objects keyed by obj_uid

    """
    network_objects: dict[str, NetworkObject] = {}

    for name in names:
        obj = create_network_host(name.name, name.ip_address, name.description, ip_version=4)
        network_objects[name.name] = obj

    return network_objects


def normalize_network_objects(network_objects_list: list[AsaNetworkObject]) -> dict[str, NetworkObject]:
    """
    Normalize network objects from ASA configuration.

    Args:
        network_objects_list: List of AsaNetworkObject instances

    Returns:
        Dictionary of normalized network objects keyed by obj_uid

    """
    network_objects: dict[str, NetworkObject] = {}

    for obj in network_objects_list:
        if obj.fqdn is not None:
            # handle FQDN objects as empty group for now /TODO
            network_obj = create_network_group_object(obj.name, [], obj.description)
            network_objects[obj.name] = network_obj
        elif obj.ip_address and obj.subnet_mask:
            # Network object with subnet mask
            network_obj = create_network_subnet(
                obj.name, obj.ip_address, obj.subnet_mask, obj.description, ip_version=4
            )
            network_objects[obj.name] = network_obj
        elif obj.ip_address and obj.ip_address_end:
            network_obj = create_network_range(obj.name, obj.ip_address, obj.ip_address_end, obj.description)
            network_objects[obj.name] = network_obj
        elif obj.ip_address:
            # Host object (single IP address)
            network_obj = create_network_host(obj.name, obj.ip_address, obj.description, ip_version=4)
            network_objects[obj.name] = network_obj

    return network_objects


def normalize_network_object_groups(
    object_groups: list[AsaNetworkObjectGroup], network_objects: dict[str, NetworkObject]
) -> dict[str, NetworkObject]:
    """
    Normalize network object groups from ASA configuration.

    Args:
        object_groups: List of AsaNetworkObjectGroup instances
        network_objects: Existing network objects dictionary to update
        logger: Logger instance for warnings

    Returns:
        Updated network objects dictionary including groups

    """
    for group in object_groups:
        member_refs: list[str] = []

        for member in group.objects:
            try:
                network_obj = get_network_group_member(member, network_objects)
            except ValueError as e:
                # a dropped member would import a group narrower than the firewall's
                raise AsaConfigParseError(f"unresolvable member of network object-group '{group.name}': {e}") from e
            member_refs.append(network_obj.obj_uid)

        group_obj = create_network_group_object(group.name, member_refs, group.description)
        network_objects[group.name] = group_obj

    return network_objects


def get_network_group_member_host(member: AsaNetworkObjectGroupMember) -> NetworkObject:
    """
    Create a host network object for a network object group member.

    Args:
        member: Network object group member of kind 'host' or 'hostv6'

    Returns:
        NetworkObject instance

    """
    ip_version = 6 if member.kind == "hostv6" else 4
    return create_network_host(member.value, member.value, None, ip_version=ip_version)


def get_network_group_member_ref(member: AsaNetworkObjectGroupMember) -> str:
    """
    Get the reference string for a network object group member.

    Args:
        member: Network object group member
    Returns:

        Reference string for the member

    """
    if member.kind == "subnet":
        if member.mask is None:
            raise ValueError("Subnet mask is required for subnet member kind.")
        return f"{member.value}/{member.mask}"
    return member.value


def create_network_group_member(ref: str, member: AsaNetworkObjectGroupMember) -> NetworkObject:
    """
    Create a network object for a network object group member.

    Args:
        ref: Reference string for the member
        member: Network object group member
    Returns:
        NetworkObject instance

    """
    if member.kind == "host":
        return create_network_host(ref, member.value, None, ip_version=4)
    if member.kind == "hostv6":
        return create_network_host(ref, member.value, None, ip_version=6)
    if member.kind == "subnet":
        return create_network_subnet(ref, member.value, member.mask, None, ip_version=4)
    if member.kind == "subnetv6":
        return create_network_subnet(ref, member.value, None, None, ip_version=6)
    raise ValueError(f"Unsupported member kind '{member.kind}' in network object group.")


def get_network_group_member(
    member: AsaNetworkObjectGroupMember, network_objects: dict[str, NetworkObject]
) -> NetworkObject:
    """
    Get network object for a network object group member reference. If it does not exist, create it.

    Args:
        member: Network object group member
        network_objects: Dictionary of existing network objects

    Returns:
        NetworkObject instance

    """
    if member.kind == "subnet" and member.value in network_objects:  # "network-object NAME MASK" with a name alias
        alias_address = get_subnet_endpoint_address(EndpointKind(kind="subnet", value=member.value), network_objects)
        member = AsaNetworkObjectGroupMember(kind="subnet", value=alias_address, mask=member.mask)
    ref = get_network_group_member_ref(member)
    if ref in network_objects:
        return network_objects[ref]
    if member.kind in ("object", "object-group"):
        raise ValueError(f"Referenced network object '{ref}' not found in configuration.")

    network_object = create_network_group_member(ref, member)
    network_objects[network_object.obj_uid] = network_object
    return network_object


def get_subnet_endpoint_address(endpoint: EndpointKind, network_objects: dict[str, NetworkObject]) -> str:
    """
    Get the network address of a subnet endpoint; with "names" enabled the address may be a name alias.

    Raises:
        ValueError: if the address is neither an IPv4 address nor a defined name

    """
    if endpoint.value in network_objects:
        alias_ip = network_objects[endpoint.value].obj_ip
        if alias_ip is None:
            raise ValueError(f"Subnet address '{endpoint.value}' refers to an object without address.")
        return str(alias_ip.ip)
    try:
        return str(IPAddress(endpoint.value, version=4))
    except (AddrFormatError, ValueError) as error:
        raise ValueError(f"Subnet address '{endpoint.value}' is neither an IPv4 address nor a defined name.") from error


def get_ipv6_or_host_rule_endpoint(endpoint: EndpointKind, network_objects: dict[str, NetworkObject]) -> NetworkObject:
    """
    Get or create the network object for a host (IPv4 or name alias), IPv6 host, IPv6 prefix or any6 endpoint.

    Raises:
        ValueError: if a host is neither an IPv4 address nor a defined name

    """
    if endpoint.kind == "any6":
        return network_objects.get("any6") or create_network_subnet("any6", "::/0", None, None, ip_version=6)
    if endpoint.value in network_objects:
        return network_objects[endpoint.value]
    if endpoint.kind == "hostv6":
        return create_network_host(endpoint.value, endpoint.value, None, ip_version=6)
    if endpoint.kind == "subnetv6":
        return create_network_subnet(endpoint.value, endpoint.value, None, None, ip_version=6)
    try:
        IPAddress(endpoint.value, version=4)
    except (AddrFormatError, ValueError) as error:
        raise ValueError(f"Host '{endpoint.value}' is neither an IPv4 address nor a defined name.") from error
    return create_network_host(endpoint.value, endpoint.value, None, ip_version=4)


def get_network_rule_endpoint(endpoint: EndpointKind, network_objects: dict[str, NetworkObject]) -> NetworkObject:
    """
    Get network object for a rule endpoint. If it does not exist, create it.

    Args:
        endpoint: Rule endpoint (src or dst)
        network_objects: Dictionary of existing network objects

    Returns:
        NetworkObject instance

    """
    if endpoint.kind in ("host", "hostv6", "subnetv6", "any6"):
        network_object = get_ipv6_or_host_rule_endpoint(endpoint, network_objects)
        if network_object.obj_uid in network_objects:
            return network_objects[network_object.obj_uid]
    elif endpoint.kind == "subnet":
        # Subnet with mask (e.g., '10.0.0.0 255.255.255.0')
        # Object name is subnet in CIDR notation
        if endpoint.mask is None:
            raise ValueError("Subnet mask is required for subnet endpoint kind.")
        address = get_subnet_endpoint_address(endpoint, network_objects)
        ref = str(IPNetwork(f"{address}/{endpoint.mask}"))
        if ref in network_objects:
            return network_objects[ref]
        network_object = create_network_subnet(ref, address, endpoint.mask, None, ip_version=4)
    elif endpoint.kind == "any":
        # 'any' keyword (0.0.0.0 - 255.255.255.255)
        if "any" in network_objects:
            return network_objects["any"]
        network_object = create_any_network_object()
    elif endpoint.kind in ("object", "object-group"):
        # Reference to existing object or object-group - assume it already exists
        ref = endpoint.value
        ref_obj = network_objects.get(ref)
        if not ref_obj:
            raise ValueError(f"Referenced network object '{ref}' not found in configuration.")
        return ref_obj
    else:
        raise ValueError(f"Unknown endpoint kind: {endpoint.kind}")

    network_objects[network_object.obj_uid] = network_object
    return network_object
