from __future__ import annotations

from types import SimpleNamespace
from typing import TYPE_CHECKING, Any, ClassVar, cast
from unittest.mock import MagicMock, patch

import pytest
from fw_modules.checkpointR8x import cp_const, cp_getter, cp_policy_layers, fwcommon
from fwo_exceptions import FwApiError, FwoImporterError

if TYPE_CHECKING:
    from collections.abc import Callable

    from model_controllers.management_controller import ManagementController
    from models.import_state import ImportState

CP_URL = "https://mds.invalid/web_api/"
SPECIAL_OBJ_UIDS = {cp_const.original_obj_uid, cp_const.any_obj_uid, cp_const.none_obj_uid, cp_const.internet_obj_uid}


def manager_mock(
    is_super_manager: bool = False,
    domain_uid: str = "",
    import_disabled: bool = False,
    devices: list[dict[str, Any]] | None = None,
) -> ManagementController:
    mock = SimpleNamespace(
        is_super_manager=is_super_manager,
        import_disabled=import_disabled,
        domain_uid=domain_uid,
        domain_name=domain_uid,
        devices=devices or [],
        build_fw_api_string=lambda: CP_URL,
        get_domain_string=lambda: domain_uid,
    )
    return cast("ManagementController", mock)


def import_state_mock() -> ImportState:
    mock = SimpleNamespace(
        fwo_config=SimpleNamespace(api_fetch_size=100),
        mgm_details=manager_mock(is_super_manager=True),
        force_import=False,
    )
    return cast("ImportState", mock)


def native_domain() -> dict[str, Any]:
    return {"objects": [], "rulebases": [], "nat_rulebases": [], "gateways": []}


def login_to_domain(manager: Any) -> str:
    return f"sid-{manager.domain_uid}"


def special_object(uid: str, **_kwargs: str) -> dict[str, Any]:
    return {"chunks": [{"objects": [{"uid": uid, "domain": {"domain-type": "data domain"}}]}]}


class TestGetObjects:
    def test_object_tables_of_a_domain_after_a_disabled_domain_go_to_its_own_native_domain(self) -> None:
        managers = [
            manager_mock(is_super_manager=True),
            manager_mock(domain_uid="domain-disabled", import_disabled=True),
            manager_mock(domain_uid="domain-b"),
        ]
        native_config: dict[str, Any] = {"domains": [native_domain(), native_domain(), native_domain()]}
        target_domains: list[int] = []

        def record_domain(_manager: Any, domain: dict[str, Any], *_args: Any, **_kwargs: Any) -> None:
            index = next(i for i, candidate in enumerate(native_config["domains"]) if candidate is domain)
            target_domains.append(index)

        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=managers),
            patch.object(fwcommon, "get_objects_per_domain", side_effect=record_domain),
        ):
            fwcommon.get_objects(native_config, import_state_mock())

        # the super manager fills the first domain twice (Check Point Data and Global), domain-b its own third domain
        assert target_domains == [0, 0, 2]

    def test_global_object_types_and_special_objects_are_fetched_only_once(self) -> None:
        managers = [manager_mock(is_super_manager=True), manager_mock(domain_uid="domain-a")]
        native_config: dict[str, Any] = {"domains": [native_domain(), native_domain()]}
        fetched_types: dict[str, list[str]] = {}

        def login(manager: Any) -> str:
            return f"sid-{manager.domain_uid}"

        def get_objects_per_type(obj_type: str, _params: dict[str, Any], sid: str, _url: str) -> dict[str, Any]:
            fetched_types.setdefault(sid, []).append(obj_type)
            return {"type": obj_type, "chunks": []}

        special_object_fetch = MagicMock(side_effect=special_object)
        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=managers),
            patch.object(cp_getter, "login", side_effect=login),
            patch.object(cp_getter, "logout"),
            patch.object(fwcommon, "get_objects_per_type", side_effect=get_objects_per_type),
            patch.object(cp_getter, "get_object_details_from_api", special_object_fetch),
        ):
            fwcommon.get_objects(native_config, import_state_mock())

        global_types = set(cp_const.global_api_obj_types)
        assert fetched_types["sid-"] == cp_const.local_api_obj_types
        assert fetched_types["sid-Global"] == cp_const.api_obj_types
        assert fetched_types["sid-domain-a"] == cp_const.local_api_obj_types
        assert not global_types & set(fetched_types["sid-"] + fetched_types["sid-domain-a"])
        fetched_special_uids = [fetch.args[0] for fetch in special_object_fetch.call_args_list]
        assert sorted(fetched_special_uids) == sorted(SPECIAL_OBJ_UIDS)

    def test_stand_alone_manager_fetches_all_object_types_in_one_session(self) -> None:
        native_config: dict[str, Any] = {"domains": [native_domain()]}
        manager = manager_mock()
        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=[manager]),
            patch.object(fwcommon, "get_objects_per_domain") as per_domain,
        ):
            fwcommon.get_objects(native_config, import_state_mock())

        per_domain.assert_called_once()
        assert per_domain.call_args.args[2] == cp_const.api_obj_types


