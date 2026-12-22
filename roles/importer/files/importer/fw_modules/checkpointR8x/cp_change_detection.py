"""
Change detection for Check Point managements: decides whether an import has to run or can be skipped.

An import is skipped only when all of the following hold for every management to import (on a multi-domain
server the MDS itself and every domain whose import is enabled):
- it was imported before by a successful import, which is the last import that wrote its latest_config;
  this is the start of the change check, so imports that were skipped or failed never move it, and an import from
  a file, which may be older than the config on the management, and a clearing import, which writes an empty config,
  remove it, so that the next import fetches the config,
- that import is not older than FULL_IMPORT_INTERVAL (a periodic full import also covers changes that cannot be
  detected, e.g. a changed normalization after an upgrade of FWO),
- no gateway was changed in FWO since then: an enabled gateway without active rulebase links or a disabled gateway
  with active rulebase links needs an import,
- Check Point reports no changes (show-changes) since then in any of its domains; on a multi-domain server the
  Global domain is checked as well. CLOCK_SKEW_MARGIN is subtracted from the start, so that a management clock
  behind the FWO clock does not hide a change.
Whenever one of these cannot be determined (e.g. a failed or incomplete answer of the FWO API or of Check Point),
the import runs. A requested shutdown is passed on instead, so that the import ends without fetching the config.

Answers of Check Point (seen with R81.20 and the MDS API 2.2.1) that the change check relies on:
- show-changes rejects a from-date with an offset; it reads a date without one in the time zone of the management,
  so the start is sent as wall-clock reading in the management time zone (the time zone of the imported management,
  as all domains of a multi-domain server run on its clock),
- no change since from-date is a failed task with NO_CHANGES_DESCRIPTION, not a task with an empty list,
- in a domain with fewer than two published sessions (often the MDS level and the Global domain) show-changes starts
  no task; the last published session decides then. When Check Point finds none, its answer is the same as when the
  permission profile hides it, so a first publication could go unseen: the import runs (on the MDS level, which has no
  published session, this means that a multi-domain server is always imported).
"""

from __future__ import annotations

import json
import re
import time
from copy import deepcopy
from datetime import datetime, timedelta, timezone
from typing import TYPE_CHECKING, Any, TypeAlias, cast
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

import fwo_const
import fwo_globals
from fw_modules.checkpointR8x import cp_getter
from fwo_api import FwoApi
from fwo_exceptions import FwoImporterError, ShutdownRequestedError
from fwo_log import FWOLogger

if TYPE_CHECKING:
    from fwo_api_call import FwoApiCall
    from model_controllers.management_controller import ManagementController

# a JSON object of a Check Point answer
JsonObject: TypeAlias = dict[str, Any]

# results of a change check in one domain
CHANGES_FOUND = 1
NO_CHANGES = 0
CHANGES_UNDETERMINED = -1
# status values of a Check Point task
STATUS_IN_PROGRESS = "in progress"
STATUS_SUCCEEDED = "succeeded"
STATUS_FAILED = "failed"
# progress description of the failed show-changes task that means: no changes since from-date
NO_CHANGES_DESCRIPTION = "Unable to build the diff reply"
# message of show-changes in a domain with fewer than two published sessions, which starts no task then
TOO_FEW_SESSIONS_MESSAGE = "minimum of two published sessions"
# code of show-last-published-session when no published session is found or the permission profile hides it
OBJECT_NOT_FOUND_CODE = "generic_err_object_not_found"
# from-date format of show-changes, which rejects an offset
CHECK_POINT_DATE_FORMAT = "%Y-%m-%dT%H:%M:%S"
TASK_POLL_START_SECONDS = 1
TASK_POLL_INCREASE_SECONDS = 2
TASK_POLL_MAX_SECONDS = 40
MILLISECONDS_PER_SECOND = 1000
CLOCK_SKEW_MARGIN = timedelta(minutes=10)
FULL_IMPORT_INTERVAL = timedelta(hours=24)
GLOBAL_DOMAIN_NAME = "Global"
CHANGE_DETECTION_STATE_QUERY = "import/getChangeDetectionState.graphql"
IMPORT_START_TIMES_QUERY = "import/getSuccessfulImportStartTimes.graphql"
# fractional seconds of an ISO timestamp, which datetime.fromisoformat of Python 3.10 only reads with 3 or 6 digits
FRACTION_PATTERN = re.compile(r"^(?P<base>[^.]*T\d{2}:\d{2}:\d{2})(?:\.(?P<fraction>\d+))?(?P<offset>.*)$")
MICROSECOND_DIGITS = 6


