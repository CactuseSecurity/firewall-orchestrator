from services.uid2id_mapper import Uid2IdMap, Uid2IdMapper


def test_clear_local_keeps_the_global_mappings() -> None:
    uid_map = Uid2IdMap()
    uid_map.set("g", 1, is_global=True)
    uid_map.set("m", 2)
    uid_map.set("m", 3)

    uid_map.clear_local()

    assert uid_map.get("m") is None
    assert uid_map.get("m", before_update=True) is None
    assert uid_map.get("g") == 1


def test_make_local_global_keeps_current_and_outdated_ids() -> None:
    uid_map = Uid2IdMap()
    uid_map.set("rb", 1)
    uid_map.set("rb", 2)

    uid_map.make_local_global()
    assert uid_map.get("rb", before_update=True) == 1
    uid_map.set("rb", 7)

    assert uid_map.local == {"rb": 7}
    assert uid_map.global_map == {"rb": 2}
    # the sub-manager's own entry wins over the super manager's, also before the update
    assert uid_map.get("rb", before_update=True) == 7
    uid_map.clear_local()
    assert uid_map.get("rb") == 2


def test_a_uid_of_the_previous_sub_manager_is_not_found_for_the_next_one(uid2id_mapper: Uid2IdMapper) -> None:
    # an object of an intermediate FMC domain is imported into two sub-managers, each with its own database id
    uid2id_mapper.nwobj_uid2id.update({"m-host": 10})
    uid2id_mapper.rule_uid2id.update({"r-mid": 20})

    uid2id_mapper.clear_local_mappings()
    uid2id_mapper.nwobj_uid2id.update({"m-host": 11})
    uid2id_mapper.rule_uid2id.update({"r-mid": 21})

    assert uid2id_mapper.get_network_object_id("m-host", before_update=True) == 11
    assert uid2id_mapper.get_rule_id("r-mid", before_update=True) == 21


def test_the_mappings_of_the_super_manager_stay_for_its_sub_managers(uid2id_mapper: Uid2IdMapper) -> None:
    uid2id_mapper.rulebase_uid2id.update({"pol-global": 5})
    uid2id_mapper.nwobj_uid2id.update({"g-host": 6}, is_global=True)

    uid2id_mapper.make_local_mappings_global()
    uid2id_mapper.clear_local_mappings()

    assert uid2id_mapper.get_rulebase_id("pol-global") == 5
    assert uid2id_mapper.get_network_object_id("g-host") == 6
