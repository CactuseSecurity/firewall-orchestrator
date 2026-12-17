"""Read the distributed firewall configuration of an NSX manager via the policy API."""

from __future__ import annotations

from typing import TYPE_CHECKING, Any, TypeVar, cast
from urllib.parse import quote

import fwo_globals
import requests
from fw_modules.nsx4ff import nsx_const
from fw_modules.nsx4ff.nsx_models import NsxGroup, NsxNativeConfig, NsxRule, NsxSecurityPolicy, NsxService
from fwo_const import FWO_HTTP_TIMEOUT
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from fwo_log import FWOLogger
from pydantic import BaseModel, TypeAdapter, ValidationError
from utils.vendor_normalization import dict_list, format_url_host

if TYPE_CHECKING:
    from models.management import Management

T = TypeVar("T", bound=BaseModel)

HTTP_OK = 200
HTTP_UNAUTHORIZED = 401
HTTP_FORBIDDEN = 403
MAX_ERROR_TEXT_LENGTH = 500


def build_api_url(hostname: str, port: int | None) -> str:
    port_suffix = f":{port}" if port else ""
    return f"https://{format_url_host(hostname)}{port_suffix}{nsx_const.NSX_POLICY_API_PATH}"


def get_domain(mgm_details: Management) -> str:
    """The domain of the distributed firewall policies is the domain (config path) of the management, 'default' if unset."""
    return mgm_details.domain_name or nsx_const.NSX_DEFAULT_DOMAIN


def get_page(session: requests.Session, url: str, params: dict[str, Any]) -> dict[str, Any]:
    """
    Read one page of a list call.

    Raises:
        FwLoginFailedError: If the credentials are rejected.
        FwApiCallFailedError: If the call fails.

    """
    try:
        # redirects are not followed, so that the credentials are only sent to the configured manager
        response = session.get(url, params=params, timeout=FWO_HTTP_TIMEOUT, allow_redirects=False)
    except requests.exceptions.RequestException as request_error:
        raise FwApiCallFailedError(f"NSX API call to {url} failed ({type(request_error).__name__})") from None
    if response.status_code in (HTTP_UNAUTHORIZED, HTTP_FORBIDDEN):
        raise FwLoginFailedError(f"NSX API call to {url} was rejected with HTTP status {response.status_code}")
    if response.status_code != HTTP_OK:
        raise FwApiCallFailedError(
            f"NSX API call to {url} failed with HTTP status {response.status_code}: "
            f"{response.text[:MAX_ERROR_TEXT_LENGTH]}"
        )
    try:
        result = response.json()
    except ValueError:
        raise FwApiCallFailedError(f"NSX API call to {url} returned no JSON") from None
    if not isinstance(result, dict) or not isinstance(cast("dict[str, Any]", result).get("results", []), list):
        raise FwApiCallFailedError(f"NSX API call to {url} returned no result list")
    return cast("dict[str, Any]", result)


def get_all_results(session: requests.Session, url: str) -> list[dict[str, Any]]:
    """
    Read all results of a list call, following the cursor.

    Raises:
        FwApiCallFailedError: If a call fails, the cursor repeats or paging does not end.

    """
    results: list[dict[str, Any]] = []
    params: dict[str, Any] = {"page_size": nsx_const.NSX_PAGE_SIZE}
    seen_cursors: set[str] = set()
    for _ in range(nsx_const.NSX_MAX_PAGES):
        page = get_page(session, url, params)
        results.extend(dict_list(page.get("results")))
        cursor = page.get("cursor")
        if not cursor:
            return results
        if cursor in seen_cursors:
            raise FwApiCallFailedError(f"NSX API call to {url} returned a cursor read before")
        seen_cursors.add(cursor)
        params = {"page_size": nsx_const.NSX_PAGE_SIZE, "cursor": cursor}
    raise FwApiCallFailedError(f"NSX API call to {url} exceeded {nsx_const.NSX_MAX_PAGES} pages")


def parse_results(model_class: type[T], results: list[dict[str, Any]], context: str) -> list[T]:
    adapter: TypeAdapter[list[T]] = TypeAdapter(cast("Any", list[model_class]))
    try:
        return adapter.validate_python(results)
    except ValidationError as validation_error:
        raise FwApiCallFailedError(f"unexpected NSX {context}: {validation_error}") from None


def fetch_native_config(session: requests.Session, api_url: str, domain: str) -> NsxNativeConfig:
    domain_url = f"{api_url}/infra/domains/{quote(domain, safe='')}"
    native_config = NsxNativeConfig(
        domain=domain,
        groups=parse_results(NsxGroup, get_all_results(session, f"{domain_url}/groups"), "groups"),
        services=parse_results(NsxService, get_all_results(session, f"{api_url}/infra/services"), "services"),
        security_policies=parse_results(
            NsxSecurityPolicy, get_all_results(session, f"{domain_url}/security-policies"), "security policies"
        ),
    )
    for policy in native_config.security_policies:
        rules_url = f"{domain_url}/security-policies/{quote(policy.id, safe='')}/rules"
        policy.rules = parse_results(NsxRule, get_all_results(session, rules_url), f"rules of policy {policy.id}")
    FWOLogger.debug(
        f"read {len(native_config.groups)} groups, {len(native_config.services)} services and "
        f"{sum(len(policy.rules) for policy in native_config.security_policies)} rules of NSX domain {domain}"
    )
    return native_config


def get_native_config(mgm_details: Management) -> NsxNativeConfig:
    """
    Read groups, services, security policies and their rules of the domain of the management.

    Args:
        mgm_details: The management details.

    Returns:
        NsxNativeConfig: The native configuration.

    """
    api_url = build_api_url(mgm_details.hostname, mgm_details.port)
    with requests.Session() as session:
        # keep a CA bundle path (the host trust store); an unset certificate check (None) means verify
        session.verify = fwo_globals.verify_certs if fwo_globals.verify_certs is not None else True
        session.auth = (mgm_details.import_user, mgm_details.secret)
        session.headers.update({"Accept": "application/json"})
        return fetch_native_config(session, api_url, get_domain(mgm_details))
