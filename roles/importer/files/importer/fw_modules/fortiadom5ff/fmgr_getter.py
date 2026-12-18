from __future__ import annotations

# library for API get functions
import copy
import json
from typing import TYPE_CHECKING, Any

import fwo_globals
import requests
from fwo_const import FWO_HTTP_TIMEOUT, MAX_PAGINATION_PAGES
from fwo_exceptions import (
    FwApiCallFailedError,
    FwLoginFailedError,
    FwLogoutFailedError,
    FwoImporterError,
    FwoUnknownDeviceForManagerError,
)
from fwo_log import FWOLogger
from fwo_redaction import redact_sensitive_values

if TYPE_CHECKING:
    from models.management import Management


def api_call(url: str, command: str, json_payload: dict[str, Any], sid: str, method: str = "") -> dict[str, Any]:
    request_headers = {"Content-Type": "application/json"}
    # work on a copy, so that the session id never lands in a dict the caller keeps and may put into an error text
    json_payload = copy.deepcopy(json_payload)
    if sid != "":
        json_payload.update({"session": sid})
    if command != "":
        for p in json_payload["params"]:
            p.update({"url": command})
    if method == "":
        method = "get"
    json_payload.update({"method": method})

    r = requests.post(
        url,
        data=json.dumps(json_payload),
        headers=request_headers,
        verify=fwo_globals.verify_certs,
        timeout=FWO_HTTP_TIMEOUT,
    )
    result_json = r.json()
    # the payload carries the session token and, for the login, the password; both are redacted in every text,
    # which ends up in alerts and logs
    redacted_payload = json.dumps(redact_sensitive_values(json_payload), indent=2)
    if len(result_json.get("result") or []) == 0:
        raise FwApiCallFailedError(
            f"error while sending api_call to url {url!s} with payload {redacted_payload}, "
            f"response={json.dumps(redact_sensitive_values(result_json), indent=2)}"
        )
    FWOLogger.debug(f"api_call to url {url!s} with payload {redacted_payload}", 3)

    return result_json


def require_domain_name(domain_name: str | None, context: str) -> str:
    if not domain_name:
        raise FwoImporterError(f"Missing FortiManager ADOM domain name for {context}")
    return domain_name


def login(user: str, password: str, base_url: str) -> str | None:
    payload: dict[str, Any] = {
        "id": 1,
        "params": [
            {
                "data": [
                    {
                        "user": user,
                        "passwd": password,
                    }
                ]
            }
        ],
    }
    try:
        response = api_call(base_url, "sys/login/user", payload, "", method="exec")
    except Exception:
        raise FwLoginFailedError("FortiManager login ERROR: url=" + base_url) from None
    if "session" not in response:  # leaving out payload as it contains pwd
        raise FwLoginFailedError("FortiManager login ERROR (no sid): url=" + base_url) from None
    return response["session"]


def logout(v_url: str, sid: str, method: str = "exec") -> None:
    payload: dict[str, Any] = {"params": [{}]}

    response = api_call(v_url, "sys/logout", payload, sid, method=method)
    if (
        "result" in response
        and "status" in response["result"][0]
        and "code" in response["result"][0]["status"]
        and response["result"][0]["status"]["code"] == 0
    ):
        FWOLogger.debug("successfully logged out")
    else:
        raise FwLogoutFailedError(
            "fmgr_getter ERROR: did not get status code 0 when logging out, api call: url: " + str(v_url)
        )


def update_config_with_fortinet_api_call(
    config_json: list[dict[str, Any]],
    sid: str,
    api_base_url: str,
    api_path: str,
    result_name: str,
    payload: dict[str, Any] | None = None,
    options: list[Any] | None = None,
    limit: int = 150,
    method: str = "get",
):
    if options is None:
        options = []
    if payload is None:
        payload = {}
    offset = 0
    limit = int(limit)
    if limit < 1:
        raise FwoImporterError(f"invalid page size {limit} for fortinet api call {api_path}")
    returned_new_objects = True
    full_result: list[Any] = []
    pages_read = 0
    while returned_new_objects:
        if pages_read >= MAX_PAGINATION_PAGES:
            raise FwoImporterError(f"pagination of fortinet api call {api_path} exceeded {MAX_PAGINATION_PAGES} pages")
        payload = set_page_in_payload(payload, [offset, limit], options)
        result = fortinet_api_call(sid, api_base_url, api_path, payload=payload, method=method)
        pages_read += 1
        if len(result) > limit:
            raise FwoImporterError(
                f"fortinet api call {api_path} returned {len(result)} objects for a page of {limit}; the range was ignored"
            )
        full_result.extend(result)
        offset += limit
        if len(result) < limit:
            returned_new_objects = False

    full_result = parse_special_fortinet_api_results(result_name, full_result)

    config_json.append({"type": result_name, "data": full_result})