def has_changes_since_last_import(
    managers: list[ManagementController], api_call: FwoApiCall, now: datetime | None = None
) -> bool:
    """
    Return whether the managements have to be imported.

    Args:
        managers: The managements of this import, the super manager first; managements whose import is disabled
            are left out by the caller.
        api_call: FWO API access of the import.
        now: Current instant, for tests.

    Returns:
        False only if the import can be skipped, see the module description.

    """
    try:
        return detect_changes(managers, api_call, now or datetime.now(timezone.utc))
    except ShutdownRequestedError:
        raise
    except Exception as error:
        # the FWO API wraps a shutdown signal that arrives during a query into an error of its own
        raise_if_shutdown_requested()
        FWOLogger.warning(
            f"change detection - changes could not be determined, importing: {type(error).__name__}: {error}"
        )
        return True


def detect_changes(managers: list[ManagementController], api_call: FwoApiCall, current_time: datetime) -> bool:
    """Return whether the managements have to be imported; raises when this cannot be determined."""
    last_import_starts = get_last_import_starts(managers, api_call)
    for manager in managers:
        last_import_start = last_import_starts.get(manager.mgm_id)
        if last_import_start is None:
            FWOLogger.info(f"change detection - no complete import of management {manager.name} found, importing")
            return True
        if current_time - last_import_start > FULL_IMPORT_INTERVAL:
            FWOLogger.info(f"change detection - last import of management {manager.name} is due for renewal")
            return True

    # the domains of a multi-domain server run on its clock; their own management details carry no time zone
    zone_name = managers[0].management_time_zone
    for login_details, last_import_start in get_change_checks(managers, last_import_starts):
        raise_if_shutdown_requested()
        if has_firewall_changes(login_details, last_import_start - CLOCK_SKEW_MARGIN, zone_name):
            return True
    return False


def raise_if_shutdown_requested() -> None:
    """End the change detection when a shutdown was requested, so that the import is not started."""
    if fwo_globals.shutdown_requested:
        raise ShutdownRequestedError("shutdown requested during change detection")


def get_last_import_starts(managers: list[ManagementController], api_call: FwoApiCall) -> dict[int, datetime]:
    """
    Return the start of the last import per management id.

    Managements that need an import because of a change in FWO, or whose last import is unknown, are left out.
    """
    mgm_ids = [manager.mgm_id for manager in managers]
    state = call_api(api_call, CHANGE_DETECTION_STATE_QUERY, {"mgmIds": mgm_ids})
    changed_mgm_ids = get_mgm_ids_with_changed_gateways(get_result_list(state, "device"))
    import_id_per_mgm_id: dict[int, int] = {
        entry["mgm_id"]: entry["import_id"]
        for entry in get_result_list(state, "latest_config")
        if entry["mgm_id"] not in changed_mgm_ids
    }
    if len(import_id_per_mgm_id) == 0:
        return {}

    import_ids = sorted(set(import_id_per_mgm_id.values()))
    imports = get_result_list(call_api(api_call, IMPORT_START_TIMES_QUERY, {"importIds": import_ids}), "import_control")
    start_per_import_id = {entry["control_id"]: parse_db_instant(entry["start_time"]) for entry in imports}
    return {
        mgm_id: start_per_import_id[import_id]
        for mgm_id, import_id in import_id_per_mgm_id.items()
        if import_id in start_per_import_id
    }


def get_mgm_ids_with_changed_gateways(devices: list[dict[str, Any]]) -> set[int]:
    """Return the ids of the managements with a gateway whose import setting does not match its rulebase links."""
    changed_mgm_ids: set[int] = set()
    for device in devices:
        has_active_links = device["active_rulebase_links"]["aggregate"]["count"] > 0
        is_imported = not device["do_not_import"]
        if has_active_links != is_imported:
            FWOLogger.debug(
                f"change detection - gateway {device['dev_name']} ({device['dev_id']}) is "
                + ("imported but has no rulebase links" if is_imported else "not imported but has rulebase links")
            )
            changed_mgm_ids.add(device["mgm_id"])
    return changed_mgm_ids


def get_change_checks(
    managers: list[ManagementController], last_import_starts: dict[int, datetime]
) -> list[tuple[ManagementController, datetime]]:
    """
    Return the domains to check for changes, as login details with the start of the change check.

    A super manager is checked on its own level and in the Global domain, each other management in its domain.
    """
    change_checks: list[tuple[ManagementController, datetime]] = []
    for manager in managers:
        last_import_start = last_import_starts[manager.mgm_id]
        change_checks.append((manager, last_import_start))
        if manager.is_super_manager:
            global_domain_details = deepcopy(manager)
            global_domain_details.domain_name = GLOBAL_DOMAIN_NAME
            global_domain_details.domain_uid = GLOBAL_DOMAIN_NAME
            change_checks.append((global_domain_details, last_import_start))
    return change_checks


