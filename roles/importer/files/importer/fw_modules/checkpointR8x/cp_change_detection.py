"""
Change detection for Check Point managements: decides whether an import has to run or can be skipped.

An import is skipped only when all of the following hold for every management to import (on a multi-domain
server the MDS itself and every domain whose import is enabled):
- it was imported before by a successful import, which is the last import that wrote its latest_config;
  this is the start of the change check, so imports that were skipped or failed never move it, and an import from
  a file, which may be older than the config on the management, removes it, so that the next import fetches it,
- that import is not older than FULL_IMPORT_INTERVAL (a periodic full import also covers changes that cannot be
  detected, e.g. a changed normalization after an upgrade of FWO),
- no gateway was changed in FWO since then: an enabled gateway without active rulebase links or a disabled gateway
  with active rulebase links needs an import,
- Check Point reports no changes (show-changes) since then in any of its domains; on a multi-domain server the
  Global domain is checked as well. CLOCK_SKEW_MARGIN is subtracted from the start, so that a management clock
  behind the FWO clock does not hide a change.
Whenever one of these cannot be determined (e.g. a failed or incomplete answer of the FWO API or of Check Point),
the import runs. A requested shutdown is passed on instead, so that the import ends without fetching the config.
"""

from __future__ import annotations

import re
from copy import deepcopy
from datetime import datetime, timedelta, timezone
from typing import TYPE_CHECKING, Any, cast

import fwo_const
import fwo_globals
from fw_modules.checkpointR8x import cp_getter
from fwo_api import FwoApi
from fwo_exceptions import FwoImporterError, ShutdownRequestedError
from fwo_log import FWOLogger

if TYPE_CHECKING:
    from fwo_api_call import FwoApiCall
    from model_controllers.management_controller import ManagementController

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

    for login_details, last_import_start in get_change_checks(managers, last_import_starts):
        raise_if_shutdown_requested()
        if has_firewall_changes(login_details, last_import_start - CLOCK_SKEW_MARGIN):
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


def has_firewall_changes(login_details: ManagementController, from_time: datetime) -> bool:
    """Return whether Check Point reports changes in the domain of the login details since from_time."""
    with cp_getter.api_session(login_details) as session_id:
        change_result = cp_getter.get_changes(session_id, login_details.hostname, str(login_details.port), from_time)
    if change_result != 0:  # -1 (could not be determined) also leads to an import
        FWOLogger.info(f"change detection - changes found in domain '{login_details.get_domain_string()}'")
        return True
    return False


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
