from __future__ import annotations

from types import SimpleNamespace
from typing import TYPE_CHECKING, Any, cast
from unittest.mock import patch

import pytest
from fw_modules.checkpointR8x import cp_gateway, cp_nat, cp_rule, cp_service, fwcommon
from fwo_const import LIST_DELIMITER
from fwo_exceptions import FwoImporterErrorInconsistenciesError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController

if TYPE_CHECKING:
    from models.import_state import ImportState

PREDEFINED_DOMAIN = {"uid": "check-point-data", "name": "Check Point Data", "domain-type": "data domain"}
LOCAL_DOMAIN = {"uid": "domain-a-uid", "name": "domain-a", "domain-type": "domain"}


def service(uid: str, name: str, domain: dict[str, str]) -> dict[str, Any]:
    return {"uid": uid, "name": name, "type": "service-udp", "port": "138", "color": "black", "domain": domain}


def service_group(uid: str, name: str, members: list[Any], domain: dict[str, str]) -> dict[str, Any]:
    return {"uid": uid, "name": name, "type": "service-group", "members": members, "color": "black", "domain": domain}


def object_tables(services: list[dict[str, Any]], groups: list[dict[str, Any]]) -> list[dict[str, Any]]:
    return [
        {"type": "services-udp", "chunks": [{"objects": services}]},
        {"type": "service-groups", "chunks": [{"objects": groups}]},
    ]


def normalize(
    services: list[dict[str, Any]],
    groups: list[dict[str, Any]],
    global_svc_objects: list[dict[str, Any]] | None = None,
) -> dict[str, dict[str, Any]]:
    """Normalize the service objects of one manager and return them by name."""
    normalized_config: dict[str, Any] = {}
    cp_service.normalize_service_objects(
        {"objects": object_tables(services, groups)}, normalized_config, 1, global_svc_objects=global_svc_objects
    )
    return {obj["svc_name"]: obj for obj in normalized_config["service_objects"]}


class TestServiceGroupMembers:
    def test_members_of_the_manager_itself_are_named(self) -> None:
        services = [service("udp-1", "udp-one", LOCAL_DOMAIN), service("udp-2", "udp-two", LOCAL_DOMAIN)]
        groups = [service_group("grp-1", "local-group", ["udp-1", {"uid": "udp-2"}], LOCAL_DOMAIN)]

        normalized = normalize(services, groups)

        assert normalized["local-group"]["svc_member_names"] == LIST_DELIMITER.join(["udp-one", "udp-two"])

    def test_predefined_member_of_a_domain_group_is_named_from_the_super_manager(self) -> None:
        # as on the lab MDS: the domain group Drop_nologServices has the predefined member nbdatagram, which is
        # removed from the domain config and part of the config of the super manager only
        global_services = normalize([service("nbdatagram-uid", "nbdatagram", PREDEFINED_DOMAIN)], [])
        services = [service("udp-1", "udp-one", LOCAL_DOMAIN)]
        groups = [service_group("grp-1", "Drop_nologServices", ["udp-1", "nbdatagram-uid"], LOCAL_DOMAIN)]

        normalized = normalize(services, groups, global_svc_objects=list(global_services.values()))

        expected_names = LIST_DELIMITER.join(["udp-one", "nbdatagram"])
        assert normalized["Drop_nologServices"]["svc_member_names"] == expected_names

    def test_service_of_the_domain_wins_over_a_global_one_with_the_same_uid(self) -> None:
        global_services = [{"svc_uid": "udp-1", "svc_name": "global-name"}]
        groups = [service_group("grp-1", "local-group", ["udp-1"], LOCAL_DOMAIN)]

        normalized = normalize([service("udp-1", "local-name", LOCAL_DOMAIN)], groups, global_services)

        assert normalized["local-group"]["svc_member_names"] == "local-name"

    def test_group_at_the_end_of_the_list_gets_its_member_names(self) -> None:
        groups = [service_group("grp-last", "last-group", ["udp-1"], LOCAL_DOMAIN)]

        normalized = normalize([service("udp-1", "udp-one", LOCAL_DOMAIN)], groups)

        assert normalized["last-group"]["svc_member_names"] == "udp-one"

    def test_group_without_members_keeps_no_member_names(self) -> None:
        normalized = normalize([], [service_group("grp-empty", "empty-group", [], LOCAL_DOMAIN)])

        assert normalized["empty-group"]["svc_member_refs"] is None
        assert normalized["empty-group"]["svc_member_names"] is None

    def test_member_that_is_found_nowhere_is_an_inconsistency(self) -> None:
        groups = [service_group("grp-1", "broken-group", ["missing-uid"], LOCAL_DOMAIN)]

        with pytest.raises(FwoImporterErrorInconsistenciesError, match="missing-uid"):
            normalize([], groups, global_svc_objects=[])


def native_domain(name: str, is_super_manager: bool, objects: list[dict[str, Any]]) -> dict[str, Any]:
    return {
        "domain_name": name,
        "domain_uid": f"{name}-uid",
        "is-super-manager": is_super_manager,
        "management_name": name or "MDS",
        "management_uid": f"{name or 'mds'}-mgm-uid",
        "objects": objects,
        "rulebases": [],
        "nat_rulebases": [],
        "gateways": [],
    }


def normalize_multi_domain(
    mds_objects: list[dict[str, Any]], domain_objects: list[dict[str, Any]]
) -> FwConfigManagerListController:
    """Normalize a native MDS config with the global domain and domain-a, as the import from the API does."""
    config_in = FwConfigManagerListController.generate_empty_config()
    config_in.native_config = {
        "domains": [native_domain("", True, mds_objects), native_domain("domain-a", False, domain_objects)]
    }
    mgm_details = SimpleNamespace(mgm_id=1, management_time_zone="UTC")
    import_state = cast("ImportState", SimpleNamespace(import_id=1, mgm_details=mgm_details))

    def no_rulebases(*args: Any) -> None:
        normalized_config: dict[str, Any] = args[3]
        normalized_config["policies"] = []

    with (
        patch.object(cp_gateway, "normalize_gateways"),
        patch.object(cp_rule, "normalize_rulebases", side_effect=no_rulebases),
        patch.object(cp_nat, "normalize_nat_rules"),
    ):
        return fwcommon.normalize_config(import_state, config_in)


class TestMultiDomainNormalization:
    def test_domain_groups_resolve_members_of_the_super_manager(self) -> None:
        mds_objects = object_tables([service("nbdatagram-uid", "nbdatagram", PREDEFINED_DOMAIN)], [])
        domain_objects = object_tables(
            [service("udp-1", "udp-one", LOCAL_DOMAIN)],
            [service_group("grp-1", "Drop_nologServices", ["udp-1", "nbdatagram-uid"], LOCAL_DOMAIN)],
        )

        normalized = normalize_multi_domain(mds_objects, domain_objects)

        domain_manager = next(manager for manager in normalized.ManagerSet if manager.domain_name == "domain-a")
        group = domain_manager.configs[0].service_objects["grp-1"]
        assert group.svc_member_names == LIST_DELIMITER.join(["udp-one", "nbdatagram"])

    def test_normalized_config_contains_only_the_real_managers(self) -> None:
        normalized = normalize_multi_domain(object_tables([], []), object_tables([], []))

        manager_uids = [manager.manager_uid for manager in normalized.ManagerSet]
        assert manager_uids == ["mds-mgm-uid", "domain-a-mgm-uid"]
        assert all(len(manager.configs) == 1 for manager in normalized.ManagerSet)
