import pytest
import requests
from fw_modules.opnsense25ff import fwcommon
from fwo_exceptions import FwoNativeConfigFetchError
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.import_state_controller import ImportStateController
from pytest_mock import MockerFixture


class TestEnsureDeviceName:
    def test_ensure_device_name_uses_gateway_uid(
        self,
        import_state_controller: ImportStateController,
    ) -> None:
        import_state = import_state_controller
        import_state.state.gateway_map = {import_state.state.mgm_details.current_mgm_id: {"gw-uid": 1}}
        import_state.state.mgm_details.devices = []

        fwcommon.ensure_device_name(import_state)

        assert import_state.state.mgm_details.devices[0]["name"] == "gw-uid"

    def test_ensure_device_name_overrides_non_matching_device(
        self,
        import_state_controller: ImportStateController,
    ) -> None:
        import_state = import_state_controller
        import_state.state.gateway_map = {import_state.state.mgm_details.current_mgm_id: {"gw-uid": 1}}
        import_state.state.mgm_details.devices = [{"name": "native-hostname"}]

        fwcommon.ensure_device_name(import_state)

        assert import_state.state.mgm_details.devices[0]["name"] == "gw-uid"


def test_get_config_fetches_sanitizes_and_normalizes_config(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    response = mocker.Mock()
    response.content = b"<opnsense><system /></opnsense>"
    response.raise_for_status = mocker.Mock()
    session = mocker.MagicMock()
    session.__enter__.return_value = session
    session.get.return_value = response
    mocker.patch.object(fwcommon.requests, "Session", return_value=session)
    mocker.patch.object(fwcommon.xmltodict, "parse", return_value={"opnsense": {"system": {}}})
    sanitizer = mocker.patch.object(
        fwcommon,
        "remove_opnsense_sensitive_data",
        return_value={"opnsense": {"sanitized": True}},
    )
    normalizer = mocker.patch.object(fwcommon, "normalize_opnsense_config", return_value=config)

    rc, result = fwcommon.get_config(config, import_state_controller)

    assert rc == 0
    assert result is config
    assert config.native_config == {"opnsense": {"sanitized": True}}
    session.get.assert_called_once_with(
        "https://mock.example.com:443/api/core/backup/download/this",
        timeout=60,
    )
    response.raise_for_status.assert_called_once_with()
    assert session.verify == import_state_controller.state.verify_certs
    assert session.auth.username == "mock-user"
    assert session.auth.password == "mock-secret"  # noqa: S105
    sanitizer.assert_called_once_with({"opnsense": {"system": {}}})
    normalizer.assert_called_once_with(config, import_state=import_state_controller)


def test_get_config_uses_native_config_from_file_without_api_call(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    config.native_config = {"opnsense": {"system": {"hostname": "fw"}}}
    session_factory = mocker.patch.object(fwcommon.requests, "Session")
    sanitizer = mocker.patch.object(
        fwcommon,
        "remove_opnsense_sensitive_data",
        return_value={"opnsense": {"sanitized": True}},
    )
    normalizer = mocker.patch.object(fwcommon, "normalize_opnsense_config", return_value=config)

    rc, result = fwcommon.get_config(config, import_state_controller)

    assert rc == 0
    assert result is config
    session_factory.assert_not_called()
    sanitizer.assert_called_once_with({"opnsense": {"system": {"hostname": "fw"}}})
    normalizer.assert_called_once_with(config, import_state=import_state_controller)
    assert config.native_config == {"opnsense": {"sanitized": True}}


def test_get_config_adds_manager_set_for_native_file_configs(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    config.native_config = {"opnsense": {"system": {"hostname": "fw"}}}
    mocker.patch.object(fwcommon, "remove_opnsense_sensitive_data", return_value=config.native_config)
    mocker.patch.object(fwcommon, "normalize_opnsense_config", return_value=config)

    fwcommon.get_config(config, import_state_controller)

    assert len(config.ManagerSet) == 1
    assert config.ManagerSet[0].manager_uid == import_state_controller.state.mgm_details.uid


def test_get_config_wraps_request_errors(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    session = mocker.MagicMock()
    session.__enter__.return_value = session
    session.get.side_effect = requests.exceptions.Timeout("timeout")
    mocker.patch.object(fwcommon.requests, "Session", return_value=session)
    logger = mocker.patch.object(fwcommon.FWOLogger, "exception")

    with pytest.raises(FwoNativeConfigFetchError, match="API request failed"):
        fwcommon.get_config(config, import_state_controller)

    logger.assert_called_once_with("[-] get_config: API request failed: timeout", exc_info=True)


def test_get_config_logs_unexpected_processing_errors_with_traceback(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    response = mocker.Mock()
    response.content = b"<opnsense>invalid</opnsense>"
    response.raise_for_status = mocker.Mock()
    session = mocker.MagicMock()
    session.__enter__.return_value = session
    session.get.return_value = response
    mocker.patch.object(fwcommon.requests, "Session", return_value=session)
    mocker.patch.object(fwcommon.xmltodict, "parse", side_effect=ValueError("invalid XML"))
    logger = mocker.patch.object(fwcommon.FWOLogger, "exception")

    with pytest.raises(ValueError, match="invalid XML"):
        fwcommon.get_config(config, import_state_controller)

    logger.assert_called_once_with(
        "[-] get_config: failed to process OPNsense configuration",
        exc_info=True,
    )


def test_get_config_from_api_adds_manager_with_management_details(
    mocker: MockerFixture,
    import_state_controller: ImportStateController,
) -> None:
    config = FwConfigManagerListController.generate_empty_config()
    mocker.patch.object(fwcommon, "fetch_native_config", return_value={"opnsense": {"system": {}}})
    mocker.patch.object(fwcommon, "remove_opnsense_sensitive_data", return_value={"opnsense": {"system": {}}})
    mocker.patch.object(fwcommon, "normalize_opnsense_config", return_value=config)

    fwcommon.get_config(config, import_state_controller)

    [manager] = config.ManagerSet
    assert manager.manager_uid == "mock-uid"
    assert manager.manager_name == "Mock Management"
    assert manager.domain_name == "mock-domain"
    assert manager.domain_uid == "mock-domain-uid"
