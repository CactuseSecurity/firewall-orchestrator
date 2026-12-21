"""Entry point tests of the Palo Alto, NSX and Cisco FMC importer modules."""

import json
from pathlib import Path
from typing import Any

import pytest
from fw_modules.ciscofirepowerdomain7ff import fwcommon as cifp_fwcommon
from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcNativeConfig
from fw_modules.ciscofirepowerdomain7ff.fwcommon import CiscoFirepowerDomain7ffCommon
from fw_modules.nsx4ff import fwcommon as nsx_fwcommon
from fw_modules.nsx4ff.fwcommon import Nsx4ffCommon
from fw_modules.nsx4ff.nsx_models import NsxNativeConfig
from fw_modules.paloaltomanagement2023ff import fwcommon as palo_fwcommon
from fw_modules.paloaltomanagement2023ff.fwcommon import PaloAltoManagement2023ffCommon
from fw_modules.paloaltomanagement2023ff.palo_models import PaloNativeConfig
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fw_common import FwCommon
from pydantic import BaseModel
from pytest_mock import MockerFixture

DATA_DIR = Path(__file__).parent / "data"
PALO_FILE = DATA_DIR / "paloalto_firewall_native_config.json"
NSX_FILE = DATA_DIR / "nsx_native_config.json"
FMC_FILE = DATA_DIR / "fmc_multi_domain_native_config.json"


def load(file: Path) -> dict[str, Any]:
    return json.loads(file.read_text())


def make_fmc_single_domain_config() -> dict[str, Any]:
    native_config = load(FMC_FILE)
    native_config["isMultiDomain"] = False
    native_config["domains"] = native_config["domains"][1:]
    return native_config


@pytest.fixture
def import_state(import_state_controller: ImportStateController) -> ImportStateController:
    mgm_details = import_state_controller.state.mgm_details
    mgm_details.devices = [
        {"name": "fw1", "uid": "dev-uuid-1", "local_rulebase_name": "vsys1", "importDisabled": False},
        {"name": "fw2", "uid": "fw2", "local_rulebase_name": "vsys1", "importDisabled": True},
    ]
    mgm_details.domain_uid = "branch-uuid"
    import_state_controller.state.force_import = False
    return import_state_controller


MODULES: list[tuple[type[FwCommon], Any, str, type[BaseModel], dict[str, Any]]] = [
    (PaloAltoManagement2023ffCommon, palo_fwcommon.palo_getter, "Palo Alto", PaloNativeConfig, load(PALO_FILE)),
    (Nsx4ffCommon, nsx_fwcommon.nsx_getter, "NSX", NsxNativeConfig, load(NSX_FILE)),
    (CiscoFirepowerDomain7ffCommon, cifp_fwcommon.cifp_getter, "FMC", FmcNativeConfig, make_fmc_single_domain_config()),
]


@pytest.mark.parametrize(("module_class", "getter", "vendor", "model_class", "native_config"), MODULES)
def test_native_config_from_file_is_normalized(
    import_state: ImportStateController,
    module_class: type[FwCommon],
    getter: Any,
    vendor: str,
    model_class: type[BaseModel],
    native_config: dict[str, Any],
) -> None:
    del getter, vendor, model_class
    config = FwConfigManagerListController.generate_empty_config()
    config.native_config = native_config

    status, result = module_class().get_config(config, import_state)

    assert status == 0
    assert result is config
    [manager] = result.ManagerSet
    assert manager.manager_uid == import_state.state.mgm_details.uid
    assert not manager.is_super_manager
    normalized = manager.configs[0]
    assert normalized.rulebases
    # the disabled device fw2 is not imported
    assert [gateway.Name for gateway in normalized.gateways] == ["fw1"]


@pytest.mark.parametrize(("module_class", "getter", "vendor", "model_class", "native_config"), MODULES)
def test_invalid_native_config_fails(
    import_state: ImportStateController,
    module_class: type[FwCommon],
    getter: Any,
    vendor: str,
    model_class: type[BaseModel],
    native_config: dict[str, Any],
) -> None:
    del getter, model_class, native_config
    config = FwConfigManagerListController.generate_empty_config()
    config.native_config = {"domains": "invalid", "scopes": "invalid", "groups": "invalid", "isMultiDomain": "x"}

    with pytest.raises(FwoNativeConfigParseError, match=vendor):
        module_class().get_config(config, import_state)


@pytest.mark.parametrize(("module_class", "getter", "vendor", "model_class", "native_config"), MODULES)
def test_empty_config_is_fetched_from_api(
    mocker: MockerFixture,
    import_state: ImportStateController,
    module_class: type[FwCommon],
    getter: Any,
    vendor: str,
    model_class: type[BaseModel],
    native_config: dict[str, Any],
) -> None:
    del vendor
    fetched = model_class.model_validate(native_config)
    get_native_config = mocker.patch.object(getter, "get_native_config", return_value=fetched)
    config = FwConfigManagerListController.generate_empty_config()

    _, result = module_class().get_config(config, import_state)

    get_native_config.assert_called_once()
    assert result.native_config
    assert model_class.model_validate(result.native_config) == fetched
    assert result.ManagerSet[0].configs[0].rulebases
