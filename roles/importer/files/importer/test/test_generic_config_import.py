from __future__ import annotations

import json
from datetime import datetime, timedelta, timezone
from typing import TYPE_CHECKING, Any, cast
from unittest.mock import MagicMock

import pytest
from fwo_exceptions import FwoApiWriteError, FwoImporterError
from model_controllers import generic_config_import
from model_controllers.generic_config_import import (
    GenericConfigImport,
    build_owner_lookup,
    calculate_changes,
    find_default_owner,
    import_generic_config,
    is_new_version,
    normalize_items,
    split_changes,
    warn_about_undetermined_owners,
)
from models.generic_config import (
    GenericConfigItem,
    GenericConfigItemRecord,
    GenericItemChanges,
    GenericKeyConfig,
    GenericOwnerMapping,
    GenericOwnerRef,
    NormalizedGenericItem,
)
from pydantic import ValidationError

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from pytest_mock import MockerFixture

UTC = timezone.utc
MGM_ID = 3
IMPORT_ID = 42
FIRST_SEEN = datetime(2026, 1, 1, tzinfo=UTC)
KEY_CONFIG = GenericKeyConfig(dev_typ_id=1001, owner_match="ext_id")
DEFAULT_OWNER_ID = 9
OWNER_IDS = {"APP-1": 7, "APP-2": 8}


def _item(
    uid: str,
    name: str = "rule",
    owner: str | None = "APP-1",
    last_used: datetime | None = None,
    order: int | None = None,
) -> GenericConfigItem:
    return GenericConfigItem(
        uid=uid,
        name=name,
        scope="Rule Set > Group",
        order=order,
        match="host in Partners",
        action="allow",
        owner=owner,
        last_used=last_used,
        attributes={"pool": "web_pool"},
        raw={"@id": uid},
    )


def _record(
    record_id: int,
    item: GenericConfigItem,
    owner_id: int | None = 7,
    order: int = 0,
    owner_by_default: bool = False,
) -> GenericConfigItemRecord:
    return GenericConfigItemRecord(
        id=record_id,
        item_uid=item.uid,
        item_name=item.name,
        item_order=order,
        config_line=item.to_config_line(),
        owner_id=owner_id,
        owner_by_default=owner_by_default,
        last_used=item.last_used,
        first_seen=FIRST_SEEN,
    )


def _normalize(*items: GenericConfigItem) -> dict[str, NormalizedGenericItem]:
    return normalize_items(list(items), GenericOwnerMapping(owner_ids=OWNER_IDS))


def _normalize_with_default(
    *items: GenericConfigItem, default_owner_id: int = DEFAULT_OWNER_ID
) -> dict[str, NormalizedGenericItem]:
    return normalize_items(list(items), GenericOwnerMapping(owner_ids=OWNER_IDS, default_owner_id=default_owner_id))


class TestGenericConfigItem:
    def test_config_line_holds_everything_except_order_and_last_used(self) -> None:
        item = _item("r1", last_used=datetime(2026, 5, 1, tzinfo=UTC), order=3)

        assert item.to_config_line() == {
            "uid": "r1",
            "name": "rule",
            "scope": "Rule Set > Group",
            "enabled": True,
            "match": "host in Partners",
            "action": "allow",
            "description": None,
            "owner": "APP-1",
            "attributes": {"pool": "web_pool"},
            "raw": {"@id": "r1"},
        }

    @pytest.mark.parametrize(
        ("value", "expected"),
        [
            ("2026-05-01T10:00:00Z", datetime(2026, 5, 1, 10, tzinfo=UTC)),
            ("2026-05-01T10:00:00", datetime(2026, 5, 1, 10, tzinfo=UTC)),
            ("2026-05-01T12:00:00+02:00", datetime(2026, 5, 1, 10, tzinfo=UTC)),
            (datetime(2026, 5, 1, 10), datetime(2026, 5, 1, 10, tzinfo=UTC)),  # noqa: DTZ001 - naive on purpose
            (None, None),
        ],
    )
    def test_last_used_is_time_zone_aware(self, value: Any, expected: datetime | None) -> None:
        assert GenericConfigItem(uid="r1", last_used=value).last_used == expected

    @pytest.mark.parametrize("data", [{"uid": ""}, {"name": "no uid"}, {"uid": "r1", "path": "unknown field"}])
    def test_invalid_items_are_rejected(self, data: dict[str, Any]) -> None:
        with pytest.raises(ValidationError):
            GenericConfigItem(**data)


