from __future__ import annotations

import time
from typing import Any, NamedTuple, cast

import fwo_globals
import requests
from fw_modules.illumiomanagementREST import il_const
from fwo_const import FWO_HTTP_TIMEOUT
from fwo_exceptions import FwApiCallFailedError, FwLoginFailedError
from fwo_log import FWOLogger
from fwo_redaction import redact_secret_in_text, redact_url_credentials

HTTP_CONTENT_TYPE_JSON = "application/json"
HTTP_STATUS_OK = 200
HTTP_STATUS_ACCEPTED = 202
HTTP_STATUS_UNAUTHORIZED = 401
HTTP_STATUS_FORBIDDEN = 403
HTTP_STATUS_NOT_FOUND = 404


class IllumioApiKey(NamedTuple):
    """API key of the PCE: the key id (the import user of the management) and its secret."""

    key_id: str
    secret: str


def build_api_base_url(hostname: str, port: int | str | None) -> str:
    """Return the base url of the REST API v2 of the PCE, e.g. https://pce.example.com:8443/api/v2."""
    port_suffix = f":{port}" if port else ""
    return f"https://{hostname}{port_suffix}{il_const.IL_API_BASE_PATH}"


def get_org_id(config_path: str | None) -> int:
    """
    Return the org id of the PCE from the config path of the management, the first org if it is empty.

    Raises:
        FwLoginFailedError: If the config path is not a positive whole number.

    """
    org_text = (config_path or "").strip()
    if org_text == "":
        return il_const.IL_DEFAULT_ORG_ID
    if not org_text.isdecimal() or not il_const.IL_DEFAULT_ORG_ID <= int(org_text) <= il_const.IL_MAX_ORG_ID:
        raise FwLoginFailedError(
            f"Illumio org id '{org_text[: il_const.IL_MAX_ERROR_BODY_LENGTH]}' in the config path of the management is "
            "not a positive whole number; leave the config path empty for org 1."
        )
    return int(org_text)


def create_session(api_key: IllumioApiKey) -> requests.Session:
    """Return a session that authenticates with the API key and checks the certificate as configured."""
    session = requests.Session()
    session.auth = (api_key.key_id, api_key.secret)
    # keep a CA bundle path (the host trust store); an unset certificate check (None) means verify
    session.verify = fwo_globals.verify_certs if fwo_globals.verify_certs is not None else True
    session.headers.update({"Accept": HTTP_CONTENT_TYPE_JSON})
    return session


def describe_answer(response: requests.Response, api_key: IllumioApiKey) -> str:
    """Return the status and the shortened answer body of the PCE for an error message, without the API key."""
    body = redact_secret_in_text(response.text.strip(), api_key.secret)[: il_const.IL_MAX_ERROR_BODY_LENGTH]
    return f"HTTP {response.status_code}: {body}" if body else f"HTTP {response.status_code}"


def call_pce(
    session: requests.Session,
    url: str,
    api_key: IllumioApiKey,
    params: dict[str, Any] | None = None,
    headers: dict[str, str] | None = None,
) -> requests.Response:
    """
    Send a GET request to the PCE. A redirect is not followed, so that the API key goes to the configured PCE only.

    Raises:
        FwLoginFailedError: If the PCE cannot be reached, answers with a redirect or rejects the API key.

    """
    try:
        response = session.get(url, params=params, headers=headers, timeout=FWO_HTTP_TIMEOUT, allow_redirects=False)
    except requests.exceptions.RequestException as exc:
        reason = redact_url_credentials(redact_secret_in_text(f"{type(exc).__name__}: {exc}", api_key.secret))
        raise FwLoginFailedError(f"Illumio PCE {url} is unreachable: {reason}") from exc
    if response.is_redirect:
        location = redact_url_credentials(redact_secret_in_text(response.headers.get("Location", ""), api_key.secret))
        raise FwLoginFailedError(
            f"Illumio PCE {url} answered with HTTP {response.status_code} redirect to "
            f"'{location[: il_const.IL_MAX_ERROR_LOCATION_LENGTH]}', which is not followed: "
            "check the host name and port of the management."
        )
    if response.status_code == HTTP_STATUS_UNAUTHORIZED:
        raise FwLoginFailedError(
            f"Illumio PCE {url} rejected the API key ({describe_answer(response, api_key)}): "
            "check the API key id (import user) and the secret of the management."
        )
    return response


