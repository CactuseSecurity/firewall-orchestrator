import pytest
from fwo_const import LIST_DELIMITER
from fwo_exceptions import ImportRecursionLimitReachedError
from pytest_mock import MockerFixture
from services.group_flats_mapper import CONFIG_NOT_SET_MESSAGE, MAX_RECURSION_LEVEL, GroupFlatsMapper
from test.utils.config_builder import FwConfigBuilder


class TestGroupFlatsMapperConfigNotSet:
    def test_get_network_object_flats_without_config_returns_empty_set(self, mocker: MockerFixture) -> None:
        mapper = GroupFlatsMapper()
        mock_log_error = mocker.patch.object(mapper, "log_error")

        flats = mapper.get_network_object_flats(["some-uid"])

        assert flats == set()
        mock_log_error.assert_called_once_with(f"{CONFIG_NOT_SET_MESSAGE} - networks")

    def test_get_service_object_flats_without_config_returns_empty_set(self, mocker: MockerFixture) -> None:
        mapper = GroupFlatsMapper()
        mock_log_error = mocker.patch.object(mapper, "log_error")

        flats = mapper.get_service_object_flats(["some-uid"])

        assert flats == set()
        mock_log_error.assert_called_once_with(f"{CONFIG_NOT_SET_MESSAGE} - services")

    def test_get_user_flats_without_config_returns_empty_set(self, mocker: MockerFixture) -> None:
        mapper = GroupFlatsMapper()
        mock_log_error = mocker.patch.object(mapper, "log_error")

        flats = mapper.get_user_flats(["some-uid"])

        assert flats == set()
        mock_log_error.assert_called_once_with(f"{CONFIG_NOT_SET_MESSAGE} - users")


class TestGroupFlatsMapperDuplicateMembers:
    def test_get_network_object_flats_deduplicates_members(self, fwconfig_builder: FwConfigBuilder) -> None:
        # Arrange: outer group contains inner group and member, inner group contains member twice
        config = fwconfig_builder.build_empty_config()
        outer_group = fwconfig_builder.add_network_object(config)
        inner_group = fwconfig_builder.add_network_object(config)
        member = fwconfig_builder.add_network_object(config)
        outer_group.obj_typ = "group"
        outer_group.obj_member_refs = f"{inner_group.obj_uid}{LIST_DELIMITER}{member.obj_uid}"
        inner_group.obj_typ = "group"
        inner_group.obj_member_refs = f"{member.obj_uid}{LIST_DELIMITER}{member.obj_uid}"
        member.obj_typ = "host"
        member.obj_member_refs = None
        mapper = GroupFlatsMapper()
        mapper.init_config(config)

        # Act
        flats = mapper.get_network_object_flats([outer_group.obj_uid, inner_group.obj_uid])

        # Assert
        assert isinstance(flats, set)
        assert flats == {outer_group.obj_uid, inner_group.obj_uid, member.obj_uid}

    def test_get_service_object_flats_deduplicates_members(self, fwconfig_builder: FwConfigBuilder) -> None:
        # Arrange: outer group contains inner group and member, inner group contains member twice
        config = fwconfig_builder.build_empty_config()
        outer_group = fwconfig_builder.add_service_object(config)
        inner_group = fwconfig_builder.add_service_object(config)
        member = fwconfig_builder.add_service_object(config)
        outer_group.svc_member_refs = f"{inner_group.svc_uid}{LIST_DELIMITER}{member.svc_uid}"
        inner_group.svc_member_refs = f"{member.svc_uid}{LIST_DELIMITER}{member.svc_uid}"
        member.svc_typ = "simple"
        member.svc_member_refs = None
        mapper = GroupFlatsMapper()
        mapper.init_config(config)

        # Act
        flats = mapper.get_service_object_flats([outer_group.svc_uid, inner_group.svc_uid])

        # Assert
        assert isinstance(flats, set)
        assert flats == {outer_group.svc_uid, inner_group.svc_uid, member.svc_uid}

    def test_get_user_flats_deduplicates_members(self, fwconfig_builder: FwConfigBuilder) -> None:
        # Arrange: outer group contains inner group and member, inner group contains member twice
        config = fwconfig_builder.build_empty_config()
        member = fwconfig_builder.add_user_object(config)
        inner_group = fwconfig_builder.add_user_group_object(config, member_count=0)
        outer_group = fwconfig_builder.add_user_group_object(config, member_count=0)
        inner_group["user_member_refs"] = f"{member['user_uid']}{LIST_DELIMITER}{member['user_uid']}"
        outer_group["user_member_refs"] = f"{inner_group['user_uid']}{LIST_DELIMITER}{member['user_uid']}"
        mapper = GroupFlatsMapper()
        mapper.init_config(config)

        # Act
        flats = mapper.get_user_flats([outer_group["user_uid"], inner_group["user_uid"]])

        # Assert
        assert isinstance(flats, set)
        assert flats == {outer_group["user_uid"], inner_group["user_uid"], member["user_uid"]}


