from __future__ import annotations

from typing import TYPE_CHECKING

import fwo_const
from fw_modules.guardicoremanagementREST import gc_const
from fw_modules.guardicoremanagementREST.gc_models import GcLabelRef, GcObjectRef
from fwo_log import FWOLogger
from models.networkobject import NetworkObject
from netaddr import AddrFormatError, IPAddress, IPNetwork, IPRange, IPSet

if TYPE_CHECKING:
    from fw_modules.guardicoremanagementREST.gc_models import (
        GcAndLabels,
        GcAsset,
        GcLabel,
        GcLabelGroup,
        GcLabelGroupVersion,
        GcOrLabels,
        GcRuleSide,
        GuardicoreConfig,
    )

IPV4_VERSION = 4
IPV4_HOST_PREFIX = 32
IPV6_HOST_PREFIX = 128


def parse_ip_set(argument: object) -> IPSet:
    """
    Parse an IP address, a CIDR or a range "start-end" into an IP set; return an empty set for anything else.
    """
    text = str(argument).strip() if argument is not None else ""
    try:
        if "-" in text:
            start, end = (part.strip() for part in text.split("-", 1))
            return IPSet(IPRange(start, end))
        return IPSet([IPNetwork(text)])
    except (AddrFormatError, ValueError, TypeError):
        FWOLogger.warning(f"ignoring unparsable Guardicore IP value '{text}'")
        return IPSet()


def get_label_name(label_ref: GcLabelRef, labels_by_id: dict[str, GcLabel]) -> str:
    label = labels_by_id.get(label_ref.id)
    key = label.key if label is not None else label_ref.key
    value = label.value if label is not None else label_ref.value
    if key is None or value is None:
        return label_ref.id
    return f"{key}{gc_const.GC_LABEL_NAME_SEPARATOR}{value}"


def build_cidr_object(cidr: IPNetwork) -> NetworkObject:
    """Build a host or network object spanning the CIDR, with start and end as host addresses."""
    host_prefix = IPV4_HOST_PREFIX if cidr.version == IPV4_VERSION else IPV6_HOST_PREFIX
    is_host = cidr.prefixlen == host_prefix
    first_ip = IPAddress(cidr.first, cidr.version)
    last_ip = IPAddress(cidr.last, cidr.version)
    return NetworkObject(
        obj_uid=str(cidr.cidr),
        obj_name=str(first_ip) if is_host else str(cidr.cidr),
        obj_ip=IPNetwork(f"{first_ip}/{host_prefix}"),
        obj_ip_end=IPNetwork(f"{last_ip}/{host_prefix}"),
        obj_color=fwo_const.DEFAULT_COLOR,
        obj_typ="host" if is_host else "network",
    )


LABEL_GROUP_COMMENT = "Guardicore label group"


def get_label_group_name(version: GcLabelGroupVersion) -> str:
    """Return the name of a label group version, else "key: value"."""
    return version.name or f"{version.key}{gc_const.GC_LABEL_NAME_SEPARATOR}{version.value}"


def is_deleted_asset(asset: GcAsset) -> bool:
    """Tell whether Centra lists an asset as deleted: it carries no labels and no longer counts as a member of any."""
    return (asset.status or "").lower() == gc_const.GC_ASSET_STATUS_DELETED


