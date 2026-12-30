"""Importer module for the local traffic configuration of F5 BIG-IP load balancers (generic, non-firewall items)."""

from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.f5bigip15ff.f5_getter import F5RestClient, build_base_url, read_native_config
from fw_modules.f5bigip15ff.f5_normalizer import build_config_items
from fwo_log import FWOLogger
from models.fw_common import GenericConfigCommon
from utils.secret_redaction import SecretRegistry, redacted_errors

if TYPE_CHECKING:
    from fw_modules.f5bigip15ff.f5_models import F5NativeConfig
    from model_controllers.import_state_controller import ImportStateController
    from models.generic_config import GenericConfigItem


def fetch_native_config(import_state: ImportStateController) -> F5NativeConfig:
    """Read the configuration of the device, deleting the login token in any case."""
    mgm_details = import_state.state.mgm_details
    secrets = SecretRegistry(mgm_details.secret)
    client = F5RestClient(
        build_base_url(mgm_details.hostname, mgm_details.port), import_state.state.verify_certs, secrets
    )
    with redacted_errors(secrets):
        try:
            client.login(mgm_details.import_user, mgm_details.secret)
            return read_native_config(client)
        finally:
            client.logout()


class F5BigIp15ffCommon(GenericConfigCommon):
    def get_config_items(self, import_state: ImportStateController) -> list[GenericConfigItem]:
        native_config = fetch_native_config(import_state)
        items = build_config_items(native_config)
        FWOLogger.debug(f"f5: read {len(native_config.virtuals)} virtual servers, {len(items)} config items in total")
        return items
