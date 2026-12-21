"""Read the configuration of a PAN-OS firewall or a Panorama via the XML API (login) and the REST API (config)."""

from __future__ import annotations

import re
import xml.etree.ElementTree as ET
from typing import TYPE_CHECKING, Any, TypeVar, cast

import fwo_globals
import requests
from fw_modules.paloaltomanagement2023ff import palo_const
from fw_modules.paloaltomanagement2023ff.palo_mapping import (
    get_device_group_name,
    get_importable_devices,
    get_importable_sub_managers,
    get_vsys_name,
)
from fw_modules.paloaltomanagement2023ff.palo_models import (
    PaloAddress,
    PaloAddressGroup,
    PaloNativeConfig,
    PaloScopeConfig,
    PaloSecurityRule,
    PaloService,
    PaloServiceGroup,
    PaloZone,
)
from fwo_const import FWO_HTTP_TIMEOUT
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from fwo_log import FWOLogger
from pydantic import BaseModel, TypeAdapter, ValidationError
from utils.secret_redaction import SecretRegistry, redacted_errors
from utils.vendor_normalization import check_super_manager, dict_list, format_url_host, require_super_manager_flag

if TYPE_CHECKING:
    from models.management import Management

T = TypeVar("T", bound=BaseModel)

HTTP_OK = 200
MAX_ERROR_TEXT_LENGTH = 500
SW_VERSION_PATTERN = re.compile(r"^(\d+)\.(\d+)")


def build_base_url(hostname: str, port: int | None) -> str:
    port_suffix = f":{port}" if port else ""
    return f"https://{format_url_host(hostname)}{port_suffix}"


def _shorten(text: str) -> str:
    return text[:MAX_ERROR_TEXT_LENGTH]


def _parse_xml_answer(response: requests.Response, context: str) -> ET.Element:
    """Parse the XML answer of the XML API and check its status."""
    if response.status_code != HTTP_OK:
        raise FwApiCallFailedError(f"Palo Alto {context} failed with HTTP status {response.status_code}")
    if len(response.content) > palo_const.PALO_MAX_XML_RESPONSE_BYTES:
        raise FwApiCallFailedError(f"Palo Alto {context} returned an oversized answer")
    try:
        # S314: the stdlib parser resolves no external entities (no XXE), the expat of the supported platforms
        # (2.4.1 and later) limits entity expansion, and the answer is capped at PALO_MAX_XML_RESPONSE_BYTES above
        root = ET.fromstring(response.content)  # noqa: S314
    except ET.ParseError:
        raise FwApiCallFailedError(f"Palo Alto {context} returned no valid XML") from None
    if root.get("status") != palo_const.PALO_XML_STATUS_SUCCESS:
        message = " ".join(text.strip() for text in root.itertext() if text.strip())
        # unshortened: redacted_errors shortens the message after its secrets are redacted
        raise FwApiCallFailedError(f"Palo Alto {context} failed: {message}")
    return root


def generate_api_key(session: requests.Session, base_url: str, user: str, password: str) -> str:
    """
    Generate an API key with the XML API.

    The credentials are sent in the body of a POST request, never in the url, and redirects are not followed.

    Raises:
        FwLoginFailedError: If the key generation fails.

    """
    try:
        response = session.post(
            base_url + palo_const.PALO_XML_API_PATH,
            data={"type": "keygen", "user": user, "password": password},
            timeout=FWO_HTTP_TIMEOUT,
            allow_redirects=False,
        )
        root = _parse_xml_answer(response, "key generation")
    except requests.exceptions.RequestException as request_error:
        raise FwLoginFailedError(f"Palo Alto login to {base_url} failed ({type(request_error).__name__})") from None
    except FwApiCallFailedError as api_error:
        raise FwLoginFailedError(f"Palo Alto login to {base_url} failed: {api_error}") from None
    key = root.findtext("result/key")
    if not key:
        raise FwLoginFailedError(f"Palo Alto login to {base_url} failed: no API key returned")
    return key


def parse_rest_api_version(sw_version: str) -> str:
    """
    Derive the REST API version (e.g. v10.2) from the PAN-OS software version (e.g. 10.2.4-h3).

    Raises:
        FwApiCallFailedError: If the software version is unknown or too old for the REST API.

    """
    match = SW_VERSION_PATTERN.match(sw_version.strip())
    if match is None:
        raise FwApiCallFailedError(f"unknown PAN-OS software version '{_shorten(sw_version)}'")
    major, minor = int(match.group(1)), int(match.group(2))
    if (major, minor) < palo_const.PALO_MIN_REST_API_VERSION:
        min_version = ".".join(str(part) for part in palo_const.PALO_MIN_REST_API_VERSION)
        raise FwApiCallFailedError(f"PAN-OS {sw_version} is not supported, version {min_version} or newer is required")
    return f"v{major}.{minor}"


