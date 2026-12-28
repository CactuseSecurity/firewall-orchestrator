from __future__ import annotations

# library for all FWORCH API calls in importer module
import datetime as dt
import json
import time
import traceback
from typing import TYPE_CHECKING, Any, cast

import fwo_const
from fwo_api import FwoApi
from fwo_exceptions import FwoApiFailedLockImportError, FwoApiFailureError, FwoApiWriteError
from fwo_log import FWOLogger
from query_analyzer import QueryAnalyzer

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from model_controllers.management_controller import ManagementController
    from models.fwconfig_normalized import FwConfigNormalized
    from models.import_state import ImportState

# NOTE: we cannot import ImportState(Controller) here due to circular refs


def is_import_lock_conflict(lock_result: dict[str, Any]) -> bool:
    """Return whether an import lock mutation failed because another import of the management is running."""
    errors: Any = lock_result.get("errors")
    if not isinstance(errors, list):
        return False
    return any(fwo_const.IMPORT_LOCK_INDEX_NAME in str(error) for error in cast("list[Any]", errors))


class FwoApiCall:
    def __init__(self, api: FwoApi):
        self.api = api
        self.query_info = {}
        self.query_analyzer = QueryAnalyzer()

    def get_mgm_ids(self, query_variables: dict[str, list[Any]] | None = None) -> list[int]:
        # a super manager imports its sub-managers (e.g. the domains of a Check Point MDS) in the same import, so only
        # the managements without a super manager are listed
        if query_variables is None:
            query_variables = {}
        mgm_query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "device/getManagementWithSubs.graphql"])
        result = self.api.call(mgm_query, query_variables=query_variables)
        if "data" in result and "management" in result["data"]:
            return [mgm["id"] for mgm in result["data"]["management"]]
        return []

    def get_config_value(self, key: str = "limit") -> str | None:
        query_variables: dict[str, str] = {"key": key}
        cfg_query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "config/getConfigValue.graphql"])

        try:
            result = self.api.call(cfg_query, query_variables=query_variables)
        except Exception:
            FWOLogger.error("fwo_api: failed to get config value for key " + key)
            return None

        if "data" in result and "config" in result["data"]:
            first_result = result["data"]["config"][0]
            if "config_value" in first_result:
                return first_result["config_value"]
        return None

    def get_config_values(self, key_filter: str = "limit") -> dict[str, str] | None:
        query_variables: dict[str, str] = {"keyFilter": key_filter + "%"}
        config_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "config/getConfigValuesByKeyFilter.graphql"]
        )

        try:
            result = self.api.call(config_query, query_variables=query_variables)
        except Exception:
            FWOLogger.error("fwo_api: failed to get config values for key filter " + key_filter)
            return None

        if "data" in result and "config" in result["data"]:
            result_array = result["data"]["config"]
            return {v["config_key"]: v["config_value"] for _, v in enumerate(result_array)}
        return None

    # this mgm field is used by mw dailycheck scheduler
    def log_import_attempt(self, mgm_id: int, successful: bool):
        now = dt.datetime.now(dt.timezone.utc).isoformat()
        query_variables: dict[str, Any] = {
            "mgmId": mgm_id,
            "timeStamp": now,
            "success": successful,
        }
        mgm_mutation = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/updateManagementLastImportAttempt.graphql"]
        )
        return self.api.call(mgm_mutation, query_variables=query_variables)

    def set_import_lock(
        self,
        mgm_details: ManagementController,
        is_initial_import: int,
        import_type_id: int = fwo_const.IMPORT_TYPE_RULE,
    ) -> int:
        import_id = -1
        mgm_id = mgm_details.mgm_id
        lock_result: dict[str, Any] = {}
        try:  # set import lock
            lock_mutation = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/addImportForMgm.graphql"])
            lock_result = self.api.call(
                lock_mutation,
                query_variables={
                    "mgmId": mgm_id,
                    "importTypeId": import_type_id,
                    "isInitialImport": is_initial_import,
                },
            )
            if lock_result["data"]["insert_import_control"]["returning"][0]["control_id"]:
                import_id = lock_result["data"]["insert_import_control"]["returning"][0]["control_id"]
            return import_id
        except Exception:
            if import_type_id == fwo_const.IMPORT_TYPE_RULE_HIT and is_import_lock_conflict(lock_result):
                # a running import holds the lock: the rule hits are refreshed with the next scheduled request
                FWOLogger.info(f"rule hit import - management id {mgm_id} is locked by another import, skipping")
                raise FwoApiFailedLockImportError(
                    f"fwo_api: failed to get rule hit import lock for management id {mgm_id}"
                ) from None
            FWOLogger.error(
                f"import_management - failed to get import lock for management id {mgm_id}: "
                f"{lock_result.get('errors', traceback.format_exc())!s}"
            )
            if import_id == -1:
                self.create_data_issue(
                    mgm_id=mgm_id,
                    severity=1,
                    description="failed to get import lock for management id " + str(mgm_id),
                )
                self.set_alert(
                    import_id=import_id,
                    title="import error",
                    mgm_id=mgm_id,
                    severity=1,
                    description="fwo_api: failed to get import lock",
                    source="import",
                    alert_code=15,
                    mgm_details=mgm_details,
                )
                raise FwoApiFailedLockImportError(
                    "fwo_api: failed to get import lock for management id " + str(mgm_id)
                ) from None
            return import_id

    def get_rule_hit_import_requests(self) -> set[int]:
        """Return the ids of all managements with a pending rule hit import request."""
        request_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/getRuleHitImportRequests.graphql"]
        )
        result = self.api.call(request_query, query_variables={})
        if "errors" in result:
            raise FwoApiFailureError(f"failed to get rule hit import requests: {result['errors']!s}")
        return {request["mgm_id"] for request in result["data"]["rule_hit_import_request"]}

    def delete_rule_hit_import_request(self, mgm_id: int) -> None:
        """Remove the pending rule hit import request of a management."""
        delete_mutation = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/deleteRuleHitImportRequest.graphql"]
        )
        result = self.api.call(delete_mutation, query_variables={"mgmId": mgm_id})
        if "errors" in result:
            raise FwoApiWriteError(
                f"failed to delete rule hit import request of management {mgm_id}: {result['errors']!s}"
            )

    def count_rule_changes_per_import(self, import_id: int):
        change_count_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/getRuleChangesPerImport.graphql"]
        )
        try:
            count_result = self.api.call(change_count_query, query_variables={"importId": import_id})
            rule_changes_in_import = int(count_result["data"]["changelog_rule_aggregate"]["aggregate"]["count"])
        except Exception as e:
            FWOLogger.exception(f"failed to count changes for import id {import_id!s}: {e!s}")
            rule_changes_in_import = 0
        return rule_changes_in_import

    def count_any_changes_per_import(self, import_id: int):
        change_count_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/getChangesPerImport.graphql"]
        )
        try:
            count_result = self.api.call(change_count_query, query_variables={"importId": import_id})
            changes_in_import = (
                int(count_result["data"]["changelog_object_aggregate"]["aggregate"]["count"])
                + int(count_result["data"]["changelog_service_aggregate"]["aggregate"]["count"])
                + int(count_result["data"]["changelog_user_aggregate"]["aggregate"]["count"])
                + int(count_result["data"]["changelog_rule_aggregate"]["aggregate"]["count"])
            )
        except Exception as e:
            FWOLogger.exception(f"failed to count changes for import id {import_id!s}: {e!s}")
            changes_in_import = 0
        return changes_in_import

    def unlock_import(self, import_state: ImportState, success: bool, import_errors: str | None = None) -> bool:
        """Stamps stop_time on the import_control row. Returns whether the row was actually stamped."""
        import_id = import_state.import_id
        mgm_id = import_state.mgm_details.mgm_id
        import_stats = import_state.stats

        try:
            query_variables: dict[str, Any] = {
                "importId": import_id,
                "success": success,
                "changesFound": import_stats.get_total_change_number() > 0,
                "policyChangesFound": import_stats.get_rule_change_number() > 0,
                "changeNumber": import_stats.get_security_relevant_rule_change_number(),
                "importErrors": import_errors,
            }

            unlock_mutation = FwoApi.get_graphql_code(
                [fwo_const.GRAPHQL_QUERY_PATH + "import/updateImportStopTime.graphql"]
            )

            unlock_result = self.api.call(unlock_mutation, query_variables=query_variables)
            if "errors" in unlock_result:
                raise FwoApiFailedLockImportError(unlock_result["errors"])
            affected_rows: int = unlock_result["data"]["update_import_control"]["affected_rows"]
        except Exception as e:
            FWOLogger.exception("failed to unlock import for management id " + str(mgm_id) + ": " + str(e))
            return False
        return affected_rows > 0

    #   currently temporarily only working with single chunk
    def import_json_config(
        self,
        import_state: ImportState,
        config: FwConfigNormalized,
        start_import: bool,
    ):
        import_mutation = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/addImportConfig.graphql"])

        try:
            query_vars: dict[str, Any] = {
                "debug_mode": FWOLogger.is_debug_level(1),
                "mgmId": import_state.mgm_details.mgm_id,
                "importId": import_state.import_id,
                "config": config,
                "start_import_flag": start_import,
            }
            import_result = self.api.call(import_mutation, query_variables=query_vars)
            # note: this will not detect errors in triggered stored procedure run
            if "errors" in import_result:
                FWOLogger.exception(
                    "fwo_api:import_json_config - error while writing importable config for mgm id "
                    + str(import_state.mgm_details.mgm_id)
                    + ": "
                    + str(import_result["errors"])
                )
            else:
                _ = import_result["data"]["insert_import_config"]["affected_rows"]
        except Exception:
            FWOLogger.exception(
                f"failed to write normalized config for mgm id {import_state.mgm_details.mgm_id!s}: {traceback.format_exc()!s}"
            )

    def delete_json_config_in_import_table(self, query_variables: dict[str, Any]):
        delete_mutation = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/deleteImportConfig.graphql"])
        try:
            delete_result = self.api.call(delete_mutation, query_variables=query_variables)
            _ = delete_result["data"]["delete_import_config"]["affected_rows"]
        except Exception:
            FWOLogger.exception("failed to delete config without changes")

    def get_error_string_from_imp_control(
        self, _: ImportStateController, query_variables: dict[str, Any]
    ) -> list[dict[str, Any]]:  # TYPING: confirm return type
        error_query = (
            "query getErrors($importId:bigint) { import_control(where:{control_id:{_eq:$importId}}) { import_errors } }"
        )
        return self.api.call(error_query, query_variables=query_variables)["data"]["import_control"]

    def create_data_issue(
        self,
        obj_name: str | None = None,
        mgm_id: int | None = None,
        dev_id: int | None = None,
        severity: int = 1,
        rule_uid: str | None = None,
        object_type: str | None = None,
        description: str | None = None,
        source: str = "import",
    ) -> None:
        if obj_name in {"all", "Original"}:
            return  # ignore resolve errors for enriched objects that are not in the native config

        create_data_issue_mutation = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "monitor/addLogEntry.graphql"]
        )

        query_variables: dict[str, Any] = {"source": source, "severity": severity}

        if dev_id is not None:
            query_variables.update({"devId": dev_id})
        if mgm_id is not None:
            query_variables.update({"mgmId": mgm_id})
        if obj_name is not None:
            query_variables.update({"objectName": obj_name})
        if object_type is not None:
            query_variables.update({"objectType": object_type})
        if rule_uid is not None:
            query_variables.update({"ruleUid": rule_uid})
        if description is not None:
            query_variables.update({"description": description})

        try:
            result = self.api.call(create_data_issue_mutation, query_variables=query_variables)
            changes = result["data"]["insert_log_data_issue"]["returning"]
            if len(changes) != 1:
                FWOLogger.warning(f"create_data_issue: unexpected result creating data issue: {json.dumps(result)}")
        except Exception as e:
            FWOLogger.error(f"failed to create log_data_issue: {json.dumps(query_variables)}: {e!s}")

    def set_alert(
        self,
        import_id: int | None = None,
        title: str | None = None,
        mgm_id: int | None = None,
        dev_id: int | None = None,
        severity: int | None = 1,
        json_data: dict[str, Any] | None = None,
        description: str | None = None,
        source: str = "import",
        user_id: int | None = None,
        ref_alert: str | None = None,
        alert_code: int | None = None,
        mgm_details: ManagementController | None = None,
    ):
        add_alert_mutation = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "monitor/addAlert.graphql"])

        query_variables = {"source": source}

        self._set_alert_build_query_vars(
            query_variables,
            dev_id,
            user_id,
            mgm_id,
            ref_alert,
            title,
            description,
            alert_code,
        )

        if json_data is None:
            json_data = {}
        if severity is not None:
            json_data.update({"severity": severity})
        if import_id is not None:
            json_data.update({"import_id": import_id})
        if mgm_details is not None:
            json_data.update({"mgm_name": mgm_details.name})
        query_variables.update({"jsonData": json.dumps(json_data)})

        try:
            import_result = self.api.call(add_alert_mutation, query_variables=query_variables)
            new_alert_id = import_result["data"]["insert_alert"]["returning"][0]["newIdLong"]
            if (
                alert_code is None or mgm_id is None
            ):  # WWS-CHECK: changed: "mgm_id is not None" -> "mgm_id is None" # TODO: review
                return

            # Acknowledge older alert for same problem on same management
            self.acknowledge_open_alerts(mgm_id, alert_code, keep_alert_id=new_alert_id)
        except Exception as e:
            FWOLogger.error(f"failed to create alert entry: {json.dumps(query_variables)}; exception: {e!s}")
            raise

    def acknowledge_open_alerts(self, mgm_id: int, alert_code: int, keep_alert_id: int = 0) -> None:
        """
        Acknowledge the open alerts of a management with the given code, e.g. once their cause is gone.

        Args:
            mgm_id: Management the alerts belong to.
            alert_code: Code of the alerts to acknowledge.
            keep_alert_id: Alert that stays open, e.g. the one just created; 0 acknowledges all.

        """
        get_alert_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "monitor/getAlertByManagement.graphql"]
        )
        ack_alert_mutation = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "monitor/updateAlert.graphql"])
        query_variables: dict[str, Any] = {"mgmId": mgm_id, "alertCode": alert_code, "currentAlertId": keep_alert_id}
        open_alerts = self.api.call(get_alert_query, query_variables=query_variables)
        if "data" not in open_alerts or "alert" not in open_alerts["data"]:
            return

        for alert in open_alerts["data"]["alert"]:
            if "alert_id" in alert:
                ack_variables: dict[str, Any] = {
                    "userId": 0,
                    "alertId": alert["alert_id"],
                    "ackTimeStamp": dt.datetime.now(dt.timezone.utc).isoformat(),
                }
                _ = self.api.call(ack_alert_mutation, query_variables=ack_variables)

    def _set_alert_build_query_vars(
        self,
        query_variables: dict[str, Any],
        dev_id: int | None,
        user_id: int | None,
        mgm_id: int | None,
        ref_alert: str | None,
        title: str | None,
        description: str | None,
        alert_code: int | None,
    ):
        if dev_id is not None:
            query_variables.update({"devId": dev_id})
        if user_id is not None:
            query_variables.update({"userId": user_id})
        if mgm_id is not None:
            query_variables.update({"mgmId": mgm_id})
        if ref_alert is not None:
            query_variables.update({"refAlert": ref_alert})
        if title is not None:
            query_variables.update({"title": title})
        if description is not None:
            query_variables.update({"description": description})
        if alert_code is not None:
            query_variables.update({"alertCode": alert_code})

    @staticmethod
    def truncate_import_error(import_error: str | None) -> str | None:
        """Keeps persisted import errors short enough to stay readable in the monitoring table."""
        if import_error is None or len(import_error) <= fwo_const.MAX_IMPORT_ERROR_LENGTH:
            return import_error
        return import_error[: fwo_const.MAX_IMPORT_ERROR_LENGTH] + " [truncated]"

    @staticmethod
    def is_lock_conflict(import_state: ImportState, exception: BaseException) -> bool:
        """Returns whether the run failed because another import holds the lock of its management."""
        return isinstance(exception, FwoApiFailedLockImportError) and import_state.import_id <= 0

    def set_import_errors(self, import_state: ImportState, import_errors: str | None) -> None:
        """Writes the error text of an import that keeps its lock, without stamping its stop_time."""
        try:
            errors_mutation = FwoApi.get_graphql_code(
                [fwo_const.GRAPHQL_QUERY_PATH + "import/updateImportErrors.graphql"]
            )
            result = self.api.call(
                errors_mutation, query_variables={"importId": import_state.import_id, "importErrors": import_errors}
            )
            if "errors" in result:
                raise FwoApiWriteError(str(result["errors"]))
        except Exception:
            FWOLogger.exception(f"failed to write the errors of import {import_state.import_id!s}")

    def complete_import(self, import_state: ImportState, exception: BaseException | None = None) -> bool:
        """
        Finishes the import. Returns whether the import_control row was stamped (lock released).

        If the data of the failed import could not be rolled back, the row is not stamped: it keeps the
        import lock, so that no later import builds on the partial data, and the ui offers its rollback.
        Its error text is written all the same, so that the import status page shows why.

        A run that did not get the import lock was already reported by set_import_lock (data issue and
        alert 15). It raises no import error alert, which would acknowledge the open alert of the import
        holding the lock, e.g. the one about its failed rollback.
        """
        if not import_state.responsible_for_importing:
            return True

        try:
            self.log_import_attempt(import_state.mgm_details.mgm_id, successful=exception is None)
        except Exception:
            FWOLogger.error("error while trying to log import attempt")

        exception_message: str | None = None
        if exception is not None:
            # prefer a custom .message but always fall back to str(exception) so the failure reason is never lost
            failure_reason: str = str(getattr(exception, "message", None) or exception)
            if import_state.rollback_failed:
                failure_reason += fwo_const.ROLLBACK_FAILED_NOTE
            exception_message = failure_reason

        import_unlocked = False
        if import_state.rollback_failed:
            self.set_import_errors(import_state, self.truncate_import_error(exception_message))
        else:
            import_unlocked = self.unlock_import(
                import_state, success=exception is None, import_errors=self.truncate_import_error(exception_message)
            )

        import_result = (
            "import_management: import no. "
            + str(import_state.import_id)
            + " for management "
            + import_state.mgm_details.name
            + " (id="
            + str(import_state.mgm_details.mgm_id)
            + ")"
            + str(" threw errors," if exception is not None else " successful,")
            + " total change count: "
            + str(import_state.stats.get_total_change_number())
            + ", rule change count: "
            + str(import_state.stats.get_rule_change_number())
            + ", security-relevant rule change count: "
            + str(import_state.stats.get_security_relevant_rule_change_number())
            + ", duration: "
            + str(int(time.time()) - import_state.start_time)
            + "s"
        )

        if import_state.stats.get_change_details() != {} and exception is None:
            import_result += ", change details: " + str(import_state.stats.get_change_details())

        if exception is not None and not self.is_lock_conflict(import_state, exception):
            self.create_data_issue(severity=1, description=exception_message)
            self.set_alert(
                import_id=import_state.import_id,
                title="import error",
                mgm_id=import_state.mgm_details.mgm_id,
                severity=2,
                description=exception_message,
                source="import",
                alert_code=fwo_const.ALERT_CODE_IMPORT_ERROR_UNSPECIFIC,
                mgm_details=import_state.mgm_details,
            )

        # the error message is logged unchanged, in the form in which it was redacted
        error_text = f", ERRORS: {exception_message}" if exception_message is not None else ""
        FWOLogger.info(import_result.encode().decode("unicode_escape") + error_text)

        return import_unlocked

    def get_last_complete_import(self, query_vars: dict[str, Any]) -> tuple[int, str]:
        mgm_query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/getLastCompleteImport.graphql"])
        last_full_import_date: str = ""
        last_full_import_id: int = 0
        try:
            past_details = self.api.call(mgm_query, query_variables=query_vars)
            if len(past_details["data"]["import_control"]) > 0:
                last_full_import_date = past_details["data"]["import_control"][0]["start_time"]
                last_full_import_id = past_details["data"]["import_control"][0]["control_id"]
        except Exception as _:
            FWOLogger.error(
                f"error while getting past import details for mgm {query_vars!s}: {traceback.format_exc()!s}"
            )
            raise

        return last_full_import_id, last_full_import_date

    def call(
        self,
        query: str,
        query_variables: dict[str, list[Any] | Any] | None = None,
        analyze_payload: bool = False,
    ) -> dict[str, Any]:
        return self.api.call(query, query_variables, analyze_payload)
