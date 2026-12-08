from __future__ import annotations

from typing import TYPE_CHECKING, Any

import fwo_const
from fwo_api import FwoApi
from fwo_exceptions import FwoImporterError

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from model_controllers.management_controller import ManagementController

POLICY_GATEWAY_TYPE_VERSION: str = "REST"


def get_policy_gateway_uid(mgm_details: ManagementController) -> str:
    """
    Return the uid of the dummy gateway of a management whose policies are enforced on hosts.

    It is the name of the first device of the management, else the management name, else its hostname.

    Raises:
        FwoImporterError: If the management has neither a device name nor a name or hostname.

    """
    if mgm_details.devices and "name" in mgm_details.devices[0]:
        return mgm_details.devices[0]["name"]
    if mgm_details.name:
        return mgm_details.name
    if mgm_details.hostname:
        return mgm_details.hostname
    raise FwoImporterError("Management details must contain a device name or management name/hostname.")


def ensure_policy_gateway(import_state: ImportStateController, gateway_type_name: str, vendor_name: str) -> None:
    """
    Register a dummy FWO gateway that groups the policies of a management enforced on hosts (Guardicore, Illumio).

    Nothing is done if the management already has a gateway. The FWO API lets the importer insert only gateways of the
    host-based gateway types below a management of the matching vendor.

    Args:
        import_state (ImportStateController): The import state of the management.
        gateway_type_name (str): Name of the gateway device type (version REST), e.g. "Illumio Gateway".
        vendor_name (str): Vendor named in error messages.

    Raises:
        FwoImporterError: If the gateway type is unknown or the gateway cannot be created.

    """
    state = import_state.state
    mgm_id = state.mgm_details.current_mgm_id
    if state.gateway_map.get(mgm_id):
        return

    error_prefix = f"Cannot register {vendor_name} policy gateway"
    gateway_uid = get_policy_gateway_uid(state.mgm_details)
    type_result: dict[str, Any] = import_state.api_call.call(
        query=FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "device/getDeviceTypeIdByName.graphql"]),
        query_variables={"name": gateway_type_name, "version": POLICY_GATEWAY_TYPE_VERSION},
    )
    device_types: list[dict[str, Any]] = type_result.get("data", {}).get("stm_dev_typ", [])
    if "errors" in type_result or len(device_types) != 1:
        raise FwoImporterError(f"{error_prefix}: {gateway_type_name} {POLICY_GATEWAY_TYPE_VERSION} type not found")

    result: dict[str, Any] = import_state.api_call.call(
        query=FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "device/newPolicyGateway.graphql"]),
        query_variables={
            "name": gateway_uid,
            "uid": gateway_uid,
            "devTypeId": device_types[0]["dev_typ_id"],
            "managementId": mgm_id,
        },
    )
    if "errors" in result:
        raise FwoImporterError(f"{error_prefix}: device creation failed")
    gateways: list[dict[str, Any]] = result.get("data", {}).get("insert_device", {}).get("returning", [])
    if len(gateways) != 1 or not isinstance(gateways[0].get("newId"), int):
        raise FwoImporterError(f"{error_prefix}: device ID missing")
    state.gateway_map[mgm_id] = {gateway_uid: gateways[0]["newId"]}
