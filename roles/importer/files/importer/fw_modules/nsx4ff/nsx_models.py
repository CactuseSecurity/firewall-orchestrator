"""Pydantic models of the NSX policy API objects (distributed firewall) that the importer reads."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict


class NsxBaseModel(BaseModel):
    model_config = ConfigDict(extra="ignore")


class NsxExpression(NsxBaseModel):
    resource_type: str
    ip_addresses: list[str] = []
    paths: list[str] = []


class NsxGroup(NsxBaseModel):
    id: str
    path: str
    display_name: str
    description: str | None = None
    expression: list[NsxExpression] = []


class NsxServiceEntry(NsxBaseModel):
    id: str
    resource_type: str
    display_name: str | None = None
    l4_protocol: str | None = None
    destination_ports: list[str] = []
    source_ports: list[str] = []
    protocol: str | None = None
    protocol_number: int | None = None
    alg: str | None = None
    nested_service_path: str | None = None


class NsxService(NsxBaseModel):
    id: str
    path: str
    display_name: str
    description: str | None = None
    service_entries: list[NsxServiceEntry] = []


class NsxRule(NsxBaseModel):
    id: str
    path: str
    display_name: str
    unique_id: str | None = None
    sequence_number: int = 0
    source_groups: list[str] = []
    destination_groups: list[str] = []
    services: list[str] = []
    service_entries: list[NsxServiceEntry] = []
    action: Literal["ALLOW", "DROP", "REJECT", "JUMP_TO_APPLICATION"]
    disabled: bool = False
    logged: bool = False
    sources_excluded: bool = False
    destinations_excluded: bool = False
    notes: str | None = None
    description: str | None = None


class NsxSecurityPolicy(NsxBaseModel):
    id: str
    path: str
    display_name: str
    category: str | None = None
    sequence_number: int = 0
    rules: list[NsxRule] = []


class NsxNativeConfig(NsxBaseModel):
    domain: str
    groups: list[NsxGroup] = []
    services: list[NsxService] = []
    security_policies: list[NsxSecurityPolicy] = []
