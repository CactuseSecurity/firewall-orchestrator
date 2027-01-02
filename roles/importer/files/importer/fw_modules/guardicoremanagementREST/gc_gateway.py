from __future__ import annotations

from typing import TYPE_CHECKING

from fw_modules.guardicoremanagementREST import gc_const
from model_controllers import policy_gateway

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController


def ensure_policy_gateway(import_state: ImportStateController) -> None:
    """Register a dummy FWO gateway to group policies enforced on Guardicore hosts."""
    policy_gateway.ensure_policy_gateway(import_state, gc_const.GC_GATEWAY_DEVICE_TYPE_NAME, "Guardicore")
