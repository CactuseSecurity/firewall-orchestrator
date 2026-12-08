from fw_modules.illumiomanagementREST import il_const, il_getter, il_normalizer
from fw_modules.illumiomanagementREST.il_models import IllumioConfig
from fwo_base import ensure_device_name, write_native_config_to_file
from fwo_exceptions import FwoNativeConfigParseError
from model_controllers import policy_gateway
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from models.fw_common import FwCommon
from models.fwconfigmanager import FwConfigManager
from pydantic import ValidationError


class IllumioManagementRESTCommon(FwCommon):
    """Importer module of an org of an Illumio Core PCE, read through the REST API v2 with an API key."""

    def get_config(
        self, config_in: FwConfigManagerListController, import_state: ImportStateController
    ) -> tuple[int, FwConfigManagerListController]:
        mgm_details = import_state.state.mgm_details
        ensure_manager_set(config_in, import_state)
        ensure_device_name(import_state)
        if config_in.native_config_is_empty():
            base_url = il_getter.build_api_base_url(mgm_details.hostname, mgm_details.port)
            api_key = il_getter.IllumioApiKey(key_id=mgm_details.import_user, secret=mgm_details.secret)
            org_id = il_getter.get_org_id(mgm_details.domain_name)
            config_in.native_config = il_getter.get_native_config(base_url, api_key, org_id)

        try:
            native_config = IllumioConfig.model_validate(config_in.native_config)
        except ValidationError as ve:
            raise FwoNativeConfigParseError(f"Error while parsing Illumio native config: {ve!s}")

        policy_gateway.ensure_policy_gateway(
            import_state, il_const.IL_GATEWAY_DEVICE_TYPE_NAME, il_const.IL_VENDOR_NAME
        )
        write_native_config_to_file(import_state.state, config_in.native_config)

        config_in.ManagerSet[0].configs = [il_normalizer.normalize_config(native_config, mgm_details)]
        config_in.ManagerSet[0].manager_uid = mgm_details.uid

        return 0, config_in


def ensure_manager_set(config_in: FwConfigManagerListController, import_state: ImportStateController) -> None:
    """Add the manager of the PCE org to the config if it has none yet."""
    if len(config_in.ManagerSet) > 0:
        return
    mgm_details = import_state.state.mgm_details
    config_in.add_manager(
        manager=FwConfigManager(
            manager_uid=mgm_details.uid,
            manager_name=mgm_details.name,
            is_super_manager=mgm_details.is_super_manager,
            sub_manager_ids=mgm_details.sub_manager_ids,
            domain_name=mgm_details.domain_name,
            domain_uid=mgm_details.domain_uid,
            configs=[],
        )
    )
