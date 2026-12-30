"""HTTP access to the iControl REST API of an F5 BIG-IP. Only reads, apart from creating and deleting the login token."""

from __future__ import annotations

import re
import time
from typing import TYPE_CHECKING, Any, cast

import requests
from fw_modules.f5bigip15ff.f5_models import F5NativeConfig, F5TypedObject
from fwo_const import FWO_HTTP_TIMEOUT
from fwo_exceptions import FwLoginFailedError, FwoGenericConfigError
from fwo_log import FWOLogger
from utils.generic_items import as_dict
from utils.secret_redaction import answer_text
from utils.vendor_normalization import dict_list, format_url_host

if TYPE_CHECKING:
    from utils.secret_redaction import SecretRegistry

LOGIN_PATH = "/mgmt/shared/authn/login"
TOKEN_PATH = "/mgmt/shared/authz/tokens/"  # noqa: S105 - URL path, no credential
CONFIG_PATH = "/mgmt/tm/"
LOGIN_PROVIDER = "tmos"
TOKEN_HEADER = "X-F5-Auth-Token"  # noqa: S105 - header name, no credential
# a token is valid for 20 minutes; reading a large configuration may take longer, so it is replaced in time
TOKEN_RENEWAL_SECONDS = 900
PAGE_SIZE = 100
MAX_PAGES = 10000
HTTP_OK = 200
HTTP_UNAUTHORIZED = 401
HTTP_FORBIDDEN = 403
HTTP_NOT_FOUND = 404
PROFILES = "ltm/profile"
MONITORS = "ltm/monitor"
PERSISTENCE = "ltm/persistence"
# the type of a profile, monitor or persistence profile is the last path segment of its collection
TYPE_PATTERN = re.compile(r"/ltm/(?:profile|monitor|persistence)/([a-z0-9-]+)(?:[/?]|$)")
# no collections of objects: the pseudo monitor 'none' and the single settings object of all persistence profiles
TYPES_WITHOUT_OBJECTS = {"none", "global-settings"}


def build_base_url(hostname: str, port: int | None) -> str:
    port_suffix = f":{port}" if port else ""
    return f"https://{format_url_host(hostname)}{port_suffix}"