def get_rest_api_version(session: requests.Session, base_url: str) -> str:
    try:
        response = session.get(
            base_url + palo_const.PALO_XML_API_PATH,
            params={"type": "version"},
            timeout=FWO_HTTP_TIMEOUT,
            allow_redirects=False,
        )
    except requests.exceptions.RequestException as request_error:
        raise FwApiCallFailedError(
            f"Palo Alto version query to {base_url} failed ({type(request_error).__name__})"
        ) from None
    root = _parse_xml_answer(response, "version query")
    return parse_rest_api_version(root.findtext("result/sw-version") or "")


def build_location_params(location: str, scope_name: str) -> dict[str, str]:
    """Return the query parameters that select a location (shared, a virtual system or a device group)."""
    if location == palo_const.PALO_LOCATION_SHARED:
        return {"location": location}
    return {"location": location, location: scope_name}


class PaloRestClient:
    """Reads the entries of REST API resources with an authenticated session."""

    def __init__(self, session: requests.Session, base_url: str, rest_api_version: str) -> None:
        self.session = session
        self.api_url = f"{base_url}{palo_const.PALO_REST_API_PATH}/{rest_api_version}/"

    def get_entries(self, resource: str, params: dict[str, str]) -> list[dict[str, Any]]:
        """
        Read all entries of a resource at a location.

        Raises:
            FwApiCallFailedError: If the call fails or the answer is incomplete.

        """
        url = self.api_url + resource
        try:
            # the API key travels in a header that requests keeps on redirects to other hosts, so never follow one
            response = self.session.get(url, params=params, timeout=FWO_HTTP_TIMEOUT, allow_redirects=False)
        except requests.exceptions.RequestException as request_error:
            raise FwApiCallFailedError(f"Palo Alto API call to {url} failed ({type(request_error).__name__})") from None
        try:
            result_json = response.json()
        except ValueError:
            raise FwApiCallFailedError(
                f"Palo Alto API call to {url} returned no JSON (HTTP status {response.status_code})"
            ) from None
        return _extract_entries(url, params, response.status_code, result_json)


def _extract_entries(url: str, params: dict[str, str], status_code: int, result_json: Any) -> list[dict[str, Any]]:
    if not isinstance(result_json, dict):
        raise FwApiCallFailedError(f"Palo Alto API call to {url} returned an unexpected answer")
    answer = cast("dict[str, Any]", result_json)
    if status_code != HTTP_OK or answer.get("@status") != palo_const.PALO_REST_STATUS_SUCCESS:
        message = str(answer.get("message", ""))  # unshortened, see _parse_xml_answer
        raise FwApiCallFailedError(
            f"Palo Alto API call to {url} ({params}) failed with HTTP status {status_code}, "
            f"code {answer.get('@code')}: {message}"
        )
    results = dict_list(answer.get("result"))
    if not results:
        return []
    entries = dict_list(results[0].get("entry"))
    total_count = str(results[0].get("@total-count", ""))
    if total_count.isdigit() and int(total_count) > len(entries):
        raise FwApiCallFailedError(
            f"Palo Alto API call to {url} ({params}) returned {len(entries)} of {total_count} entries"
        )
    return entries


def parse_entries(model_class: type[T], entries: list[dict[str, Any]], context: str) -> list[T]:
    adapter: TypeAdapter[list[T]] = TypeAdapter(cast("Any", list[model_class]))
    try:
        return adapter.validate_python(entries)
    except ValidationError as validation_error:
        raise FwApiCallFailedError(f"unexpected Palo Alto {context}: {validation_error}") from None