def set_page_in_payload(payload: dict[str, Any], page_range: list[int], options: list[Any]) -> dict[str, Any]:
    """Set the page range and the options of a paged fortinet api call in the first params entry of the payload."""
    if payload == {}:
        payload = {"params": [{"range": page_range}]}
    elif "params" in payload and len(payload["params"]) > 0:
        payload["params"][0].update({"range": page_range})

    if len(options) > 0:
        payload["params"][0].update({"option": options})
    return payload


def parse_special_fortinet_api_results(result_name: str, full_result: list[Any]) -> list[Any]:
    if result_name == "nw_obj_global_firewall/internet-service-basic":
        if len(full_result) > 0 and "response" in full_result[0] and "results" in full_result[0]["response"]:
            full_result = full_result[0]["response"]["results"]
        else:
            FWOLogger.warning(f"did not get expected results for {result_name} - setting to empty list")
            full_result = []
    return full_result


def fortinet_api_call(
    sid: str, api_base_url: str, api_path: str, payload: dict[str, Any] | None = None, method: str = "get"
) -> list[Any]:
    if payload is None:
        payload = {}
    if payload == {}:
        payload = {"params": [{}]}
    api_result = api_call(api_base_url, api_path, payload, sid, method=method)
    plain_result: dict[str, Any] = api_result["result"][0]
    if "data" in plain_result:
        result = plain_result["data"]
        if isinstance(
            result, dict
        ):  # code implicitly expects result to be a list, but some fmgr data results are dicts
            result: list[Any] = [result]
    else:
        result = []
    return result


def get_devices_from_manager(adom_mgm_details: Management, sid: str, fm_api_url: str) -> dict[str, Any]:
    device_vdom_dict: dict[str, dict[str, str]] = {}

    adom_name = require_domain_name(adom_mgm_details.domain_name, "device inventory")
    device_results = fortinet_api_call(sid, fm_api_url, "/dvmdb/adom/" + adom_name + "/device")
    for mgm_details_device in adom_mgm_details.devices:
        if not mgm_details_device["importDisabled"]:
            found_fmgr_device = False
            for fmgr_device in device_results:
                found_fmgr_device = parse_device_and_vdom(
                    fmgr_device, mgm_details_device, device_vdom_dict, found_fmgr_device
                )
            if not found_fmgr_device:
                raise FwoUnknownDeviceForManagerError(
                    "Could not find " + mgm_details_device["name"] + " in Fortimanager Config"
                ) from None

    return device_vdom_dict


def parse_device_and_vdom(
    fmgr_device: dict[str, Any],
    mgm_details_device: dict[str, Any],
    device_vdom_dict: dict[str, dict[str, str]],
    found_fmgr_device: bool,
) -> bool:
    if "vdom" in fmgr_device:
        for fmgr_vdom in fmgr_device["vdom"]:
            if mgm_details_device["name"] == fmgr_device["name"] + "_" + fmgr_vdom["name"]:
                found_fmgr_device = True
                if fmgr_device["name"] in device_vdom_dict:
                    device_vdom_dict[fmgr_device["name"]].update({fmgr_vdom["name"]: ""})
                else:
                    device_vdom_dict.update({fmgr_device["name"]: {fmgr_vdom["name"]: ""}})
    return found_fmgr_device


def get_policy_packages_from_manager(sid: str, fm_api_url: str, adom: str = "") -> list[Any]:
    url = "/pm/pkg/global" if adom == "" else "/pm/pkg/adom/" + adom
    return fortinet_api_call(sid, fm_api_url, url)
