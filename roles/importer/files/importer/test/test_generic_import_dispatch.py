# pyright: reportPrivateUsage=false
from __future__ import annotations

from socket import gethostname
from typing import TYPE_CHECKING, cast
from unittest.mock import MagicMock

import common
import pytest
from fw_modules.checkpointR8x.fwcommon import CheckpointR8xCommon
from fw_modules.f5bigip15ff.fwcommon import F5BigIp15ffCommon
from fw_modules.skyhighwebgateway12ff.fwcommon import SkyhighWebGateway12ffCommon
from fwo_const import MAX_FIREWALL_DEV_TYP_ID
from fwo_exceptions import FwoImporterError
from model_controllers.management_controller import ManagementController

if TYPE_CHECKING:
    from pathlib import Path

    from model_controllers.import_state_controller import ImportStateController
    from pytest_mock import MockerFixture

MGM_ID = 3
IMPORT_ID = 77
SKYHIGH_DEV_TYP_ID = 1001
F5_DEV_TYP_ID = 1002
CHECKPOINT_DEV_TYP_ID = 9


def _set_device_type(import_state_controller: ImportStateController, dev_typ_id: int, name: str, version: str) -> None:
    import_state_controller.state.mgm_details.device_type_id = dev_typ_id
    import_state_controller.state.mgm_details.device_type_name = name
    import_state_controller.state.mgm_details.device_type_version = version


class TestModuleSelection:
    def test_skyhigh_package_name(self, import_state_controller: ImportStateController) -> None:
        _set_device_type(import_state_controller, SKYHIGH_DEV_TYP_ID, "Skyhigh Web Gateway", "12ff")

        assert common.get_module_package_name(import_state_controller.state) == "skyhighwebgateway12ff"
        assert common.is_generic_device_type(import_state_controller.state)
        assert common.has_importer_module(import_state_controller.state)
        assert isinstance(common.get_generic_module(import_state_controller.state), SkyhighWebGateway12ffCommon)
        assert isinstance(common.get_module(import_state_controller.state), SkyhighWebGateway12ffCommon)

    def test_f5_package_name(self, import_state_controller: ImportStateController) -> None:
        _set_device_type(import_state_controller, F5_DEV_TYP_ID, "F5 BIG-IP", "15ff")

        assert common.get_module_package_name(import_state_controller.state) == "f5bigip15ff"
        assert isinstance(common.get_generic_module(import_state_controller.state), F5BigIp15ffCommon)

    def test_firewall_types_have_no_generic_module(self, import_state_controller: ImportStateController) -> None:
        _set_device_type(import_state_controller, CHECKPOINT_DEV_TYP_ID, "Check Point", "R8x")

        assert not common.is_generic_device_type(import_state_controller.state)
        assert common.get_generic_module(import_state_controller.state) is None
        assert isinstance(common.get_module(import_state_controller.state), CheckpointR8xCommon)

    @pytest.mark.parametrize(
        ("dev_typ_id", "expected_generic"),
        [(MAX_FIREWALL_DEV_TYP_ID, False), (MAX_FIREWALL_DEV_TYP_ID + 1, True), (0, False)],
    )
    def test_generic_device_types_start_above_1000(
        self, import_state_controller: ImportStateController, dev_typ_id: int, expected_generic: bool
    ) -> None:
        _set_device_type(import_state_controller, dev_typ_id, "any", "1")

        assert common.is_generic_device_type(import_state_controller.state) is expected_generic

    def test_generic_module_with_firewall_id_is_not_offered(
        self, import_state_controller: ImportStateController
    ) -> None:
        # a generic importer module is only used for a device type id above 1000
        _set_device_type(import_state_controller, 35, "Skyhigh Web Gateway", "12ff")

        assert not common.has_importer_module(import_state_controller.state)
        assert common.get_generic_module(import_state_controller.state) is None
        with pytest.raises(FwoImporterError, match="no firewall importer module"):
            common.get_module(import_state_controller.state)

    def test_firewall_module_with_generic_id_is_not_offered(
        self, import_state_controller: ImportStateController
    ) -> None:
        _set_device_type(import_state_controller, SKYHIGH_DEV_TYP_ID + 1, "Check Point", "R8x")

        assert not common.has_importer_module(import_state_controller.state)
        with pytest.raises(FwoImporterError, match="no generic importer module"):
            common.get_generic_module(import_state_controller.state)
        with pytest.raises(FwoImporterError, match="no generic importer module"):
            common.get_module(import_state_controller.state)

    def test_firewall_factories_hold_no_generic_module(self) -> None:
        generic_packages = set(common.get_generic_importer_module_factories())

        assert generic_packages
        assert generic_packages.isdisjoint(common.get_importer_module_factories())


def test_from_json_reads_device_type_id() -> None:
    management = ManagementController.from_json(
        {
            "id": MGM_ID,
            "uid": "proxy",
            "name": "proxy",
            "deviceType": {"id": SKYHIGH_DEV_TYP_ID, "name": "Skyhigh Web Gateway", "version": "12ff"},
            "hostname": "proxy.example.invalid",
            "port": 4712,
            "import_credential": {"user": "importer", "secret": "secret"},
            "isSuperManager": False,
            "subManagers": [],
            "devices": [],
            "importDisabled": False,
        }
    )

    assert management.device_type_id == SKYHIGH_DEV_TYP_ID


class TestGenericImportBranch:
    @pytest.fixture
    def mocks(
        self, mocker: MockerFixture, import_state_controller: ImportStateController, tmp_path: Path
    ) -> dict[str, MagicMock]:
        state = import_state_controller.state
        state.mgm_details.importer_hostname = gethostname()
        state.force_import = False
        cast("MagicMock", import_state_controller.api_call.set_import_lock).return_value = IMPORT_ID
        mocker.patch("common.IMPORT_TMP_PATH", str(tmp_path / "import"))
        mocker.patch("common.ManagementController.build_gateway_list", return_value=[])
        return {
            "generic_import": mocker.patch("common.import_generic_config"),
            "get_config": mocker.patch("common.get_config_top_level"),
            "config_importer": mocker.patch("common.FwConfigImport").return_value,
        }

    @pytest.mark.parametrize("clear_management_data", [False, True])
    def test_generic_device_skips_firewall_import(
        self,
        mocks: dict[str, MagicMock],
        import_state_controller: ImportStateController,
        clear_management_data: bool,
    ) -> None:
        _set_device_type(import_state_controller, SKYHIGH_DEV_TYP_ID, "Skyhigh Web Gateway", "12ff")

        common._import_management(
            MGM_ID, file=None, limit=100, clear_management_data=clear_management_data, suppress_consistency_check=False
        )

        assert import_state_controller.state.import_id == IMPORT_ID
        call = mocks["generic_import"].call_args
        assert call.args[0] is import_state_controller
        assert isinstance(call.args[1], SkyhighWebGateway12ffCommon)
        assert call.args[2] is clear_management_data
        mocks["get_config"].assert_not_called()
        mocks["config_importer"].import_management_set.assert_not_called()
        mocks["config_importer"].clear_management.assert_not_called()

    def test_firewall_device_does_not_use_generic_import(
        self, mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        _set_device_type(import_state_controller, CHECKPOINT_DEV_TYP_ID, "Check Point", "R8x")
        mocks["get_config"].return_value = (False, MagicMock())

        common._import_management(
            MGM_ID, file=None, limit=100, clear_management_data=False, suppress_consistency_check=False
        )

        mocks["generic_import"].assert_not_called()
        mocks["get_config"].assert_called_once()