class TestSpecialObjects:
    def test_special_objects_are_added_to_network_and_services_other_tables_only(self) -> None:
        special_objects: dict[str, dict[str, Any]] = {}
        tables: dict[str, dict[str, Any]] = {
            obj_type: {"type": obj_type, "chunks": []} for obj_type in ["hosts", "networks", "services-other"]
        }
        special_object_fetch = MagicMock(side_effect=special_object)

        with patch.object(cp_getter, "get_object_details_from_api", special_object_fetch):
            for obj_type, table in tables.items():
                fwcommon.add_special_objects_to_global_domain(table, obj_type, "sid", CP_URL, special_objects)

        assert tables["hosts"]["chunks"] == []
        assert [chunk["objects"][0]["uid"] for chunk in tables["networks"]["chunks"]] == [
            cp_const.original_obj_uid,
            cp_const.any_obj_uid,
            cp_const.none_obj_uid,
            cp_const.internet_obj_uid,
        ]
        assert [chunk["objects"][0]["uid"] for chunk in tables["services-other"]["chunks"]] == [
            cp_const.original_obj_uid,
            cp_const.any_obj_uid,
            cp_const.none_obj_uid,
        ]
        assert special_object_fetch.call_count == len(SPECIAL_OBJ_UIDS)

    def test_each_table_gets_its_own_copy_of_a_special_object(self) -> None:
        special_objects: dict[str, dict[str, Any]] = {}
        networks: dict[str, Any] = {"type": "networks", "chunks": []}
        services: dict[str, Any] = {"type": "services-other", "chunks": []}

        with patch.object(cp_getter, "get_object_details_from_api", side_effect=special_object):
            fwcommon.add_special_objects_to_global_domain(networks, "networks", "sid", CP_URL, special_objects)
            fwcommon.add_special_objects_to_global_domain(services, "services-other", "sid", CP_URL, special_objects)

        networks["chunks"][0]["objects"][0]["domain"] = "changed by normalization"
        assert services["chunks"][0]["objects"][0]["domain"] == {"domain-type": "data domain"}


class TestRemovePredefinedObjects:
    def test_only_objects_of_the_domain_itself_remain(self) -> None:
        def obj(uid: str, domain_type: str) -> dict[str, Any]:
            return {"uid": uid, "domain": {"domain-type": domain_type}}

        object_table: dict[str, Any] = {
            "type": "hosts",
            "chunks": [
                {
                    "objects": [
                        obj("predefined-1", "data domain"),
                        obj("predefined-2", "data domain"),
                        obj("local-1", "domain"),
                        obj("global-1", "global domain"),
                        obj("global-2", "global domain"),
                        obj("local-2", "domain"),
                        {"uid": "without-domain"},
                    ]
                },
                {"total": 0},
            ],
        }

        fwcommon.remove_predefined_objects_for_domains(object_table)

        assert [o["uid"] for o in object_table["chunks"][0]["objects"]] == ["local-1", "local-2"]

    def test_service_groups_keep_all_objects(self) -> None:
        object_table: dict[str, Any] = {
            "type": "service-groups",
            "chunks": [{"objects": [{"uid": "predefined", "domain": {"domain-type": "data domain"}}]}],
        }

        fwcommon.remove_predefined_objects_for_domains(object_table)

        assert len(object_table["chunks"][0]["objects"]) == 1


