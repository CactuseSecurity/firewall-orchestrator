"""Read the configuration of a Cisco Secure Firewall Management Center (FMC) via its REST API."""

from __future__ import annotations

import json
import time
from typing import TYPE_CHECKING, Any, TypeVar, cast
from urllib.parse import quote

import fwo_globals
import requests
from fw_modules.ciscofirepowerdomain7ff import cifp_const
from fw_modules.ciscofirepowerdomain7ff.cifp_mapping import (
    FmcDomainRef,
    find_domain,
    find_sub_manager_domains,
    get_global_domain,
    get_importable_devices,
    get_importable_sub_managers,
    match_fmc_device,
)
from fw_modules.ciscofirepowerdomain7ff.cifp_models import (
    FmcAccessPolicy,
    FmcAccessRule,
    FmcDevice,
    FmcDomainConfig,
    FmcNativeConfig,
    FmcNetworkGroup,
    FmcNetworkObject,
    FmcOwnedObject,
    FmcPortGroup,
    FmcPortObject,
    FmcRef,
)
from fwo_const import FWO_HTTP_TIMEOUT
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from fwo_log import FWOLogger
from pydantic import BaseModel, TypeAdapter, ValidationError
from utils.secret_redaction import SecretRegistry, answer_text, redacted_errors
from utils.vendor_normalization import check_super_manager, format_url_host, require_super_manager_flag

if TYPE_CHECKING:
    from models.management import Management

T = TypeVar("T", bound=BaseModel)

HTTP_OK = 200
HTTP_NO_CONTENT = 204
HTTP_UNAUTHORIZED = 401
HTTP_NOT_FOUND = 404
HTTP_TOO_MANY_REQUESTS = 429


def build_api_url(hostname: str, port: int | None) -> str:
    port_suffix = f":{port}" if port else ""
    return f"https://{format_url_host(hostname)}{port_suffix}{cifp_const.FMC_API_PATH}"


def as_json_object(value: object) -> dict[str, Any] | None:
    """Return the value of an FMC answer as JSON object, None if it is none."""
    return cast("dict[str, Any]", value) if isinstance(value, dict) else None


def parse_domains_header(domains_header: str | None) -> list[FmcDomainRef]:
    """
    Parse the DOMAINS header of the token answer: a JSON list of {"name": ..., "uuid": ...}.

    Raises:
        FwLoginFailedError: If the header is missing or malformed.

    """
    try:
        domains = json.loads(domains_header or "")
    except ValueError:
        raise FwLoginFailedError("FMC login returned no valid domain list") from None
    if not isinstance(domains, list):
        raise FwLoginFailedError("FMC login returned no valid domain list")
    domain_refs: list[FmcDomainRef] = []
    for domain in cast("list[Any]", domains):
        domain_dict = as_json_object(domain)
        if domain_dict is not None and "uuid" in domain_dict and "name" in domain_dict:
            domain_refs.append(FmcDomainRef(uid=str(domain_dict["uuid"]), name=str(domain_dict["name"])))
    if not domain_refs:
        raise FwLoginFailedError("FMC login returned no domain")
    return domain_refs


def get_retry_seconds(response: requests.Response) -> float:
    """Seconds to wait after a rate limited call: the Retry-After header if usable, else a default, both capped."""
    retry_after = response.headers.get("Retry-After", "")
    seconds = float(retry_after) if retry_after.isdigit() else float(cifp_const.FMC_DEFAULT_RETRY_SECONDS)
    return min(seconds, float(cifp_const.FMC_MAX_RETRY_SECONDS))


