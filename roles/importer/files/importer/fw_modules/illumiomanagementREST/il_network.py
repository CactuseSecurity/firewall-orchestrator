from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.illumiomanagementREST import il_const
from fwo_log import FWOLogger
from models.networkobject import NetworkObject
from netaddr import AddrFormatError, IPAddress, IPNetwork, IPRange, IPSet

if TYPE_CHECKING:
    from fw_modules.illumiomanagementREST.il_label_logic import LabelAndGroup
    from fw_modules.illumiomanagementREST.il_models import (
        IlFqdn,
        IlIpList,
        IlIpRange,
        IlLabel,
        IlLabelGroup,
        IllumioConfig,
        IlWorkload,
    )

IPV4_VERSION = 4
IPV4_HOST_PREFIX = 32
IPV6_HOST_PREFIX = 128


def get_label_name(label: IlLabel) -> str:
    """Return the name of a label as FWO shows it, "key: value", e.g. "env: Production"."""
    return f"{label.key}{il_const.IL_LABEL_NAME_SEPARATOR}{label.value}"


def parse_ip_range(entry: IlIpRange) -> IPSet:
    """Return the addresses of an IP list entry (address, CIDR or range); empty for a value that cannot be parsed."""
    try:
        if entry.to_ip:
            return IPSet(IPRange(entry.from_ip.strip(), entry.to_ip.strip()))
        return IPSet([IPNetwork(entry.from_ip.strip())])
    except (AddrFormatError, ValueError, TypeError):
        FWOLogger.warning(f"ignoring unparsable Illumio IP list entry '{entry.from_ip}' - '{entry.to_ip}'")
        return IPSet()


def get_ip_list_addresses(ip_list: IlIpList) -> IPSet:
    """Return the addresses of an IP list: its included entries without its excluded ones."""
    included = IPSet()
    excluded = IPSet()
    for entry in ip_list.ip_ranges:
        if entry.exclusion:
            excluded |= parse_ip_range(entry)
        else:
            included |= parse_ip_range(entry)
    return included - excluded


def describe_ip_range(entry: IlIpRange) -> str:
    return f"{entry.from_ip}-{entry.to_ip}" if entry.to_ip else entry.from_ip


def get_ip_list_comment(ip_list: IlIpList) -> str | None:
    """Return the comment of an IP list: its description and the entries it excludes, which are no members."""
    parts: list[str] = [ip_list.description] if ip_list.description else []
    exclusions = [describe_ip_range(entry) for entry in ip_list.ip_ranges if entry.exclusion]
    if exclusions:
        parts.append("excluding " + ", ".join(exclusions))
    return "; ".join(parts) if parts else None


def to_host_network(address: IPAddress) -> IPNetwork:
    host_prefix = IPV4_HOST_PREFIX if address.version == IPV4_VERSION else IPV6_HOST_PREFIX
    return IPNetwork(f"{address}/{host_prefix}")


def build_address_object(ip_range: IPRange) -> NetworkObject:
    """
    Build the object of a contiguous address range: a host, a network if the range is one CIDR, else a range.

    Start and end are host addresses; the uid is the CIDR or "start-end", so that IP lists share their members.
    """
    first_ip = IPAddress(ip_range.first, ip_range.version)
    last_ip = IPAddress(ip_range.last, ip_range.version)
    cidrs = ip_range.cidrs()
    if len(cidrs) == 1:
        cidr = cidrs[0]
        is_host = ip_range.first == ip_range.last
        uid = str(cidr.cidr)
        name = str(first_ip) if is_host else uid
        obj_typ = "host" if is_host else "network"
    else:
        uid = f"{first_ip}-{last_ip}"
        name = uid
        obj_typ = "ip_range"
    return NetworkObject(
        obj_uid=uid,
        obj_name=name,
        obj_ip=to_host_network(first_ip),
        obj_ip_end=to_host_network(last_ip),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_typ=obj_typ,
    )


def parse_workload_address(workload: IlWorkload, address: str) -> IPRange | None:
    """Return an interface address of a workload as range of one address, None if it cannot be parsed."""
    try:
        ip_address = IPAddress(address)
    except (AddrFormatError, ValueError, TypeError):
        FWOLogger.warning(f"ignoring unparsable address '{address}' of Illumio workload {workload.href}")
        return None
    return IPRange(ip_address, ip_address)


def get_workload_uid(workload: IlWorkload) -> str:
    """Return the uid of the group of a workload, "workload:<id>"."""
    return il_const.IL_WORKLOAD_UID_PREFIX + workload.get_id()


