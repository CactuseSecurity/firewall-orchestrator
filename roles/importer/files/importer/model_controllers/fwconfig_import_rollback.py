import time
import traceback

import fwo_const
from fwo_api import FwoApi
from fwo_api_call import FwoApiCall
from fwo_log import FWOLogger
from models.import_state import ImportState


# this class is used for rolling back an import
class FwConfigImportRollback:
    # this function deletes all new entries added in this import
    # also resets all entries that have been marked removed
    # TODO: also take super management id into account as second option

    def rollback_current_import(self, import_state: ImportState, fwo_api_call: FwoApiCall) -> bool:
        """
        Rolls back the data of the current import and keeps its import_control row.

        A failed attempt is repeated once after a short pause. Returns whether the rollback succeeded.
        """
        rollback_mutation = FwoApi.get_graphql_code(
            [
                f"{fwo_const.GRAPHQL_QUERY_PATH}import/rollbackImportData.graphql",
                f"{fwo_const.GRAPHQL_QUERY_PATH}import/fragments/rollbackImportDataFields.graphql",
            ]
        )
        for attempt in range(1, fwo_const.ROLLBACK_ATTEMPTS + 1):
            if self._try_rollback(import_state, fwo_api_call, rollback_mutation):
                FWOLogger.info(f"import {import_state.import_id!s} has been rolled back successfully")
                return True
            if attempt < fwo_const.ROLLBACK_ATTEMPTS:
                FWOLogger.warning(
                    f"rollback of import {import_state.import_id!s} failed, "
                    f"retrying in {fwo_const.ROLLBACK_RETRY_DELAY_SECONDS}s"
                )
                time.sleep(fwo_const.ROLLBACK_RETRY_DELAY_SECONDS)
        return False

    @staticmethod
    def _try_rollback(import_state: ImportState, fwo_api_call: FwoApiCall, rollback_mutation: str) -> bool:
        mgm_id = import_state.mgm_details.mgm_id
        try:
            rollback_result = fwo_api_call.call(
                rollback_mutation, query_variables={"importIds": [import_state.import_id]}
            )
        except Exception:
            FWOLogger.exception(f"failed to rollback current import for mgm id {mgm_id!s}: {traceback.format_exc()!s}")
            return False
        if "errors" in rollback_result:
            FWOLogger.error(
                f"error while trying to roll back current import for mgm id {mgm_id!s}: {rollback_result['errors']!s}"
            )
            return False
        return True
