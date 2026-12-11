from __future__ import annotations

from typing import TYPE_CHECKING, Any

import pytest
from common import get_importer_module_factories, get_module
from fw_modules.illumiomanagementREST import il_getter
from fw_modules.illumiomanagementREST.fwcommon import IllumioManagementRESTCommon
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers import policy_gateway
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from pytest_mock import MockerFixture

NATIVE_CONFIG: dict[str, Any] = {
    "org_id": 7,
    "product_version": {"version": "26.2.20", "build": 3028, "long_display": "26.2.20-3028"},
}


@pytest.fixture
def illumio_import_state(import_state_controller: ImportStateController) -> ImportStateController:
    mgm_details = import_state_controller.state.mgm_details
    mgm_details.hostname = "pce.example.com"
    mgm_details.port = 8443
    mgm_details.import_user = "api_1234"
    mgm_details.secret = "s3cr3t-key"  # noqa: S105
    mgm_details.domain_name = "7"
    return import_state_controller


def test_module_is_registered_for_the_device_type(mocker: MockerFixture) -> None:
    state = mocker.MagicMock()
    state.mgm_details.device_type_name = "Illumio Management"
    state.mgm_details.device_type_version = "REST"

    assert get_importer_module_factories()["illumiomanagementREST"] is IllumioManagementRESTCommon
    assert isinstance(get_module(state), IllumioManagementRESTCommon)
    assert IllumioManagementRESTCommon().supports_rule_hits() is False


def test_get_config_connects_with_api_key_and_org(
    illumio_import_state: ImportStateController, mocker: MockerFixture
) -> None:
    get_native_config = mocker.patch.object(il_getter, "get_native_config", return_value=dict(NATIVE_CONFIG))
    ensure_gateway = mocker.patch("model_controllers.policy_gateway.ensure_policy_gateway")

    result, config = IllumioManagementRESTCommon().get_config(FwConfigManagerListController(), illumio_import_state)

    assert result == 0
    get_native_config.assert_called_once_with(
        "https://pce.example.com:8443/api/v2", il_getter.IllumioApiKey("api_1234", "s3cr3t-key"), 7
    )
    ensure_gateway.assert_called_once_with(illumio_import_state, "Illumio Gateway", "Illumio")
    manager = config.ManagerSet[0]
    assert manager.manager_uid == "mock-uid"
    assert manager.domain_name == "7"
    assert [gateway.Uid for gateway in manager.configs[0].gateways] == ["Mock Management"]
    assert manager.configs[0].rulebases == []
    assert manager.configs[0].network_objects == {}


def test_get_config_uses_native_config_from_file(
    illumio_import_state: ImportStateController, mocker: MockerFixture
) -> None:
    get_native_config = mocker.patch.object(il_getter, "get_native_config")
    mocker.patch("model_controllers.policy_gateway.ensure_policy_gateway")
    config_in = FwConfigManagerListController()
    config_in.native_config = dict(NATIVE_CONFIG)

    _, config = IllumioManagementRESTCommon().get_config(config_in, illumio_import_state)

    get_native_config.assert_not_called()
    assert len(config.ManagerSet) == 1
    assert len(config.ManagerSet[0].configs[0].gateways) == 1


@pytest.mark.parametrize(
    "native_config",
    [{"org_id": 0, "product_version": {"version": "26.2.20"}}, {"org_id": 1}, {"org_id": 1, "product_version": {}}],
)
def test_get_config_rejects_invalid_native_config(
    native_config: dict[str, Any], illumio_import_state: ImportStateController, mocker: MockerFixture
) -> None:
    ensure_gateway = mocker.patch("model_controllers.policy_gateway.ensure_policy_gateway")
    config_in = FwConfigManagerListController()
    config_in.native_config = native_config

    with pytest.raises(FwoNativeConfigParseError, match="Illumio native config"):
        IllumioManagementRESTCommon().get_config(config_in, illumio_import_state)
    ensure_gateway.assert_not_called()


def test_registers_illumio_policy_gateway(illumio_import_state: ImportStateController, mocker: MockerFixture) -> None:
    api_call = mocker.patch.object(
        illumio_import_state.api_call,
        "call",
        side_effect=[
            {"data": {"stm_dev_typ": [{"dev_typ_id": 36}]}},
            {"data": {"insert_device": {"returning": [{"newId": 43}]}}},
        ],
    )

    policy_gateway.ensure_policy_gateway(illumio_import_state, "Illumio Gateway", "Illumio")

    assert api_call.call_args_list[0].kwargs["query_variables"] == {"name": "Illumio Gateway", "version": "REST"}
    assert api_call.call_args_list[1].kwargs["query_variables"]["devTypeId"] == 36
    assert illumio_import_state.state.gateway_map == {3: {"Mock Management": 43}}
