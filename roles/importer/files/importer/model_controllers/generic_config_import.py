"""
Import step for generic (non-firewall) config items such as proxy or load balancer rules.

The importer module delivers the full list of config items of a management as GenericConfigItem objects.
This step maps them to generic.config_item and brings the stored items up to date:

- a new item gets a new row,
- a changed item (config line, name or owner) gets a new version, the old one is marked removed,
- a vanished item is marked removed,
- order and last-used value are updated in place, as they change without the item changing.

An item whose owner cannot be determined (no owner tag, or a tag that matches no owner) gets the default owner of its
device type (device specific setting defaultOwner) and is marked with owner_by_default.

Recertification data is never touched here.
"""

from __future__ import annotations

import json
from datetime import datetime  # noqa: TC003 - Pydantic resolves this type at runtime
from typing import TYPE_CHECKING, Any

from fwo_api import FwoApi
from fwo_const import GRAPHQL_QUERY_PATH
from fwo_exceptions import FwoApiWriteError, FwoImporterError
from fwo_log import FWOLogger
from models.generic_config import (
    GenericConfigItem,
    GenericConfigItemRecord,
    GenericItemChanges,
    GenericKeyConfig,
    GenericOwnerMapping,
    GenericOwnerRef,
    NormalizedGenericItem,
)

if TYPE_CHECKING:
    from collections.abc import Iterator

    from model_controllers.import_state_controller import ImportStateController
    from models.fw_common import GenericConfigCommon


# The items of a load balancer contain the code and lists they use, i.e. some 100 kB each. Items are therefore written
# and read in parts, as the memory the API needs grows with the size of a single request or answer.
MAX_WRITE_CHARS = 20_000_000
READ_PAGE_SIZE = 200


def build_owner_lookup(owners: list[GenericOwnerRef], owner_match: str) -> dict[str, int]:
    """Map owner name or external app id (depending on owner_match) to the owner id."""
    lookup: dict[str, int] = {}
    for owner in owners:
        key = owner.app_id_external if owner_match == "ext_id" else owner.name
        if key:
            lookup[key] = owner.id
    return lookup


def find_default_owner(owners: list[GenericOwnerRef], default_owner_id: int | None) -> int | None:
    """Return the id of the configured default owner, or None if there is no usable one."""
    if default_owner_id is None:
        return None
    if any(owner.id == default_owner_id and owner.active for owner in owners):
        return default_owner_id
    FWOLogger.warning(
        f"generic import: the default owner with id {default_owner_id} does not exist or is not active - "
        "items without a matching owner stay unassigned"
    )
    return None


def normalize_item(item: GenericConfigItem, owner_mapping: GenericOwnerMapping, position: int) -> NormalizedGenericItem:
    """Map one delivered item to the columns of generic.config_item."""
    matched_owner_id = owner_mapping.owner_ids.get(item.owner) if item.owner else None
    owner_id = matched_owner_id if matched_owner_id is not None else owner_mapping.default_owner_id
    if item.owner and matched_owner_id is None:
        FWOLogger.debug(f"generic import: no owner found for '{item.owner}' of item {item.uid}")
    return NormalizedGenericItem(
        item_uid=item.uid,
        item_name=item.name,
        item_order=item.order if item.order is not None else position,
        config_line=item.to_config_line(),
        owner_id=owner_id,
        owner_by_default=matched_owner_id is None and owner_id is not None,
        last_used=item.last_used,
    )


def normalize_items(
    items: list[GenericConfigItem], owner_mapping: GenericOwnerMapping
) -> dict[str, NormalizedGenericItem]:
    """Normalize all delivered items; of several items with the same uid only the first one is kept."""
    normalized: dict[str, NormalizedGenericItem] = {}
    for position, item in enumerate(items):
        if item.uid in normalized:
            FWOLogger.warning(f"generic import: duplicate config item uid '{item.uid}' - keeping the first one")
            continue
        normalized[item.uid] = normalize_item(item, owner_mapping, position)
    return normalized