class GcNetworkObjectCollector:
    """
    Turns Guardicore labels and rule sides into FWO network objects.

    Every label, label group, asset and address classification resolves to a set of IP addresses, which becomes a
    group whose members are one object per CIDR. Combinations of labels that Guardicore ANDs within a rule side
    become groups of the intersection of the label IP sets.
    """

    def __init__(self, native_config: GuardicoreConfig) -> None:
        self.network_objects: dict[str, NetworkObject] = {}
        self.labels_by_id: dict[str, GcLabel] = {label.id: label for label in native_config.labels}
        self.label_groups_by_id: dict[str, GcLabelGroup] = {group.id: group for group in native_config.label_groups}
        self.assets_by_id: dict[str, GcAsset] = {asset.id: asset for asset in native_config.assets}
        self.label_ip_sets: dict[str, IPSet] = {}
        self._collect_label_ip_sets(native_config)

    def _collect_label_ip_sets(self, native_config: GuardicoreConfig) -> None:
        for label in native_config.labels:
            ip_set = IPSet()
            for criterion in label.dynamic_criteria:
                if criterion.field != gc_const.GC_IP_CRITERIA_FIELD:
                    continue
                if criterion.op in gc_const.GC_IP_CRITERIA_OPS or criterion.op == gc_const.GC_IP_RANGE_CRITERIA_OP:
                    ip_set |= parse_ip_set(criterion.argument)
            self.label_ip_sets[label.id] = ip_set
        # assets list the labels they carry, no matter whether assigned statically, dynamically or implicitly
        for asset in native_config.assets:
            if is_deleted_asset(asset):
                continue
            asset_ip_set = self.get_asset_ip_set(asset)
            for label_ref in asset.labels:
                self.label_ip_sets[label_ref.id] = self.label_ip_sets.get(label_ref.id, IPSet()) | asset_ip_set

    @staticmethod
    def get_asset_ip_set(asset: GcAsset) -> IPSet:
        ip_set = IPSet()
        for ip in asset.get_ip_addresses():
            ip_set |= parse_ip_set(ip)
        return ip_set

    def add_group(self, uid: str, name: str, ip_set: IPSet, comment: str | None = None) -> str:
        """Add a group with one member object per CIDR of the IP set and return its uid."""
        if uid in self.network_objects:
            return uid
        member_uids: list[str] = []
        member_names: list[str] = []
        for cidr in ip_set.iter_cidrs():
            member = self.network_objects.setdefault(str(cidr.cidr), build_cidr_object(cidr))
            member_uids.append(member.obj_uid)
            member_names.append(member.obj_name)
        self.network_objects[uid] = NetworkObject(
            obj_uid=uid,
            obj_name=name,
            obj_color=fwo_const.DEFAULT_COLOR,
            obj_typ="group",
            obj_member_refs=fwo_const.LIST_DELIMITER.join(member_uids) if member_uids else None,
            obj_member_names=fwo_const.LIST_DELIMITER.join(member_names) if member_names else None,
            obj_comment=comment,
        )
        return uid

    def add_label_groups(self) -> None:
        """Add one group per Guardicore label, also for labels without any IP address."""
        for label in self.labels_by_id.values():
            self.add_label(GcLabelRef(id=label.id))

    def add_label(self, label_ref: GcLabelRef) -> str:
        """
        Add the group of a label and return its uid.

        A label missing from the label list keeps the IPs of the assets that carry it and is named by the key and value
        of the reference (as rules name them), only without them by its id.
        """
        label = self.labels_by_id.get(label_ref.id)
        if label is None:
            FWOLogger.warning(
                f"Guardicore label {label_ref.id} is referenced but not in the label list, "
                "importing it with the IPs of its assets only"
            )
        comment = label.comment if label is not None and label.comment else None
        name = get_label_name(label_ref, self.labels_by_id)
        return self.add_group(label_ref.id, name, self.label_ip_sets.get(label_ref.id, IPSet()), comment)

    def add_and_labels(self, and_labels: GcAndLabels) -> str | None:
        """Add the group for an AND combination of labels and return its uid (None if it is empty)."""
        label_refs = sorted(and_labels.and_labels, key=lambda ref: ref.id)
        if len(label_refs) == 0:
            return None
        if len(label_refs) == 1:
            return self.add_label(label_refs[0])
        ip_set = self.label_ip_sets.get(label_refs[0].id, IPSet())
        for label_ref in label_refs[1:]:
            ip_set &= self.label_ip_sets.get(label_ref.id, IPSet())
        uid = gc_const.GC_AND_LABEL_UID_SEPARATOR.join(ref.id for ref in label_refs)
        name = gc_const.GC_AND_LABEL_NAME_SEPARATOR.join(
            sorted(get_label_name(ref, self.labels_by_id) for ref in label_refs)
        )
        return self.add_group(uid, name, ip_set, "intersection of Guardicore labels")

    def get_or_labels_ip_set(self, or_labels: GcOrLabels) -> IPSet:
        ip_set = IPSet()
        for and_labels in or_labels.or_labels:
            if len(and_labels.and_labels) == 0:
                continue
            and_ip_set = self.label_ip_sets.get(and_labels.and_labels[0].id, IPSet())
            for label_ref in and_labels.and_labels[1:]:
                and_ip_set &= self.label_ip_sets.get(label_ref.id, IPSet())
            ip_set |= and_ip_set
        return ip_set

    def add_label_group(self, group_ref: GcObjectRef) -> str:
        """
        Add the group of a label group in the version Centra enforces (its published version), not its draft.

        A label group that was never published is imported empty, as Centra does not enforce it yet.
        """
        group = self.label_groups_by_id.get(group_ref.id)
        if group is None:
            FWOLogger.warning(f"Guardicore label group {group_ref.id} is referenced but unknown, importing it empty")
            return self.add_group(group_ref.id, group_ref.name or group_ref.id, IPSet())
        draft_name = get_label_group_name(group)
        published = group.get_published_version()
        if published is None:
            FWOLogger.info(f"Guardicore label group {draft_name} ({group.id}) was never published, importing it empty")
            return self.add_group(group.id, draft_name, IPSet(), LABEL_GROUP_COMMENT)
        ip_set = self.get_or_labels_ip_set(published.include_labels) - self.get_or_labels_ip_set(
            published.exclude_labels
        )
        name = get_label_group_name(published) if published.name or published.key else draft_name
        return self.add_group(group.id, name, ip_set, LABEL_GROUP_COMMENT)

    def add_asset_groups(self) -> None:
        """
        Add one group per Guardicore asset (uid "asset:<id>"), also for assets no rule references, except deleted ones.

        FWO assigns the App label of an app to the assets of its app servers, which it finds by these groups, so a
        deleted asset whose address now belongs to another asset must not be among them.
        """
        for asset in self.assets_by_id.values():
            if not is_deleted_asset(asset):
                self.add_asset(asset.id)

    def add_asset(self, asset_id: str, asset_name: str | None = None) -> str:
        """Add the group of an asset; an unknown or deleted asset that a rule references becomes a group without IPs."""
        asset = self.assets_by_id.get(asset_id)
        name = (asset.name if asset is not None else None) or asset_name or asset_id
        if asset is None:
            FWOLogger.warning(f"Guardicore asset {asset_id} is referenced but unknown, importing it without IPs")
            ip_set = IPSet()
        elif is_deleted_asset(asset):
            FWOLogger.warning(
                f"Guardicore asset {asset_id} ({name}) is referenced but deleted, importing it without IPs"
            )
            ip_set = IPSet()
        else:
            ip_set = self.get_asset_ip_set(asset)
        return self.add_group(gc_const.GC_ASSET_UID_PREFIX + asset_id, name, ip_set, "Guardicore asset")

    def add_subnet(self, subnet: str) -> str | None:
        ip_set = parse_ip_set(subnet)
        cidrs = ip_set.iter_cidrs()
        if len(cidrs) == 1:
            return self.network_objects.setdefault(str(cidrs[0].cidr), build_cidr_object(cidrs[0])).obj_uid
        if len(cidrs) == 0:
            return None
        return self.add_group(subnet, subnet, ip_set)

    def add_address_classification(self, classification: str) -> str | None:
        private_ip_set = IPSet(gc_const.GC_PRIVATE_NETWORKS)
        if classification == gc_const.GC_ADDRESS_CLASSIFICATION_PRIVATE:
            ip_set = private_ip_set
        elif classification == gc_const.GC_ADDRESS_CLASSIFICATION_INTERNET:
            ip_set = IPSet([fwo_const.ANY_IP_IPV4]) - private_ip_set
        else:
            FWOLogger.warning(f"ignoring unknown Guardicore address classification '{classification}'")
            return None
        return self.add_group(
            f"address_classification:{classification}", classification, ip_set, "Guardicore address classification"
        )

    def add_any(self) -> str:
        if gc_const.GC_ANY_OBJECT_UID not in self.network_objects:
            self.network_objects[gc_const.GC_ANY_OBJECT_UID] = NetworkObject(
                obj_uid=gc_const.GC_ANY_OBJECT_UID,
                obj_name=gc_const.GC_ANY_OBJECT_NAME,
                obj_ip=IPNetwork(fwo_const.ANY_IP_START),
                obj_ip_end=IPNetwork(fwo_const.ANY_IP_END),
                obj_color=fwo_const.DEFAULT_COLOR,
                obj_typ="network",
            )
        return gc_const.GC_ANY_OBJECT_UID

    def add_unsupported_field(self, field: str) -> str:
        """Add the empty placeholder group of a rule side field that cannot be resolved to addresses."""
        return self.add_group(
            gc_const.GC_UNSUPPORTED_UID_PREFIX + field,
            gc_const.GC_UNSUPPORTED_NAME_PREFIX + field,
            IPSet(),
            gc_const.GC_UNSUPPORTED_COMMENT,
        )

    def resolve_rule_side(self, side: GcRuleSide, rule_id: str) -> list[str]:
        """
        Return the uids of the network objects a rule side consists of (ORed); an empty side is "any".

        Each unsupported field (e.g. processes, domains) becomes a placeholder group, so that a side made only of
        such fields is not shown as "any".
        """
        uids: list[str | None] = []
        if side.labels is not None:
            # sorted like the rule labels, so that the same AND-groups in another order are no rule change
            and_group_uids = [self.add_and_labels(and_labels) for and_labels in side.labels.or_labels]
            uids.extend(sorted(uid for uid in and_group_uids if uid is not None))
        uids.extend(self.add_label_group(group_ref) for group_ref in side.label_groups)
        uids.extend(self.add_label_group(GcObjectRef(id=group_id)) for group_id in side.label_group_ids)
        uids.extend(self.add_asset(asset_ref.id, asset_ref.name) for asset_ref in side.assets)
        uids.extend(self.add_asset(asset_id) for asset_id in side.asset_ids)
        uids.extend(self.add_subnet(subnet) for subnet in side.subnets)
        if side.address_classification:
            uids.append(self.add_address_classification(side.address_classification))

        unsupported = side.get_unsupported_fields()
        if unsupported:
            FWOLogger.warning(
                f"Guardicore rule {rule_id}: importing unsupported rule side fields {unsupported} as placeholders"
            )
            uids.extend(self.add_unsupported_field(field) for field in unsupported)

        resolved = list(dict.fromkeys(uid for uid in uids if uid is not None))
        return resolved or [self.add_any()]

    def get_names(self, uids: list[str]) -> list[str]:
        return [self.network_objects[uid].obj_name for uid in uids]