def has_firewall_changes(login_details: ManagementController, from_time: datetime, zone_name: str) -> bool:
    """
    Return whether Check Point reports changes in the domain of the login details since from_time.

    Args:
        login_details: Login details of the domain to check.
        from_time: Start of the change check.
        zone_name: Time zone of the management clock.

    """
    with cp_getter.api_session(login_details) as session_id:
        change_result = get_changes(session_id, login_details.build_fw_api_string(), from_time, zone_name)
    if change_result != NO_CHANGES:  # CHANGES_UNDETERMINED also leads to an import
        FWOLogger.info(f"change detection - changes found in domain '{login_details.get_domain_string()}'")
        return True
    return False


def get_changes(sid: str, base_url: str, from_time: datetime, zone_name: str) -> int:
    """
    Return whether Check Point reports changes since from_time in the domain of the session.

    Args:
        sid: Session of the domain.
        base_url: Base url of the management API.
        from_time: Start of the change check.
        zone_name: Time zone of the management clock, in which Check Point reads the start.

    Returns:
        CHANGES_FOUND, NO_CHANGES or CHANGES_UNDETERMINED.

    """
    payload = {"from-date": management_wall_clock(from_time, zone_name), "details-level": "uid"}
    FWOLogger.debug("show-changes payload: " + json.dumps(payload))
    response = cp_getter.cp_api_call(base_url, "show-changes", payload, sid)
    task_id = response.get("task-id")
    if isinstance(task_id, str):
        return process_changes_task(base_url, {"task-id": task_id}, sid)

    message = str(response.get("message", ""))
    if TOO_FEW_SESSIONS_MESSAGE in message:
        return get_changes_from_last_published_session(base_url, sid, from_time)
    FWOLogger.warning(
        f"show-changes - no task started ({response.get('code')}: {message}) -> changes could not be determined"
    )
    return CHANGES_UNDETERMINED


def management_wall_clock(instant: datetime, zone_name: str) -> str:
    """
    Return the instant as reading of the management clock, in the from-date format of show-changes.

    A reading that occurs twice (when daylight saving time ends) is moved back until its later occurrence is not
    after the instant either: the change check may start too early, never too late.

    Raises:
        FwoImporterError: The time zone is unknown.

    """
    try:
        zone = ZoneInfo(zone_name)
    except (ZoneInfoNotFoundError, ValueError) as error:
        raise FwoImporterError(f"unknown management time zone {zone_name!r}") from error

    reading = instant.astimezone(zone).replace(tzinfo=None, microsecond=0)
    # aware datetimes of the same zone compare without their fold, so both occurrences are compared in UTC
    later_occurrence = reading.replace(tzinfo=zone, fold=1).astimezone(timezone.utc)
    if later_occurrence > instant:
        reading -= later_occurrence - instant
    return reading.strftime(CHECK_POINT_DATE_FORMAT)


def get_changes_from_last_published_session(base_url: str, sid: str, from_time: datetime) -> int:
    """
    Return whether the last published session of the domain is not older than from_time.

    Used where show-changes needs two published sessions. Only a published session with its publish time is a
    conclusive answer: Check Point gives the same answer when there is no published session and when the permission
    profile hides it, so that answer cannot rule out changes.
    """
    response = cp_getter.cp_api_call(base_url, "show-last-published-session", {}, sid)
    raw_publish_time: Any = response.get("publish-time")
    publish_time = cast("JsonObject", raw_publish_time) if isinstance(raw_publish_time, dict) else {}
    posix_milliseconds = publish_time.get("posix")
    if isinstance(posix_milliseconds, int):
        published_at = datetime.fromtimestamp(posix_milliseconds / MILLISECONDS_PER_SECOND, tz=timezone.utc)
        if published_at >= from_time:
            FWOLogger.debug(f"last published session at {published_at.isoformat()} -> changes found")
            return CHANGES_FOUND
        return NO_CHANGES
    if response.get("code") == OBJECT_NOT_FOUND_CODE:
        FWOLogger.info(
            "show-last-published-session - no published session visible (none or hidden by the permission profile) "
            "-> changes could not be determined"
        )
        return CHANGES_UNDETERMINED
    FWOLogger.warning(
        f"show-last-published-session - unexpected answer ({response.get('code')}: {response.get('message')}) "
        "-> changes could not be determined"
    )
    return CHANGES_UNDETERMINED