class TestSuperManagerRules:
    def test_super_manager_without_gateways_reuses_the_global_policy_structure(self) -> None:
        global_package: dict[str, Any] = {"name": "global-package", "uid": "global-package-uid"}
        native_config: dict[str, Any] = {"domains": [native_domain()]}
        login = MagicMock(return_value="sid-unexpected")
        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=[manager_mock(is_super_manager=True)]),
            patch.object(
                fwcommon, "handle_super_manager", return_value=([], [global_package], "global-uid", "sid-global")
            ),
            patch.object(cp_getter, "login", login),
            patch.object(cp_getter, "logout") as logout,
            patch.object(cp_getter, "get_policy_structure") as policy_structure,
            patch.object(cp_getter, "get_gateways_and_servers") as gateways_and_servers,
        ):
            fwcommon.get_rules(native_config, import_state_mock())

        assert native_config["domains"][0]["policies"] == [global_package]
        login.assert_not_called()
        policy_structure.assert_not_called()
        gateways_and_servers.assert_not_called()
        assert [logout_call.args[1] for logout_call in logout.call_args_list] == ["sid-global"]

    def test_super_manager_without_global_assignments_has_no_policies(self) -> None:
        native_config: dict[str, Any] = {"domains": [native_domain()]}
        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=[manager_mock(is_super_manager=True)]),
            patch.object(fwcommon, "handle_super_manager", return_value=([], None, None, "")),
            patch.object(cp_getter, "login") as login,
            patch.object(cp_getter, "logout") as logout,
        ):
            fwcommon.get_rules(native_config, import_state_mock())

        assert native_config["domains"][0]["policies"] == []
        login.assert_not_called()
        logout.assert_not_called()

    def test_domain_gateway_gets_its_local_policy_as_initial_link_without_global_assignments(self) -> None:
        gateway: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "importDisabled": False}
        managers = [manager_mock(is_super_manager=True), manager_mock(domain_uid="domain-a", devices=[gateway])]
        native_config: dict[str, Any] = {"domains": [native_domain(), native_domain()]}
        local_policy: dict[str, Any] = {
            "name": "local-policy",
            "uid": "local-policy-uid",
            "targets": [{"name": "gw", "uid": "gw-uid"}],
            "access-layers": [
                # global layers in the package of a domain of an imported MDS come from the global domain instead
                {"name": "global layer", "uid": "global-layer-uid", "domain": "global", "domain-type": "global domain"},
                {"name": "local layer", "uid": "local-layer-uid", "domain": "domain-a", "domain-type": "domain"},
            ],
        }

        def fill_policy_structure(*_args: Any, policy_structure: list[dict[str, Any]], **_kwargs: Any) -> int:
            policy_structure.append(local_policy)
            return 0

        def api_call(_url: str, command: str, _payload: dict[str, Any], _sid: str) -> dict[str, Any]:
            assert command == "show-global-assignments"
            return {"total": 0, "objects": []}

        with (
            patch.object(fwcommon, "create_ordered_manager_list", return_value=managers),
            patch.object(cp_getter, "login", side_effect=login_to_domain),
            patch.object(cp_getter, "logout"),
            patch.object(cp_getter, "cp_api_call", side_effect=api_call),
            patch.object(cp_getter, "get_policy_structure", side_effect=fill_policy_structure),
            patch.object(
                cp_getter,
                "get_gateways_and_servers",
                return_value=[{"uid": "gw-uid", "policy": {"access-policy-name": "local-policy"}}],
            ),
            patch.object(cp_policy_layers, "add_ordered_layers_to_native_config") as add_layers,
            patch.object(fwcommon, "handle_nat_rules"),
        ):
            fwcommon.get_rules(native_config, import_state_mock())

        assert native_config["domains"][1]["gateways"][0]["rulebase_links"] == [
            {
                "from_rulebase_uid": None,
                "from_rule_uid": None,
                "to_rulebase_uid": "local-policy-uid",
                "type": "policy",
                "is_global": False,
                "is_initial": True,
                "is_section": False,
            }
        ]
        add_layers.assert_called_once()
        assert add_layers.call_args.args[0] == ["local-policy-uid", "local-layer-uid"]
        assert add_layers.call_args.kwargs["global_ordered_layer_count"] == 0