def build_network_group_chain(
    fwconfig_builder: FwConfigBuilder, group_count: int
) -> tuple[GroupFlatsMapper, list[str], str]:
    """Build group_count nested network groups, the innermost one holding a host; outermost group uid first."""
    config = fwconfig_builder.build_empty_config()
    host = fwconfig_builder.add_network_object(config)
    host.obj_typ = "host"
    host.obj_member_refs = None
    group_uids: list[str] = []
    member_uid = host.obj_uid
    for _ in range(group_count):
        group = fwconfig_builder.add_network_object(config)
        group.obj_typ = "group"
        group.obj_member_refs = member_uid
        member_uid = group.obj_uid
        group_uids.insert(0, group.obj_uid)
    mapper = GroupFlatsMapper()
    mapper.init_config(config)
    return mapper, group_uids, host.obj_uid


class TestGroupFlatsMapperNestingDepth:
    def test_resolves_groups_nested_up_to_the_limit(self, fwconfig_builder: FwConfigBuilder) -> None:
        mapper, group_uids, host_uid = build_network_group_chain(fwconfig_builder, MAX_RECURSION_LEVEL)

        assert host_uid in mapper.get_network_object_flats([group_uids[0]])
        assert host_uid in mapper.get_network_object_flats([group_uids[-1]])

    def test_aborts_on_groups_nested_deeper_than_the_limit(self, fwconfig_builder: FwConfigBuilder) -> None:
        mapper, group_uids, _ = build_network_group_chain(fwconfig_builder, MAX_RECURSION_LEVEL + 1)

        with pytest.raises(ImportRecursionLimitReachedError):
            mapper.get_network_object_flats([group_uids[0]])
        assert mapper.network_object_flats == {}

    def test_aborts_on_service_groups_nested_deeper_than_the_limit(self, fwconfig_builder: FwConfigBuilder) -> None:
        config = fwconfig_builder.build_empty_config()
        member_uid = fwconfig_builder.add_service_object(config).svc_uid
        for _ in range(MAX_RECURSION_LEVEL + 1):
            group = fwconfig_builder.add_service_object(config)
            group.svc_member_refs = member_uid
            member_uid = group.svc_uid
        mapper = GroupFlatsMapper()
        mapper.init_config(config)

        with pytest.raises(ImportRecursionLimitReachedError):
            mapper.get_service_object_flats([member_uid])

    def test_aborts_on_user_groups_nested_deeper_than_the_limit(self, fwconfig_builder: FwConfigBuilder) -> None:
        config = fwconfig_builder.build_empty_config()
        member_uid = fwconfig_builder.add_user_object(config)["user_uid"]
        for _ in range(MAX_RECURSION_LEVEL + 1):
            group = fwconfig_builder.add_user_group_object(config, member_count=0)
            group["user_member_refs"] = member_uid
            member_uid = group["user_uid"]
        mapper = GroupFlatsMapper()
        mapper.init_config(config)

        with pytest.raises(ImportRecursionLimitReachedError):
            mapper.get_user_flats([member_uid])
