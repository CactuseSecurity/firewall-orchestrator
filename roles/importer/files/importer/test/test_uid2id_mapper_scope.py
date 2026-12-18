import pytest
from services.uid2id_mapper import Uid2IdMap, Uid2IdMapper

SUPER_RULE_ID: int = 10
SUB_A_RULE_ID: int = 20
SUB_B_RULE_ID: int = 30
SUB_B_NEW_RULE_ID: int = 31
GLOBAL_OBJECT_ID: int = 40
GLOBAL_OBJECT_NEW_ID: int = 41
LOCAL_OBJECT_ID: int = 50


def test_a_sub_manager_never_resolves_a_sibling_sub_managers_uid(uid2id_mapper: Uid2IdMapper) -> None:
    uid2id_mapper.start_management(is_super_manager=False)
    uid2id_mapper.add_rule_mappings([{"rule_uid": "implicit-deny", "rule_id": SUB_A_RULE_ID}])
    uid2id_mapper.add_rule_mappings([{"rule_uid": "only-in-a", "rule_id": SUB_A_RULE_ID + 1}])

    uid2id_mapper.start_management(is_super_manager=False)
    uid2id_mapper.add_rule_mappings([{"rule_uid": "implicit-deny", "rule_id": SUB_B_RULE_ID}])

    assert uid2id_mapper.get_rule_id("implicit-deny", before_update=True) == SUB_B_RULE_ID
    with pytest.raises(KeyError):
        uid2id_mapper.get_rule_id("only-in-a")


def test_a_rule_replaced_in_a_sub_manager_resolves_to_its_previous_id_before_the_update(
    uid2id_mapper: Uid2IdMapper,
) -> None:
    uid2id_mapper.start_management(is_super_manager=False)
    uid2id_mapper.add_rule_mappings([{"rule_uid": "implicit-deny", "rule_id": SUB_A_RULE_ID}])
    uid2id_mapper.start_management(is_super_manager=False)
    uid2id_mapper.add_rule_mappings([{"rule_uid": "implicit-deny", "rule_id": SUB_B_RULE_ID}])
    uid2id_mapper.add_rule_mappings([{"rule_uid": "implicit-deny", "rule_id": SUB_B_NEW_RULE_ID}])

    assert uid2id_mapper.get_rule_id("implicit-deny", before_update=True) == SUB_B_RULE_ID
    assert uid2id_mapper.get_rule_id("implicit-deny") == SUB_B_NEW_RULE_ID


def test_the_super_managers_entries_stay_available_to_every_sub_manager(uid2id_mapper: Uid2IdMapper) -> None:
    uid2id_mapper.start_management(is_super_manager=True)
    uid2id_mapper.add_rulebase_mappings([{"uid": "global-layer", "id": SUPER_RULE_ID}])
    uid2id_mapper.add_network_object_mappings([{"obj_uid": "global-host", "obj_id": GLOBAL_OBJECT_ID}], is_global=True)

    for _ in range(2):
        uid2id_mapper.start_management(is_super_manager=False)
        assert uid2id_mapper.get_rulebase_id("global-layer") == SUPER_RULE_ID
        assert uid2id_mapper.get_network_object_id("global-host") == GLOBAL_OBJECT_ID


def test_a_super_manager_starts_without_the_entries_of_an_earlier_import(uid2id_mapper: Uid2IdMapper) -> None:
    uid2id_mapper.start_management(is_super_manager=True)
    uid2id_mapper.add_rule_mappings([{"rule_uid": "old", "rule_id": SUPER_RULE_ID}])

    uid2id_mapper.start_management(is_super_manager=True)

    with pytest.raises(KeyError):
        uid2id_mapper.get_rule_id("old")


def test_before_the_update_the_managements_own_entry_wins_over_an_updated_global_one() -> None:
    uid_map = Uid2IdMap()
    uid_map.set("shared-uid", GLOBAL_OBJECT_ID, is_global=True)
    uid_map.set("shared-uid", GLOBAL_OBJECT_NEW_ID, is_global=True)
    uid_map.set("shared-uid", LOCAL_OBJECT_ID)

    assert uid_map.get("shared-uid", before_update=True) == LOCAL_OBJECT_ID
    assert uid_map.get("global-only", before_update=True) is None


def test_before_the_update_a_global_entry_gives_its_previous_id() -> None:
    uid_map = Uid2IdMap()
    uid_map.set("global-uid", GLOBAL_OBJECT_ID, is_global=True)
    uid_map.set("global-uid", GLOBAL_OBJECT_NEW_ID, is_global=True)

    assert uid_map.get("global-uid", before_update=True) == GLOBAL_OBJECT_ID
    assert uid_map.get("global-uid") == GLOBAL_OBJECT_NEW_ID