class TestGlobalAssignments:
    @staticmethod
    def assignment(global_access_policy: str | None) -> dict[str, Any]:
        assignment: dict[str, Any] = {
            "type": "global-assignment",
            "uid": "assignment-uid",
            "global-domain": {"uid": "global-uid", "name": "Global"},
            "dependent-domain": {"uid": "domain-a", "name": "domain-a"},
        }
        if global_access_policy is not None:
            assignment["global-access-policy"] = global_access_policy
        return assignment

    def test_assignment_without_global_access_policy_is_parsed(self) -> None:
        parsed = cp_getter.parse_global_assignment(self.assignment(None))

        assert parsed["global-access-policy"] is None
        assert parsed["dependent-domain"]["uid"] == "domain-a"

    @staticmethod
    def global_policy(name: str, layer_domain: str) -> dict[str, Any]:
        return {
            "name": name,
            "uid": f"{name}-uid",
            "targets": [{"name": "all", "uid": "all"}],
            "access-layers": [{"name": f"{name} layer", "uid": f"{name}-layer", "domain": layer_domain}],
        }

    def handle_links(
        self, global_policies: list[dict[str, Any]], device_config: dict[str, Any], add_layers: MagicMock
    ) -> int:
        global_assignments = [
            cp_getter.parse_global_assignment(self.assignment(policy["name"])) for policy in global_policies
        ]
        with (
            patch.object(cp_policy_layers, "add_ordered_layers_to_native_config", add_layers),
            patch.object(cp_policy_layers, "define_global_rulebase_link") as define_link,
        ):
            global_layer_count = cp_policy_layers.handle_global_rulebase_links(
                manager_mock(domain_uid="domain-a"),
                import_state_mock(),
                device_config,
                global_assignments,
                global_policies,
                "global-uid",
                "sid-global",
                ["local-policy-uid", "local-layer-uid"],
                native_domain(),
                CP_URL,
            )
        if global_layer_count > 0:
            assert define_link.call_args.args[3] == ["global-policy-layer"]
        return global_layer_count

    def test_assigned_global_access_policy_adds_its_layers_and_initial_global_link(self) -> None:
        device_config: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "rulebase_links": []}
        add_layers = MagicMock(return_value=["global-policy-layer"])

        global_layer_count = self.handle_links(
            [self.global_policy("other-policy", "other-domain"), self.global_policy("global-policy", "global-uid")],
            device_config,
            add_layers,
        )

        # the policy without a layer of the global domain is skipped, the next assigned policy is used
        assert global_layer_count == 2
        assert add_layers.call_args.args[0] == ["global-policy-uid", "global-policy-layer"]
        assert device_config["rulebase_links"] == [
            {
                "from_rulebase_uid": None,
                "from_rule_uid": None,
                "to_rulebase_uid": "global-policy-uid",
                "type": "policy",
                "is_global": True,
                "is_initial": True,
                "is_section": False,
            }
        ]

    def test_assignment_of_another_domain_adds_no_global_layers(self) -> None:
        device_config: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "rulebase_links": []}
        add_layers = MagicMock()
        policy = self.global_policy("global-policy", "global-uid")
        assignment = self.assignment("global-policy")
        assignment["dependent-domain"] = {"uid": "domain-b", "name": "domain-b"}

        assigned = cp_policy_layers.get_assigned_global_access_policies(
            [cp_getter.parse_global_assignment(assignment)], [policy], "domain-a"
        )

        assert assigned == []
        assert self.handle_links([], device_config, add_layers) == 0
        add_layers.assert_not_called()

    def test_threat_prevention_only_assignment_adds_no_global_layers(self) -> None:
        global_assignments = [cp_getter.parse_global_assignment(self.assignment(None))]
        device_config: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "rulebase_links": []}

        with patch.object(cp_policy_layers, "add_ordered_layers_to_native_config") as add_layers:
            global_layer_count = cp_policy_layers.handle_global_rulebase_links(
                manager_mock(domain_uid="domain-a"),
                import_state_mock(),
                device_config,
                global_assignments,
                [{"name": "global-policy", "uid": "global-policy-uid", "targets": [], "access-layers": []}],
                "global-uid",
                "sid-global",
                ["local-policy-uid", "local-layer-uid"],
                native_domain(),
                CP_URL,
            )

        assert global_layer_count == 0
        assert device_config["rulebase_links"] == []
        add_layers.assert_not_called()

    def test_global_assignments_are_fetched_page_by_page(self) -> None:
        chunks = [
            {"total": 3, "to": 2, "objects": [self.assignment("policy-1"), self.assignment("policy-2")]},
            {"total": 3, "to": 3, "objects": [self.assignment(None)]},
        ]
        offsets: list[int] = []

        def api_call(_url: str, _command: str, payload: dict[str, Any], _sid: str) -> dict[str, Any]:
            offsets.append(payload["offset"])
            return chunks[len(offsets) - 1]

        with patch.object(cp_getter, "cp_api_call", side_effect=api_call):
            assignments = cp_getter.get_global_assignments(CP_URL, "sid", {"limit": 2})

        assert offsets == [0, 2]
        assert [a["global-access-policy"] for a in assignments] == ["policy-1", "policy-2", None]

    def test_repeated_page_of_global_assignments_stops_paging(self) -> None:
        chunks = [
            {"total": 2, "to": 1, "objects": [self.assignment("policy-1")]},
            {"total": 2, "to": 1, "objects": [self.assignment("policy-1")]},
        ]
        offsets: list[int] = []

        def api_call(_url: str, _command: str, payload: dict[str, Any], _sid: str) -> dict[str, Any]:
            offsets.append(payload["offset"])
            return chunks[len(offsets) - 1]

        with (
            patch.object(cp_getter, "cp_api_call", side_effect=api_call),
            pytest.raises(FwApiError, match="show-global-assignments"),
        ):
            cp_getter.get_global_assignments(CP_URL, "sid", {"limit": 1})

        assert offsets == [0, 1]

    def test_no_global_assignments_are_fetched_with_one_call(self) -> None:
        with patch.object(cp_getter, "cp_api_call", return_value={"total": 0, "objects": []}) as api_call:
            assignments = cp_getter.get_global_assignments(CP_URL, "sid", {"limit": 1})

        assert assignments == []
        api_call.assert_called_once()


