import json
from pathlib import Path
from typing import Any
from unittest.mock import MagicMock

import fwo_globals
import pytest
from fwo_api_call import FwoApiCall
from fwo_const import IMPORTER_SHUTDOWN_EXIT_CODE
from fwo_exceptions import FwoApiLoginFailedError, ShutdownRequestedError
from model_controllers.import_state_controller import ImportStateController
from pytest_mock.plugin import MockerFixture
from test.utils.test_utils import mock_get_graphql_code, mock_login

from importer.import_main_loop import (
    get_fwo_jwt,
    import_single_management,
    main_loop,
    wait_with_shutdown_check,
)


class TestGetFwoJwt:
    def test_get_fwo_jwt_success(
        self,
        mocker: MockerFixture,
    ):
        # Arrange
        expected_value = "mocked_value"
        mock_login(mocker, return_value=expected_value)

        # Act
        jwt_token = get_fwo_jwt("mocked_username", "", "mocked_mgm_api")

        # Assert
        assert jwt_token == expected_value

    def test_get_fwo_jwt_failure(
        self,
        mocker: MockerFixture,
    ):
        # Arrange
        mock_logger = mocker.patch("fwo_log.FWOLogger.error")
        side_effect = FwoApiLoginFailedError("Login failed")
        mock_login(mocker, side_effect=side_effect)

        # Act
        jwt_token = get_fwo_jwt("mocked_username", "", "mocked_mgm_api")

        # Assert
        assert jwt_token is None
        call_args = mock_logger.call_args[0][0]
        assert call_args == "Login failed"

    def test_get_fwo_jwt_unexpected_exception(
        self,
        mocker: MockerFixture,
    ):
        # Arrange
        mock_logger = mocker.patch("fwo_log.FWOLogger.error")
        mock_login(mocker, side_effect=Exception("Unexpected error"))

        # Act & Assert
        jwt_token = get_fwo_jwt("mocked_username", "", "mocked_mgm_api")

        # Assert
        assert jwt_token is None
        logged_error_message = mock_logger.call_args[0][0]
        assert logged_error_message.startswith(
            "import_main_loop - unspecified error during FWO API login - skipping: Traceback"
        )

    def test_get_fwo_jwt_does_not_swallow_a_shutdown(self, mocker: MockerFixture) -> None:
        # a stop during the login retries is a regular stop, not a failed login
        mock_logger = mocker.patch("fwo_log.FWOLogger.error")
        mock_login(mocker, side_effect=ShutdownRequestedError())

        with pytest.raises(ShutdownRequestedError):
            get_fwo_jwt("mocked_username", "", "mocked_mgm_api")
        mock_logger.assert_not_called()


class TestWaitWithShutdownCheck:
    @pytest.fixture(autouse=True)
    def _reset_shutdown_requested(self):
        # Guard against cross-test pollution of this process-global flag, regardless
        # of test order or whether a preceding test failed before its own cleanup ran.
        fwo_globals.shutdown_requested = False
        yield
        fwo_globals.shutdown_requested = False

    def test_wait_completes_without_shutdown(
        self,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
    ):
        # Arrange
        mock_sleep = mocker.patch("importer.import_main_loop.time").sleep
        mock_logger = mocker.patch("importer.import_main_loop.FWOLogger")
        monkeypatch.setattr(fwo_globals, "shutdown_requested", False)

        sleep_duration = 3

        # Execute
        wait_with_shutdown_check(sleep_duration)

        # Assert
        assert mock_sleep.call_count == sleep_duration
        mock_logger.info.assert_not_called()

    def test_shutdown_requested_immediately(
        self,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
    ):
        # Arrange
        mock_sleep = mocker.patch("importer.import_main_loop.time").sleep
        mock_logger = mocker.patch("importer.import_main_loop.FWOLogger")
        monkeypatch.setattr(fwo_globals, "shutdown_requested", True)

        # Act
        with pytest.raises(SystemExit) as excinfo:
            wait_with_shutdown_check(5)

        # Assert
        assert excinfo.value.code == IMPORTER_SHUTDOWN_EXIT_CODE
        mock_sleep.assert_not_called()
        mock_logger.info.assert_called_once()

    def test_shutdown_requested_during_loop(
        self,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
    ):
        # Arrange
        mock_sleep = mocker.patch("importer.import_main_loop.time").sleep
        mock_logger = mocker.patch("importer.import_main_loop.FWOLogger")
        monkeypatch.setattr(fwo_globals, "shutdown_requested", False)

        def side_effect_simulating_external_shutdown(_: int):
            if mock_sleep.call_count >= 2:
                fwo_globals.shutdown_requested = True

        mock_sleep.side_effect = side_effect_simulating_external_shutdown

        # Act
        with pytest.raises(SystemExit) as excinfo:
            wait_with_shutdown_check(10)  # Requesting 10 seconds

        # Assert
        assert excinfo.value.code == IMPORTER_SHUTDOWN_EXIT_CODE
        assert mock_sleep.call_count == 2
        mock_logger.info.assert_called_once()

    def test_shutdown_requested_with_zero_sleep_exits(
        self,
        mocker: MockerFixture,
        monkeypatch: pytest.MonkeyPatch,
    ):
        # Arrange
        mock_sleep = mocker.patch("importer.import_main_loop.time").sleep
        mock_logger = mocker.patch("importer.import_main_loop.FWOLogger")
        monkeypatch.setattr(fwo_globals, "shutdown_requested", True)

        # Act
        with pytest.raises(SystemExit) as excinfo:
            wait_with_shutdown_check(0)

        # Assert
        assert excinfo.value.code == IMPORTER_SHUTDOWN_EXIT_CODE
        mock_sleep.assert_not_called()
        mock_logger.info.assert_called_once()