class FmcClient:
    """An authenticated FMC API session with token refresh, rate limit handling and paging."""

    def __init__(self, session: requests.Session, api_url: str, secrets: SecretRegistry | None = None) -> None:
        self.session = session
        self.api_url = api_url
        # every token issued during the import, so that errors can be redacted even after the logout
        self.secrets = secrets if secrets is not None else SecretRegistry()
        self.access_token = ""
        self.refresh_token = ""
        self.refresh_count = 0
        self.login_count = 0
        # kept to generate a new token once the refreshes of the current one are used up
        self._credentials: tuple[str, str] | None = None

    def _post(self, resource: str, headers: dict[str, str], auth: tuple[str, str] | None = None) -> requests.Response:
        # tokens and credentials must only reach the configured FMC, so redirects are not followed
        return self.session.post(
            self.api_url + resource, headers=headers, auth=auth, timeout=FWO_HTTP_TIMEOUT, allow_redirects=False
        )

    def _set_tokens(self, response: requests.Response) -> None:
        access_token = response.headers.get(cifp_const.FMC_ACCESS_TOKEN_HEADER)
        if not access_token:
            raise FwLoginFailedError("FMC returned no access token")
        self.access_token = access_token
        self.refresh_token = response.headers.get(cifp_const.FMC_REFRESH_TOKEN_HEADER, "")
        self.secrets.add(self.access_token)
        self.secrets.add(self.refresh_token)

    def login(self, user: str, password: str) -> list[FmcDomainRef]:
        """
        Generate an access token.

        Raises:
            FwLoginFailedError: If the login fails.

        Returns:
            list[FmcDomainRef]: The domains the user can access.

        """
        self._credentials = (user, password)
        self.login_count += 1
        self.refresh_count = 0
        try:
            response = self._post(cifp_const.FMC_TOKEN_RESOURCE, headers={}, auth=(user, password))
        except requests.exceptions.RequestException as request_error:
            raise FwLoginFailedError(f"FMC login to {self.api_url} failed ({type(request_error).__name__})") from None
        if response.status_code not in (HTTP_OK, HTTP_NO_CONTENT):
            raise FwLoginFailedError(f"FMC login to {self.api_url} failed with HTTP status {response.status_code}")
        self._set_tokens(response)
        return parse_domains_header(response.headers.get(cifp_const.FMC_DOMAINS_HEADER))

    def _refresh(self) -> None:
        """Refresh the expired access token, or generate a new one once the refreshes are used up."""
        if self.refresh_count >= cifp_const.FMC_MAX_TOKEN_REFRESHES or not self.refresh_token:
            if not self._can_login_again():
                raise FwLoginFailedError("FMC access token expired and cannot be refreshed any more")
            self.login(*self._login_credentials())
            return
        self.refresh_count += 1
        try:
            response = self._post(
                cifp_const.FMC_REFRESH_RESOURCE,
                headers={
                    cifp_const.FMC_ACCESS_TOKEN_HEADER: self.access_token,
                    cifp_const.FMC_REFRESH_TOKEN_HEADER: self.refresh_token,
                },
            )
        except requests.exceptions.RequestException as request_error:
            raise FwLoginFailedError(f"FMC token refresh failed ({type(request_error).__name__})") from None
        if response.status_code == HTTP_UNAUTHORIZED and self._can_login_again():
            # the FMC no longer accepts the refresh token
            self.login(*self._login_credentials())
            return
        if response.status_code not in (HTTP_OK, HTTP_NO_CONTENT):
            raise FwLoginFailedError(f"FMC token refresh failed with HTTP status {response.status_code}")
        self._set_tokens(response)

    def _can_login_again(self) -> bool:
        return self._credentials is not None and self.login_count < cifp_const.FMC_MAX_LOGINS

    def _login_credentials(self) -> tuple[str, str]:
        if self._credentials is None:
            raise FwLoginFailedError("FMC login credentials are no longer available")
        return self._credentials

    def logout(self) -> None:
        """Revoke the access token and forget the credentials; a failure is only logged, the token expires anyway."""
        self._credentials = None
        if not self.access_token:
            return
        try:
            self._post(cifp_const.FMC_REVOKE_RESOURCE, headers={cifp_const.FMC_ACCESS_TOKEN_HEADER: self.access_token})
        except requests.exceptions.RequestException as request_error:
            FWOLogger.warning(f"logout from FMC failed ({type(request_error).__name__}), ignoring it")
        self.access_token = ""

    def get(self, url: str, params: dict[str, Any]) -> requests.Response:
        """GET a url, waiting on rate limiting and refreshing an expired token."""
        rate_limit_retries = 0
        while True:
            try:
                response = self.session.get(
                    url,
                    params=params,
                    headers={cifp_const.FMC_ACCESS_TOKEN_HEADER: self.access_token},
                    timeout=FWO_HTTP_TIMEOUT,
                    allow_redirects=False,
                )
            except requests.exceptions.RequestException as request_error:
                raise FwApiCallFailedError(f"FMC API call to {url} failed ({type(request_error).__name__})") from None
            if response.status_code == HTTP_UNAUTHORIZED:
                self._refresh()
            elif (
                response.status_code == HTTP_TOO_MANY_REQUESTS
                and rate_limit_retries < cifp_const.FMC_MAX_RATE_LIMIT_RETRIES
            ):
                rate_limit_retries += 1
                time.sleep(get_retry_seconds(response))
            else:
                return response

    def get_json(self, url: str, params: dict[str, Any]) -> dict[str, Any]:
        result = self.get_json_or_none(url, params, allow_not_found=False)
        if result is None:
            raise FwApiCallFailedError(f"FMC API call to {url} found nothing")
        return result

    def get_json_or_none(self, url: str, params: dict[str, Any], allow_not_found: bool) -> dict[str, Any] | None:
        """GET a JSON object; None if the resource is not found and that is allowed."""
        response = self.get(url, params)
        if allow_not_found and response.status_code == HTTP_NOT_FOUND:
            return None
        if response.status_code != HTTP_OK:
            # unshortened: redacted_errors shortens the message after its secrets are redacted
            raise FwApiCallFailedError(
                f"FMC API call to {url} failed with HTTP status {response.status_code}: {answer_text(response)}"
            )
        try:
            result = response.json()
        except ValueError:
            raise FwApiCallFailedError(f"FMC API call to {url} returned no JSON") from None
        answer = as_json_object(result)
        if answer is None:
            raise FwApiCallFailedError(f"FMC API call to {url} returned an unexpected answer")
        return answer

    def domain_url(self, domain_uid: str, resource: str) -> str:
        return f"{self.api_url}{cifp_const.FMC_CONFIG_DOMAIN_PATH}{quote(domain_uid, safe='')}/{resource}"

    def get_all(self, domain_uid: str, resource: str, optional: bool = False) -> list[dict[str, Any]]:
        """
        Read all items of a list resource in a domain (expanded), page by page. The importer takes the list as the
        full state of the resource, so an incomplete list fails instead of being taken as removed items.

        Args:
            domain_uid: The domain.
            resource: The resource below the domain, e.g. object/hosts.
            optional: Return no items instead of failing if the FMC does not know the resource (older versions).

        Raises:
            FwApiCallFailedError: If a call fails, a page is malformed, repeats items, changes the item count or
                paging ends early or not at all.

        """
        url = self.domain_url(domain_uid, resource)
        items: list[dict[str, Any]] = []
        seen_ids: set[str] = set()
        total: int | None = None
        for _ in range(cifp_const.FMC_MAX_PAGES):
            params = {"offset": len(items), "limit": cifp_const.FMC_PAGE_SIZE, "expanded": "true"}
            page = self.get_json_or_none(url, params, allow_not_found=optional and not items)
            if page is None:
                FWOLogger.warning(f"FMC does not know {resource}, skipping it")
                return []
            total = keep_total_count(total, read_total_count(page, url), url)
            page_items = read_page_items(page, url)
            add_unique_ids(seen_ids, page_items, url)
            items.extend(page_items)
            if len(items) > total:
                raise FwApiCallFailedError(f"FMC API call to {url} returned more items than its count of {total}")
            if len(items) == total:
                return items
            if not page_items:
                raise FwApiCallFailedError(f"FMC API call to {url} ended after {len(items)} of {total} items")
        raise FwApiCallFailedError(f"FMC API call to {url} exceeded {cifp_const.FMC_MAX_PAGES} pages")


