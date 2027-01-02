from __future__ import annotations

import os
import unittest.mock
from pathlib import Path

import pytest


def find_repo_graphql_query_path(start_path: Path) -> Path | None:
    for parent in start_path.resolve().parents:
        query_path = parent / "roles" / "common" / "files" / "fwo-api-calls"
        if query_path.is_dir():
            return query_path
    return None


if repo_graphql_query_path := find_repo_graphql_query_path(Path(__file__)):
    os.environ.setdefault("FWO_GRAPHQL_QUERY_PATH", str(repo_graphql_query_path))

from typing import TYPE_CHECKING

import fwo_api  # must be imported after FWO_GRAPHQL_QUERY_PATH is set above
from fwo_api import FwoApi
from fwo_api_call import FwoApiCall
from model_controllers.fwconfig_import_gateway import FwConfigImportGateway
from model_controllers.fwconfig_import_object import FwConfigImportObject
from model_controllers.fwconfig_import_rule import FwConfigImportRule
from model_controllers.import_state_controller import ImportStateController
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from models.fwconfig_normalized import FwConfigNormalized
from models.fwconfigmanager import FwConfigManager
from models.import_state import ImportState
from services.enums import Lifetime, Services
from services.global_state import GlobalState
from services.group_flats_mapper import GroupFlatsMapper
from services.service_provider import ServiceProvider
from services.uid2id_mapper import Uid2IdMapper
from test.utils.config_builder import FwConfigBuilder

if TYPE_CHECKING:
    from pytest_mock import MockerFixture


@pytest.fixture(autouse=True)
def disable_fwo_api_retries(monkeypatch: pytest.MonkeyPatch) -> None:
    # every test sees exactly one request per api call, as before retries existed; tests of the
    # retries themselves opt back in by setting their own delays
    monkeypatch.setattr(fwo_api, "FWO_API_RETRY_DELAYS_SECONDS", ())


@pytest.fixture
def api_call(mocker: MockerFixture, api_connection: FwoApi) -> FwoApiCall:
    fwo_api_call: FwoApiCall = unittest.mock.create_autospec(FwoApiCall)
    fwo_api_call.call = mocker.MagicMock()
    fwo_api_call.api = api_connection
    return fwo_api_call


@pytest.fixture
def api_connection(mocker: MockerFixture) -> FwoApi:
    fwo_api_connection: FwoApi = unittest.mock.create_autospec(FwoApi)
    fwo_api_connection.call = mocker.MagicMock()
    return fwo_api_connection


@pytest.fixture
def import_state_controller(
    management_controller: ManagementController,
    api_call: FwoApiCall,
    api_connection: FwoApi,
) -> ImportStateController:
    import_state = ImportState()
    import_state.mgm_details = management_controller
    import_state.tracks = {"ordered": 2, "inline": 3, "concatenated": 4, "domain": 5}
    import_state.link_types = {
        "ordered": 2,
        "inline": 3,
        "concatenated": 4,
        "domain": 5,
    }

    import_state.color_map = {
        "black": 1,
        "red": 2,
        "green": 3,
        "blue": 4,
    }

    import_state.actions = {
        "none": 1,
        "accept": 2,
    }

    import_state.tracks = {
        "none": 1,
        "log": 2,
    }

    import_state.network_obj_type_map = {"network": 1, "group": 2, "host": 3, "machine_range": 4}
    import_state.service_obj_type_map = {"simple": 1, "group": 2, "rpc": 3}
    import_state.user_obj_type_map = {"group": 1, "simple": 2}

    import_state_controller: ImportStateController = unittest.mock.create_autospec(ImportStateController)
    import_state_controller.state = import_state
    import_state_controller.api_call = api_call
    import_state_controller.api_connection = api_connection

    return import_state_controller


@pytest.fixture
def group_flats_mapper() -> GroupFlatsMapper:
    return unittest.mock.create_autospec(GroupFlatsMapper)