def warn_about_undetermined_owners(
    items: dict[str, NormalizedGenericItem], owner_mapping: GenericOwnerMapping, management_name: str
) -> None:
    """Log how many items name no owner and how many name one that does not exist, as these are different mistakes."""
    without_tag = 0
    without_match = 0
    for item in items.values():
        if item.owner_id is not None and not item.owner_by_default:
            continue
        if item.config_line.get("owner"):
            without_match += 1
        else:
            without_tag += 1
    if without_tag == 0 and without_match == 0:
        return
    consequence = (
        "they stay without owner and cannot be recertified"
        if owner_mapping.default_owner_id is None
        else f"they are assigned to the default owner with id {owner_mapping.default_owner_id}"
    )
    FWOLogger.warning(
        f"generic import of management {management_name}: {without_tag} items have no owner tag, "
        f"the tag of {without_match} items matches no owner - {consequence}"
    )


def is_new_version(existing: GenericConfigItemRecord, item: NormalizedGenericItem) -> bool:
    """Whether an item changed in a way that needs a new version (everything except order and last use)."""
    return (
        existing.item_name != item.item_name
        or existing.owner_id != item.owner_id
        or existing.owner_by_default != item.owner_by_default
        or existing.config_line != item.config_line
    )


def to_insert_object(
    item: NormalizedGenericItem, mgm_id: int, import_id: int, first_seen: datetime | None
) -> dict[str, Any]:
    """Build the GraphQL insert object of a new item version."""
    insert_object: dict[str, Any] = {
        "mgm_id": mgm_id,
        "item_uid": item.item_uid,
        "item_name": item.item_name,
        "item_order": item.item_order,
        "config_line": item.config_line,
        "owner_id": item.owner_id,
        "owner_by_default": item.owner_by_default,
        "last_used": item.last_used.isoformat() if item.last_used else None,
        "created": import_id,
    }
    if first_seen is not None:
        insert_object["first_seen"] = first_seen.isoformat()
    return insert_object


def needs_in_place_update(existing: GenericConfigItemRecord, item: NormalizedGenericItem) -> bool:
    return existing.item_order != item.item_order or existing.last_used != item.last_used


def calculate_changes(
    existing_items: list[GenericConfigItemRecord],
    new_items: dict[str, NormalizedGenericItem],
    mgm_id: int,
    import_id: int,
) -> GenericItemChanges:
    """Compare the stored active items with the delivered ones and collect the writes needed."""
    changes = GenericItemChanges()
    existing_by_uid = {existing.item_uid: existing for existing in existing_items}
    for uid, item in new_items.items():
        existing = existing_by_uid.get(uid)
        if existing is None:
            changes.new_items.append(to_insert_object(item, mgm_id, import_id, None))
            changes.added += 1
        elif is_new_version(existing, item):
            changes.removed_ids.append(existing.id)
            changes.replaced_ids[uid] = existing.id
            changes.new_items.append(to_insert_object(item, mgm_id, import_id, existing.first_seen))
            changes.changed += 1
        elif needs_in_place_update(existing, item):
            changes.in_place_updates.append(
                {
                    "where": {"id": {"_eq": existing.id}},
                    "_set": {
                        "item_order": item.item_order,
                        "last_used": item.last_used.isoformat() if item.last_used else None,
                    },
                }
            )
    for uid, existing in existing_by_uid.items():
        if uid not in new_items:
            changes.removed_ids.append(existing.id)
            changes.deleted += 1
    return changes


def split_changes(changes: GenericItemChanges) -> Iterator[GenericItemChanges]:
    """
    Split the writes into parts of at most MAX_WRITE_CHARS (or a single larger item).

    Each part is one transaction and holds a new version together with the removal of the old one. The first part also
    holds the vanished items and the updates in place. If a later part fails, the rollback of the import undoes them.
    """
    replaced_ids = set(changes.replaced_ids.values())
    part = GenericItemChanges(
        removed_ids=[item_id for item_id in changes.removed_ids if item_id not in replaced_ids],
        in_place_updates=changes.in_place_updates,
    )
    part_size = 0
    for new_item in changes.new_items:
        size = len(json.dumps(new_item))
        if part.new_items and part_size + size > MAX_WRITE_CHARS:
            yield part
            part, part_size = GenericItemChanges(), 0
        part.new_items.append(new_item)
        part_size += size
        replaced_id = changes.replaced_ids.get(new_item["item_uid"])
        if replaced_id is not None:
            part.removed_ids.append(replaced_id)
    if part.new_items or part.removed_ids or part.in_place_updates:
        yield part


