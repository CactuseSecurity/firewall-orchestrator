"""Pydantic models of the PAN-OS REST API entries (firewall and Panorama) that the importer reads."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

# the XML attribute holding the name of an entry in the PAN-OS REST API answers
PALO_NAME_ATTRIBUTE = "@name"


class PaloBaseModel(BaseModel):
    model_config = ConfigDict(populate_by_name=True, extra="ignore")


class PaloMemberList(PaloBaseModel):
    """A PAN-OS member list ({"member": [...]}); a single member may come as plain string."""

    member: list[str] = []

    @field_validator("member", mode="before")
    @classmethod
    def wrap_single_member(cls, value: Any) -> Any:
        if isinstance(value, str):
            return [value]
        return value


def members_of(member_list: PaloMemberList | None) -> list[str]:
    """Return the members of an optional member list."""
    return list(member_list.member) if member_list is not None else []


class PaloAddress(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)
    ip_netmask: str | None = Field(default=None, alias="ip-netmask")
    ip_range: str | None = Field(default=None, alias="ip-range")
    ip_wildcard: str | None = Field(default=None, alias="ip-wildcard")
    fqdn: str | None = None
    description: str | None = None
    tag: PaloMemberList | None = None


class PaloDynamicFilter(PaloBaseModel):
    filter: str = ""


class PaloAddressGroup(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)
    static: PaloMemberList | None = None
    dynamic: PaloDynamicFilter | None = None
    description: str | None = None
    tag: PaloMemberList | None = None


class PaloPortSpec(PaloBaseModel):
    port: str
    source_port: str | None = Field(default=None, alias="source-port")


class PaloServiceProtocol(PaloBaseModel):
    tcp: PaloPortSpec | None = None
    udp: PaloPortSpec | None = None
    sctp: PaloPortSpec | None = None


class PaloService(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)
    protocol: PaloServiceProtocol | None = None
    description: str | None = None
    tag: PaloMemberList | None = None


class PaloServiceGroup(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)
    members: PaloMemberList | None = None
    tag: PaloMemberList | None = None


class PaloZone(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)


class PaloSecurityRule(PaloBaseModel):
    name: str = Field(alias=PALO_NAME_ATTRIBUTE)
    uuid: str | None = Field(default=None, alias="@uuid")
    from_zones: PaloMemberList | None = Field(default=None, alias="from")
    to_zones: PaloMemberList | None = Field(default=None, alias="to")
    source: PaloMemberList | None = None
    destination: PaloMemberList | None = None
    source_user: PaloMemberList | None = Field(default=None, alias="source-user")
    application: PaloMemberList | None = None
    service: PaloMemberList | None = None
    negate_source: str | None = Field(default=None, alias="negate-source")
    negate_destination: str | None = Field(default=None, alias="negate-destination")
    action: Literal["allow", "deny", "drop", "reset-client", "reset-server", "reset-both"] = "allow"
    disabled: str | None = None
    log_start: str | None = Field(default=None, alias="log-start")
    log_end: str | None = Field(default=None, alias="log-end")
    description: str | None = None
    tag: PaloMemberList | None = None


class PaloScopeConfig(PaloBaseModel):
    """Objects and rulebases of one location: shared, a virtual system (firewall) or a device group (Panorama)."""

    location: Literal["shared", "vsys", "device-group"]
    name: str
    addresses: list[PaloAddress] = []
    address_groups: list[PaloAddressGroup] = []
    services: list[PaloService] = []
    service_groups: list[PaloServiceGroup] = []
    zones: list[PaloZone] = []
    # rulebase key (pre, post, security) -> rules in processing order
    rulebases: dict[str, list[PaloSecurityRule]] = {}


class PaloNativeConfig(PaloBaseModel):
    is_panorama: bool = False
    shared: PaloScopeConfig = Field(default_factory=lambda: PaloScopeConfig(location="shared", name="shared"))
    scopes: list[PaloScopeConfig] = []