def process_changes_task(base_url: str, task_id: dict[str, Any], sid: str) -> int:
    """Wait for the show-changes task and return its result (CHANGES_FOUND, NO_CHANGES or CHANGES_UNDETERMINED)."""
    sleeptime = TASK_POLL_START_SECONDS
    status = STATUS_IN_PROGRESS

    while status == STATUS_IN_PROGRESS:
        time.sleep(sleeptime)
        tasks = cp_getter.cp_api_call(base_url, "show-task", task_id, sid)

        if "tasks" not in tasks:
            FWOLogger.error("no tasks in task response")
            return CHANGES_UNDETERMINED

        for task in tasks["tasks"]:
            status, result = process_single_task(task)
            if status != STATUS_IN_PROGRESS:
                return result

        sleeptime += TASK_POLL_INCREASE_SECONDS
        if sleeptime > TASK_POLL_MAX_SECONDS:
            FWOLogger.error("task took too long, aborting")
            return CHANGES_UNDETERMINED

    return NO_CHANGES


def process_single_task(task: dict[str, Any]) -> tuple[str, int]:
    """Return the status of a show-changes task and its result."""
    FWOLogger.debug("task: " + json.dumps(task), 6)

    if "status" not in task:
        FWOLogger.error("no status in task")
        return STATUS_FAILED, CHANGES_UNDETERMINED

    status = task["status"]

    if STATUS_SUCCEEDED in status:
        return status, check_task_details_for_changes(task)
    if status == STATUS_FAILED:
        if NO_CHANGES_DESCRIPTION in str(task.get("progress-description", "")):
            FWOLogger.debug("show-changes - no changes since the start of the check")
            return status, NO_CHANGES
        # any other failure cannot rule out changes, so the import runs
        FWOLogger.info("show-changes - status: failed -> changes could not be determined")
        return status, CHANGES_UNDETERMINED
    if status == STATUS_IN_PROGRESS:
        FWOLogger.debug("status: in progress")
        return status, NO_CHANGES
    FWOLogger.error("unknown status: " + status)
    return STATUS_FAILED, CHANGES_UNDETERMINED


def check_task_details_for_changes(task: dict[str, Any]) -> int:
    """Check task details to see if changes were found."""
    # only a complete answer rules out changes, an incomplete one counts as undetermined, so the import runs
    raw_task_details: Any = task.get("task-details")
    task_details: list[Any] = cast("list[Any]", raw_task_details) if isinstance(raw_task_details, list) else []
    if len(task_details) == 0:
        FWOLogger.warning("show-changes - succeeded task without task details -> changes could not be determined")
        return CHANGES_UNDETERMINED
    for detail in task_details:
        detail_object: JsonObject = cast("JsonObject", detail) if isinstance(detail, dict) else {}
        # only a list of changes is an answer, an empty list the explicit answer that nothing changed
        if not isinstance(detail_object.get("changes"), list):
            FWOLogger.warning("show-changes - task detail without list of changes -> changes could not be determined")
            return CHANGES_UNDETERMINED
        if detail_object["changes"]:
            FWOLogger.debug("status: succeeded -> changes found")
            return CHANGES_FOUND
    FWOLogger.debug("status: succeeded -> but no changes found")
    return NO_CHANGES


def call_api(api_call: FwoApiCall, query_file: str, query_variables: dict[str, Any]) -> dict[str, Any]:
    """Run a query of the change detection and return its data."""
    query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + query_file])
    try:
        result = api_call.call(query, query_variables=query_variables)
    except Exception as error:
        raise FwoImporterError(f"query {query_file} failed: {type(error).__name__}") from error
    if "errors" in result or "data" not in result:
        raise FwoImporterError(f"query {query_file} failed: {result.get('errors')!s}")
    return result["data"]


def get_result_list(data: dict[str, Any], field: str) -> list[dict[str, Any]]:
    """Return a list field of a query result; a missing field is an incomplete answer, not an empty list."""
    entries = data.get(field)
    if not isinstance(entries, list):
        raise FwoImporterError(f"query result without field {field}")
    return cast("list[dict[str, Any]]", entries)


def parse_db_instant(value: str) -> datetime:
    """Parse a timestamptz value of the API; a value without an offset is taken as UTC."""
    normalized_value = value.strip().replace("Z", "+00:00")
    match = FRACTION_PATTERN.match(normalized_value)
    if match is None:
        raise FwoImporterError(f"unexpected timestamp format: {value}")
    fraction = (match.group("fraction") or "").ljust(MICROSECOND_DIGITS, "0")[:MICROSECOND_DIGITS]
    try:
        parsed = datetime.fromisoformat(f"{match.group('base')}.{fraction}{match.group('offset')}")
    except ValueError:
        raise FwoImporterError(f"unexpected timestamp format: {value}") from None
    if parsed.tzinfo is None:
        return parsed.replace(tzinfo=timezone.utc)
    return parsed
