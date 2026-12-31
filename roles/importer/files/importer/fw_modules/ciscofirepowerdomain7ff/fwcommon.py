from fw_modules.ciscofirepowerdomain7ff import cifp_getter, cifp_normalizer
from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcNativeConfig
from fwo_base import write_native_config_to_file
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fw_common import FwCommon
from pydantic import ValidationError


class CiscoFirepowerDomain7ffCommon(FwCommon):
    """Importer of Cisco Secure Firewall Management Centers (single domain or multi-domain with sub-managers)."""

    def get_config(
        self, config_in: FwConfigManagerListController, import_state: ImportStateController
    ) -> tuple[int, FwConfigManagerListController]:
        mgm_details = import_state.state.mgm_details
        force_import = import_state.state.force_import
        if config_in.native_config_is_empty():
            native_config = cifp_getter.get_native_config(mgm_details, force_import)
            config_in.native_config = native_config.model_dump(by_alias=True)
        else:
            try:
                native_config = FmcNativeConfig.model_validate(config_in.native_config)
            except ValidationError as validation_error:
                raise FwoNativeConfigParseError(f"error while parsing FMC native config: {validation_error}") from None

        write_native_config_to_file(import_state.state, config_in.native_config)

        normalized_managers = cifp_normalizer.normalize_config(native_config, mgm_details, force_import)
        config_in.ManagerSet = normalized_managers.ManagerSet
        return 0, config_in