class TestPolicyStructurePaging:
    def test_packages_are_fetched_page_by_page(self) -> None:
        def package(name: str) -> dict[str, Any]:
            return {
                "name": name,
                "uid": f"{name}-uid",
                "installation-targets": "all",
                "access-layers": [{"name": f"{name} layer", "uid": f"{name}-layer", "domain": {"uid": "domain"}}],
            }

        chunks = [
            {"total": 2, "to": 1, "packages": [package("first")]},
            {"total": 2, "to": 2, "packages": [package("second")]},
        ]
        offsets: list[int] = []

        def api_call(_url: str, _command: str, payload: dict[str, Any], _sid: str) -> dict[str, Any]:
            offsets.append(payload["offset"])
            return chunks[len(offsets) - 1]

        policy_structure: list[dict[str, Any]] = []
        with patch.object(cp_getter, "cp_api_call", side_effect=api_call):
            cp_getter.get_policy_structure(
                CP_URL, "sid", {"limit": 1}, manager_mock(), policy_structure=policy_structure
            )

        assert offsets == [0, 1]
        assert [p["name"] for p in policy_structure] == ["first", "second"]

    def test_repeated_page_of_packages_stops_paging_before_adding_it_again(self) -> None:
        package: dict[str, Any] = {
            "name": "first",
            "uid": "first-uid",
            "installation-targets": "all",
            "access-layers": [{"name": "first layer", "uid": "first-layer", "domain": {"uid": "domain"}}],
        }
        offsets: list[int] = []

        def api_call(_url: str, _command: str, payload: dict[str, Any], _sid: str) -> dict[str, Any]:
            offsets.append(payload["offset"])
            return {"total": 2, "to": 1, "packages": [package]}

        policy_structure: list[dict[str, Any]] = []
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=api_call),
            pytest.raises(FwApiError, match="show-packages"),
        ):
            cp_getter.get_policy_structure(
                CP_URL, "sid", {"limit": 1}, manager_mock(), policy_structure=policy_structure
            )

        assert offsets == [0, 1]
        assert [p["name"] for p in policy_structure] == ["first"]

    def test_no_packages_are_fetched_with_one_call(self) -> None:
        policy_structure: list[dict[str, Any]] = []
        with patch.object(cp_getter, "cp_api_call", return_value={"total": 0, "packages": []}) as api_call:
            cp_getter.get_policy_structure(
                CP_URL, "sid", {"limit": 1}, manager_mock(), policy_structure=policy_structure
            )

        assert policy_structure == []
        api_call.assert_called_once()