def read_total_count(page: dict[str, Any], url: str) -> int:
    """Return the number of items of all pages, which every page of an FMC list names in its paging info."""
    paging = as_json_object(page.get("paging"))
    count = paging.get("count") if paging is not None else None
    if not isinstance(count, int) or isinstance(count, bool) or count < 0:
        raise FwApiCallFailedError(f"FMC API call to {url} returned a page without item count")
    return count


def keep_total_count(total: int | None, page_total: int, url: str) -> int:
    """
    Return the item count of the list: the one the first page names. Every page names the count of all pages.

    Raises:
        FwApiCallFailedError: If a page names another count than the first one, i.e. the list changed while read.

    """
    if total is not None and page_total != total:
        raise FwApiCallFailedError(
            f"FMC API call to {url} changed its item count from {total} to {page_total} while paging"
        )
    return page_total


def add_unique_ids(seen_ids: set[str], page_items: list[dict[str, Any]], url: str) -> None:
    """
    Add the ids of the items of a page to those read before.

    Raises:
        FwApiCallFailedError: If an id repeats, within the page or from an earlier page: the list changed while read,
            and the repeated item takes the place of another one.

    """
    for item in page_items:
        if "id" not in item:
            continue
        item_id = str(item["id"])
        if item_id in seen_ids:
            raise FwApiCallFailedError(f"FMC API call to {url} returned the item '{item_id}' twice")
        seen_ids.add(item_id)