class TestNormalization:
    def test_owner_lookup_by_ext_id_and_by_name(self) -> None:
        owners = [GenericOwnerRef(id=1, name="App One", app_id_external="APP-1"), GenericOwnerRef(id=2, name="No Ext")]

        assert build_owner_lookup(owners, "ext_id") == {"APP-1": 1}
        assert build_owner_lookup(owners, "name") == {"App One": 1, "No Ext": 2}

    def test_maps_core_fields_to_columns(self) -> None:
        last_used = datetime(2026, 5, 1, 10, tzinfo=UTC)
        items = _normalize(_item("r1", owner="APP-2", last_used=last_used), _item("r2", owner="UNKNOWN"))

        assert items["r1"].item_name == "rule"
        assert items["r1"].owner_id == 8
        assert items["r1"].item_order == 0
        assert items["r1"].last_used == last_used
        assert items["r1"].config_line["raw"] == {"@id": "r1"}
        assert items["r2"].owner_id is None
        assert items["r2"].item_order == 1

    def test_keeps_the_first_of_duplicate_uids(self) -> None:
        items = _normalize(_item("dup", name="first"), _item("dup", name="second"))

        assert list(items) == ["dup"]
        assert items["dup"].item_name == "first"

    @pytest.mark.parametrize(("order", "expected"), [(17, 17), (None, 1)])
    def test_order_with_fallback_to_position(self, order: int | None, expected: int) -> None:
        assert _normalize(_item("r0"), _item("r1", order=order))["r1"].item_order == expected


class TestDefaultOwner:
    @pytest.mark.parametrize("owner", [None, "", "UNKNOWN"])
    def test_item_without_tag_or_match_gets_the_default_owner(self, owner: str | None) -> None:
        item = _normalize_with_default(_item("r1", owner=owner))["r1"]

        assert item.owner_id == DEFAULT_OWNER_ID
        assert item.owner_by_default is True

    @pytest.mark.parametrize("owner", [None, "UNKNOWN"])
    def test_item_stays_unassigned_without_default_owner(self, owner: str | None) -> None:
        item = _normalize(_item("r1", owner=owner))["r1"]

        assert item.owner_id is None
        assert item.owner_by_default is False

    def test_matching_tag_wins_over_the_default_owner(self) -> None:
        item = _normalize_with_default(_item("r1", owner="APP-2"))["r1"]

        assert item.owner_id == 8
        assert item.owner_by_default is False

    def test_tag_of_the_default_owner_is_not_marked(self) -> None:
        item = _normalize_with_default(_item("r1", owner="APP-1"), default_owner_id=7)["r1"]

        assert item.owner_id == 7
        assert item.owner_by_default is False

    def test_default_owner_is_written(self) -> None:
        changes = calculate_changes([], _normalize_with_default(_item("r1", owner=None)), MGM_ID, IMPORT_ID)

        assert changes.new_items[0]["owner_id"] == DEFAULT_OWNER_ID
        assert changes.new_items[0]["owner_by_default"] is True

    def test_unchanged_default_assignment_needs_no_write(self) -> None:
        item = _item("r1", owner=None)
        existing = _record(1, item, owner_id=DEFAULT_OWNER_ID, owner_by_default=True)

        changes = calculate_changes([existing], _normalize_with_default(item), MGM_ID, IMPORT_ID)

        assert not changes.new_items
        assert not changes.removed_ids

    def test_changed_default_owner_gives_new_version(self) -> None:
        item = _item("r1", owner=None)
        existing = _record(1, item, owner_id=DEFAULT_OWNER_ID, owner_by_default=True)

        changes = calculate_changes([existing], _normalize_with_default(item, default_owner_id=8), MGM_ID, IMPORT_ID)

        assert changes.changed == 1
        assert changes.new_items[0]["owner_id"] == 8
        assert changes.new_items[0]["first_seen"] == FIRST_SEEN.isoformat()

    def test_mark_is_removed_when_the_tag_later_matches_the_default_owner(self) -> None:
        item = _item("r1", owner="APP-1")
        existing = _record(1, item, owner_id=7, owner_by_default=True)  # APP-1 did not exist at the last import

        changes = calculate_changes([existing], _normalize_with_default(item, default_owner_id=7), MGM_ID, IMPORT_ID)

        assert changes.changed == 1
        assert changes.new_items[0]["owner_id"] == 7
        assert changes.new_items[0]["owner_by_default"] is False

    @pytest.mark.parametrize(
        ("default_owner_id", "expected", "warned"),
        [(None, None, False), (1, 1, False), (2, None, True), (3, None, True)],
    )
    def test_only_an_existing_active_owner_is_used(
        self, mocker: MockerFixture, default_owner_id: int | None, expected: int | None, warned: bool
    ) -> None:
        warning = mocker.patch("model_controllers.generic_config_import.FWOLogger.warning")
        owners = [GenericOwnerRef(id=1, name="Active"), GenericOwnerRef(id=2, name="Inactive", active=False)]

        assert find_default_owner(owners, default_owner_id) == expected
        assert warning.called is warned

    @pytest.mark.parametrize(
        ("default_owner_id", "consequence"),
        [(None, "stay without owner"), (DEFAULT_OWNER_ID, "assigned to the default owner with id 9")],
    )
    def test_warning_counts_missing_and_unmatched_tags(
        self, mocker: MockerFixture, default_owner_id: int | None, consequence: str
    ) -> None:
        warning = mocker.patch("model_controllers.generic_config_import.FWOLogger.warning")
        mapping = GenericOwnerMapping(owner_ids=OWNER_IDS, default_owner_id=default_owner_id)
        items = [_item("r1"), _item("r2", owner=None), _item("r3", owner="X"), _item("r4", owner="Y")]

        warn_about_undetermined_owners(normalize_items(items, mapping), mapping, "proxy")

        message = warning.call_args.args[0]
        assert "1 items have no owner tag" in message
        assert "the tag of 2 items matches no owner" in message
        assert consequence in message

    def test_no_warning_when_every_owner_is_found(self, mocker: MockerFixture) -> None:
        warning = mocker.patch("model_controllers.generic_config_import.FWOLogger.warning")

        warn_about_undetermined_owners(_normalize(_item("r1")), GenericOwnerMapping(owner_ids=OWNER_IDS), "proxy")

        warning.assert_not_called()


