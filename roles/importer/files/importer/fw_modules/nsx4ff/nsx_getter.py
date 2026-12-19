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
from utils.secret_redaction import SecretRegistry, answer_text, redacted_errors
from utils.vendor_normalization import format_url_host

if TYPE_CHECKING:
    from models.management import Management

T = TypeVar("T", bound=BaseModel)

HTTP_OK = 200
HTTP_UNAUTHORIZED = 401
HTTP_FORBIDDEN = 403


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
            f"NSX API call to {url} failed with HTTP status {response.status_code}: {answer_text(response)}"
        )
    try:
        result = response.json()
    except ValueError:
        raise FwApiCallFailedError(f"NSX API call to {url} returned no JSON") from None
    if not isinstance(result, dict):
        raise FwApiCallFailedError(f"NSX API call to {url} returned no result list")
    page = cast("dict[str, Any]", result)
    results = page.get("results")
    # the result list is required: a page without it would otherwise be taken as a list without entries
    if not isinstance(results, list) or not all(isinstance(entry, dict) for entry in cast("list[object]", results)):
        raise FwApiCallFailedError(f"NSX API call to {url} returned no or a malformed result list")
    return page


def get_all_results(session: requests.Session, url: str) -> list[dict[str, Any]]:
    """
    Read all results of a list call, following the cursor. The importer takes the list as the full state, so an
    incomplete list fails instead of being taken as removed entries.

    Raises:
        FwApiCallFailedError: If a call fails, a page is malformed, the cursor or an entry repeats, fewer results
            than announced arrive or paging does not end.

    """
    results: list[dict[str, Any]] = []
    seen_keys: set[str] = set()
    params: dict[str, Any] = {"page_size": nsx_const.NSX_PAGE_SIZE}
    seen_cursors: set[str] = set()
    expected_count: int | None = None
    for _ in range(nsx_const.NSX_MAX_PAGES):
        page = get_page(session, url, params)
        expected_count = merge_result_count(expected_count, get_result_count(page, url), url)
        for entry in cast("list[dict[str, Any]]", page["results"]):
            add_unique_result(results, seen_keys, entry, url)
        cursor = page.get("cursor")
        if not cursor:
            if expected_count is not None and len(results) != expected_count:
                raise FwApiCallFailedError(f"NSX API call to {url} returned {len(results)} of {expected_count} results")
            return results
        if cursor in seen_cursors:
            raise FwApiCallFailedError(f"NSX API call to {url} returned a cursor read before")
        seen_cursors.add(cursor)
        params = {"page_size": nsx_const.NSX_PAGE_SIZE, "cursor": cursor}
    raise FwApiCallFailedError(f"NSX API call to {url} exceeded {nsx_const.NSX_MAX_PAGES} pages")


def get_result_count(page: dict[str, Any], url: str) -> int | None:
    """
    Return the number of results of all pages that a page names, None if it names none.

    Raises:
        FwApiCallFailedError: If the page names a count that is no non-negative integer; it would otherwise be taken
            as no count, and a short list would pass.

    """
    result_count = page.get("result_count")
    if result_count is None:
        return None
    if isinstance(result_count, int) and not isinstance(result_count, bool) and result_count >= 0:
        return result_count
    raise FwApiCallFailedError(f"NSX API call to {url} returned an invalid result count")


def merge_result_count(expected_count: int | None, page_count: int | None, url: str) -> int | None:
    """
    Return the result count of the list: the first one a page names. Every page names the count of all pages.

    Raises:
        FwApiCallFailedError: If a page names another count than an earlier one, i.e. the list changed while read.

    """
    if expected_count is None:
        return page_count
    if page_count is not None and page_count != expected_count:
        raise FwApiCallFailedError(
            f"NSX API call to {url} changed its result count from {expected_count} to {page_count} while paging"
        )
    return expected_count


def add_unique_result(results: list[dict[str, Any]], seen_keys: set[str], entry: dict[str, Any], url: str) -> None:
    """Add a result, rejecting one read before (by its path, or its id within the list)."""
    key = entry.get("path") or entry.get("id")
    if key is not None:
        if str(key) in seen_keys:
            raise FwApiCallFailedError(f"NSX API call to {url} returned the entry '{key}' twice")
        seen_keys.add(str(key))
    results.append(entry)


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
    secrets = SecretRegistry()
    secrets.add_basic_auth(mgm_details.import_user, mgm_details.secret)
    with redacted_errors(secrets), requests.Session() as session:
        # keep a CA bundle path (the host trust store); an unset certificate check (None) means verify
        session.verify = fwo_globals.verify_certs if fwo_globals.verify_certs is not None else True
        session.auth = (mgm_details.import_user, mgm_details.secret)
        session.headers.update({"Accept": "application/json"})
        return fetch_native_config(session, api_url, get_domain(mgm_details))
