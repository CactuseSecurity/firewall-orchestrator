from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field


class IllumioProductVersion(BaseModel):
    """Product version of the PCE (GET /api/v2/product_version), e.g. version 26.2.20, build 3028."""

    model_config = ConfigDict(extra="ignore")

    version: str
    build: int | None = None
    long_display: str | None = None


class IlHrefRef(BaseModel):
    """Reference to another object of the PCE by its href, e.g. a label of a label group."""

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str | None = None


class IlLabelDimension(BaseModel):
    """Label dimension (label type), e.g. key "role", display name "Role"."""

    model_config = ConfigDict(extra="ignore")

    href: str
    key: str
    display_name: str | None = None
    deleted: bool = False


class IlLabel(BaseModel):
    """Label: a value of a label dimension, e.g. key "env", value "Production"."""

    model_config = ConfigDict(extra="ignore")

    href: str
    key: str
    value: str
    deleted: bool = False


class IlLabelGroup(BaseModel):
    """Label group: labels of one dimension and label groups of the same dimension, ORed."""

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str
    key: str | None = None
    description: str | None = None
    labels: list[IlHrefRef] = []
    sub_groups: list[IlHrefRef] = []


class IlIpRange(BaseModel):
    """Entry of an IP list: an address or CIDR (from_ip), or a range from_ip to to_ip, included or excluded."""

    model_config = ConfigDict(extra="ignore")

    from_ip: str
    to_ip: str | None = None
    exclusion: bool = False
    description: str | None = None


class IlFqdn(BaseModel):
    model_config = ConfigDict(extra="ignore")

    fqdn: str
    description: str | None = None


class IlIpList(BaseModel):
    """IP list: included and excluded addresses, CIDRs and ranges, and FQDNs."""

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str
    description: str | None = None
    ip_ranges: list[IlIpRange] = []
    fqdns: list[IlFqdn] = []


class IlServicePort(BaseModel):
    """
    Port entry of a service: protocol number (-1 = any), port or port range (port to to_port), or ICMP type and code.

    Windows services (windows_services) carry the same fields and name a Windows service or process.
    """

    model_config = ConfigDict(extra="ignore")

    proto: int | None = None
    port: int | None = None
    to_port: int | None = None
    icmp_type: int | None = None
    icmp_code: int | None = None
    service_name: str | None = None
    process_name: str | None = None


class IlService(BaseModel):
    """Service: ports and protocols (service_ports), or Windows services and processes (windows_services)."""

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str
    description: str | None = None
    process_name: str | None = None
    service_ports: list[IlServicePort] | None = None
    windows_services: list[IlServicePort] | None = None


class IlInterface(BaseModel):
    """Network interface of a workload with its address, e.g. eth0 10.0.0.5."""

    model_config = ConfigDict(extra="ignore")

    name: str | None = None
    address: str | None = None


class IlVenRef(BaseModel):
    """VEN (agent) of a managed workload; its status is e.g. active, suspended or stopped."""

    model_config = ConfigDict(extra="ignore")

    href: str
    status: str | None = None


class IlWorkload(BaseModel):
    """
    Workload: a host whose interface addresses the labels it carries resolve to.

    A managed workload runs a VEN, which enforces the policy; an unmanaged one (without VEN) only gives its addresses
    to the labels it carries.
    """

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str | None = None
    hostname: str | None = None
    ven: IlVenRef | None = None
    interfaces: list[IlInterface] = []
    labels: list[IlHrefRef] = []
    enforcement_mode: str | None = None
    online: bool | None = None
    deleted: bool = False

    def get_id(self) -> str:
        """Return the id of the workload, the last part of its href, e.g. the uuid of /orgs/1/workloads/<uuid>."""
        return self.href.rstrip("/").rsplit("/", 1)[-1]

    def get_addresses(self) -> list[str]:
        """Return the interface addresses of the workload, each once, in the order of its interfaces."""
        addresses = [interface.address.strip() for interface in self.interfaces if interface.address]
        return list(dict.fromkeys(addresses))


class IlActor(BaseModel):
    """
    Actor of a rule side or entry of a scope: a label, label group, IP list or workload, or "ams" (all managed
    workloads) in the field actors. Other kinds (e.g. virtual services) are kept as extra fields.
    """

    model_config = ConfigDict(extra="allow")

    label: IlHrefRef | None = None
    label_group: IlHrefRef | None = None
    ip_list: IlHrefRef | None = None
    workload: IlHrefRef | None = None
    actors: str | None = None
    # a label or label group actor with exclusion matches the workloads NOT carrying the label
    exclusion: bool = False

    def get_unsupported_kinds(self) -> list[str]:
        """Return the kinds of actor this actor names that the importer cannot resolve, e.g. virtual_service."""
        return sorted(self.model_extra or {})


class IlRuleService(IlServicePort):
    """Service of a rule: a service object (href) or an inline port entry."""

    href: str | None = None


class IlRule(BaseModel):
    """
    Allow or deny rule of a rule set: consumers (source) may reach providers (destination) on the ingress services.

    An extra-scope rule (unscoped_consumers) restricts only its providers to the scope of the rule set, an intra-scope
    rule both sides. A deny rule with override is evaluated before all other rules.
    """

    model_config = ConfigDict(extra="ignore")

    href: str
    description: str | None = None
    enabled: bool = True
    consumers: list[IlActor] = []
    providers: list[IlActor] = []
    ingress_services: list[IlRuleService] = []
    egress_services: list[dict[str, Any]] = []
    consuming_security_principals: list[dict[str, Any]] = []
    unscoped_consumers: bool = False
    override: bool = False
    sec_connect: bool = False
    stateless: bool = False
    machine_auth: bool = False
    network_type: str | None = None
    resolve_labels_as: dict[str, list[str]] | None = None
    use_workload_subnets: list[str] = []


class IlRuleSet(BaseModel):
    """Rule set: allow and deny rules applying within its scopes (label sets, ORed); [[]] is the global scope."""

    model_config = ConfigDict(extra="ignore")

    href: str
    name: str
    description: str | None = None
    enabled: bool = True
    scopes: list[list[IlActor]] = [[]]
    rules: list[IlRule] = []
    deny_rules: list[IlRule] = []
    ip_tables_rules: list[dict[str, Any]] = []


class IllumioConfig(BaseModel):
    """
    Native config read from one org of an Illumio Core PCE.

    Label groups, IP lists and services are read in their active (provisioned) version; labels and workloads have
    no draft. pending_changes holds the
    draft changes not provisioned yet per object type (GET /sec_policy/pending), active_policy_version the version of
    the active policy.
    """

    model_config = ConfigDict(extra="ignore")

    org_id: int = Field(ge=1)
    product_version: IllumioProductVersion
    active_policy_version: int | None = None
    pending_changes: dict[str, Any] = {}
    label_dimensions: list[IlLabelDimension] = []
    labels: list[IlLabel] = []
    label_groups: list[IlLabelGroup] = []
    ip_lists: list[IlIpList] = []
    services: list[IlService] = []
    workloads: list[IlWorkload] = []
    rule_sets: list[IlRuleSet] = []