def read_page_items(page: dict[str, Any], url: str) -> list[dict[str, Any]]:
    """Return the items of a page: the FMC leaves them out of a page without items."""
    page_items = page.get("items", [])
    if not isinstance(page_items, list) or not all(isinstance(item, dict) for item in cast("list[object]", page_items)):
        raise FwApiCallFailedError(f"FMC API call to {url} returned malformed items")
    return cast("list[dict[str, Any]]", page_items)


def parse_items(model_class: type[T], items: list[dict[str, Any]], context: str) -> list[T]:
    adapter: TypeAdapter[list[T]] = TypeAdapter(cast("Any", list[model_class]))
    try:
        return adapter.validate_python(items)
    except ValidationError as validation_error:
        raise FwApiCallFailedError(f"unexpected FMC {context}: {validation_error}") from None


def fetch_objects(client: FmcClient, domain_config: FmcDomainConfig) -> None:
    domain_uid = domain_config.domain_uid
    for resource in cifp_const.FMC_NETWORK_OBJECT_RESOURCES:
        domain_config.network_objects += parse_items(FmcNetworkObject, client.get_all(domain_uid, resource), resource)
    domain_config.network_objects += parse_items(
        FmcNetworkObject, client.get_all(domain_uid, cifp_const.FMC_FQDN_RESOURCE, optional=True), "fqdns"
    )
    domain_config.network_groups = parse_items(
        FmcNetworkGroup, client.get_all(domain_uid, cifp_const.FMC_NETWORK_GROUP_RESOURCE), "network groups"
    )
    for resource in cifp_const.FMC_PORT_OBJECT_RESOURCES:
        domain_config.port_objects += parse_items(FmcPortObject, client.get_all(domain_uid, resource), resource)
    domain_config.port_groups = parse_items(
        FmcPortGroup, client.get_all(domain_uid, cifp_const.FMC_PORT_GROUP_RESOURCE), "port groups"
    )
    domain_config.security_zones = parse_items(
        FmcRef, client.get_all(domain_uid, cifp_const.FMC_SECURITY_ZONE_RESOURCE), "security zones"
    )


def get_policy_resource(policy_id: str) -> str:
    return f"{cifp_const.FMC_ACCESS_POLICY_RESOURCE}/{quote(policy_id, safe='')}"


def read_policy(client: FmcClient, domain_uid: str, policy_id: str) -> FmcOwnedObject:
    """Read an access policy with its owning domain, without its rules."""
    policy_resource = get_policy_resource(policy_id)
    return parse_items(
        FmcOwnedObject, [client.get_json(client.domain_url(domain_uid, policy_resource), {})], "access policy"
    )[0]


def fetch_access_policy(client: FmcClient, domain_uid: str, policy_id: str) -> FmcAccessPolicy:
    """Read an access policy with its owning domain and its rules in rule order."""
    return fetch_policy_rules(client, domain_uid, read_policy(client, domain_uid, policy_id))


def fetch_policy_rules(client: FmcClient, domain_uid: str, policy: FmcOwnedObject) -> FmcAccessPolicy:
    """Read the rules of an access policy in rule order."""
    policy_resource = get_policy_resource(policy.id)
    rules = parse_items(
        FmcAccessRule, client.get_all(domain_uid, f"{policy_resource}/accessrules"), f"rules of policy {policy.name}"
    )
    rules.sort(key=lambda rule: rule.metadata.rule_index if rule.metadata and rule.metadata.rule_index else 0)
    return FmcAccessPolicy(id=policy.id, name=policy.name, owner_domain_uid=policy.owner_domain_uid, rules=rules)


def fetch_global_policies(client: FmcClient, domain_config: FmcDomainConfig) -> None:
    """
    Read all access policies of the Global domain: they are rulebases of the super manager, also those whose devices
    are paused or disabled, as their gateways keep linking to them.
    """
    policies = parse_items(
        FmcOwnedObject,
        client.get_all(domain_config.domain_uid, cifp_const.FMC_ACCESS_POLICY_RESOURCE),
        "access policies",
    )
    for policy in policies:
        # the expanded list names the owning domain, so policies of other domains are skipped before reading rules
        owned_policy = policy
        if owned_policy.owner_domain_uid is None:
            # the list lacks the owner: read the policy itself, so a policy of a sub-domain is not taken as Global
            owned_policy = read_policy(client, domain_config.domain_uid, policy.id)
        if owned_policy.owner_domain_uid in (None, domain_config.domain_uid):
            domain_config.access_policies.append(fetch_policy_rules(client, domain_config.domain_uid, owned_policy))


