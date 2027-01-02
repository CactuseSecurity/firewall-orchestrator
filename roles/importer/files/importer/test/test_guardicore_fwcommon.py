from fw_modules.guardicoremanagementREST import fwcommon
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fwconfig_normalized import FwConfigNormalized
from pytest_mock import MockerFixture


class TestGetConfig:
    def test_config_from_api_gets_manager_with_management_details(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mocker.patch.object(fwcommon.gc_getter, "get_native_config", return_value={"native": "config"})
        mocker.patch.object(fwcommon.GuardicoreConfig, "model_validate")
        mocker.patch.object(fwcommon, "ensure_policy_gateway")
        mocker.patch.object(fwcommon, "write_native_config_to_file")
        mocker.patch.object(fwcommon, "get_common_service_ruleset_format", return_value="format")
        normalized = FwConfigNormalized()
        mocker.patch.object(fwcommon.gc_normalizer, "normalize_config", return_value=normalized)
        config_in = FwConfigManagerListController.generate_empty_config()

        _, result = fwcommon.GuardicoreManagementRESTCommon().get_config(config_in, import_state_controller)

        [manager] = result.ManagerSet
        assert manager.manager_uid == "mock-uid"
        assert manager.manager_name == "Mock Management"
        assert manager.domain_name == "mock-domain"
        assert manager.domain_uid == "mock-domain-uid"
        assert manager.configs == [normalized]