class F5RestClient:
    """Token based client: the login returns a token that authorizes all further calls, the logout deletes it."""

    def __init__(self, base_url: str, verify: bool | str, secrets: SecretRegistry) -> None:
        self.base_url = base_url
        self.session = requests.Session()
        self.session.verify = verify
        self.session.headers.update({"Accept": "application/json"})
        self._secrets = secrets
        self._user = ""
        self._password = ""
        self._token: str | None = None
        self._token_created = 0.0

    def _send(self, method: str, path: str, **arguments: Any) -> requests.Response:
        # redirects are not followed, so that credentials and token are only sent to the configured device
        return self.session.request(
            method, self.base_url + path, timeout=FWO_HTTP_TIMEOUT, allow_redirects=False, **arguments
        )

    def login(self, user: str, password: str) -> None:
        """
        Get a token for the import user.

        Raises:
            FwLoginFailedError: If the device rejects the login, is not reachable or answers without a token.

        """
        self._user, self._password = user, password
        self._secrets.add(password)
        credentials = {"username": user, "password": password, "loginProviderName": LOGIN_PROVIDER}
        try:
            response = self._send("POST", LOGIN_PATH, json=credentials)
        except requests.exceptions.RequestException as request_error:
            raise FwLoginFailedError(f"f5: login failed ({type(request_error).__name__})") from None
        if response.status_code != HTTP_OK:
            raise FwLoginFailedError(f"f5: login failed with status {response.status_code}: {answer_text(response)}")
        try:
            token = as_dict(as_dict(response.json()).get("token")).get("token")
        except ValueError:
            token = None
        if not isinstance(token, str) or not token:
            raise FwLoginFailedError("f5: the login answer contains no token")
        self._secrets.add(token)
        self._token = token
        self._token_created = time.monotonic()
        self.session.headers[TOKEN_HEADER] = token

    def _delete_token(self) -> None:
        """Delete the token on the device, which limits the number of tokens per user; a failure is only logged."""
        if self._token is None:
            return
        try:
            response = self._send("DELETE", TOKEN_PATH + self._token)
            if response.status_code != HTTP_OK:
                FWOLogger.warning(f"f5: deleting the login token failed with status {response.status_code}")
        except requests.exceptions.RequestException as request_error:
            FWOLogger.warning(f"f5: deleting the login token failed ({type(request_error).__name__})")
        finally:
            self._token = None
            self.session.headers.pop(TOKEN_HEADER, None)

    def logout(self) -> None:
        self._delete_token()
        self.session.close()

    def _renew_old_token(self) -> None:
        if self._token is not None and time.monotonic() - self._token_created > TOKEN_RENEWAL_SECONDS:
            self._delete_token()
            self.login(self._user, self._password)

    def _get_page(self, path: str, params: dict[str, str]) -> dict[str, Any] | None:
        """
        Read one page of a collection, None if the device does not know the collection.

        Raises:
            FwLoginFailedError: If the user may not read the collection.
            FwoGenericConfigError: If the call fails or returns no JSON object.

        """
        self._renew_old_token()
        try:
            response = self._send("GET", CONFIG_PATH + path, params=params)
        except requests.exceptions.RequestException as request_error:
            raise FwoGenericConfigError(f"f5: reading {path} failed ({type(request_error).__name__})") from None
        if response.status_code == HTTP_NOT_FOUND:
            return None
        if response.status_code in (HTTP_UNAUTHORIZED, HTTP_FORBIDDEN):
            raise FwLoginFailedError(f"f5: reading {path} was rejected with status {response.status_code}")
        if response.status_code != HTTP_OK:
            raise FwoGenericConfigError(
                f"f5: reading {path} failed with status {response.status_code}: {answer_text(response)}"
            )
        try:
            page = response.json()
        except ValueError:
            page = None
        if not isinstance(page, dict):
            raise FwoGenericConfigError(f"f5: reading {path} returned no JSON object")
        return cast("dict[str, Any]", page)

    def get_collection(self, path: str, expand: bool = False, optional: bool = False) -> list[dict[str, Any]]:
        """
        Read all objects of a collection page by page. The importer takes them as the full state, so an incomplete
        list fails instead of being taken as removed objects.

        Args:
            path: The collection below /mgmt/tm/, e.g. 'ltm/virtual'.
            expand: Whether to include the subcollections (pool members, profiles of a virtual server, ...).
            optional: Whether the collection may be missing (other version, module not provisioned).

        Returns:
            list[dict[str, Any]]: The objects, empty if an optional collection is missing.

        Raises:
            FwoGenericConfigError: If a call fails, a page is malformed, an object arrives twice, the number of
                objects changes or differs from the announced one, or paging does not end.

        """
        objects: dict[str, dict[str, Any]] = {}
        total: int | None = None
        for page_number in range(MAX_PAGES):
            params = {"$top": str(PAGE_SIZE), "$skip": str(page_number * PAGE_SIZE)}
            if expand:
                params["expandSubcollections"] = "true"
            page = self._get_page(path, params)
            if page is None:
                if optional and page_number == 0:
                    FWOLogger.debug(f"f5: the device has no collection {path}")
                    return []
                raise FwoGenericConfigError(f"f5: the device does not know {path}")
            entries = get_page_items(page, path)
            total = merge_total(total, page, path)
            add_objects(objects, entries, path)
            if is_last_page(page, len(entries), total):
                if total is not None and len(objects) != total:
                    raise FwoGenericConfigError(f"f5: reading {path} returned {len(objects)} of {total} objects")
                return list(objects.values())
        raise FwoGenericConfigError(f"f5: reading {path} exceeded {MAX_PAGES} pages")

    def get_types(self, path: str) -> list[str]:
        """Read the types below ltm/profile, ltm/monitor or ltm/persistence."""
        page = self._get_page(path, {})
        if page is None:
            raise FwoGenericConfigError(f"f5: the device does not know {path}")
        types = {
            type_name_from_link(as_dict(entry.get("reference")).get("link")) for entry in get_page_items(page, path)
        }
        return sorted(type_name for type_name in types if type_name and type_name not in TYPES_WITHOUT_OBJECTS)