class TestDomainImportedOnItsOwn:
    """A domain imported without its MDS reads its global layers in its own session and keeps them in its config."""

    POLICY: dict[str, Any] = {  # noqa: RUF012
        "name": "Standard",
        "uid": "policy-uid",
        "targets": [{"name": "gw", "uid": "gw-uid"}],
        "access-layers": [
            {"name": "Network", "uid": "global-layer", "domain": "global-uid", "domain-type": "global domain"},
            {"name": "Access", "uid": "access-layer", "domain": "domain-a", "domain-type": "domain"},
            {"name": "AccessPost", "uid": "post-layer", "domain": "domain-a", "domain-type": "domain"},
        ],
    }

    @staticmethod
    def fetch_rulebase(*args: Any, **kwargs: Any) -> list[str]:
        """Simulate cp_getter.get_rulebases: the global layer starts with the placeholder for the domain rules."""
        native_config_domain: dict[str, Any] = args[3]
        policy_rulebases_uid_list: list[str] = args[5]
        rulebase_uid: str = kwargs["rulebase_uid"]
        policy_rulebases_uid_list.append(rulebase_uid)
        if all(rulebase["uid"] != rulebase_uid for rulebase in native_config_domain["rulebases"]):
            rules: list[dict[str, Any]] = [{"type": "access-rule", "uid": f"{rulebase_uid}-rule"}]
            if rulebase_uid == "global-layer":
                rules.insert(0, {"type": "place-holder", "uid": "placeholder-rule"})
            native_config_domain["rulebases"].append({"uid": rulebase_uid, "chunks": [{"rulebase": rules}]})
        return policy_rulebases_uid_list

    def process(
        self, policy: dict[str, Any], fetch_rulebase: Callable[..., list[str]] | None = None
    ) -> tuple[dict[str, Any], MagicMock]:
        gateway: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "importDisabled": False}
        manager = manager_mock(domain_uid="domain-a", devices=[gateway])
        import_state = cast(
            "ImportState",
            SimpleNamespace(fwo_config=SimpleNamespace(api_fetch_size=100), mgm_details=manager, force_import=False),
        )
        domain = native_domain()
        with (
            patch.object(
                cp_getter, "get_rulebases", side_effect=fetch_rulebase or self.fetch_rulebase
            ) as get_rulebases,
            patch.object(fwcommon, "handle_nat_rules"),
        ):
            fwcommon.process_devices(
                manager,
                [policy],
                None,
                None,
                None,
                None,
                CP_URL,
                "sid-domain-a",
                domain,
                domain,
                import_state,
                [{"uid": "gw-uid", "policy": {"access-policy-name": policy["name"]}}],
            )
        return domain, get_rulebases

    @staticmethod
    def links(domain: dict[str, Any]) -> list[tuple[str, str | None, str, bool, bool]]:
        return [
            (link["type"], link["from_rulebase_uid"], link["to_rulebase_uid"], link["is_initial"], link["is_global"])
            for link in domain["gateways"][0]["rulebase_links"]
        ]

    def test_global_layer_comes_first_and_its_placeholder_leads_to_the_domain_layers(self) -> None:
        domain, get_rulebases = self.process(self.POLICY)

        assert self.links(domain) == [
            ("policy", None, "policy-uid", True, False),
            ("ordered", "policy-uid", "global-layer", False, False),
            # the placeholder rule is the rulebase the domain rules are linked from, as in an MDS import
            ("domain", "placeholder-rule", "access-layer", False, False),
            ("ordered", "access-layer", "post-layer", False, False),
        ]
        # read in the session of the domain, as rulebases of the domain itself
        assert {call.args[1] for call in get_rulebases.call_args_list} == {"sid-domain-a"}
        assert all(call.kwargs["is_global"] is False for call in get_rulebases.call_args_list)
        assert [rulebase["uid"] for rulebase in domain["rulebases"]] == [
            "policy-uid",
            "global-layer",
            "access-layer",
            "post-layer",
        ]

    def test_global_layer_without_placeholder_fails_instead_of_dropping_the_domain_layers(self) -> None:
        def fetch_without_placeholder(*args: Any, **kwargs: Any) -> list[str]:
            native_config_domain: dict[str, Any] = args[3]
            policy_rulebases_uid_list: list[str] = args[5]
            rulebase_uid: str = kwargs["rulebase_uid"]
            policy_rulebases_uid_list.append(rulebase_uid)
            native_config_domain["rulebases"].append({"uid": rulebase_uid, "chunks": []})
            return policy_rulebases_uid_list

        with pytest.raises(FwoImporterError, match="no placeholder"):
            self.process(self.POLICY, fetch_without_placeholder)

    def test_failed_answer_for_the_global_layer_fails_the_import(self) -> None:
        # the import ends while fetching the config, so the previous import with the same local rule is kept
        def cp_api_call(_url: str, command: str, payload: dict[str, Any], _sid: str | None) -> dict[str, Any]:
            assert command == "show-access-rulebase"
            if payload["uid"] == "global-layer":
                return {"code": "generic_error", "message": "global layer could not be read"}
            rule = {"type": "access-rule", "uid": f"{payload['uid']}-rule"}
            return {"uid": payload["uid"], "name": payload["uid"], "total": 1, "from": 1, "to": 1, "rulebase": [rule]}

        gateway: dict[str, Any] = {"name": "gw", "uid": "gw-uid", "importDisabled": False}
        manager = manager_mock(domain_uid="domain-a", devices=[gateway])
        import_state = cast(
            "ImportState",
            SimpleNamespace(fwo_config=SimpleNamespace(api_fetch_size=100), mgm_details=manager, force_import=False),
        )
        domain = native_domain()
        with (
            patch.object(cp_getter, "cp_api_call", side_effect=cp_api_call),
            patch.object(cp_getter, "resolve_checkpoint_uids_via_object_dict"),
            patch.object(fwcommon, "handle_nat_rules"),
            pytest.raises(FwApiError, match="global layer could not be read"),
        ):
            fwcommon.process_devices(
                manager,
                [self.POLICY],
                None,
                None,
                None,
                None,
                CP_URL,
                "sid-domain-a",
                domain,
                domain,
                import_state,
                [{"uid": "gw-uid", "policy": {"access-policy-name": self.POLICY["name"]}}],
            )

    def test_policy_without_global_layers_is_linked_as_before(self) -> None:
        policy = {**self.POLICY, "access-layers": self.POLICY["access-layers"][1:]}

        domain, _ = self.process(policy)

        assert self.links(domain) == [
            ("policy", None, "policy-uid", True, False),
            ("ordered", "policy-uid", "access-layer", False, False),
            ("ordered", "access-layer", "post-layer", False, False),
        ]

    def test_global_layers_of_a_policy_not_targeting_the_gateway_are_ignored(self) -> None:
        policy = {**self.POLICY, "targets": [{"name": "other", "uid": "other-gw"}]}

        assert cp_policy_layers.get_global_layer_uids(policy, {"uid": "gw-uid"}) == []
        assert cp_policy_layers.get_global_layer_uids(self.POLICY, {"uid": "gw-uid"}) == ["global-layer"]


