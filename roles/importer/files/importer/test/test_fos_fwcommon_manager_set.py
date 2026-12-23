from fw_modules.fortiosmanagementREST import fwcommon
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fwconfig_normalized import FwConfigNormalized
from pytest_mock import MockerFixture


class TestEnsureManagerSet:
    def test_ensure_manager_set_adds_manager(self, import_state_controller: ImportStateController):
        import_state = import_state_controller
        config_in = FwConfigManagerListController()

        fwcommon.ensure_manager_set(config_in, import_state)

        assert len(config_in.ManagerSet) == 1
        assert config_in.ManagerSet[0].manager_uid == import_state.state.mgm_details.uid

    def test_config_from_api_gets_manager_with_management_details(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        native_config = mocker.Mock()
        native_config.model_dump.return_value = {"native": "config"}
        mocker.patch.object(fwcommon.fos_getter, "get_native_config", return_value=native_config)
        mocker.patch.object(fwcommon, "write_native_config_to_file")
        normalized = FwConfigNormalized()
        mocker.patch.object(fwcommon.fos_normalizer, "normalize_config", return_value=normalized)
        config_in = FwConfigManagerListController.generate_empty_config()

        _, result = fwcommon.FortiosManagementRESTCommon().get_config(config_in, import_state_controller)

        [manager] = result.ManagerSet
        assert manager.manager_uid == "mock-uid"
        assert manager.manager_name == "Mock Management"
        assert manager.domain_name == "mock-domain"
        assert manager.domain_uid == "mock-domain-uid"
        assert manager.configs == [normalized]