class TestCalculateChanges:
    def test_new_item_is_inserted(self) -> None:
        changes = calculate_changes([], _normalize(_item("r1")), MGM_ID, IMPORT_ID)

        assert changes.added == 1
        assert changes.new_items[0]["item_uid"] == "r1"
        assert changes.new_items[0]["created"] == IMPORT_ID
        assert changes.new_items[0]["mgm_id"] == MGM_ID
        assert "first_seen" not in changes.new_items[0]

    def test_unchanged_item_needs_no_write(self) -> None:
        changes = calculate_changes([_record(1, _item("r1"))], _normalize(_item("r1")), MGM_ID, IMPORT_ID)

        assert not changes.new_items
        assert not changes.removed_ids
        assert not changes.in_place_updates

    @pytest.mark.parametrize(
        "update",
        [{"action": "block"}, {"enabled": False}, {"attributes": {"pool": "other"}}, {"raw": {"@id": "changed"}}],
    )
    def test_changed_item_gets_new_version_keeping_first_seen(self, update: dict[str, Any]) -> None:
        changed = _item("r1").model_copy(update=update)

        changes = calculate_changes([_record(1, _item("r1"))], _normalize(changed), MGM_ID, IMPORT_ID)

        assert changes.changed == 1
        assert changes.removed_ids == [1]
        assert changes.new_items[0]["first_seen"] == FIRST_SEEN.isoformat()

    def test_owner_change_gives_new_version(self) -> None:
        changes = calculate_changes(
            [_record(1, _item("r1"))], _normalize(_item("r1", owner="APP-2")), MGM_ID, IMPORT_ID
        )

        assert changes.changed == 1

    def test_vanished_item_is_removed(self) -> None:
        changes = calculate_changes([_record(1, _item("r1"))], {}, MGM_ID, IMPORT_ID)

        assert changes.deleted == 1
        assert changes.removed_ids == [1]
        assert not changes.new_items

    def test_last_used_and_order_are_updated_in_place(self) -> None:
        existing = _record(1, _item("r1", last_used=datetime(2026, 1, 1, tzinfo=UTC)), order=5)
        delivered = _normalize(_item("r1", last_used=datetime(2026, 6, 1, tzinfo=UTC)))

        changes = calculate_changes([existing], delivered, MGM_ID, IMPORT_ID)

        assert not changes.new_items
        assert changes.in_place_updates == [
            {"where": {"id": {"_eq": 1}}, "_set": {"item_order": 0, "last_used": "2026-06-01T00:00:00+00:00"}}
        ]

    def test_last_used_and_order_are_ignored_for_versioning(self) -> None:
        existing = _record(1, _item("r1", last_used=datetime(2026, 1, 1, tzinfo=UTC)), order=5)
        delivered = _normalize(_item("r1", last_used=datetime(2026, 6, 1, tzinfo=UTC), order=9))["r1"]

        assert is_new_version(existing, delivered) is False


