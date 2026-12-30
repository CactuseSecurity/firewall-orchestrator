import itertools
import time

from fwo_const import LIST_DELIMITER
from model_controllers.check_consistency import FwConfigImportCheckConsistency
from model_controllers.import_state_controller import ImportStateController
from models.fwconfig_normalized import FwConfigNormalized
from models.networkobject import NetworkObject
from test.utils.config_builder import FwConfigBuilder

DIAMOND_LEVELS: int = 40
GROUPS_PER_LEVEL: int = 2
MAX_CHECK_SECONDS: float = 1.0


def build_diamond_groups(config: FwConfigNormalized, fwconfig_builder: FwConfigBuilder) -> list[list[NetworkObject]]:
    """Build levels of two groups each, where both groups of a level contain both groups of the next level."""
    levels: list[list[NetworkObject]] = [
        [fwconfig_builder.add_standard_network_group_object(config, obj_members=[]) for _ in range(GROUPS_PER_LEVEL)]
        for _ in range(DIAMOND_LEVELS)
    ]
    for upper_level, lower_level in itertools.pairwise(levels):
        member_refs: str = LIST_DELIMITER.join(group.obj_uid for group in lower_level)
        for group in upper_level:
            group.obj_member_refs = member_refs
    return levels


def run_cycle_check(
    import_state_controller: ImportStateController, config: FwConfigNormalized
) -> tuple[FwConfigImportCheckConsistency, float]:
    checker = FwConfigImportCheckConsistency(import_state=import_state_controller.state)
    start: float = time.perf_counter()
    checker.check_network_object_consistency(config=config, global_config=None, fix_unresolvable_refs=False)
    return checker, time.perf_counter() - start


def test_deeply_nested_diamond_groups_are_checked_quickly(
    import_state_controller: ImportStateController, fwconfig_builder: FwConfigBuilder
) -> None:
    config, _ = fwconfig_builder.build_config(network_object_count=1, service_object_count=1)
    build_diamond_groups(config, fwconfig_builder)

    checker, duration = run_cycle_check(import_state_controller, config)

    assert "circularNwObjRefs" not in checker.issues
    assert duration < MAX_CHECK_SECONDS


def test_a_back_edge_in_diamond_groups_is_reported(
    import_state_controller: ImportStateController, fwconfig_builder: FwConfigBuilder
) -> None:
    config, _ = fwconfig_builder.build_config(network_object_count=1, service_object_count=1)
    levels: list[list[NetworkObject]] = build_diamond_groups(config, fwconfig_builder)
    levels[-1][0].obj_member_refs = levels[0][0].obj_uid  # the deepest group contains a top group

    checker, duration = run_cycle_check(import_state_controller, config)

    # every group reaches the cycle through the top group, except the deepest group that has no members
    expected: set[str] = {group.obj_uid for level in levels for group in level} - {levels[-1][1].obj_uid}
    assert set(checker.issues["circularNwObjRefs"]) == expected
    assert duration < MAX_CHECK_SECONDS


def test_a_group_containing_a_cycle_is_reported_like_the_cycle(
    import_state_controller: ImportStateController, fwconfig_builder: FwConfigBuilder
) -> None:
    config, _ = fwconfig_builder.build_config(network_object_count=1, service_object_count=1)
    group_a: NetworkObject = fwconfig_builder.add_standard_network_group_object(config, obj_members=[])
    group_b: NetworkObject = fwconfig_builder.add_standard_network_group_object(config, obj_members=[])
    outer: NetworkObject = fwconfig_builder.add_standard_network_group_object(config, obj_members=[group_a])
    separate: NetworkObject = fwconfig_builder.add_standard_network_group_object(config, obj_members=[])
    group_a.obj_member_refs = group_b.obj_uid
    group_b.obj_member_refs = group_a.obj_uid

    checker, _ = run_cycle_check(import_state_controller, config)

    assert set(checker.issues["circularNwObjRefs"]) == {group_a.obj_uid, group_b.obj_uid, outer.obj_uid}
    assert separate.obj_uid not in checker.issues["circularNwObjRefs"]


def test_a_self_referencing_group_is_reported(
    import_state_controller: ImportStateController, fwconfig_builder: FwConfigBuilder
) -> None:
    config, _ = fwconfig_builder.build_config(network_object_count=1, service_object_count=1)
    group: NetworkObject = fwconfig_builder.add_standard_network_group_object(config, obj_members=[])
    group.obj_member_refs = LIST_DELIMITER.join([group.obj_uid, "unknown-member"])

    checker, _ = run_cycle_check(import_state_controller, config)

    assert checker.issues["circularNwObjRefs"] == [group.obj_uid]