def get_page_items(page: dict[str, Any], path: str) -> list[dict[str, Any]]:
    """The objects of a page; an empty collection has no 'items'."""
    items = page.get("items", [])
    if not isinstance(items, list) or not all(isinstance(item, dict) for item in cast("list[object]", items)):
        raise FwoGenericConfigError(f"f5: reading {path} returned a malformed object list")
    return cast("list[dict[str, Any]]", items)


def merge_total(total: int | None, page: dict[str, Any], path: str) -> int | None:
    """The number of objects of all pages, named by every page; another number means the list changed while read."""
    page_total = page.get("totalItems")
    if not isinstance(page_total, int):
        return total
    if total is not None and page_total != total:
        raise FwoGenericConfigError(f"f5: {path} changed from {total} to {page_total} objects while it was read")
    return page_total


def add_objects(objects: dict[str, dict[str, Any]], entries: list[dict[str, Any]], path: str) -> None:
    for entry in entries:
        key = str(entry.get("fullPath") or entry.get("name") or "")
        if not key:
            raise FwoGenericConfigError(f"f5: reading {path} returned an object without name")
        if key in objects:
            raise FwoGenericConfigError(f"f5: reading {path} returned the object '{key}' twice")
        objects[key] = entry


def is_last_page(page: dict[str, Any], entry_count: int, total: int | None) -> bool:
    """No link to a next page ends the list; without a total, a full page could still be followed by another one."""
    return "nextLink" not in page and (total is not None or entry_count != PAGE_SIZE)


def type_name_from_link(link: object) -> str | None:
    match = TYPE_PATTERN.search(link) if isinstance(link, str) else None
    return match.group(1) if match else None


def by_path(objects: list[dict[str, Any]]) -> dict[str, dict[str, Any]]:
    return {str(entry.get("fullPath") or entry.get("name")): entry for entry in objects}


def get_used_profile_types(virtuals: list[dict[str, Any]]) -> list[str] | None:
    """Types of all profiles the virtual servers use, None if a reference does not tell its type."""
    types: set[str] = set()
    for virtual in virtuals:
        for profile in dict_list(as_dict(virtual.get("profilesReference")).get("items")):
            type_name = type_name_from_link(as_dict(profile.get("nameReference")).get("link"))
            if type_name is None:
                return None
            types.add(type_name)
    return sorted(types)


def read_typed_objects(client: F5RestClient, path: str, types: list[str]) -> dict[str, F5TypedObject]:
    """Read the profiles, monitors or persistence profiles of several types."""
    return {
        full_path: F5TypedObject(object_type=type_name, settings=settings)
        for type_name in types
        for full_path, settings in by_path(client.get_collection(f"{path}/{type_name}", optional=True)).items()
    }


def read_native_config(client: F5RestClient) -> F5NativeConfig:
    """Read everything the config items are built from."""
    virtuals = client.get_collection("ltm/virtual", expand=True)
    profile_types = get_used_profile_types(virtuals)
    if profile_types is None:
        profile_types = client.get_types(PROFILES)
    return F5NativeConfig(
        virtuals=virtuals,
        self_ips=client.get_collection("net/self"),
        routes=client.get_collection("net/route"),
        snats=client.get_collection("ltm/snat"),
        nats=client.get_collection("ltm/nat"),
        virtual_addresses=by_path(client.get_collection("ltm/virtual-address")),
        traffic_matching_criteria=by_path(client.get_collection("ltm/traffic-matching-criteria", optional=True)),
        address_lists=by_path(client.get_collection("net/address-list", optional=True)),
        port_lists=by_path(client.get_collection("net/port-list", optional=True)),
        pools=by_path(client.get_collection("ltm/pool", expand=True)),
        nodes=by_path(client.get_collection("ltm/node")),
        irules=by_path(client.get_collection("ltm/rule")),
        policies=by_path(client.get_collection("ltm/policy", expand=True)),
        snatpools=by_path(client.get_collection("ltm/snatpool")),
        data_groups=by_path(client.get_collection("ltm/data-group/internal")),
        profiles=read_typed_objects(client, PROFILES, profile_types),
        monitors=read_typed_objects(client, MONITORS, client.get_types(MONITORS)),
        persistence=read_typed_objects(client, PERSISTENCE, client.get_types(PERSISTENCE)),
    )