def as_json_object(value: object) -> dict[str, Any] | None:
    """Return a JSON value as JSON object, None if it is no object."""
    return cast("dict[str, Any]", value) if isinstance(value, dict) else None


def read_json_object(response: requests.Response, url: str, api_key: IllumioApiKey) -> dict[str, Any]:
    """
    Return the JSON object of a successful answer of the PCE.

    Raises:
        FwApiCallFailedError: If the call failed or the answer is no JSON object.

    """
    if response.status_code != HTTP_STATUS_OK:
        raise FwApiCallFailedError(f"Illumio API call to {url} failed ({describe_answer(response, api_key)}).")
    try:
        result = response.json()
    except ValueError as exc:
        raise FwApiCallFailedError(f"Illumio API call to {url} returned no JSON.") from exc
    json_object = as_json_object(result)
    if json_object is None:
        raise FwApiCallFailedError(f"Illumio API call to {url} returned no JSON object.")
    return json_object


def get_product_version(session: requests.Session, base_url: str, api_key: IllumioApiKey) -> dict[str, Any]:
    """
    Return the product version of the PCE, which checks that the PCE is reachable and accepts the API key.

    Raises:
        FwLoginFailedError: If the PCE cannot be reached or rejects the API key.
        FwApiCallFailedError: If the call fails otherwise.

    """
    url = base_url + il_const.IL_PRODUCT_VERSION_ENDPOINT
    return read_json_object(call_pce(session, url, api_key), url, api_key)


def check_org_access(session: requests.Session, base_url: str, org_id: int, api_key: IllumioApiKey) -> None:
    """
    Check that the API key may read the org, by reading one label of it.

    Raises:
        FwLoginFailedError: If the org does not exist or the API key has no role in it.
        FwApiCallFailedError: If the call fails otherwise.

    """
    url = base_url + il_const.IL_ORG_PATH_FORMAT.format(org_id=org_id) + il_const.IL_LABELS_ENDPOINT
    response = call_pce(session, url, api_key, params={"max_results": 1})
    if response.status_code in (HTTP_STATUS_FORBIDDEN, HTTP_STATUS_NOT_FOUND):
        raise FwLoginFailedError(
            f"Illumio PCE {url} denied access to org {org_id} ({describe_answer(response, api_key)}): "
            "check the org id (config path of the management) and the role of the API key in this org."
        )
    if response.status_code != HTTP_STATUS_OK:
        raise FwApiCallFailedError(f"Illumio API call to {url} failed ({describe_answer(response, api_key)}).")


def get_org_url(base_url: str, org_id: int) -> str:
    """Return the url of the org, e.g. https://pce.example.com:8443/api/v2/orgs/1."""
    return base_url + il_const.IL_ORG_PATH_FORMAT.format(org_id=org_id)


def read_json_list(response: requests.Response, url: str, api_key: IllumioApiKey) -> list[dict[str, Any]]:
    """
    Return the objects of a successful answer of the PCE that lists a collection.

    Raises:
        FwApiCallFailedError: If the call failed or the answer is no JSON list of objects.

    """
    if response.status_code != HTTP_STATUS_OK:
        raise FwApiCallFailedError(f"Illumio API call to {url} failed ({describe_answer(response, api_key)}).")
    try:
        result = response.json()
    except ValueError as exc:
        raise FwApiCallFailedError(f"Illumio API call to {url} returned no JSON.") from exc
    if not isinstance(result, list):
        raise FwApiCallFailedError(f"Illumio API call to {url} returned no list.")
    json_objects = (as_json_object(item) for item in cast("list[Any]", result))
    return [json_object for json_object in json_objects if json_object is not None]


def get_total_count(response: requests.Response) -> int | None:
    """Return the number of objects of the collection the PCE names in the X-Total-Count header, if any."""
    total = response.headers.get(il_const.IL_TOTAL_COUNT_HEADER, "").strip()
    return int(total) if total.isdecimal() else None


