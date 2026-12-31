# pyright: reportPrivateUsage=false
from __future__ import annotations

from socket import gethostname
from typing import TYPE_CHECKING, Any, cast
from unittest.mock import MagicMock

import common
import fwo_globals
import pytest
from common import (
    get_config_from_api,
    get_config_top_level,
    get_module_package_name,
    handle_unexpected_exception,
    has_importer_module,
    import_from_file,
    import_management,
    release_kept_import_lock,
    roll_back_exception_handler,
    set_filename,
)
from fwo_exceptions import (
    FwLoginFailedError,
    FwoApiFailedLockImportError,
    FwoApiWriteError,
    FwoImporterError,
    FwoImporterErrorInconsistenciesError,
    ImportInterruptionError,
    ImportRecursionLimitReachedError,
    ShutdownRequestedError,
)
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController

if TYPE_CHECKING:
    from pathlib import Path

    from fwo_api_call import FwoApiCall
    from model_controllers.import_state_controller import ImportStateController
    from pytest_mock import MockerFixture

MGM_ID = 3
IMPORT_ID = 17
SUPPORTED_TYPE_NAME = "Guardicore Management"
SUPPORTED_TYPE_VERSION = "REST"
UNSUPPORTED_TYPE_NAME = "JUNOS"
UNSUPPORTED_TYPE_VERSION = "10-21"


def _mock(value: Any) -> MagicMock:
    return cast("MagicMock", value)


@pytest.fixture
def import_mocks(mocker: MockerFixture) -> dict[str, MagicMock]:
    mocker.patch("common.fwo_signalling.register_signalling_handlers")
    return {
        "inner": mocker.patch("common._import_management"),
        "rollback": mocker.patch("common.roll_back_exception_handler"),
        "shutdown": mocker.patch("common.handle_shutdown_exception"),
        "unexpected": mocker.patch("common.handle_unexpected_exception"),
        "config_importer": mocker.patch("common.FwConfigImport"),
    }


def _run_import_management(api_call: FwoApiCall) -> None:
    import_management(
        MGM_ID,
        api_call,
        limit=100,
        clear_management_data=False,
    )