@pytest.fixture
def global_state(
    import_state_controller: ImportStateController,
) -> GlobalState:
    global_state = GlobalState(import_state_controller)
    global_state.normalized_config = FwConfigNormalized()
    global_state.global_normalized_config = FwConfigNormalized()
    global_state.previous_config = FwConfigNormalized()
    global_state.previous_global_config = FwConfigNormalized()
    return global_state


@pytest.fixture
def fwconfig_import_gateway() -> FwConfigImportGateway:
    return FwConfigImportGateway()


@pytest.fixture
def management_controller() -> ManagementController:
    return ManagementController(
        mgm_id=3,
        uid="mock-uid",
        devices=[],
        device_info=DeviceInfo(name="Mock Management", type_name="MockDevice", type_version="1.0"),
        connection_info=ConnectionInfo(hostname="mock.example.com", port=443),
        importer_hostname="mock-importer",
        credential_info=CredentialInfo(
            secret="mock-secret",  # noqa: S106
            import_user="mock-user",
            additional_credential=None,
        ),
        manager_info=ManagerInfo(is_super_manager=False, sub_manager_ids=[], sub_managers=[]),
        domain_info=DomainInfo(domain_name="mock-domain", domain_uid="mock-domain-uid"),
        import_disabled=False,
    )


@pytest.fixture
def fwconfig_builder() -> FwConfigBuilder:
    return FwConfigBuilder()


@pytest.fixture
def uid2id_mapper(
    service_provider: ServiceProvider,
    global_state: GlobalState,
) -> Uid2IdMapper:
    uid2id_mapper = service_provider.get_uid2id_mapper(import_id=global_state.import_state.state.import_id)
    uid2id_mapper.update_rulebase_mapping = unittest.mock.MagicMock()
    return uid2id_mapper


@pytest.fixture(autouse=True)
def service_provider(request: pytest.FixtureRequest) -> ServiceProvider:
    """
    Reset the service provider for every test and register the shared test doubles.

    The doubles are resolved through the fixtures on first use only. Building them takes several
    create_autospec calls, about 0.1 s per test, and most tests never ask the service provider for
    them. A test that requests global_state or group_flats_mapper itself still gets the very
    instance the service provider hands out, because pytest caches fixture values per test.
    """
    service_provider = ServiceProvider()
    service_provider.reset()

    def resolve_global_state() -> GlobalState:
        global_state: GlobalState = request.getfixturevalue("global_state")
        return global_state

    def resolve_group_flats_mapper() -> GroupFlatsMapper:
        group_flats_mapper: GroupFlatsMapper = request.getfixturevalue("group_flats_mapper")
        return group_flats_mapper

    service_provider.register(Services.GLOBAL_STATE, resolve_global_state, Lifetime.SINGLETON)
    service_provider.register(Services.GROUP_FLATS_MAPPER, resolve_group_flats_mapper, Lifetime.IMPORT)
    service_provider.register(Services.PREV_GROUP_FLATS_MAPPER, resolve_group_flats_mapper, Lifetime.IMPORT)
    service_provider.register(Services.UID2ID_MAPPER, Uid2IdMapper, Lifetime.IMPORT)
    return service_provider


@pytest.fixture
def fwconfig_import_rule_mock() -> FwConfigImportRule:
    fw_config_import_rule: FwConfigImportRule = unittest.mock.create_autospec(FwConfigImportRule)
    return fw_config_import_rule


@pytest.fixture
def fwconfig_import_rule() -> FwConfigImportRule:
    return FwConfigImportRule()


@pytest.fixture
def fwconfig_import_object() -> FwConfigImportObject:
    return FwConfigImportObject()


@pytest.fixture
def fw_config_manager() -> FwConfigManager:
    return FwConfigManager(
        manager_uid="mock-manager-uid",
        manager_name="Mock Manager",
        is_super_manager=False,
        domain_uid="mock-domain-uid",
        domain_name="Mock Domain",
        sub_manager_ids=[],
        configs=[],
    )