def get_workload_comment(workload: IlWorkload) -> str:
    """Describe a workload, e.g. "Illumio workload, managed, VEN active, enforcement full, online"."""
    parts: list[str] = [il_const.IL_WORKLOAD_COMMENT, "managed" if workload.ven is not None else "unmanaged"]
    if workload.ven is not None and workload.ven.status:
        parts.append(f"VEN {workload.ven.status}")
    if workload.enforcement_mode:
        parts.append(f"enforcement {workload.enforcement_mode}")
    if workload.online is not None:
        parts.append("online" if workload.online else "offline")
    return ", ".join(parts)


def build_fqdn_object(fqdn: IlFqdn) -> NetworkObject:
    return NetworkObject(
        obj_uid=il_const.IL_FQDN_UID_PREFIX + fqdn.fqdn,
        obj_name=fqdn.fqdn,
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_typ="domain",
        obj_comment=fqdn.description or None,
    )


class IlNetworkObjectCollector:
    """
    Turns Illumio workloads, labels, label groups and IP lists into FWO network objects.

    Every workload that is not deleted becomes a group (uid "workload:<id>") of its interface addresses, whether it is
    online or offline and whether its VEN is active or suspended, as it keeps its labels. Every label becomes a group
    (uid = its href) of the workloads carrying it, so that it resolves to their addresses; a label group becomes a
    group of its labels and label groups. An IP list becomes a group of its addresses without the excluded ones, and of
    its FQDNs.
    """

    def __init__(self, native_config: IllumioConfig) -> None:
        self.network_objects: dict[str, NetworkObject] = {}
        deleted_keys = {dimension.key for dimension in native_config.label_dimensions if dimension.deleted}
        self.labels: list[IlLabel] = [
            label for label in native_config.labels if not label.deleted and label.key not in deleted_keys
        ]
        self.label_names: dict[str, str] = {label.href: get_label_name(label) for label in self.labels}
        self.label_group_names: dict[str, str] = {group.href: group.name for group in native_config.label_groups}
        self.workloads: list[IlWorkload] = [workload for workload in native_config.workloads if not workload.deleted]
        self.workloads_by_label: dict[str, list[str]] = {}
        self.workload_labels: dict[str, set[str]] = {
            workload.href: {label_ref.href for label_ref in workload.labels} for workload in self.workloads
        }

    def add_group(self, uid: str, name: str, member_uids: list[str], comment: str | None) -> None:
        member_names = [self.get_object_name(member_uid) for member_uid in member_uids]
        self.network_objects[uid] = NetworkObject(
            obj_uid=uid,
            obj_name=name,
            obj_color=fwo_const.DEFAULT_COLOR,
            obj_typ="group",
            obj_member_refs=fwo_const.LIST_DELIMITER.join(member_uids) if member_uids else None,
            obj_member_names=fwo_const.LIST_DELIMITER.join(member_names) if member_names else None,
            obj_comment=comment,
        )

    def get_object_name(self, uid: str) -> str:
        if uid in self.network_objects:
            return self.network_objects[uid].obj_name
        return self.label_names.get(uid) or self.label_group_names.get(uid) or uid

    def add_workloads(self) -> None:
        """Add one group per workload with one host object per interface address; hosts are shared."""
        for workload in self.workloads:
            member_uids: list[str] = []
            for address in workload.get_addresses():
                ip_range = parse_workload_address(workload, address)
                if ip_range is not None:
                    member_uids.append(self.add_member(build_address_object(ip_range)))
            name = workload.name or workload.hostname or workload.get_id()
            self.add_group(get_workload_uid(workload), name, member_uids, get_workload_comment(workload))

    def get_workloads_by_label(self) -> dict[str, list[str]]:
        """Return the uids of the workload groups per label href, sorted; labels unknown or deleted are left out."""
        workloads_by_label: dict[str, list[str]] = {href: [] for href in self.label_names}
        for workload in self.workloads:
            for label_ref in workload.labels:
                if label_ref.href in workloads_by_label:
                    workloads_by_label[label_ref.href].append(get_workload_uid(workload))
                else:
                    FWOLogger.warning(
                        f"Illumio workload {workload.href} carries the unknown or deleted label {label_ref.href}, "
                        "leaving it out"
                    )
        return {href: sorted(set(uids)) for href, uids in workloads_by_label.items()}

    def add_labels(self) -> None:
        """Add one group per label with the workloads carrying it as members; add the workloads first."""
        workloads_by_label = self.get_workloads_by_label()
        self.workloads_by_label = workloads_by_label
        for label in self.labels:
            self.add_group(label.href, get_label_name(label), workloads_by_label[label.href], il_const.IL_LABEL_COMMENT)

    def add_label_groups(self, label_groups: list[IlLabelGroup]) -> None:
        """Add one group per label group with its labels and label groups as members, skipping unknown ones."""
        for group in label_groups:
            member_uids: list[str] = []
            for member in [*group.labels, *group.sub_groups]:
                if member.href in self.label_names or member.href in self.label_group_names:
                    member_uids.append(member.href)
                else:
                    FWOLogger.warning(
                        f"Illumio label group {group.name} ({group.href}) references the unknown or deleted object "
                        f"{member.href}, leaving it out"
                    )
            comment = (
                f"{il_const.IL_LABEL_GROUP_COMMENT} of {group.key}" if group.key else il_const.IL_LABEL_GROUP_COMMENT
            )
            self.add_group(group.href, group.name, member_uids, comment)

    def add_ip_lists(self, ip_lists: list[IlIpList]) -> None:
        """Add one group per IP list with one member per contiguous address range and per FQDN."""
        for ip_list in ip_lists:
            address_members = [
                build_address_object(ip_range) for ip_range in get_ip_list_addresses(ip_list).iter_ipranges()
            ]
            fqdn_members = [build_fqdn_object(fqdn) for fqdn in ip_list.fqdns]
            member_uids = [self.add_member(member) for member in [*address_members, *fqdn_members]]
            unique_member_uids = list(dict.fromkeys(member_uids))
            self.add_group(ip_list.href, ip_list.name, unique_member_uids, get_ip_list_comment(ip_list))

    def add_member(self, member: NetworkObject) -> str:
        """Add a member object unless an object with its uid exists (members are shared), and return its uid."""
        if member.obj_uid not in self.network_objects:
            self.network_objects[member.obj_uid] = member
        return member.obj_uid

    def add_and_group(self, group: LabelAndGroup) -> str:
        """
        Add the object of an AND-group of labels and return its uid: the label itself for one label, else a group of
        the workloads carrying all its labels (uid "href&href", name "key: value & key: value", both sorted).

        Add the labels first.
        """
        hrefs = sorted(group.values())
        if len(hrefs) == 1:
            return hrefs[0]
        uid = il_const.IL_AND_LABEL_UID_SEPARATOR.join(hrefs)
        if uid not in self.network_objects:
            workload_sets: list[set[str]] = [set(self.workloads_by_label.get(href, [])) for href in hrefs]
            member_uids: list[str] = sorted(workload_sets[0].intersection(*workload_sets[1:]))
            name = il_const.IL_AND_LABEL_NAME_SEPARATOR.join(sorted(self.label_names[href] for href in hrefs))
            self.add_group(uid, name, member_uids, "intersection of Illumio labels")
        return uid

    def add_all_workloads(self) -> str:
        """Add the group of all workloads, managed and unmanaged (actor "ams", All Workloads), and return its uid."""
        uid = il_const.IL_ALL_WORKLOADS_UID
        if uid not in self.network_objects:
            member_uids = sorted(get_workload_uid(workload) for workload in self.workloads)
            self.add_group(uid, il_const.IL_ALL_WORKLOADS_NAME, member_uids, "Illumio: all workloads")
        return uid

    def add_referenced_object(self, uid: str, name: str, kind: str) -> str:
        """Return the uid of an object a rule references; an unknown one becomes an empty group with a warning."""
        if uid not in self.network_objects:
            FWOLogger.warning(f"Illumio {kind} {name} is referenced by a rule but unknown, importing it empty")
            self.add_group(uid, name, [], f"unknown Illumio {kind}")
        return uid

    def add_ip_list_actor(self, href: str) -> str:
        return self.add_referenced_object(href, href, "IP list")

    def is_workload_in_scope(self, href: str, scope_groups: list[LabelAndGroup]) -> bool:
        """
        Tell whether a workload carries all labels of one of the scope AND-groups. An unknown workload counts as in
        scope, so that the rule keeps its (empty) group.
        """
        labels = self.workload_labels.get(href)
        if labels is None:
            return True
        return any(set(group.values()) <= labels for group in scope_groups)

    def add_workload_actor(self, href: str) -> str:
        workload_id = href.rstrip("/").rsplit("/", 1)[-1]
        return self.add_referenced_object(il_const.IL_WORKLOAD_UID_PREFIX + workload_id, href, "workload")

    def add_placeholder(self, kind: str) -> str:
        """Add the empty placeholder group of a rule side part the importer cannot resolve to addresses."""
        uid = il_const.IL_UNSUPPORTED_UID_PREFIX + kind
        if uid not in self.network_objects:
            self.add_group(uid, f"{kind} (not imported)", [], f"Illumio {kind}: not resolved to addresses by FWO")
        return uid

    def get_names(self, uids: list[str]) -> list[str]:
        return [self.network_objects[uid].obj_name for uid in uids]
