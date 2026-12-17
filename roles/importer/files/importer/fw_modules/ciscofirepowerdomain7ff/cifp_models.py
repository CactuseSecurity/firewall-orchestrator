"""Pydantic models of the Cisco Secure Firewall Management Center (FMC) REST API objects that the importer reads."""

from __future__ import annotations

from typing import Literal, cast

from pydantic import BaseModel, ConfigDict, model_validator
from pydantic.alias_generators import to_camel


class FmcBaseModel(BaseModel):
    model_config = ConfigDict(alias_generator=to_camel, validate_by_name=True, extra="ignore")

    @model_validator(mode="before")
    @classmethod
    def drop_null_values(cls, data: object) -> object:
        """
        The FMC may send null for an unset field, which then keeps its default (e.g. an empty list), or null entries
        in a list, which are left out.
        """
        if not isinstance(data, dict):
            return data
        values: dict[str, object] = {}
        for key, value in cast("dict[str, object]", data).items():
            if isinstance(value, list):
                values[key] = [entry for entry in cast("list[object]", value) if entry is not None]
            elif value is not None:
                values[key] = value
        return values


class FmcRef(FmcBaseModel):
    id: str | None = None
    name: str | None = None
    type: str | None = None


class FmcMetadataDomain(FmcBaseModel):
    id: str | None = None
    name: str | None = None


class FmcMetadata(FmcBaseModel):
    domain: FmcMetadataDomain | None = None
    rule_index: int | None = None


class FmcOwnedObject(FmcBaseModel):
    id: str
    name: str
    type: str
    description: str | None = None
    metadata: FmcMetadata | None = None

    @property
    def owner_domain_uid(self) -> str | None:
        if self.metadata is None or self.metadata.domain is None:
            return None
        return self.metadata.domain.id


class FmcNetworkObject(FmcOwnedObject):
    """Host, Network, Range or FQDN object."""

    value: str | None = None


class FmcNetworkLiteral(FmcBaseModel):
    type: str | None = None
    value: str


class FmcNetworkGroup(FmcOwnedObject):
    objects: list[FmcRef] = []
    literals: list[FmcNetworkLiteral] = []


class FmcPortObject(FmcOwnedObject):
    """ProtocolPortObject, ICMPV4Object or ICMPV6Object."""

    protocol: str | None = None
    port: str | None = None
    icmp_type: str | None = None
    code: str | None = None


class FmcPortLiteral(FmcBaseModel):
    type: str
    protocol: str | None = None
    port: str | None = None
    icmp_type: str | None = None


class FmcPortGroup(FmcOwnedObject):
    objects: list[FmcRef] = []


class FmcNetworkSelection(FmcBaseModel):
    objects: list[FmcRef] = []
    literals: list[FmcNetworkLiteral] = []


class FmcPortSelection(FmcBaseModel):
    objects: list[FmcRef] = []
    literals: list[FmcPortLiteral] = []


class FmcObjectSelection(FmcBaseModel):
    objects: list[FmcRef] = []


class FmcCriteriaSelection(FmcBaseModel):
    """A rule criterion the importer does not normalize (users, URLs, VLAN tags, ...): only whether it is set counts."""

    model_config = ConfigDict(alias_generator=to_camel, validate_by_name=True, extra="allow")

    @model_validator(mode="before")
    @classmethod
    def wrap_other_shapes(cls, data: object) -> object:
        """A criterion in another shape than an object (e.g. a plain list) is kept as its only entry."""
        if isinstance(data, dict):
            return cast("dict[str, object]", data)
        return {"entries": data}

    def has_entries(self) -> bool:
        """Whether any list or value of the criterion is non-empty: '{"objects": []}' is not set."""
        return any(bool(value) for value in (self.model_extra or {}).values())


class FmcApplicationSelection(FmcBaseModel):
    applications: list[FmcRef] = []
    application_filters: list[FmcRef] = []
    inline_application_filters: list[FmcCriteriaSelection] = []


class FmcAccessRule(FmcBaseModel):
    id: str
    name: str
    action: Literal["ALLOW", "TRUST", "BLOCK", "BLOCK_INTERACTIVE", "BLOCK_RESET", "BLOCK_RESET_INTERACTIVE", "MONITOR"]
    enabled: bool = True
    source_networks: FmcNetworkSelection | None = None
    destination_networks: FmcNetworkSelection | None = None
    source_ports: FmcPortSelection | None = None
    destination_ports: FmcPortSelection | None = None
    source_zones: FmcObjectSelection | None = None
    destination_zones: FmcObjectSelection | None = None
    applications: FmcApplicationSelection | None = None
    source_dynamic_objects: FmcObjectSelection | None = None
    destination_dynamic_objects: FmcObjectSelection | None = None
    # criteria the normalized rule cannot express; they are named in the rule comment
    users: FmcCriteriaSelection | None = None
    urls: FmcCriteriaSelection | None = None
    vlan_tags: FmcCriteriaSelection | None = None
    source_security_group_tags: FmcCriteriaSelection | None = None
    destination_security_group_tags: FmcCriteriaSelection | None = None
    time_range_objects: list[FmcRef] = []
    log_begin: bool = False
    log_end: bool = False
    description: str | None = None
    metadata: FmcMetadata | None = None


class FmcAccessPolicy(FmcBaseModel):
    id: str
    name: str
    owner_domain_uid: str | None = None
    rules: list[FmcAccessRule] = []


class FmcDevice(FmcBaseModel):
    id: str
    name: str
    access_policy: FmcRef | None = None


class FmcDomainConfig(FmcBaseModel):
    """The objects, devices and access policies read in one FMC domain."""

    domain_uid: str
    domain_name: str
    network_objects: list[FmcNetworkObject] = []
    network_groups: list[FmcNetworkGroup] = []
    port_objects: list[FmcPortObject] = []
    port_groups: list[FmcPortGroup] = []
    security_zones: list[FmcRef] = []
    devices: list[FmcDevice] = []
    access_policies: list[FmcAccessPolicy] = []


class FmcNativeConfig(FmcBaseModel):
    """
    The native configuration of an FMC.

    For a super manager (multi-domain FMC) the first domain is the global domain, the others the domains of the
    sub-managements. For a single management it is the one domain of the management.
    """

    is_multi_domain: bool = False
    domains: list[FmcDomainConfig] = []