def _api_results(
    existing: list[dict[str, Any]], key_configs: list[dict[str, Any]] | None = None
) -> list[dict[str, Any]]:
    key_config_rows = key_configs if key_configs is not None else [KEY_CONFIG.model_dump()]
    return [
        {"data": {"generic_device_type_key_config": key_config_rows}},
        {"data": {"owner": [{"id": 7, "name": "App One", "app_id_external": "APP-1"}]}},
        {"data": {"generic_config_item": existing}},
        {"data": {}},
    ]


class TestSplitChanges:
    @staticmethod
    def _changes() -> GenericItemChanges:
        # r1 is new, r2 and r3 changed, r4 vanished, r5 only moved
        existing = [_record(number, _item(f"r{number}"), order=0) for number in (2, 3, 4)]
        moved = _record(5, _item("r5"), order=99)
        delivered = _normalize(_item("r1"), _item("r2", name="new"), _item("r3", name="new"), _item("r5"))
        return calculate_changes([*existing, moved], delivered, MGM_ID, IMPORT_ID)

    def test_small_changes_are_one_write(self) -> None:
        changes = self._changes()

        parts = list(split_changes(changes))

        assert len(parts) == 1
        assert parts[0].new_items == changes.new_items
        assert sorted(parts[0].removed_ids) == sorted(changes.removed_ids) == [2, 3, 4]
        assert parts[0].in_place_updates == changes.in_place_updates
        assert len(changes.in_place_updates) == 1

    def test_old_and_new_version_are_in_the_same_part(self, mocker: MockerFixture) -> None:
        mocker.patch.object(generic_config_import, "MAX_WRITE_CHARS", 1)

        parts = list(split_changes(self._changes()))

        assert [[item["item_uid"] for item in part.new_items] for part in parts] == [["r1"], ["r2"], ["r3"]]
        assert [part.removed_ids for part in parts] == [[4], [2], [3]]
        assert [len(part.in_place_updates) for part in parts] == [1, 0, 0]

    def test_parts_are_filled_up_to_the_limit(self, mocker: MockerFixture) -> None:
        changes = calculate_changes([], _normalize(*[_item(f"r{number}") for number in range(5)]), MGM_ID, IMPORT_ID)
        size = len(json.dumps(changes.new_items[0]))
        mocker.patch.object(generic_config_import, "MAX_WRITE_CHARS", 2 * size)

        assert [len(part.new_items) for part in split_changes(changes)] == [2, 2, 1]

    def test_no_part_without_changes(self) -> None:
        assert list(split_changes(GenericItemChanges())) == []

    def test_removals_without_new_items_are_written(self) -> None:
        assert [part.removed_ids for part in split_changes(GenericItemChanges(removed_ids=[1]))] == [[1]]


