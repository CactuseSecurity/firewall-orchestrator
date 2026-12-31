from typing import Protocol, cast
from unittest.mock import MagicMock

import common
import fwo_const
import fwo_globals
import pytest
from fwo_api import FwoApi
from fwo_api_call import FwoApiCall
from fwo_exceptions import FwoApiFailedLockImportError, FwoApiWriteError
from model_controllers.fwconfig_import_rollback import FwConfigImportRollback
from model_controllers.import_state_controller import ImportStateController
from pytest_mock import MockerFixture


class MockAssertions(Protocol):
    def assert_not_called(self) -> None: ...

    def assert_called_once(self) -> None: ...


IMPORT_ID = 42


class TestRollBackExceptionHandler:
    @pytest.fixture(autouse=True)
    def locked_import(self, import_state_controller: ImportStateController) -> None:
        # the handler only acts on an import that holds the lock
        import_state_controller.state.import_id = IMPORT_ID

    def test_genuine_failure_after_data_changes_keeps_import_record(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        import_state_controller.state.rollback_required = True
        mocker.patch.object(fwo_globals, "shutdown_requested", new=False)
        mock_rollback = mocker.patch("common.FwConfigImportRollback")

        # Act
        common.roll_back_exception_handler(import_state_controller, config_importer=MagicMock(), exc=Exception("boom"))

        # Assert
        cast("MockAssertions", mock_rollback.return_value.rollback_current_import).assert_called_once()
        cast("MockAssertions", import_state_controller.delete_import).assert_not_called()

    def test_failure_before_data_changes_deletes_import_record(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        import_state_controller.state.rollback_required = False
        mocker.patch.object(fwo_globals, "shutdown_requested", new=False)
        mocker.patch("common.FwConfigImportRollback")

        # Act
        common.roll_back_exception_handler(import_state_controller, config_importer=MagicMock(), exc=Exception("boom"))

        # Assert
        cast("MockAssertions", import_state_controller.delete_import).assert_called_once()

    def test_shutdown_after_data_changes_deletes_import_record(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        import_state_controller.state.rollback_required = True
        mocker.patch.object(fwo_globals, "shutdown_requested", new=True)
        mocker.patch("common.FwConfigImportRollback")

        # Act
        common.roll_back_exception_handler(import_state_controller, config_importer=MagicMock(), exc=Exception("boom"))

        # Assert
        cast("MockAssertions", import_state_controller.delete_import).assert_called_once()


class TestRollbackCurrentImport:
    def test_uses_data_only_mutation_with_import_id_list(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        import_state_controller.state.import_id = 99
        get_code = mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        fwo_api_call = cast("FwoApiCall", MagicMock(spec=FwoApiCall))
        fwo_api_call.call = MagicMock(return_value={"data": {}})

        # Act
        FwConfigImportRollback().rollback_current_import(
            import_state=import_state_controller.state, fwo_api_call=fwo_api_call
        )

        # Assert
        requested_files = get_code.call_args.args[0]
        assert requested_files[0].endswith("import/rollbackImportData.graphql")
        # the data statements live in a shared fragment, which has to travel with the operation
        assert requested_files[1].endswith("import/fragments/rollbackImportDataFields.graphql")
        fwo_api_call.call.assert_called_once()
        assert fwo_api_call.call.call_args.kwargs["query_variables"] == {"importIds": [99]}

    @staticmethod
    def _rollback_with_answers(
        mocker: MockerFixture, import_state_controller: ImportStateController, answers: list[object]
    ) -> tuple[bool, MagicMock, MagicMock]:
        mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        sleep = mocker.patch("model_controllers.fwconfig_import_rollback.time.sleep")
        fwo_api_call = cast("FwoApiCall", MagicMock(spec=FwoApiCall))
        call = MagicMock(side_effect=answers)
        fwo_api_call.call = call
        rolled_back = FwConfigImportRollback().rollback_current_import(
            import_state=import_state_controller.state, fwo_api_call=fwo_api_call
        )
        return rolled_back, call, sleep

    def test_reports_success(self, mocker: MockerFixture, import_state_controller: ImportStateController) -> None:
        rolled_back, call, sleep = self._rollback_with_answers(mocker, import_state_controller, [{"data": {}}])

        assert rolled_back is True
        call.assert_called_once()
        sleep.assert_not_called()

    def test_retries_once_after_an_exception(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        rolled_back, call, sleep = self._rollback_with_answers(
            mocker, import_state_controller, [ConnectionError("api unreachable"), {"data": {}}]
        )

        assert rolled_back is True
        assert call.call_count == fwo_const.ROLLBACK_ATTEMPTS
        sleep.assert_called_once_with(fwo_const.ROLLBACK_RETRY_DELAY_SECONDS)

    def test_reports_failure_when_every_attempt_returns_errors(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        errors = {"errors": [{"message": "database unavailable"}]}
        rolled_back, call, _ = self._rollback_with_answers(mocker, import_state_controller, [errors, errors])

        assert rolled_back is False
        assert call.call_count == fwo_const.ROLLBACK_ATTEMPTS


class TestUnlockImportPersistsErrors:
    def test_import_errors_forwarded_to_mutation_variables(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        import_state_controller.state.import_id = 42
        mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        api = MagicMock(spec=FwoApi)
        api.call = MagicMock(return_value={"data": {"update_import_control": {"affected_rows": 1}}})
        fwo_api_call = FwoApiCall(api)

        # Act
        fwo_api_call.unlock_import(import_state_controller.state, success=False, import_errors="boom")

        # Assert
        query_variables = api.call.call_args.kwargs["query_variables"]
        assert query_variables["importErrors"] == "boom"
        assert query_variables["success"] is False


class TestCompleteImportForwardsErrors:
    def test_exception_message_is_written_as_import_errors(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        unlock = mocker.patch.object(fwo_api_call, "unlock_import")
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        mocker.patch.object(fwo_api_call, "set_alert")

        # Act
        fwo_api_call.complete_import(import_state_controller.state, exception=Exception("boom"))

        # Assert
        unlock.assert_called_once()
        assert unlock.call_args.kwargs["success"] is False
        assert unlock.call_args.kwargs["import_errors"] == "boom"

    def test_successful_import_writes_no_import_errors(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        unlock = mocker.patch.object(fwo_api_call, "unlock_import")
        mocker.patch.object(fwo_api_call, "log_import_attempt")

        # Act
        fwo_api_call.complete_import(import_state_controller.state, exception=None)

        # Assert
        unlock.assert_called_once()
        assert unlock.call_args.kwargs["success"] is True
        assert unlock.call_args.kwargs["import_errors"] is None

    def test_empty_message_attribute_falls_back_to_str(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        unlock = mocker.patch.object(fwo_api_call, "unlock_import")
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        mocker.patch.object(fwo_api_call, "set_alert")

        class EmptyMessageError(Exception):
            message = None

        # Act
        fwo_api_call.complete_import(import_state_controller.state, exception=EmptyMessageError("boom"))

        # Assert
        # an exception with an empty/None .message must still forward the reason via str(exception)
        unlock.assert_called_once()
        assert unlock.call_args.kwargs["success"] is False
        assert unlock.call_args.kwargs["import_errors"] == "boom"


class TestCompleteImportAfterFailedRollback:
    """A failed import whose data could not be rolled back must keep the import lock."""

    @staticmethod
    def _complete_failed_import(
        mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> tuple[bool, MagicMock, MagicMock, MagicMock]:
        import_state_controller.state.rollback_failed = True
        fwo_api_call = FwoApiCall(MagicMock(spec=FwoApi))
        unlock = mocker.patch.object(fwo_api_call, "unlock_import", return_value=True)
        mocker.patch.object(fwo_api_call, "set_import_errors")
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        data_issue = mocker.patch.object(fwo_api_call, "create_data_issue")
        alert = mocker.patch.object(fwo_api_call, "set_alert")
        unlocked = fwo_api_call.complete_import(import_state_controller.state, exception=Exception("boom"))
        return unlocked, unlock, data_issue, alert

    def test_does_not_stamp_the_import(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        unlocked, unlock, _, _ = self._complete_failed_import(mocker, import_state_controller)

        assert unlocked is False
        unlock.assert_not_called()

    def test_names_the_failed_rollback_in_data_issue_and_alert(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        _, _, data_issue, alert = self._complete_failed_import(mocker, import_state_controller)

        expected = "boom" + fwo_const.ROLLBACK_FAILED_NOTE
        assert data_issue.call_args.kwargs["description"] == expected
        assert alert.call_args.kwargs["description"] == expected

    def test_writes_the_error_text_to_the_locked_import(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.rollback_failed = True
        fwo_api_call = FwoApiCall(MagicMock(spec=FwoApi))
        mocker.patch.object(fwo_api_call, "unlock_import")
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        mocker.patch.object(fwo_api_call, "set_alert")
        set_errors = mocker.patch.object(fwo_api_call, "set_import_errors")

        fwo_api_call.complete_import(import_state_controller.state, exception=Exception("boom"))

        # the import status page shows the reason right away, since the locked import is the last import
        set_errors.assert_called_once_with(import_state_controller.state, "boom" + fwo_const.ROLLBACK_FAILED_NOTE)


class TestSetImportErrors:
    def test_writes_the_errors_without_stamping_the_import(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        get_code = mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        api = MagicMock(spec=FwoApi)
        api.call = MagicMock(return_value={"data": {"update_import_control": {"affected_rows": 1}}})
        import_state_controller.state.import_id = IMPORT_ID

        FwoApiCall(api).set_import_errors(import_state_controller.state, "boom")

        assert get_code.call_args.args[0][0].endswith("import/updateImportErrors.graphql")
        assert api.call.call_args.kwargs["query_variables"] == {"importId": IMPORT_ID, "importErrors": "boom"}

    @pytest.mark.parametrize("failure", [{"errors": ["denied"]}, ConnectionError("api unreachable")])
    def test_logs_a_failed_write(
        self, failure: object, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        api = MagicMock(spec=FwoApi)
        api.call = MagicMock(side_effect=failure) if isinstance(failure, Exception) else MagicMock(return_value=failure)
        mock_exception = mocker.patch("fwo_api_call.FWOLogger.exception")

        FwoApiCall(api).set_import_errors(import_state_controller.state, "boom")

        assert "failed to write the errors of import" in mock_exception.call_args.args[0]


class TestCompleteImportOnLockConflict:
    """A run blocked by the lock of another import was reported by set_import_lock already."""

    @staticmethod
    def _complete(
        mocker: MockerFixture, import_state_controller: ImportStateController, exception: Exception
    ) -> tuple[MagicMock, MagicMock, MagicMock]:
        fwo_api_call = FwoApiCall(MagicMock(spec=FwoApi))
        mocker.patch.object(fwo_api_call, "unlock_import", return_value=False)
        attempt = mocker.patch.object(fwo_api_call, "log_import_attempt")
        data_issue = mocker.patch.object(fwo_api_call, "create_data_issue")
        alert = mocker.patch.object(fwo_api_call, "set_alert")
        fwo_api_call.complete_import(import_state_controller.state, exception=exception)
        return attempt, data_issue, alert

    def test_raises_no_import_error_alert(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.import_id = -1

        attempt, data_issue, alert = self._complete(
            mocker, import_state_controller, FwoApiFailedLockImportError("locked")
        )

        # an alert 14 would acknowledge the open alert of the import holding the lock
        alert.assert_not_called()
        data_issue.assert_not_called()
        attempt.assert_called_once()

    def test_other_errors_before_the_lock_still_raise_an_alert(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.import_id = -1

        _, data_issue, alert = self._complete(mocker, import_state_controller, ValueError("boom"))

        data_issue.assert_called_once()
        assert alert.call_args.kwargs["alert_code"] == fwo_const.ALERT_CODE_IMPORT_ERROR_UNSPECIFIC


class TestImportWithFailedRollback:
    def test_failed_import_whose_rollback_fails_stays_locked(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange: the import writes data, fails, and its rollback fails on every attempt
        def fail_after_writing(*_args: object) -> None:
            import_state_controller.state.import_id = IMPORT_ID
            import_state_controller.state.rollback_required = True
            raise FwoApiWriteError("boom")

        mocker.patch("common.fwo_signalling.register_signalling_handlers")
        mocker.patch.object(fwo_globals, "shutdown_requested", new=False)
        mocker.patch(
            "common.ServiceProvider"
        ).return_value.get_global_state.return_value.import_state = import_state_controller
        mocker.patch("common.FwConfigImport")
        mocker.patch("common._import_management", side_effect=fail_after_writing)
        mock_rollback = mocker.patch("common.FwConfigImportRollback")
        mock_rollback.return_value.rollback_current_import.return_value = False
        fwo_api_call = FwoApiCall(MagicMock(spec=FwoApi))
        unlock = mocker.patch.object(fwo_api_call, "unlock_import", return_value=True)
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        alert = mocker.patch.object(fwo_api_call, "set_alert")

        # Act
        common.import_management(3, fwo_api_call, limit=100, clear_management_data=False)

        # Assert: neither stamped nor removed, so the lock protects the partial data
        unlock.assert_not_called()
        cast("MockAssertions", import_state_controller.delete_import).assert_not_called()
        assert alert.call_args.kwargs["description"] == "boom" + fwo_const.ROLLBACK_FAILED_NOTE

    def test_next_cycle_blocked_by_the_lock_keeps_the_alert_open(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange: the next cycle finds the lock of the import whose rollback failed
        def blocked_by_lock(*_args: object) -> None:
            import_state_controller.state.import_id = -1
            raise FwoApiFailedLockImportError("fwo_api: failed to get import lock for management id 3")

        mocker.patch("common.fwo_signalling.register_signalling_handlers")
        mocker.patch.object(fwo_globals, "shutdown_requested", new=False)
        mocker.patch(
            "common.ServiceProvider"
        ).return_value.get_global_state.return_value.import_state = import_state_controller
        mocker.patch("common.FwConfigImport")
        mocker.patch("common._import_management", side_effect=blocked_by_lock)
        mock_rollback = mocker.patch("common.FwConfigImportRollback")
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        mocker.patch.object(fwo_api_call, "unlock_import", return_value=False)
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        acknowledge = mocker.patch.object(fwo_api_call, "acknowledge_open_alerts")

        # Act
        common.import_management(3, fwo_api_call, limit=100, clear_management_data=False)

        # Assert: no rollback, no alert, so the open alert about the failed rollback is not acknowledged
        mock_rollback.assert_not_called()
        api.call.assert_not_called()
        acknowledge.assert_not_called()
        cast("MockAssertions", import_state_controller.delete_import).assert_not_called()


class TestUnlockImportReportsLockRelease:
    """
    A kept import_control row whose stop_time was never stamped holds the per management import
    lock, so unlock_import has to report whether it really stamped the row.
    """

    @staticmethod
    def _build_api_call(mocker: MockerFixture, call_result: object) -> FwoApiCall:
        mocker.patch.object(FwoApi, "get_graphql_code", return_value="mutation")
        api = MagicMock(spec=FwoApi)
        if isinstance(call_result, Exception):
            api.call = MagicMock(side_effect=call_result)
        else:
            api.call = MagicMock(return_value=call_result)
        return FwoApiCall(api)

    def test_returns_true_when_row_was_stamped(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        fwo_api_call = self._build_api_call(mocker, {"data": {"update_import_control": {"affected_rows": 1}}})

        assert fwo_api_call.unlock_import(import_state_controller.state, success=False) is True

    def test_returns_false_when_no_row_was_stamped(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        fwo_api_call = self._build_api_call(mocker, {"data": {"update_import_control": {"affected_rows": 0}}})

        assert fwo_api_call.unlock_import(import_state_controller.state, success=False) is False

    def test_returns_false_when_api_is_unreachable(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        fwo_api_call = self._build_api_call(mocker, ConnectionError("api unreachable"))

        assert fwo_api_call.unlock_import(import_state_controller.state, success=False) is False

    def test_complete_import_propagates_failed_unlock(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        mocker.patch.object(fwo_api_call, "unlock_import", return_value=False)
        mocker.patch.object(fwo_api_call, "log_import_attempt")
        mocker.patch.object(fwo_api_call, "create_data_issue")
        mocker.patch.object(fwo_api_call, "set_alert")

        # Act / Assert - the caller needs this to drop the row and release the import lock
        assert fwo_api_call.complete_import(import_state_controller.state, exception=Exception("boom")) is False

    def test_complete_import_reports_success_when_unlocked(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # Arrange
        api = MagicMock(spec=FwoApi)
        fwo_api_call = FwoApiCall(api)
        mocker.patch.object(fwo_api_call, "unlock_import", return_value=True)
        mocker.patch.object(fwo_api_call, "log_import_attempt")

        # Act / Assert
        assert fwo_api_call.complete_import(import_state_controller.state, exception=None) is True


class TestTruncateImportError:
    def test_keeps_short_error_unchanged(self) -> None:
        assert FwoApiCall.truncate_import_error("short") == "short"

    def test_keeps_none(self) -> None:
        assert FwoApiCall.truncate_import_error(None) is None

    def test_truncates_long_traceback(self) -> None:
        long_error = "x" * (fwo_const.MAX_IMPORT_ERROR_LENGTH + 500)

        truncated = FwoApiCall.truncate_import_error(long_error)

        assert truncated is not None
        assert truncated.endswith(" [truncated]")
        assert len(truncated) == fwo_const.MAX_IMPORT_ERROR_LENGTH + len(" [truncated]")
