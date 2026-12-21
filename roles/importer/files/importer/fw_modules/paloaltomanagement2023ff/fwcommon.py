from fw_modules.paloaltomanagement2023ff import palo_getter, palo_normalizer
from fw_modules.paloaltomanagement2023ff.palo_models import PaloNativeConfig
from fwo_base import write_native_config_to_file
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fw_common import FwCommon
from pydantic import ValidationError


class PaloAltoManagement2023ffCommon(FwCommon):
    """Importer of PAN-OS firewalls (virtual systems as gateways) and Panoramas (device groups as sub-managers)."""

    def get_config(
        self, config_in: FwConfigManagerListController, import_state: ImportStateController
    ) -> tuple[int, FwConfigManagerListController]:
        mgm_details = import_state.state.mgm_details
        force_import = import_state.state.force_import
        if config_in.native_config_is_empty():
            native_config = palo_getter.get_native_config(mgm_details, force_import)
            config_in.native_config = native_config.model_dump(by_alias=True)
        else:
            try:
                native_config = PaloNativeConfig.model_validate(config_in.native_config)
            except ValidationError as validation_error:
                raise FwoNativeConfigParseError(
                    f"error while parsing Palo Alto native config: {validation_error}"
                ) from None

        write_native_config_to_file(import_state.state, config_in.native_config)

        normalized_managers = palo_normalizer.normalize_config(native_config, mgm_details, force_import)
        config_in.ManagerSet = normalized_managers.ManagerSet
        return 0, config_in