def needs_async_read(read_count: int, total: int | None) -> bool:
    """Tell whether a synchronous read missed objects: fewer than the total, or a full page without total."""
    if total is not None:
        return total > read_count
    return read_count >= il_const.IL_SYNC_MAX_RESULTS


def get_org_path(location: str, org_url: str, base_url: str) -> str:
    """
    Return a path the PCE names in an answer (job, datafile) if it lies in the org, e.g. /orgs/1/jobs/<id>.

    Raises:
        FwApiCallFailedError: If the path is no path of the org, so that it is not followed.

    """
    org_path = org_url.removeprefix(base_url)
    if not location.startswith(org_path + "/") or ".." in location or "//" in location or "?" in location:
        raise FwApiCallFailedError(
            f"Illumio PCE named the unexpected location '{location[: il_const.IL_MAX_ERROR_LOCATION_LENGTH]}'."
        )
    return location


def get_poll_seconds(response: requests.Response) -> int:
    """Return the seconds to wait before the next poll of a job: its Retry-After, capped."""
    retry_after = response.headers.get("Retry-After", "").strip()
    seconds = int(retry_after) if retry_after.isdecimal() else il_const.IL_JOB_MIN_POLL_SECONDS
    return min(max(seconds, il_const.IL_JOB_MIN_POLL_SECONDS), il_const.IL_JOB_MAX_POLL_SECONDS)


def wait_for_job(session: requests.Session, base_url: str, org_url: str, job_path: str, api_key: IllumioApiKey) -> str:
    """
    Poll an asynchronous job of the PCE until it is done and return the path of its result (a datafile).

    Raises:
        FwApiCallFailedError: If the job fails, names no result or does not finish in time.

    """
    url = base_url + job_path
    deadline = time.monotonic() + il_const.IL_JOB_TIMEOUT_SECONDS
    while time.monotonic() < deadline:
        response = call_pce(session, url, api_key)
        job = read_json_object(response, url, api_key)
        status = job.get("status")
        if status == il_const.IL_JOB_STATUS_DONE:
            result = as_json_object(job.get("result"))
            result_href = result.get("href") if result is not None else None
            if not isinstance(result_href, str):
                raise FwApiCallFailedError(f"Illumio job {url} is done, but names no result.")
            return get_org_path(result_href, org_url, base_url)
        if status == il_const.IL_JOB_STATUS_FAILED:
            raise FwApiCallFailedError(f"Illumio job {url} failed ({describe_answer(response, api_key)}).")
        time.sleep(get_poll_seconds(response))
    raise FwApiCallFailedError(f"Illumio job {url} did not finish within {il_const.IL_JOB_TIMEOUT_SECONDS} seconds.")


def read_collection_async(
    session: requests.Session, base_url: str, org_url: str, url: str, api_key: IllumioApiKey
) -> list[dict[str, Any]]:
    """
    Read a collection as asynchronous job: request it, wait for the job and read its datafile.

    Raises:
        FwApiCallFailedError: If the job cannot be started or fails, or the datafile holds fewer or more objects than
            the PCE names as its total.

    """
    response = call_pce(session, url, api_key, headers=il_const.IL_ASYNC_PREFER_HEADER)
    location = response.headers.get("Location", "")
    if response.status_code != HTTP_STATUS_ACCEPTED or location == "":
        raise FwApiCallFailedError(
            f"Illumio PCE did not start an asynchronous job for {url} ({describe_answer(response, api_key)})."
        )
    result_path = wait_for_job(session, base_url, org_url, get_org_path(location, org_url, base_url), api_key)
    result_url = base_url + result_path
    result_response = call_pce(session, result_url, api_key)
    objects = read_json_list(result_response, result_url, api_key)
    total = get_total_count(result_response)
    if total is not None and total != len(objects):
        raise FwApiCallFailedError(
            f"Illumio job result {result_url} for {url} holds {len(objects)} of {total} objects."
        )
    return objects