class TestGenericConfigImport:
    @pytest.fixture
    def generic_state(self, import_state_controller: ImportStateController) -> ImportStateController:
        import_state_controller.state.import_id = IMPORT_ID
        import_state_controller.state.mgm_details.device_type_name = "Skyhigh Web Gateway"
        import_state_controller.state.mgm_details.device_type_version = "12ff"
        return import_state_controller

    @staticmethod
    def _call_mock(state: ImportStateController) -> MagicMock:
        return cast("MagicMock", state.api_call.call)

    def test_writes_changes_and_counts_them(self, generic_state: ImportStateController) -> None:
        existing = [_record(1, _item("old")).model_dump(mode="json")]
        self._call_mock(generic_state).side_effect = _api_results(existing)

        changes = GenericConfigImport(generic_state).import_items([_item("new")])

        write_call = self._call_mock(generic_state).call_args_list[-1]
        variables = write_call.kwargs["query_variables"]
        assert variables["importId"] == IMPORT_ID
        assert variables["removedIds"] == [1]
        assert variables["newItems"][0]["owner_id"] == 7
        assert variables["newItems"][0]["config_line"]["attributes"] == {"pool": "web_pool"}
        assert changes.added == 1
        assert changes.deleted == 1
        statistics = generic_state.state.stats.statistics
        assert statistics.generic_item_add_count == 1
        assert statistics.generic_item_delete_count == 1
        assert generic_state.state.stats.get_total_change_number() == 2
        assert generic_state.state.rollback_required is True
        assert generic_state.state.stats.get_rule_change_number() == 0

    def test_stored_items_are_read_page_by_page(
        self, generic_state: ImportStateController, mocker: MockerFixture
    ) -> None:
        mocker.patch.object(generic_config_import, "READ_PAGE_SIZE", 2)
        records = [_record(number, _item(f"r{number}")).model_dump(mode="json") for number in (3, 5, 8)]
        pages = [{"data": {"generic_config_item": page}} for page in (records[:2], records[2:])]
        self._call_mock(generic_state).side_effect = pages

        items = GenericConfigImport(generic_state).get_existing_items(MGM_ID)

        assert [item.id for item in items] == [3, 5, 8]
        assert [call.kwargs["query_variables"] for call in self._call_mock(generic_state).call_args_list] == [
            {"mgmId": MGM_ID, "afterId": 0, "limit": 2},
            {"mgmId": MGM_ID, "afterId": 5, "limit": 2},
        ]

    def test_no_write_without_changes(self, generic_state: ImportStateController) -> None:
        existing = [_record(1, _item("r1")).model_dump(mode="json")]
        self._call_mock(generic_state).side_effect = _api_results(existing)

        GenericConfigImport(generic_state).import_items([_item("r1")])

        assert self._call_mock(generic_state).call_count == 3
        assert generic_state.state.rollback_required is False

    def test_owner_lookup_skipped_without_owners(self, generic_state: ImportStateController) -> None:
        results = _api_results([])
        del results[1]
        self._call_mock(generic_state).side_effect = results

        changes = GenericConfigImport(generic_state).import_items([_item("r1", owner=None)])

        assert changes.new_items[0]["owner_id"] is None

    def test_default_owner_of_the_device_type_is_used(self, generic_state: ImportStateController) -> None:
        generic_state.state.mgm_details.default_owner_id = 7
        self._call_mock(generic_state).side_effect = _api_results([])

        changes = GenericConfigImport(generic_state).import_items([_item("r1", owner=None)])

        assert changes.new_items[0]["owner_id"] == 7
        assert changes.new_items[0]["owner_by_default"] is True

    def test_unknown_default_owner_leaves_the_items_unassigned(self, generic_state: ImportStateController) -> None:
        generic_state.state.mgm_details.default_owner_id = 99
        self._call_mock(generic_state).side_effect = _api_results([])

        changes = GenericConfigImport(generic_state).import_items([_item("r1", owner=None)])

        assert changes.new_items[0]["owner_id"] is None
        assert changes.new_items[0]["owner_by_default"] is False

    def test_missing_key_config_fails_import(self, generic_state: ImportStateController) -> None:
        self._call_mock(generic_state).side_effect = _api_results([], [])

        generic_import = GenericConfigImport(generic_state)

        with pytest.raises(FwoImporterError, match="no key configuration"):
            generic_import.import_items([])

    def test_api_errors_fail_import(self, generic_state: ImportStateController) -> None:
        self._call_mock(generic_state).return_value = {"errors": ["permission denied"]}

        generic_import = GenericConfigImport(generic_state)

        with pytest.raises(FwoApiWriteError):
            generic_import.import_items([])

    def test_clearing_removes_all_items_without_reading_the_device(self, generic_state: ImportStateController) -> None:
        existing = [_record(1, _item("r1")).model_dump(mode="json")]
        results = _api_results(existing)
        del results[1]  # without items there are no owners to look up
        self._call_mock(generic_state).side_effect = results
        module = MagicMock()

        changes = import_generic_config(generic_state, module, clear_management_data=True)

        module.get_config_items.assert_not_called()
        assert changes.removed_ids == [1]

    def test_reads_items_with_module(self, generic_state: ImportStateController) -> None:
        self._call_mock(generic_state).side_effect = _api_results([])
        module = MagicMock()
        module.get_config_items.return_value = [_item("r1")]

        changes = import_generic_config(generic_state, module, clear_management_data=False)

        module.get_config_items.assert_called_once_with(generic_state)
        assert changes.added == 1


def test_first_seen_of_new_version_is_kept_in_time_order() -> None:
    later = FIRST_SEEN + timedelta(days=30)
    record = _record(1, _item("r1")).model_copy(update={"first_seen": later})

    changes = calculate_changes([record], _normalize(_item("r1", name="renamed")), MGM_ID, IMPORT_ID)

    assert changes.new_items[0]["first_seen"] == later.isoformat()
