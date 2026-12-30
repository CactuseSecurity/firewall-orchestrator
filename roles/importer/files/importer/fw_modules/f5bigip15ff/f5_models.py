"""Native configuration of an F5 BIG-IP as read via iControl REST."""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel


class F5TypedObject(BaseModel):
    """A profile, monitor or persistence profile: its type (http, client-ssl, ...) is only part of its URL."""

    object_type: str
    settings: dict[str, Any]


class F5NativeConfig(BaseModel):
    """
    The local traffic configuration needed for the config items.

    The lists hold the objects that become config items, the dicts the objects used by them, keyed by full path.
    """

    virtuals: list[dict[str, Any]] = []
    self_ips: list[dict[str, Any]] = []
    routes: list[dict[str, Any]] = []
    snats: list[dict[str, Any]] = []
    nats: list[dict[str, Any]] = []
    virtual_addresses: dict[str, dict[str, Any]] = {}
    traffic_matching_criteria: dict[str, dict[str, Any]] = {}
    address_lists: dict[str, dict[str, Any]] = {}
    port_lists: dict[str, dict[str, Any]] = {}
    pools: dict[str, dict[str, Any]] = {}
    nodes: dict[str, dict[str, Any]] = {}
    irules: dict[str, dict[str, Any]] = {}
    policies: dict[str, dict[str, Any]] = {}
    snatpools: dict[str, dict[str, Any]] = {}
    data_groups: dict[str, dict[str, Any]] = {}
    profiles: dict[str, F5TypedObject] = {}
    monitors: dict[str, F5TypedObject] = {}
    persistence: dict[str, F5TypedObject] = {}