def get_collection(
    session: requests.Session, base_url: str, org_url: str, path: str, api_key: IllumioApiKey
) -> list[dict[str, Any]]:
    """
    Read all objects of a collection of the org, named by its path in the org, e.g. /labels.

    A synchronous GET returns at most IL_SYNC_MAX_RESULTS objects. If the PCE names a larger total (X-Total-Count),
    the collection is read again as asynchronous job, whose result holds all objects.

    Raises:
        FwApiCallFailedError: If a call fails or the objects read do not match the total.

    """
    url = org_url + path
    response = call_pce(session, url, api_key, params={"max_results": il_const.IL_SYNC_MAX_RESULTS})
    objects = read_json_list(response, url, api_key)
    total = get_total_count(response)
    if not needs_async_read(len(objects), total):
        return objects
    FWOLogger.info(
        f"Illumio collection {url} holds {total or 'more than ' + str(len(objects))} objects, reading it as job"
    )
    return read_collection_async(session, base_url, org_url, url, api_key)


def get_active_policy_version(
    session: requests.Session, base_url: str, org_url: str, api_key: IllumioApiKey
) -> int | None:
    """Return the version of the active policy, the highest provisioned policy version; None before the first."""
    versions = get_collection(session, base_url, org_url, il_const.IL_POLICY_VERSIONS_ENDPOINT, api_key)
    numbers = [version["version"] for version in versions if isinstance(version.get("version"), int)]
    return max(numbers) if numbers else None


def get_pending_changes(session: requests.Session, org_url: str, api_key: IllumioApiKey) -> dict[str, Any]:
    """Return the draft changes that are not provisioned yet, per object type; empty if there are none."""
    url = org_url + il_const.IL_PENDING_CHANGES_ENDPOINT
    return read_json_object(call_pce(session, url, api_key), url, api_key)


def get_native_config(base_url: str, api_key: IllumioApiKey, org_id: int) -> dict[str, Any]:
    """
    Connect to the PCE and read the native config of the org.

    Labels, label dimensions and workloads have no draft; label groups, IP lists, services and rule sets are read in the active
    policy, as only provisioned policy is enforced. A collection above the synchronous limit, typically the workloads,
    is read as asynchronous job.

    Returns:
        dict[str, Any]: The native config: org id, product version, active policy version, pending changes and the raw
            API objects per type.

    """
    org_url = get_org_url(base_url, org_id)
    active = il_const.IL_ACTIVE_POLICY_PATH
    with create_session(api_key) as session:
        product_version = get_product_version(session, base_url, api_key)
        check_org_access(session, base_url, org_id, api_key)
        native_config: dict[str, Any] = {
            "org_id": org_id,
            "product_version": product_version,
            "active_policy_version": get_active_policy_version(session, base_url, org_url, api_key),
            "pending_changes": get_pending_changes(session, org_url, api_key),
            "label_dimensions": get_collection(
                session, base_url, org_url, il_const.IL_LABEL_DIMENSIONS_ENDPOINT, api_key
            ),
            "labels": get_collection(session, base_url, org_url, il_const.IL_LABELS_ENDPOINT, api_key),
            "label_groups": get_collection(
                session, base_url, org_url, active + il_const.IL_LABEL_GROUPS_ENDPOINT, api_key
            ),
            "ip_lists": get_collection(session, base_url, org_url, active + il_const.IL_IP_LISTS_ENDPOINT, api_key),
            "services": get_collection(session, base_url, org_url, active + il_const.IL_SERVICES_ENDPOINT, api_key),
            "workloads": get_collection(session, base_url, org_url, il_const.IL_WORKLOADS_ENDPOINT, api_key),
            "rule_sets": get_collection(session, base_url, org_url, active + il_const.IL_RULE_SETS_ENDPOINT, api_key),
        }
    FWOLogger.debug(
        f"read Illumio PCE {base_url} version {product_version.get('long_display')}, org {org_id}, active policy "
        f"version {native_config['active_policy_version']}: {len(native_config['labels'])} labels, "
        f"{len(native_config['label_groups'])} label groups, {len(native_config['ip_lists'])} IP lists, "
        f"{len(native_config['services'])} services, {len(native_config['workloads'])} workloads, "
        f"{len(native_config['rule_sets'])} rule sets"
    )
    return native_config