def fetch_scope(
    client: PaloRestClient,
    location: str,
    scope_name: str,
    rulebase_resources: dict[str, str],
    with_zones: bool = False,
) -> PaloScopeConfig:
    """
    Read the objects and rulebases of one location.

    Args:
        client: The REST client.
        location: shared, vsys or device-group.
        scope_name: The name of the virtual system or device group, 'shared' for the shared location.
        rulebase_resources: Rulebase key -> REST resource of the rulebases to read.
        with_zones: Read the zones (only virtual systems of a firewall have zones).

    Returns:
        PaloScopeConfig: The native objects and rulebases of the location.

    """
    params = build_location_params(location, scope_name)
    context = f"{location} {scope_name}"
    scope = PaloScopeConfig(
        location=cast("Any", location),
        name=scope_name,
        addresses=parse_entries(PaloAddress, client.get_entries(palo_const.PALO_ADDRESSES, params), context),
        address_groups=parse_entries(
            PaloAddressGroup, client.get_entries(palo_const.PALO_ADDRESS_GROUPS, params), context
        ),
        services=parse_entries(PaloService, client.get_entries(palo_const.PALO_SERVICES, params), context),
        service_groups=parse_entries(
            PaloServiceGroup, client.get_entries(palo_const.PALO_SERVICE_GROUPS, params), context
        ),
    )
    if with_zones:
        scope.zones = parse_entries(PaloZone, client.get_entries(palo_const.PALO_ZONES, params), context)
    for rulebase_key, resource in rulebase_resources.items():
        scope.rulebases[rulebase_key] = parse_entries(PaloSecurityRule, client.get_entries(resource, params), context)
    FWOLogger.debug(
        f"read {len(scope.addresses)} addresses, {len(scope.services)} services and "
        f"{sum(len(rules) for rules in scope.rulebases.values())} rules of {context}"
    )
    return scope


PANORAMA_RULEBASES: dict[str, str] = {
    palo_const.PALO_RULEBASE_PRE: palo_const.PALO_SECURITY_PRE_RULES,
    palo_const.PALO_RULEBASE_POST: palo_const.PALO_SECURITY_POST_RULES,
}
FIREWALL_RULEBASES: dict[str, str] = {palo_const.PALO_RULEBASE_LOCAL: palo_const.PALO_SECURITY_RULES}


def fetch_panorama_config(client: PaloRestClient, mgm_details: Management, force_import: bool) -> PaloNativeConfig:
    """Read the shared objects and rules of a Panorama and those of the device groups of its sub-managements."""
    native_config = PaloNativeConfig(is_panorama=True)
    native_config.shared = fetch_scope(
        client, palo_const.PALO_LOCATION_SHARED, palo_const.PALO_SHARED_SCOPE_NAME, PANORAMA_RULEBASES
    )
    for sub_manager in get_importable_sub_managers(mgm_details, force_import):
        native_config.scopes.append(
            fetch_scope(
                client, palo_const.PALO_LOCATION_DEVICE_GROUP, get_device_group_name(sub_manager), PANORAMA_RULEBASES
            )
        )
    return native_config


def fetch_firewall_config(client: PaloRestClient, mgm_details: Management, force_import: bool) -> PaloNativeConfig:
    """Read the shared objects of a firewall and the objects, zones and rules of the virtual systems of its devices."""
    native_config = PaloNativeConfig(is_panorama=False)
    native_config.shared = fetch_scope(client, palo_const.PALO_LOCATION_SHARED, palo_const.PALO_SHARED_SCOPE_NAME, {})
    vsys_names = sorted({get_vsys_name(device) for device in get_importable_devices(mgm_details.devices, force_import)})
    for vsys_name in vsys_names:
        native_config.scopes.append(
            fetch_scope(client, palo_const.PALO_LOCATION_VSYS, vsys_name, FIREWALL_RULEBASES, with_zones=True)
        )
    return native_config


def get_native_config(mgm_details: Management, force_import: bool) -> PaloNativeConfig:
    """
    Read the native configuration of a Panorama (super manager) or a firewall.

    Args:
        mgm_details: The management details.
        force_import: Also read disabled sub-managements and devices.

    Returns:
        PaloNativeConfig: The native configuration.

    """
    base_url = build_base_url(mgm_details.hostname, mgm_details.port)
    # before the login, so that a wrong setup costs no API key
    require_super_manager_flag(mgm_details, palo_const.PALO_SUPER_MANAGEMENT_TYPE)
    if mgm_details.is_super_manager:
        check_super_manager(
            mgm_details,
            get_importable_devices(mgm_details.devices, force_import),
            get_importable_sub_managers(mgm_details, force_import),
            palo_const.PALO_SUB_MANAGEMENT_TYPE,
        )
    secrets = SecretRegistry(mgm_details.secret)
    with redacted_errors(secrets), requests.Session() as session:
        # keep a CA bundle path (the host trust store); an unset certificate check (None) means verify
        session.verify = fwo_globals.verify_certs if fwo_globals.verify_certs is not None else True
        api_key = generate_api_key(session, base_url, mgm_details.import_user, mgm_details.secret)
        secrets.add(api_key)
        session.headers.update({palo_const.PALO_API_KEY_HEADER: api_key})
        client = PaloRestClient(session, base_url, get_rest_api_version(session, base_url))
        if mgm_details.is_super_manager:
            return fetch_panorama_config(client, mgm_details, force_import)
        return fetch_firewall_config(client, mgm_details, force_import)
