from __future__ import annotations

from typing import TYPE_CHECKING

import pytest
from fwo_exceptions import FwoImporterError
from model_controllers.policy_gateway import get_policy_gateway_uid

if TYPE_CHECKING:
    from model_controllers.management_controller import ManagementController


def test_uid_is_the_first_device_name(management_controller: ManagementController) -> None:
    management_controller.devices = [{"name": "policy-gateway"}]

    assert get_policy_gateway_uid(management_controller) == "policy-gateway"


def test_uid_falls_back_to_management_name(management_controller: ManagementController) -> None:
    assert get_policy_gateway_uid(management_controller) == "Mock Management"


def test_uid_falls_back_to_hostname(management_controller: ManagementController) -> None:
    management_controller.name = ""

    assert get_policy_gateway_uid(management_controller) == "mock.example.com"


def test_uid_needs_a_name(management_controller: ManagementController) -> None:
    management_controller.name = ""
    management_controller.hostname = ""

    with pytest.raises(FwoImporterError, match="device name or management name/hostname"):
        get_policy_gateway_uid(management_controller)