class GenericConfigImport:
    """Imports the generic config items of one management (see module docstring)."""

    def __init__(self, import_state: ImportStateController) -> None:
        self.import_state = import_state

    def _call(self, query_file: str, variables: dict[str, Any]) -> dict[str, Any]:
        query = FwoApi.get_graphql_code([GRAPHQL_QUERY_PATH + query_file])
        result = self.import_state.api_call.call(query, query_variables=variables)
        if "errors" in result:
            raise FwoApiWriteError(f"generic import: api call {query_file} failed: {result['errors']!s}")
        return result["data"]

    def get_key_config(self, device_type_name: str, device_type_version: str) -> GenericKeyConfig:
        data = self._call(
            "generic/getGenericKeyConfig.graphql",
            {"devTypName": device_type_name, "devTypVersion": device_type_version},
        )
        configs = data["generic_device_type_key_config"]
        if len(configs) == 0:
            raise FwoImporterError(
                f"generic import: no key configuration found for device type {device_type_name} {device_type_version}"
            )
        return GenericKeyConfig(**configs[0])

    def get_owner_mapping(self, key_config: GenericKeyConfig, items: list[GenericConfigItem]) -> GenericOwnerMapping:
        """Read the owners the items refer to, and check the default owner of the device type if one is set."""
        default_owner_id = self.import_state.state.mgm_details.default_owner_id
        if not items or (default_owner_id is None and not any(item.owner for item in items)):
            return GenericOwnerMapping()
        data = self._call("generic/getOwnersForGenericMapping.graphql", {})
        owners = [GenericOwnerRef(**owner) for owner in data["owner"]]
        return GenericOwnerMapping(
            owner_ids=build_owner_lookup(owners, key_config.owner_match),
            default_owner_id=find_default_owner(owners, default_owner_id),
        )

    def get_existing_items(self, mgm_id: int) -> list[GenericConfigItemRecord]:
        """Read all active items page by page; no other import of the management runs at the same time."""
        items: list[GenericConfigItemRecord] = []
        while True:
            data = self._call(
                "generic/getActiveGenericConfigItems.graphql",
                {"mgmId": mgm_id, "afterId": items[-1].id if items else 0, "limit": READ_PAGE_SIZE},
            )
            page = data["generic_config_item"]
            items.extend(GenericConfigItemRecord(**item) for item in page)
            if len(page) < READ_PAGE_SIZE:
                return items

    def write_changes(self, changes: GenericItemChanges, import_id: int) -> None:
        for part in split_changes(changes):
            # from now on a shutdown has to undo the parts written so far as well
            self.import_state.state.rollback_required = True
            self._call(
                "generic/updateGenericConfigItems.graphql",
                {
                    "importId": import_id,
                    "removedIds": part.removed_ids,
                    "newItems": part.new_items,
                    "inPlaceUpdates": part.in_place_updates,
                },
            )

    def import_items(self, items: list[GenericConfigItem]) -> GenericItemChanges:
        """Bring the stored config items of the management in line with the delivered ones."""
        state = self.import_state.state
        mgm_details = state.mgm_details
        key_config = self.get_key_config(mgm_details.device_type_name, mgm_details.device_type_version)
        owner_mapping = self.get_owner_mapping(key_config, items)
        normalized = normalize_items(items, owner_mapping)
        warn_about_undetermined_owners(normalized, owner_mapping, mgm_details.name)
        changes = calculate_changes(
            self.get_existing_items(mgm_details.mgm_id), normalized, mgm_details.mgm_id, state.import_id
        )
        self.write_changes(changes, state.import_id)
        stats = state.stats.statistics
        stats.generic_item_add_count += changes.added
        stats.generic_item_change_count += changes.changed
        stats.generic_item_delete_count += changes.deleted
        FWOLogger.info(
            f"generic import of management {mgm_details.name}: {len(normalized)} items, "
            f"{changes.added} added, {changes.changed} changed, {changes.deleted} removed"
        )
        return changes


def import_generic_config(
    import_state: ImportStateController, module: GenericConfigCommon, clear_management_data: bool
) -> GenericItemChanges:
    """Read the config items with the module (or none when clearing the management) and import them."""
    items: list[GenericConfigItem] = [] if clear_management_data else module.get_config_items(import_state)
    return GenericConfigImport(import_state).import_items(items)
