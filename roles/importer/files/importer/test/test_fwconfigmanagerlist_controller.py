from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.management_controller import ManagementController
from models.fwconfig_normalized import FwConfigNormalized
from models.fwconfigmanager import FwConfigManager


def build_manager(uid: str, configs: list[FwConfigNormalized]) -> FwConfigManager:
    return FwConfigManager(
        manager_uid=uid,
        manager_name=uid,
        is_super_manager=False,
        sub_manager_ids=[],
        domain_name="",
        domain_uid="",
        configs=configs,
    )


class TestGenerateEmptyConfig:
    def test_empty_config_has_no_manager(self) -> None:
        config = FwConfigManagerListController.generate_empty_config()

        assert config.ManagerSet == []
        assert config.native_config == {}

    def test_empty_configs_do_not_share_the_manager_set(self) -> None:
        first = FwConfigManagerListController.generate_empty_config()
        second = FwConfigManagerListController.generate_empty_config()

        first.add_manager(build_manager("mgm", []))

        assert second.ManagerSet == []

    def test_empty_config_is_empty(self) -> None:
        config = FwConfigManagerListController.generate_empty_config()

        assert config.normalized_config_is_empty()
        assert config.has_empty_config()

    def test_native_config_without_manager_contains_only_native(self) -> None:
        config = FwConfigManagerListController.generate_empty_config()
        config.native_config = {"native": "config"}

        assert config.contains_only_native()
        assert not config.has_empty_config()

    def test_empty_config_serializes_without_manager(self) -> None:
        config = FwConfigManagerListController.generate_empty_config()

        assert config.model_dump(by_alias=True)["ManagerSet"] == []


class TestEnsureManager:
    def test_adds_manager_from_management_details(self, management_controller: ManagementController) -> None:
        config = FwConfigManagerListController.generate_empty_config()

        manager = config.ensure_manager(management_controller)

        assert config.ManagerSet == [manager]
        assert manager.manager_uid == "mock-uid"
        assert manager.manager_name == "Mock Management"
        assert not manager.is_super_manager
        assert manager.sub_manager_ids == []
        assert manager.domain_name == "mock-domain"
        assert manager.domain_uid == "mock-domain-uid"
        assert manager.configs == []

    def test_keeps_existing_manager(self, management_controller: ManagementController) -> None:
        config = FwConfigManagerListController.generate_empty_config()
        existing = build_manager("file-uid", [FwConfigNormalized()])
        config.add_manager(existing)

        manager = config.ensure_manager(management_controller)

        assert manager is existing
        assert len(config.ManagerSet) == 1

    def test_normalized_manager_makes_config_non_empty(self, management_controller: ManagementController) -> None:
        config = FwConfigManagerListController.generate_empty_config()

        config.ensure_manager(management_controller).configs.append(FwConfigNormalized())

        assert not config.normalized_config_is_empty()
        assert not config.has_empty_config()