def fetch_domain(
    client: FmcClient,
    domain: FmcDomainRef,
    devices: list[dict[str, Any]],
    known_policy_ids: frozenset[str] = frozenset(),
) -> FmcDomainConfig:
    """
    Read the objects of a domain, its devices and the access policies assigned to the given FWO devices, except the
    known policies (those of the Global domain, read for the super manager already).
    """
    domain_config = FmcDomainConfig(domain_uid=domain.uid, domain_name=domain.name)
    fetch_objects(client, domain_config)
    if not devices:
        return domain_config
    domain_config.devices = parse_items(
        FmcDevice, client.get_all(domain.uid, cifp_const.FMC_DEVICE_RESOURCE), "devices"
    )
    policy_ids: list[str] = []
    for device in devices:
        fmc_device = match_fmc_device(device, domain_config.devices)
        if fmc_device.access_policy is None or not fmc_device.access_policy.id:
            FWOLogger.warning(f"FMC device '{fmc_device.name}' has no access policy")
        elif fmc_device.access_policy.id not in policy_ids and fmc_device.access_policy.id not in known_policy_ids:
            policy_ids.append(fmc_device.access_policy.id)
    domain_config.access_policies = [fetch_access_policy(client, domain.uid, policy_id) for policy_id in policy_ids]
    return domain_config


def fetch_native_config(
    client: FmcClient, domains: list[FmcDomainRef], mgm_details: Management, force_import: bool
) -> FmcNativeConfig:
    if not mgm_details.is_super_manager:
        domain = find_domain(domains, mgm_details)
        devices = get_importable_devices(mgm_details.devices, force_import)
        return FmcNativeConfig(is_multi_domain=False, domains=[fetch_domain(client, domain, devices)])
    native_config = FmcNativeConfig(is_multi_domain=True)
    global_domain_config = fetch_domain(client, get_global_domain(domains), [])
    fetch_global_policies(client, global_domain_config)
    native_config.domains.append(global_domain_config)
    global_policy_ids = frozenset(policy.id for policy in global_domain_config.access_policies)
    sub_managers = get_importable_sub_managers(mgm_details, force_import)
    for sub_manager, domain in find_sub_manager_domains(domains, sub_managers):
        devices = get_importable_devices(sub_manager.devices, force_import)
        native_config.domains.append(fetch_domain(client, domain, devices, global_policy_ids))
    return native_config


def get_native_config(mgm_details: Management, force_import: bool) -> FmcNativeConfig:
    """
    Read the native configuration of an FMC: the Global domain and the domains of the sub-managements for a super
    manager, the domain of the management otherwise.

    Args:
        mgm_details: The management details.
        force_import: Also read disabled sub-managements and devices.

    Returns:
        FmcNativeConfig: The native configuration.

    """
    # before the login, so that a wrong setup costs no API session
    require_super_manager_flag(mgm_details, cifp_const.FMC_SUPER_MANAGEMENT_TYPE)
    if mgm_details.is_super_manager:
        check_super_manager(
            mgm_details,
            get_importable_devices(mgm_details.devices, force_import),
            get_importable_sub_managers(mgm_details, force_import),
            cifp_const.FMC_SUB_MANAGEMENT_TYPE,
        )
    secrets = SecretRegistry()
    secrets.add_basic_auth(mgm_details.import_user, mgm_details.secret)
    with redacted_errors(secrets), requests.Session() as session:
        # keep a CA bundle path (the host trust store); an unset certificate check (None) means verify
        session.verify = fwo_globals.verify_certs if fwo_globals.verify_certs is not None else True
        client = FmcClient(session, build_api_url(mgm_details.hostname, mgm_details.port), secrets)
        try:
            # the login is inside the block: a token issued by a login that fails afterwards is revoked as well
            domains = client.login(mgm_details.import_user, mgm_details.secret)
            return fetch_native_config(client, domains, mgm_details, force_import)
        finally:
            client.logout()