class TestImportManagementExceptionHandling:
    def test_successful_import_completes_import(
        self,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
    ) -> None:
        _run_import_management(api_call)

        import_mocks["inner"].assert_called_once()
        _mock(api_call.complete_import).assert_called_once_with(import_state_controller.state, None)
        import_mocks["rollback"].assert_not_called()

    def test_login_failure_is_rolled_back_and_completed(
        self,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
    ) -> None:
        error = FwLoginFailedError("login failed")
        import_mocks["inner"].side_effect = error
        import_mocks["rollback"].return_value = False

        _run_import_management(api_call)

        # the rollback handler removes the record of an import that wrote no data, exactly once
        import_mocks["rollback"].assert_called_once()
        _mock(import_state_controller.delete_import).assert_not_called()
        _mock(api_call.complete_import).assert_called_once_with(import_state_controller.state, error)

    def test_early_failure_does_not_remove_the_deleted_record_again(
        self,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
        mocker: MockerFixture,
    ) -> None:
        import_mocks["inner"].side_effect = FwLoginFailedError("login failed")
        import_mocks["rollback"].return_value = False
        # the record is gone, so the stamp finds no row
        _mock(api_call.complete_import).return_value = False
        mock_warning = mocker.patch("common.FWOLogger.warning")

        _run_import_management(api_call)

        _mock(import_state_controller.delete_import).assert_not_called()
        mock_warning.assert_not_called()

    def test_kept_record_that_cannot_be_stamped_is_removed(
        self,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
    ) -> None:
        import_mocks["inner"].side_effect = FwoImporterError("write failed")
        import_mocks["rollback"].return_value = True
        _mock(api_call.complete_import).return_value = False

        _run_import_management(api_call)

        _mock(import_state_controller.delete_import).assert_called_once()

    def test_unexpected_error_with_kept_record_that_cannot_be_stamped_is_removed(
        self,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
    ) -> None:
        import_mocks["inner"].side_effect = ValueError("unexpected")
        import_mocks["unexpected"].return_value = True
        _mock(api_call.complete_import).return_value = False

        _run_import_management(api_call)

        _mock(import_state_controller.delete_import).assert_called_once()

    @pytest.mark.parametrize(
        "error", [ImportRecursionLimitReachedError("deep"), FwoImporterErrorInconsistenciesError("inconsistent")]
    )
    def test_consistency_errors_delete_import_without_rollback(
        self,
        error: Exception,
        import_mocks: dict[str, MagicMock],
        api_call: FwoApiCall,
        import_state_controller: ImportStateController,
    ) -> None:
        import_mocks["inner"].side_effect = error

        _run_import_management(api_call)

        _mock(import_state_controller.delete_import).assert_called_once()
        import_mocks["rollback"].assert_not_called()
        _mock(api_call.complete_import).assert_called_once_with(import_state_controller.state, error)

    @pytest.mark.parametrize("error", [KeyboardInterrupt(), ShutdownRequestedError("stop")])
    def test_shutdown_is_handled_and_reraised_without_completing(
        self, error: BaseException, import_mocks: dict[str, MagicMock], api_call: FwoApiCall
    ) -> None:
        import_mocks["inner"].side_effect = error

        with pytest.raises(type(error)):
            _run_import_management(api_call)

        import_mocks["shutdown"].assert_called_once()
        _mock(api_call.complete_import).assert_not_called()

    def test_interruption_during_shutdown_is_handled_as_shutdown(
        self, import_mocks: dict[str, MagicMock], api_call: FwoApiCall, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        monkeypatch.setattr(fwo_globals, "shutdown_requested", True)
        import_mocks["inner"].side_effect = ImportInterruptionError("interrupted")

        with pytest.raises(ImportInterruptionError):
            _run_import_management(api_call)

        import_mocks["shutdown"].assert_called_once()
        import_mocks["rollback"].assert_not_called()
        _mock(api_call.complete_import).assert_not_called()

    def test_interruption_without_shutdown_rolls_back_and_completes(
        self, import_mocks: dict[str, MagicMock], api_call: FwoApiCall, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        monkeypatch.setattr(fwo_globals, "shutdown_requested", False)
        import_mocks["inner"].side_effect = ImportInterruptionError("interrupted")

        with pytest.raises(ImportInterruptionError):
            _run_import_management(api_call)

        import_mocks["shutdown"].assert_not_called()
        import_mocks["rollback"].assert_called_once()
        _mock(api_call.complete_import).assert_called_once()

    @pytest.mark.parametrize("error", [FwoApiWriteError("write"), FwoImporterError("import")])
    def test_importer_errors_roll_back(
        self, error: Exception, import_mocks: dict[str, MagicMock], api_call: FwoApiCall
    ) -> None:
        import_mocks["inner"].side_effect = error

        _run_import_management(api_call)

        import_mocks["rollback"].assert_called_once()
        import_mocks["unexpected"].assert_not_called()

    def test_unexpected_errors_are_handled(self, import_mocks: dict[str, MagicMock], api_call: FwoApiCall) -> None:
        import_mocks["inner"].side_effect = ValueError("unexpected")

        _run_import_management(api_call)

        import_mocks["unexpected"].assert_called_once()

    def test_errors_during_completion_are_logged(
        self, import_mocks: dict[str, MagicMock], api_call: FwoApiCall, mocker: MockerFixture
    ) -> None:
        mock_error = mocker.patch("common.FWOLogger.error")
        _mock(api_call.complete_import).side_effect = FwoImporterError("complete failed")

        _run_import_management(api_call)

        assert "Error during import completion" in mock_error.call_args.args[0]
        assert import_mocks["inner"].called


class TestImportManagementInner:
    @pytest.fixture
    def inner_mocks(
        self, mocker: MockerFixture, import_state_controller: ImportStateController, tmp_path: Path
    ) -> dict[str, MagicMock]:
        state = import_state_controller.state
        state.mgm_details.importer_hostname = gethostname()
        state.mgm_details.device_type_name = SUPPORTED_TYPE_NAME
        state.mgm_details.device_type_version = SUPPORTED_TYPE_VERSION
        state.force_import = False
        state.is_initial_import = False
        _mock(import_state_controller.api_call.set_import_lock).return_value = IMPORT_ID
        mocker.patch("common.IMPORT_TMP_PATH", str(tmp_path / "import"))
        mocker.patch("common.ManagementController.build_gateway_list", return_value=[])
        return {
            "config_importer": mocker.patch("common.FwConfigImport").return_value,
            "get_config": mocker.patch("common.get_config_top_level"),
            "consistency": mocker.patch("common.FwConfigImportCheckConsistency"),
        }

    @staticmethod
    def _run(
        clear_management_data: bool = False, suppress_consistency_check: bool = False, file: str | None = None
    ) -> None:
        common._import_management(
            MGM_ID,
            file=file,
            limit=100,
            clear_management_data=clear_management_data,
            suppress_consistency_check=suppress_consistency_check,
        )

    def test_skips_disabled_management(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.mgm_details.import_disabled = True

        self._run()

        _mock(import_state_controller.api_call.set_import_lock).assert_not_called()
        inner_mocks["get_config"].assert_not_called()

    def test_skips_management_of_other_importer_host(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.mgm_details.importer_hostname = "other-importer-host"

        self._run()

        assert import_state_controller.state.responsible_for_importing is False
        inner_mocks["get_config"].assert_not_called()

    @staticmethod
    def _set_unsupported_device_type(import_state_controller: ImportStateController) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = UNSUPPORTED_TYPE_NAME
        mgm_details.device_type_version = UNSUPPORTED_TYPE_VERSION

    def test_skips_management_without_importer_module(
        self, mocker: MockerFixture, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        self._set_unsupported_device_type(import_state_controller)
        mock_info = mocker.patch("common.FWOLogger.info")

        self._run()

        _mock(import_state_controller.api_call.set_import_lock).assert_not_called()
        inner_mocks["get_config"].assert_not_called()
        assert "no importer module" in mock_info.call_args.args[0]

    def test_skips_generic_firewall_without_config_file(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = "Generic Firewall Management"
        mgm_details.device_type_version = "1.0"

        self._run()

        _mock(import_state_controller.api_call.set_import_lock).assert_not_called()
        inner_mocks["get_config"].assert_not_called()

    def test_imports_generic_firewall_from_config_uri(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = "Generic Firewall Management"
        mgm_details.device_type_version = "1.0"
        mgm_details.hostname = "https://configs.example.com/normalized_config.json"
        inner_mocks["get_config"].return_value = (False, MagicMock())

        self._run()

        inner_mocks["get_config"].assert_called_once()

    def test_imports_management_without_importer_module_from_file(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        self._set_unsupported_device_type(import_state_controller)
        inner_mocks["get_config"].return_value = (False, MagicMock())

        self._run(file="normalized_config.json")

        _mock(import_state_controller.api_call.set_import_lock).assert_called_once()
        inner_mocks["get_config"].assert_called_once()

    def test_imports_management_without_importer_module_from_config_uri(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        self._set_unsupported_device_type(import_state_controller)
        import_state_controller.state.mgm_details.hostname = "https://configs.example.com/normalized_config.json"
        inner_mocks["get_config"].return_value = (False, MagicMock())

        self._run()

        _mock(import_state_controller.api_call.set_import_lock).assert_called_once()
        inner_mocks["get_config"].assert_called_once()

    def test_clears_management_without_importer_module(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        self._set_unsupported_device_type(import_state_controller)

        self._run(clear_management_data=True)

        inner_mocks["config_importer"].clear_management.assert_called_once()

    def test_imports_management_without_importer_host(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.mgm_details.importer_hostname = ""
        inner_mocks["get_config"].return_value = (False, MagicMock())

        self._run()

        _mock(import_state_controller.api_call.set_import_lock).assert_called_once()
        inner_mocks["get_config"].assert_called_once()

    def test_imports_changed_config_and_checks_consistency(
        self, inner_mocks: dict[str, MagicMock], import_state_controller: ImportStateController, tmp_path: Path
    ) -> None:
        config = MagicMock()
        inner_mocks["get_config"].return_value = (True, config)

        self._run()

        assert import_state_controller.state.import_id == IMPORT_ID
        assert (tmp_path / "import").is_dir()
        config.store_full_normalized_config_to_file.assert_called_once_with(import_state_controller.state)
        inner_mocks["consistency"].return_value.check_fwconfig_managerlist_consistency.assert_called_once_with(config)
        inner_mocks["config_importer"].import_management_set.assert_called_once()

    def test_unchanged_config_is_not_imported(self, inner_mocks: dict[str, MagicMock]) -> None:
        config = MagicMock()
        inner_mocks["get_config"].return_value = (False, config)

        self._run()

        inner_mocks["config_importer"].import_management_set.assert_not_called()
        # the dump of the last fetched config is kept
        config.store_full_normalized_config_to_file.assert_not_called()

    def test_unchanged_config_keeps_the_normalized_config_dump(
        self,
        mocker: MockerFixture,
        inner_mocks: dict[str, MagicMock],
        import_state_controller: ImportStateController,
        tmp_path: Path,
    ) -> None:
        mocker.patch("model_controllers.fwconfigmanagerlist_controller.IMPORT_TMP_PATH", str(tmp_path))
        mocker.patch("model_controllers.fwconfigmanagerlist_controller.FWOLogger.is_debug_level", return_value=True)
        dump = tmp_path / f"mgm_id_{import_state_controller.state.mgm_details.mgm_id}_config_normalized.json"
        dump.write_text("last fetched config")
        inner_mocks["get_config"].return_value = (False, FwConfigManagerListController.generate_empty_config())

        self._run()

        assert dump.read_text() == "last fetched config"

    def test_import_does_not_delete_old_imports(self, inner_mocks: dict[str, MagicMock]) -> None:
        """Deleting import_control rows cascades into rules and objects still in use, so no import may do it."""
        inner_mocks["get_config"].return_value = (True, MagicMock())

        self._run()

        deleting_calls = [call for call in inner_mocks["config_importer"].mock_calls if "delete" in call[0]]
        assert deleting_calls == []

    def test_clearing_import_skips_consistency_check_on_request(self, inner_mocks: dict[str, MagicMock]) -> None:
        self._run(clear_management_data=True, suppress_consistency_check=True)

        inner_mocks["config_importer"].clear_management.assert_called_once()
        inner_mocks["get_config"].assert_not_called()
        inner_mocks["consistency"].assert_not_called()
        inner_mocks["config_importer"].import_management_set.assert_called_once()


class TestReleaseKeptImportLock:
    @pytest.mark.parametrize(
        ("record_kept", "unlocked", "rollback_failed"),
        [
            (False, False, False),  # failure before data was written: the record is already deleted
            (True, True, False),  # kept record was stamped: the lock is released
            (True, False, True),  # rollback failed: the lock protects the partial data on purpose
        ],
    )
    def test_keeps_the_record(
        self,
        record_kept: bool,
        unlocked: bool,
        rollback_failed: bool,
        import_state_controller: ImportStateController,
    ) -> None:
        import_state_controller.state.rollback_failed = rollback_failed

        release_kept_import_lock(import_state_controller, record_kept, unlocked)

        _mock(import_state_controller.delete_import).assert_not_called()

    def test_removes_kept_record_that_could_not_be_stamped(
        self, import_state_controller: ImportStateController, mocker: MockerFixture
    ) -> None:
        mock_warning = mocker.patch("common.FWOLogger.warning")

        release_kept_import_lock(import_state_controller, import_record_kept=True, import_unlocked=False)

        _mock(import_state_controller.delete_import).assert_called_once()
        assert "removing it to release the import lock" in mock_warning.call_args.args[0]


class TestRollbackHandlers:
    @pytest.fixture(autouse=True)
    def locked_import(self, import_state_controller: ImportStateController) -> None:
        # the handler only acts on an import that holds the lock
        import_state_controller.state.import_id = IMPORT_ID

    def test_handle_unexpected_exception_rolls_back_with_importer(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mock_rollback = mocker.patch("common.roll_back_exception_handler")
        error = ValueError("x")

        handle_unexpected_exception(import_state_controller, MagicMock(), error)

        mock_rollback.assert_called_once()

    def test_handle_unexpected_exception_without_state_does_nothing(self, mocker: MockerFixture) -> None:
        mock_rollback = mocker.patch("common.roll_back_exception_handler")

        handle_unexpected_exception()

        mock_rollback.assert_not_called()

    @pytest.mark.parametrize(
        ("shutdown_requested", "error_text", "exc", "expected_log"),
        [
            (True, "", None, "Shutdown requested."),
            (False, "custom", None, "Exception: custom"),
            (False, "", ValueError("x"), "Exception: ValueError"),
            (False, "", None, "Exception: no exception provided"),
        ],
    )
    def test_roll_back_exception_handler_logs_reason_and_rolls_back(
        self,
        shutdown_requested: bool,
        error_text: str,
        exc: BaseException | None,
        expected_log: str,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
        import_state_controller: ImportStateController,
    ) -> None:
        monkeypatch.setattr(fwo_globals, "shutdown_requested", shutdown_requested)
        import_state_controller.state.rollback_required = True
        mock_rollback = mocker.patch("common.FwConfigImportRollback")
        mock_error = mocker.patch("common.FWOLogger.error")
        mock_warning = mocker.patch("common.FWOLogger.warning")

        kept = roll_back_exception_handler(import_state_controller, MagicMock(), exc, error_text)

        logged = [*mock_error.call_args_list, *mock_warning.call_args_list]
        assert logged[0].args[0] == expected_log
        mock_rollback.return_value.rollback_current_import.assert_called_once_with(
            import_state=import_state_controller.state, fwo_api_call=import_state_controller.api_call
        )
        # a genuine failure keeps its rolled back record, a shutdown removes it
        assert kept is not shutdown_requested
        assert _mock(import_state_controller.delete_import).called is shutdown_requested

    def test_roll_back_exception_handler_without_importer_skips_rollback(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.rollback_required = True
        mock_rollback = mocker.patch("common.FwConfigImportRollback")

        roll_back_exception_handler(import_state_controller, None, ValueError("x"))

        mock_rollback.assert_not_called()

    def test_run_without_import_lock_skips_rollback_and_removal(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        # a scheduled run blocked by the lock of another import has no record and wrote no data
        import_state_controller.state.import_id = -1
        mock_rollback = mocker.patch("common.FwConfigImportRollback")

        kept = roll_back_exception_handler(import_state_controller, MagicMock(), FwoApiFailedLockImportError("x"))

        assert kept is False
        assert import_state_controller.state.rollback_failed is False
        mock_rollback.assert_not_called()
        _mock(import_state_controller.delete_import).assert_not_called()

    def test_roll_back_exception_handler_logs_rollback_errors(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.rollback_required = True
        mocker.patch("common.FwConfigImportRollback", side_effect=FwoImporterError("rollback failed"))
        mock_error = mocker.patch("common.FWOLogger.error")

        roll_back_exception_handler(import_state_controller, MagicMock(), ValueError("x"))

        assert any("Error during rollback" in call.args[0] for call in mock_error.call_args_list)

    def test_handle_unexpected_exception_returns_whether_the_record_was_kept(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mocker.patch("common.roll_back_exception_handler", return_value=True)

        assert handle_unexpected_exception(import_state_controller, MagicMock(), ValueError("x")) is True

    @pytest.mark.parametrize("shutdown_requested", [False, True])
    @pytest.mark.parametrize("rollback_raises", [False, True])
    def test_failed_rollback_of_written_data_keeps_the_record_locked(
        self,
        shutdown_requested: bool,
        rollback_raises: bool,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
        import_state_controller: ImportStateController,
    ) -> None:
        monkeypatch.setattr(fwo_globals, "shutdown_requested", shutdown_requested)
        import_state_controller.state.rollback_required = True
        mock_rollback = mocker.patch("common.FwConfigImportRollback")
        if rollback_raises:
            mock_rollback.return_value.rollback_current_import.side_effect = ConnectionError("api unreachable")
        else:
            mock_rollback.return_value.rollback_current_import.return_value = False

        kept = roll_back_exception_handler(import_state_controller, MagicMock(), ValueError("x"))

        assert kept is True
        assert import_state_controller.state.rollback_failed is True
        _mock(import_state_controller.delete_import).assert_not_called()

    def test_failure_without_written_data_skips_rollback_and_removes_the_record(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.rollback_required = False
        mock_rollback = mocker.patch("common.FwConfigImportRollback")
        mock_rollback.return_value.rollback_current_import.return_value = False

        kept = roll_back_exception_handler(import_state_controller, MagicMock(), ValueError("x"))

        assert kept is False
        assert import_state_controller.state.rollback_failed is False
        # nothing was written, so no rollback (and no retry pause) is needed
        mock_rollback.return_value.rollback_current_import.assert_not_called()
        _mock(import_state_controller.delete_import).assert_called_once()

    def test_errors_while_removing_the_record_are_logged(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mocker.patch("common.FwConfigImportRollback")
        _mock(import_state_controller.delete_import).side_effect = ConnectionError("api unreachable")
        mock_error = mocker.patch("common.FWOLogger.error")

        kept = roll_back_exception_handler(import_state_controller, MagicMock(), ValueError("x"))

        assert kept is False
        assert "Error while removing the import" in mock_error.call_args.args[0]


class TestConfigRetrieval:
    def test_get_config_top_level_from_file_with_normalized_config(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        file_config = FwConfigManagerListController.generate_empty_config()
        mocker.patch("common.import_from_file", return_value=(True, file_config))
        mock_api = mocker.patch("common.get_config_from_api")

        assert get_config_top_level(import_state_controller, "config.json") == (True, file_config)
        mock_api.assert_not_called()

    def test_get_config_top_level_feeds_native_file_config_to_api(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        file_config = FwConfigManagerListController.generate_empty_config()
        file_config.native_config = {"native": True}
        mocker.patch("common.import_from_file", return_value=(True, file_config))
        mock_api = mocker.patch("common.get_config_from_api", return_value=(False, file_config))

        assert get_config_top_level(import_state_controller, "config.json") == (False, file_config)
        mock_api.assert_called_once_with(import_state_controller, file_config)

    def test_get_config_top_level_without_file_uses_api(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.mgm_details.hostname = "fw.example.com"
        import_state_controller.state.mgm_details.domain_name = None
        mock_file = mocker.patch("common.import_from_file")
        mock_api = mocker.patch("common.get_config_from_api", return_value=(True, MagicMock()))

        get_config_top_level(import_state_controller)

        mock_file.assert_not_called()
        mock_api.assert_called_once()

    def test_import_from_file_sets_file_name_and_reads_config(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        config = MagicMock()
        mock_read = mocker.patch("common.fwo_file_import.read_json_config_from_file", return_value=config)

        assert import_from_file(import_state_controller, "config.json") == (True, config)
        _mock(import_state_controller.set_import_file_name).assert_called_once_with("config.json")
        mock_read.assert_called_once_with(import_state_controller.state)

    def test_set_filename_without_uri_keeps_file_name_unset(
        self, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.mgm_details.hostname = "fw.example.com"
        import_state_controller.state.mgm_details.domain_name = None

        set_filename(import_state_controller)

        _mock(import_state_controller.set_import_file_name).assert_not_called()

    def test_get_config_from_api_fetches_changed_config(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.force_import = False
        config_in = FwConfigManagerListController.generate_empty_config()
        native_config = MagicMock()
        fw_module = mocker.patch("common.get_module").return_value
        fw_module.has_config_changed.return_value = True
        fw_module.get_config.return_value = (0, native_config)
        mock_write = mocker.patch("common.write_native_config_to_file")

        assert get_config_from_api(import_state_controller, config_in) == (True, native_config)
        fw_module.get_config.assert_called_once_with(config_in, import_state_controller)
        mock_write.assert_called_once_with(import_state_controller.state, config_in.native_config)

    def test_get_config_from_api_without_changes_returns_empty_config(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.force_import = False
        fw_module = mocker.patch("common.get_module").return_value
        fw_module.has_config_changed.return_value = False
        mock_write = mocker.patch("common.write_native_config_to_file")

        changed, config = get_config_from_api(
            import_state_controller, FwConfigManagerListController.generate_empty_config()
        )

        assert changed is False
        assert config.native_config_is_empty()
        fw_module.get_config.assert_not_called()
        mock_write.assert_not_called()

    def test_get_config_from_api_without_changes_keeps_the_native_config_dump(
        self, mocker: MockerFixture, import_state_controller: ImportStateController, tmp_path: Path
    ) -> None:
        import_state_controller.state.force_import = False
        fw_module = mocker.patch("common.get_module").return_value
        fw_module.has_config_changed.return_value = False
        mocker.patch("fwo_base.IMPORT_TMP_PATH", str(tmp_path))
        mocker.patch("fwo_base.FWOLogger.is_debug_level", return_value=True)
        dump = tmp_path / f"mgm_id_{import_state_controller.state.mgm_details.mgm_id}_config_native.json"
        dump.write_text("last fetched config")

        get_config_from_api(import_state_controller, FwConfigManagerListController.generate_empty_config())

        assert dump.read_text() == "last fetched config"

    def test_get_config_from_api_rejects_missing_native_config(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        import_state_controller.state.force_import = True
        config_in = FwConfigManagerListController.generate_empty_config()
        config_in.native_config = None
        fw_module = mocker.patch("common.get_module").return_value
        fw_module.has_config_changed.return_value = False
        fw_module.get_config.return_value = (0, MagicMock())

        with pytest.raises(FwoImporterError, match="get_config returned no config"):
            get_config_from_api(import_state_controller, config_in)

    def test_get_config_from_api_reraises_module_errors(
        self, mocker: MockerFixture, import_state_controller: ImportStateController
    ) -> None:
        mocker.patch("common.get_module", side_effect=FwoImporterError("no module"))
        mock_exception = mocker.patch("common.FWOLogger.exception")

        with pytest.raises(FwoImporterError, match="no module"):
            get_config_from_api(import_state_controller, FwConfigManagerListController.generate_empty_config())

        mock_exception.assert_called_once()


class TestModulePackageName:
    @pytest.mark.parametrize(
        ("type_name", "type_version", "expected"),
        [
            ("Check Point", "R8x", "checkpointR8x"),
            ("Check Point", "MDS R8x", "checkpointR8x"),
            ("FortiManager", "5ff", "fortiadom5ff"),
            ("Cisco Asa on FirePower", "9", "ciscoasa9"),
            ("OPNsense Standalone", "25ff", "opnsensestandalone25ff"),
            ("Palo Alto Firewall", "2023ff", "paloaltomanagement2023ff"),
            ("Palo Alto Panorama", "2023ff", "paloaltomanagement2023ff"),
            ("Palo Alto Management", "2023ff", "paloaltomanagement2023ff"),
            ("NSX", "REST", "nsx4ff"),
            ("Cisco Firepower Management Center", "7ff", "ciscofirepowerdomain7ff"),
            ("Cisco Firepower Domain", "7ff", "ciscofirepowerdomain7ff"),
        ],
    )
    def test_get_module_package_name(
        self, type_name: str, type_version: str, expected: str, import_state_controller: ImportStateController
    ) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = type_name
        mgm_details.device_type_version = type_version

        assert get_module_package_name(import_state_controller.state) == expected

    @pytest.mark.parametrize(
        ("type_name", "type_version", "expected"),
        [
            ("Check Point", "R8x", True),
            ("Check Point", "MDS R8x", True),
            ("FortiManager", "5ff", True),
            ("FortiOS Management", "REST", True),
            ("Cisco Asa", "9", True),
            ("Cisco Asa on FirePower", "9", True),
            ("Azure", "2022ff", True),
            ("Generic Firewall Management", "1.0", True),
            ("OPNsense standalone", "25ff", True),
            ("Palo Alto Panorama", "2023ff", True),
            ("Palo Alto Firewall", "2023ff", True),
            ("NSX", "REST", True),
            ("Cisco Firepower Management Center", "7ff", True),
            ("Cisco Firepower Domain", "7ff", True),
            ("Cisco Firepower Gateway", "7ff", False),
            (SUPPORTED_TYPE_NAME, SUPPORTED_TYPE_VERSION, True),
            (UNSUPPORTED_TYPE_NAME, UNSUPPORTED_TYPE_VERSION, False),
            ("DummyRouter Management", "1", False),
        ],
    )
    def test_has_importer_module(
        self, type_name: str, type_version: str, expected: bool, import_state_controller: ImportStateController
    ) -> None:
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = type_name
        mgm_details.device_type_version = type_version

        assert has_importer_module(import_state_controller.state) is expected