class TestPrepareDevice:
    DEVICE: ClassVar[dict[str, Any]] = {"name": "gw", "uid": "gw-uid", "importDisabled": False}
    GATEWAYS: ClassVar[list[dict[str, Any]]] = [{"uid": "gw-uid", "policy": {"access-policy-name": "Standard"}}]
    POLICY: ClassVar[dict[str, Any]] = {
        "name": "Standard",
        "uid": "policy-uid",
        "targets": [{"name": "gw", "uid": "gw-uid"}],
        "access-layers": [{"name": "Network", "uid": "layer-uid", "domain": ""}],
    }

    def prepare(
        self, device: dict[str, Any], policy: dict[str, Any], force_import: bool = False
    ) -> tuple[tuple[dict[str, Any], dict[str, Any], list[str]] | None, dict[str, Any]]:
        domain = native_domain()
        import_state = cast("ImportState", SimpleNamespace(force_import=force_import))
        prepared = fwcommon.prepare_device(device, manager_mock(), [policy], self.GATEWAYS, domain, import_state)
        return prepared, domain

    def test_gateway_with_policy_and_layers_is_prepared(self) -> None:
        prepared, domain = self.prepare(self.DEVICE, self.POLICY)

        assert prepared == (
            {"name": "gw", "uid": "gw-uid", "rulebase_links": []},
            self.POLICY,
            ["policy-uid", "layer-uid"],
        )
        assert domain["gateways"] == []

    @pytest.mark.parametrize(("force_import", "is_prepared"), [(False, False), (True, True)])
    def test_disabled_device_is_only_prepared_when_forced(self, force_import: bool, is_prepared: bool) -> None:
        prepared, domain = self.prepare({**self.DEVICE, "importDisabled": True}, self.POLICY, force_import)

        assert (prepared is not None) == is_prepared
        assert domain["gateways"] == []

    def test_gateway_without_policy_is_listed_without_rules(self) -> None:
        prepared, domain = self.prepare(self.DEVICE, {**self.POLICY, "name": "Other"})

        assert prepared is None
        assert domain["gateways"] == [{"name": "gw", "uid": "gw-uid", "rulebase_links": []}]

    def test_gateway_without_ordered_layers_is_listed_without_rules(self) -> None:
        prepared, domain = self.prepare(self.DEVICE, {**self.POLICY, "targets": [{"name": "other", "uid": "other-gw"}]})

        assert prepared is None
        assert domain["gateways"] == [{"name": "gw", "uid": "gw-uid", "rulebase_links": []}]
