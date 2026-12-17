"""Mapping of FWO managements and devices to FMC domains and devices."""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fwo_exceptions import FwoImporterError

if TYPE_CHECKING:
    from fw_modules.ciscofirepowerdomain7ff.cifp_models import FmcDevice
    from models.management import Management


@dataclass(frozen=True)
class FmcDomainRef:
    uid: str
    name: str


def get_global_domain(domains: list[FmcDomainRef]) -> FmcDomainRef:
    for domain in domains:
        if domain.name == cifp_const.FMC_GLOBAL_DOMAIN_NAME:
            return domain
    raise FwoImporterError("the FMC reports no Global domain")


def find_domain(domains: list[FmcDomainRef], management: Management) -> FmcDomainRef:
    """
    Find the FMC domain of a management by its domain uid, else by its domain (config path).

    The domain name may be given in full ('Global/Branch') or as its last part ('Branch'), which must then be unique.
    Without both the management imports the Global domain.

    Raises:
        FwoImporterError: If no or more than one domain matches.

    """
    if management.domain_uid:
        for domain in domains:
            if domain.uid == management.domain_uid:
                return domain
        raise FwoImporterError(f"FMC domain with uid '{management.domain_uid}' not found")
    if not management.domain_name:
        return get_global_domain(domains)
    exact_matches = [domain for domain in domains if domain.name == management.domain_name]
    if exact_matches:
        return exact_matches[0]
    suffix = cifp_const.FMC_DOMAIN_NAME_SEPARATOR + management.domain_name
    suffix_matches = [domain for domain in domains if domain.name.endswith(suffix)]
    if len(suffix_matches) == 1:
        return suffix_matches[0]
    if suffix_matches:
        raise FwoImporterError(
            f"FMC domain '{management.domain_name}' is ambiguous: "
            + ", ".join(domain.name for domain in suffix_matches)
        )
    raise FwoImporterError(f"FMC domain '{management.domain_name}' not found")


def find_sub_manager_domains(
    domains: list[FmcDomainRef], sub_managers: list[Management]
) -> list[tuple[Management, FmcDomainRef]]:
    """
    Find the FMC domain of each sub-manager of a multi-domain FMC.

    Raises:
        FwoImporterError: If a sub-manager maps to the Global domain (the super manager's) or to the domain of
            another sub-manager.

    """
    global_domain = get_global_domain(domains)
    sub_manager_of_domain: dict[str, str] = {}
    sub_manager_domains: list[tuple[Management, FmcDomainRef]] = []
    for sub_manager in sub_managers:
        domain = find_domain(domains, sub_manager)
        if domain.uid == global_domain.uid:
            raise FwoImporterError(
                f"sub-management '{sub_manager.name}' maps to the Global domain of the super management; "
                "set the name or uid of its FMC domain"
            )
        if domain.uid in sub_manager_of_domain:
            raise FwoImporterError(
                f"sub-managements '{sub_manager_of_domain[domain.uid]}' and '{sub_manager.name}' both map to "
                f"FMC domain '{domain.name}'"
            )
        sub_manager_of_domain[domain.uid] = sub_manager.name
        sub_manager_domains.append((sub_manager, domain))
    return sub_manager_domains


def get_importable_devices(devices: list[dict[str, Any]], force_import: bool) -> list[dict[str, Any]]:
    """Return the devices whose import is enabled, all devices on a forced import."""
    return [device for device in devices if force_import or not device.get("importDisabled")]


def get_importable_sub_managers(mgm_details: Management, force_import: bool) -> list[Management]:
    """Return the sub-managements (domains) whose import is enabled, all of them on a forced import."""
    return [sub for sub in mgm_details.sub_managers if force_import or not sub.import_disabled]


def match_fmc_device(device: dict[str, Any], fmc_devices: list[FmcDevice]) -> FmcDevice:
    """
    Find the FMC device of an FWO device: by uid (the FMC device id), else by name.

    Raises:
        FwoImporterError: If the device does not exist in the FMC domain.

    """
    for fmc_device in fmc_devices:
        if device.get("uid") and device.get("uid") == fmc_device.id:
            return fmc_device
    for fmc_device in fmc_devices:
        if device.get("name") == fmc_device.name:
            return fmc_device
    raise FwoImporterError(f"device '{device.get('name')}' not found in the FMC domain")