class TestImportSingleManagement:
    def test_import_single_management_calls_wait_with_shutdown_check(
        self,
        mocker: MockerFixture,
        import_state_controller: ImportStateController,
        api_call: FwoApiCall,
    ):
        # Arrange
        mock_wait = mocker.patch("importer.import_main_loop.wait_with_shutdown_check")
        mock_initialize_import = mocker.patch.object(
            ImportStateController,
            "initialize_import",
            return_value=import_state_controller,
        )
        mock_register_global_state = mocker.patch("importer.import_main_loop.register_global_state")
        mock_get_graphql_code(mocker, return_value={"data": {"jwt": "mocked_jwt"}})

        # Act
        import_single_management(
            mgm_id=1,
            fwo_api_call=api_call,
            verify_certificates=True,
            api_fetch_limit=100,
            clear=False,
            suppress_certificate_warnings=False,
            force=False,
            fwo_major_version=9,
            sleep_timer=0,
        )

        # Assert
        mock_wait.assert_called_with(0)
        mock_initialize_import.assert_called_once_with(
            mgm_id=1,
            api_call=api_call,
            suppress_cert_warnings=False,
            ssl_verification=True,
            force=False,
            version=9,
            is_clearing_import=False,
        )
        mock_register_global_state.assert_called_once_with(import_state_controller)

    def test_import_single_management_exits_on_shutdown_during_import(
        self,
        mocker: MockerFixture,
        import_state_controller: ImportStateController,
        api_call: FwoApiCall,
    ):
        # Arrange
        fwo_globals.shutdown_requested = False
        mocker.patch("importer.import_main_loop.wait_with_shutdown_check")
        mocker.patch.object(
            ImportStateController,
            "initialize_import",
            return_value=import_state_controller,
        )
        mocker.patch("importer.import_main_loop.register_global_state")
        mocker.patch("importer.import_main_loop.import_management", side_effect=ShutdownRequestedError)

        # Act
        with pytest.raises(SystemExit) as excinfo:
            import_single_management(
                mgm_id=1,
                fwo_api_call=api_call,
                verify_certificates=True,
                api_fetch_limit=100,
                clear=False,
                suppress_certificate_warnings=False,
                force=False,
                fwo_major_version=9,
                sleep_timer=0,
            )

        # Assert
        assert excinfo.value.code == IMPORTER_SHUTDOWN_EXIT_CODE


class TestMainLoopManagementSelection:
    def test_mds_is_imported_once_with_its_domains(
        self,
        mocker: MockerFixture,
        tmp_path: Path,
        import_state_controller: ImportStateController,
    ) -> None:
        # the query lists the managements without a super manager: the MDS 1 with its domain 2, and the stand-alone 3
        management_query_result: dict[str, Any] = {
            "data": {"management": [{"id": 1, "subManager": [{"mgm_id": 2}]}, {"id": 3, "subManager": []}]}
        }
        fwo_api = MagicMock()
        fwo_api.call.return_value = management_query_result
        mocker.patch("importer.import_main_loop.FwoApi", return_value=fwo_api)
        mocker.patch("importer.import_main_loop.get_fwo_jwt", return_value=json.dumps({"AccessToken": "jwt"}))
        mocker.patch("importer.import_main_loop.wait_with_shutdown_check")
        mocker.patch("importer.import_main_loop.init_service_provider")
        mocker.patch("importer.import_main_loop.ServiceProvider")
        mocker.patch("importer.import_main_loop.register_global_state")
        mocker.patch.object(FwoApiCall, "get_config_value", return_value=None)
        mocker.patch.object(FwoApiCall, "get_rule_hit_import_requests", return_value=set())
        mock_get_graphql_code(mocker, return_value="query getManagementWithSubs { management { mgm_id } }")
        mgm_details = import_state_controller.state.mgm_details
        mgm_details.device_type_name = "Check Point"
        mgm_details.device_type_version = "MDS R8x"
        mocker.patch.object(ImportStateController, "initialize_import", return_value=import_state_controller)
        mock_import = mocker.patch("importer.import_main_loop.import_management")
        password_file = tmp_path / "importer_pwd"
        password_file.write_text("secret\n")

        main_loop(
            str(password_file), "importer", "https://mw.invalid/", "https://api.invalid/", 9, 100, 0, False, False
        )

        assert [import_call.args[0] for import_call in mock_import.call_args_list] == [1, 3]
