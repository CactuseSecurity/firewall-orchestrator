from __future__ import annotations

from typing import Any, cast

from fw_modules.guardicoremanagementREST.gc_const import GC_DEFAULT_IP_PROTOCOLS
from pydantic import BaseModel, ConfigDict, Field, field_validator


class GcLabelRef(BaseModel):
    """Reference to a label as used in rules, label groups and assets: a full object or only the label id."""

    model_config = ConfigDict(extra="ignore")

    id: str
    key: str | None = None
    value: str | None = None

    @field_validator("id", mode="before")
    @classmethod
    def convert_id(cls, value: object) -> object:
        return str(value) if isinstance(value, int) else value


def convert_ids_to_refs(items: object) -> object:
    """Accept plain ids (as in published versions) besides reference objects."""
    if isinstance(items, list):
        return [{"id": item} if isinstance(item, str) else item for item in cast("list[object]", items)]
    return items


class GcAndLabels(BaseModel):
    model_config = ConfigDict(extra="ignore")

    and_labels: list[GcLabelRef] = []

    @field_validator("and_labels", mode="before")
    @classmethod
    def convert_and_labels(cls, items: object) -> object:
        return convert_ids_to_refs(items)


class GcOrLabels(BaseModel):
    model_config = ConfigDict(extra="ignore")

    or_labels: list[GcAndLabels] = []


class GcCriterion(BaseModel):
    model_config = ConfigDict(extra="ignore")

    field: str | None = None
    op: str | None = None
    argument: Any = None


class GcLabel(BaseModel):
    model_config = ConfigDict(extra="ignore")

    id: str
    key: str
    value: str
    dynamic_criteria: list[GcCriterion] = []
    static_criteria: list[GcCriterion] = []
    implicit_criteria: list[GcCriterion] = []
    comment: str | None = None


class GcLabelGroupVersion(BaseModel):
    """The name and labels of a label group in one version: the draft or the published version."""

    model_config = ConfigDict(extra="ignore")

    key: str | None = None
    value: str | None = None
    name: str | None = None
    include_labels: GcOrLabels = Field(default_factory=GcOrLabels)
    exclude_labels: GcOrLabels = Field(default_factory=GcOrLabels)


class GcLabelGroup(GcLabelGroupVersion):
    """
    A label group as the label group list returns it.

    The top level holds the draft, which an edit in Centra changes at once (state CREATED or MODIFIED), while
    published_version holds the version Centra enforces, with plain label ids. A label group that was never published
    has published_version null.
    """

    id: str
    state: str | None = None
    published_version: GcLabelGroupVersion | None = None

    def get_published_version(self) -> GcLabelGroupVersion | None:
        """
        Return the version Centra enforces, None for a label group that was never published.

        A response without published_version at all (older Centra releases) counts as published at the top level.
        """
        if "published_version" not in self.model_fields_set:
            return self
        return self.published_version


class GcNic(BaseModel):
    model_config = ConfigDict(extra="ignore")

    ip_addresses: list[str] = []


class GcAsset(BaseModel):
    model_config = ConfigDict(extra="ignore")

    id: str
    name: str = ""
    status: str | None = None
    nics: list[GcNic] = []
    labels: list[GcLabelRef] = []
    os_info: dict[str, Any] | None = None

    def get_ip_addresses(self) -> list[str]:
        ips: list[str] = []
        for nic in self.nics:
            ips.extend(ip for ip in nic.ip_addresses if ip not in ips)
        return ips


class GcObjectRef(BaseModel):
    """Reference to an asset or label group within a rule side."""

    model_config = ConfigDict(extra="ignore")

    id: str
    name: str | None = None


class GcRuleSide(BaseModel):
    """
    Source or destination of a rule. An empty side matches any address.

    Fields this importer cannot express as addresses (e.g. processes or domains) end up in model_extra.
    """

    model_config = ConfigDict(extra="allow")

    labels: GcOrLabels | None = None
    label_groups: list[GcObjectRef] = []
    label_group_ids: list[str] = []
    assets: list[GcObjectRef] = []
    asset_ids: list[str] = []
    subnets: list[str] = []
    address_classification: str | None = None

    @field_validator("label_groups", "assets", mode="before")
    @classmethod
    def convert_object_refs(cls, items: object) -> object:
        return convert_ids_to_refs(items)

    def get_unsupported_fields(self) -> list[str]:
        return sorted(key for key, value in (self.model_extra or {}).items() if value)


class GcPortRange(BaseModel):
    model_config = ConfigDict(extra="ignore")

    start: int
    end: int


class GcIcmpMatch(BaseModel):
    model_config = ConfigDict(extra="ignore")

    icmp_type: int | None = None
    icmp_codes: list[int] = []


class GcAuthor(BaseModel):
    model_config = ConfigDict(extra="ignore")

    username: str | None = None


class GcRule(BaseModel):
    model_config = ConfigDict(extra="ignore")

    id: str
    action: str
    section_position: str
    state: str | None = None
    enabled: bool = True
    comments: str | None = None
    ruleset_name: str | None = None
    ip_protocols: list[str] = []
    ports: list[int] = []
    port_ranges: list[GcPortRange] = []
    exclude_ports: list[int] = []
    exclude_port_ranges: list[GcPortRange] = []
    icmp_matches: list[GcIcmpMatch] = []
    source: GcRuleSide = Field(default_factory=GcRuleSide)
    destination: GcRuleSide = Field(default_factory=GcRuleSide)
    last_hit: int | None = None
    author: GcAuthor | None = None
    creation_time: int | str | None = None
    network_profile: str | None = None
    attributes: dict[str, Any] = {}

    def get_ip_protocols(self) -> list[str]:
        """Return the protocols of the rule; a rule without the field has TCP and UDP, the documented default."""
        if "ip_protocols" not in self.model_fields_set:
            return list(GC_DEFAULT_IP_PROTOCOLS)
        return self.ip_protocols

    def get_creation_order(self) -> tuple[int, str]:
        """Return a key that orders rules by creation time (epoch milliseconds, unknown first), then by id."""
        creation_time = self.creation_time
        if isinstance(creation_time, str):
            creation_time = int(creation_time) if creation_time.isdigit() else None
        return (creation_time if creation_time is not None else 0, self.id)


class GuardicoreConfig(BaseModel):
    """Native Guardicore configuration as fetched from the management API (and stored as native config)."""

    model_config = ConfigDict(extra="ignore")

    labels: list[GcLabel] = []
    label_groups: list[GcLabelGroup] = []
    assets: list[GcAsset] = []
    rules: list[GcRule] = []
