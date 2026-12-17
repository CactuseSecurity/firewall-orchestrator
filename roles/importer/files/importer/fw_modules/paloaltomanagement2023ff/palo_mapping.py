"""Mapping of FWO managements and devices to PAN-OS device groups and virtual systems."""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from fw_modules.paloaltomanagement2023ff.palo_const import PALO_DEFAULT_VSYS
from fwo_exceptions import FwoImporterError

if TYPE_CHECKING:
    from models.management import Management


def get_device_group_name(sub_manager: Management) -> str:
    """The device group of a Panorama sub-management is its domain (config path), its name if no domain is set."""
    device_group = sub_manager.domain_name or sub_manager.name
    if not device_group:
        raise FwoImporterError(f"Panorama sub-management {sub_manager.mgm_id} has neither a domain nor a name.")
    return device_group


def get_vsys_name(device: dict[str, Any]) -> str:
    """The virtual system of a firewall device is its local rulebase name, vsys1 if none is set."""
    return device.get("local_rulebase_name") or PALO_DEFAULT_VSYS


def get_gateway_uid(device: dict[str, Any]) -> str:
    """The gateway uid is the device uid, which the import maps to the FWO device, its name if no uid is set."""
    gateway_uid = device.get("uid") or device.get("name")
    if not gateway_uid:
        raise FwoImporterError(f"device {device.get('id')} has neither a uid nor a name.")
    return str(gateway_uid)


def get_importable_devices(devices: list[dict[str, Any]], force_import: bool) -> list[dict[str, Any]]:
    """Return the devices whose import is enabled, all devices on a forced import."""
    return [device for device in devices if force_import or not device.get("importDisabled")]


def get_importable_sub_managers(mgm_details: Management, force_import: bool) -> list[Management]:
    """Return the sub-managements (device groups) whose import is enabled, all of them on a forced import."""
    return [sub for sub in mgm_details.sub_managers if force_import or not sub.import_disabled]
