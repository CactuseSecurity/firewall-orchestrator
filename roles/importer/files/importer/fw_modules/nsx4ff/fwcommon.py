from fw_modules.nsx4ff import nsx_getter, nsx_normalizer
from fw_modules.nsx4ff.nsx_models import NsxNativeConfig
from fwo_base import write_native_config_to_file
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fw_common import FwCommon
from models.fwconfigmanager import FwConfigManager
from pydantic import ValidationError
from utils.vendor_normalization import require_unique_gateway_uids


class Nsx4ffCommon(FwCommon):
    """Importer of the distributed firewall of an NSX manager (policy API, NSX-T 3 and NSX 4)."""

    def get_config(
        self, config_in: FwConfigManagerListController, import_state: ImportStateController
    ) -> tuple[int, FwConfigManagerListController]:
        mgm_details = import_state.state.mgm_details
        if config_in.native_config_is_empty():
            native_config = nsx_getter.get_native_config(mgm_details)
            config_in.native_config = native_config.model_dump()
        else:
            try:
                native_config = NsxNativeConfig.model_validate(config_in.native_config)
            except ValidationError as validation_error:
                raise FwoNativeConfigParseError(f"error while parsing NSX native config: {validation_error}") from None

        write_native_config_to_file(import_state.state, config_in.native_config)

        devices = [
            device
            for device in mgm_details.devices
            if import_state.state.force_import or not device.get("importDisabled")
        ]
        require_unique_gateway_uids(mgm_details)
        normalized_config = nsx_normalizer.normalize_config(native_config, devices, mgm_details.uid)
        config_in.ManagerSet = [
            FwConfigManager(
                manager_uid=mgm_details.uid,
                manager_name=mgm_details.name,
                is_super_manager=False,
                domain_name=mgm_details.domain_name,
                domain_uid=mgm_details.domain_uid,
                sub_manager_ids=[],
                configs=[normalized_config],
            )
        ]
        return 0, config_in
