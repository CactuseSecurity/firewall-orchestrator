from __future__ import annotations

import sys
import time
import traceback
from pathlib import Path
from socket import gethostname

from fw_modules.azure2022ff.fwcommon import Azure2022ffCommon
from fw_modules.checkpointR8x.fwcommon import CheckpointR8xCommon
from fw_modules.ciscoasa9.fwcommon import CiscoAsa9Common
from fw_modules.ciscofirepowerdomain7ff.fwcommon import CiscoFirepowerDomain7ffCommon
from fw_modules.fortiadom5ff.fwcommon import FortiAdom5ffCommon
from fw_modules.fortiosmanagementREST.fwcommon import FortiosManagementRESTCommon
from fw_modules.generic.fwcommon import GenericFirewallCommon
from fw_modules.guardicoremanagementREST.fwcommon import GuardicoreManagementRESTCommon
from fw_modules.nsx4ff.fwcommon import Nsx4ffCommon
from fw_modules.opnsense25ff.fwcommon import OPNsense25common
from fw_modules.paloaltomanagement2023ff.fwcommon import PaloAltoManagement2023ffCommon
from fwo_const import IMPORTER_BASE_DIR
from fwo_log import FWOLogger
from model_controllers.fwconfig_import_rollback import FwConfigImportRollback
from model_controllers.management_controller import ManagementController

if IMPORTER_BASE_DIR not in sys.path:
    sys.path.append(IMPORTER_BASE_DIR)  # adding absolute path here once
from typing import TYPE_CHECKING

import fwo_file_import
import fwo_globals
import fwo_signalling
from fwo_base import string_is_uri, write_native_config_to_file
from fwo_const import IMPORT_TMP_PATH
from fwo_exceptions import (
    FwLoginFailedError,
    FwoApiWriteError,
    FwoImporterError,
    FwoImporterErrorInconsistenciesError,
    ImportInterruptionError,
    ImportRecursionLimitReachedError,
    ShutdownRequestedError,
)
from model_controllers.check_consistency import FwConfigImportCheckConsistency
from model_controllers.fwconfig_import import FwConfigImport
from model_controllers.fwconfigmanagerlist_controller import (
    FwConfigManagerListController,
)
from services.enums import Services
from services.service_provider import ServiceProvider

if TYPE_CHECKING:
    from collections.abc import Callable

    from fwo_api_call import FwoApiCall
    from model_controllers.import_state_controller import ImportStateController
    from models.fw_common import FwCommon
    from models.gateway import Gateway
    from models.import_state import ImportState

"""
    import_management: import a single management (if no import for it is running)
    if mgmId is that of a super management, it will import all submanagements as well
    lock mgmt for import via FWORCH API call, generating new import_id
    check if we need to import (no md5, api call if anything has changed since last import)
    get complete config (get, enrich, parse)
    write into json dict write json dict to new table (single entry for complete config)
    this top level function mainly deals with exception handling

    expects service_provider to be initialized
"""


def is_responsible_importer(importer_host_name: str) -> bool:
    """Return whether this host imports a management whose effective importer host name is given; empty means any."""
    return importer_host_name in ("", gethostname())


def import_management(
    mgm_id: int,
    api_call: FwoApiCall,
    limit: int,
    clear_management_data: bool,
    file: str | None = None,
    suppress_consistency_check: bool = False,
) -> None:
    fwo_signalling.register_signalling_handlers()
    service_provider = ServiceProvider()
    import_state = service_provider.get_global_state().import_state
    config_importer = FwConfigImport()
    exception: BaseException | None = None
    shutdown_exception: BaseException | None = None
    # a failed import whose data was written keeps its import_control row to stay visible in the ui
    import_record_kept = False

    try:
        _import_management(
            mgm_id,
            file,
            limit,
            clear_management_data,
            suppress_consistency_check,
        )
    except FwLoginFailedError as e:
        exception = e
        import_record_kept = roll_back_exception_handler(
            import_state, config_importer=config_importer, exc=e, error_text=""
        )
    except (
        ImportRecursionLimitReachedError,
        FwoImporterErrorInconsistenciesError,
    ) as e:
        import_state.delete_import()  # delete whole import
        exception = e
    except (KeyboardInterrupt, ShutdownRequestedError) as e:
        shutdown_exception = e
        handle_shutdown_exception(import_state, config_importer=config_importer, exc=e)
        raise
    except ImportInterruptionError as e:
        if fwo_globals.shutdown_requested:
            shutdown_exception = e
            handle_shutdown_exception(import_state, config_importer=config_importer, exc=e)
        else:
            exception = e
            import_record_kept = roll_back_exception_handler(
                import_state,
                config_importer=config_importer,
                exc=e,
                error_text="",
            )
        raise
    except (FwoApiWriteError, FwoImporterError) as e:
        exception = e
        import_record_kept = roll_back_exception_handler(
            import_state, config_importer=config_importer, exc=e, error_text=""
        )
    except Exception as e:
        exception = e
        import_record_kept = handle_unexpected_exception(
            import_state=import_state, config_importer=config_importer, e=e
        )
    finally:
        try:
            if shutdown_exception is None:
                import_unlocked = api_call.complete_import(import_state.state, exception)
                release_kept_import_lock(import_state, import_record_kept, import_unlocked)
            ServiceProvider().dispose_service(Services.UID2ID_MAPPER, import_state.state.import_id)
        except Exception as e:
            FWOLogger.error(f"Error during import completion: {e!s}")


def release_kept_import_lock(
    import_state: ImportStateController, import_record_kept: bool, import_unlocked: bool
) -> None:
    """
    Removes a kept import_control row whose stop_time could not be stamped.

    Such a row holds the per management import lock and would block all further imports. Its data
    has been rolled back, so dropping the row loses only the error record. A row whose rollback
    failed stays locked on purpose: the lock protects its data until it is rolled back in the ui.
    """
    if not import_record_kept or import_unlocked or import_state.state.rollback_failed:
        return
    FWOLogger.warning(
        f"could not stamp failed import {import_state.state.import_id!s}, removing it to release the import lock"
    )
    import_state.delete_import()


def _import_management(
    mgm_id: int,
    file: str | None,
    limit: int,
    clear_management_data: bool,
    suppress_consistency_check: bool,
) -> None:
    config_normalized: FwConfigManagerListController

    config_changed_since_last_import = True
    service_provider = ServiceProvider()
    import_state = service_provider.get_global_state().import_state
    config_importer = FwConfigImport()
    FWOLogger.debug(f"import_management - limit: {limit}", 9)

    if import_state.state.mgm_details.import_disabled and not import_state.state.force_import:
        FWOLogger.info(f"import_management - import disabled for mgm  {mgm_id!s} - skipping")
        return

    if (
        not is_responsible_importer(import_state.state.mgm_details.importer_hostname)
        and not import_state.state.force_import
    ):
        FWOLogger.info(
            f"import_management - this host ({gethostname()}) is not responsible for importing management {mgm_id!s}"
        )
        import_state.state.responsible_for_importing = False
        return

    if not clear_management_data and not is_importable(import_state, file):
        mgm_details = import_state.state.mgm_details
        FWOLogger.info(
            f"import_management - no importer module for device type '{mgm_details.device_type_name} "
            f"{mgm_details.device_type_version}' of mgm {mgm_id!s} - skipping"
        )
        return

    Path(IMPORT_TMP_PATH).mkdir(parents=True, exist_ok=True)  # make sure tmp path exists
    gateways = ManagementController.build_gateway_list(import_state.state.mgm_details)

    import_state.state.import_id = import_state.api_call.set_import_lock(
        import_state.state.mgm_details,
        import_state.state.is_initial_import,
    )
    FWOLogger.info(
        f"starting import of management {import_state.state.mgm_details.name} ({mgm_id!s}), import_id={import_state.state.import_id!s}"
    )

    if clear_management_data:
        config_normalized = config_importer.clear_management()
    else:
        # get config
        config_changed_since_last_import, config_normalized = get_config_top_level(import_state, file, gateways)

        # write normalized config to file; a run without changes fetched no config, the last dump is kept
        if config_changed_since_last_import or import_state.state.force_import:
            config_normalized.store_full_normalized_config_to_file(import_state.state)
        FWOLogger.debug(
            "import_management - getting config total duration "
            + str(int(time.time()) - import_state.state.start_time)
            + "s"
        )

    # check config consistency and import it
    if config_changed_since_last_import or import_state.state.force_import:
        if not suppress_consistency_check:
            FwConfigImportCheckConsistency(import_state.state).check_fwconfig_managerlist_consistency(config_normalized)
        config_importer.import_management_set(service_provider, config_normalized)


# importer modules that only read a config file or URI and cannot fetch the config from the device themselves
CONFIG_FILE_ONLY_MODULES: frozenset[str] = frozenset({"genericfirewallmanagement1.0"})
PALO_ALTO_PACKAGE_NAME = "paloaltomanagement2023ff"
NSX_PACKAGE_NAME = "nsx4ff"
CISCO_FIREPOWER_PACKAGE_NAME = "ciscofirepowerdomain7ff"
# device types (name, version) served by one package: the managers and sub-managers of a vendor
SHARED_PACKAGE_DEVICE_TYPES: dict[tuple[str, str], str] = {
    ("Palo Alto Firewall", "2023ff"): PALO_ALTO_PACKAGE_NAME,
    ("Palo Alto Panorama", "2023ff"): PALO_ALTO_PACKAGE_NAME,
    ("Palo Alto Management", "2023ff"): PALO_ALTO_PACKAGE_NAME,
    ("NSX", "REST"): NSX_PACKAGE_NAME,
    ("Cisco Firepower Management Center", "7ff"): CISCO_FIREPOWER_PACKAGE_NAME,
    ("Cisco Firepower Domain", "7ff"): CISCO_FIREPOWER_PACKAGE_NAME,
}


def is_importable(import_state: ImportStateController, file: str | None) -> bool:
    """Return whether the management can be imported: from a config file/URI or with a product-specific module."""
    if file is not None or get_config_uri(import_state) is not None:
        return True
    if get_module_package_name(import_state.state) in CONFIG_FILE_ONLY_MODULES:
        return False
    return has_importer_module(import_state.state)


def handle_unexpected_exception(
    import_state: ImportStateController | None = None,
    config_importer: FwConfigImport | None = None,
    e: Exception | None = None,
) -> bool:
    """Rolls back the import after an unexpected error. Returns whether its import_control row was kept."""
    if import_state is not None and config_importer is not None:
        return roll_back_exception_handler(import_state, config_importer=config_importer, exc=e)
    return False


def handle_shutdown_exception(
    import_state: ImportStateController,
    config_importer: FwConfigImport | None = None,
    exc: BaseException | None = None,
):
    import_id = import_state.state.import_id
    if import_id <= 0:
        FWOLogger.warning("Shutdown requested before import lock was acquired.")
        return

    if import_state.state.rollback_required:
        roll_back_exception_handler(
            import_state,
            config_importer=config_importer,
            exc=exc,
            error_text="shutdown requested",
        )
        return

    FWOLogger.warning("Shutdown requested before import data changes. Removing import lock without rollback.")
    import_state.delete_import()


def log_import_failure(exc: BaseException | None, error_text: str) -> None:
    """Logs why an import is aborted: a shutdown request, the given error text or the exception type."""
    if fwo_globals.shutdown_requested:
        FWOLogger.warning("Shutdown requested.")
    elif error_text != "":
        FWOLogger.error(f"Exception: {error_text}")
    elif exc is not None:
        FWOLogger.error(f"Exception: {type(exc).__name__}")
    else:
        FWOLogger.error("Exception: no exception provided")


def roll_back_exception_handler(
    import_state: ImportStateController,
    config_importer: FwConfigImport | None = None,
    exc: BaseException | None = None,
    error_text: str = "",
) -> bool:
    """
    Rolls back the data of a failed import and decides about its import_control row.

    The row is kept for a genuine failure after data was written, so that the error stays visible.
    If the rollback of such data fails, the row is kept as well, marked with rollback_failed and later
    not stamped: it then keeps the import lock and protects the partial data until it is rolled back
    in the ui. Otherwise the row is deleted. Returns whether the row was kept.

    A run that never got the import lock has no row, and a run that failed before writing data has
    nothing to roll back: both skip the rollback, so a failing api adds no retry pause to them.
    """
    log_import_failure(exc, error_text)
    if import_state.state.import_id <= 0:
        FWOLogger.info("No import lock was acquired, nothing to roll back.")
        return False

    data_written = import_state.state.rollback_required
    rolled_back = True
    try:
        if not data_written:
            FWOLogger.info("No data has been written, skipping rollback.")
        elif config_importer is not None:
            rolled_back = FwConfigImportRollback().rollback_current_import(
                import_state=import_state.state, fwo_api_call=import_state.api_call
            )
        else:
            FWOLogger.info("No config_importer found, skipping rollback.")
    except Exception as rollback_error:
        FWOLogger.error(f"Error during rollback: {type(rollback_error).__name__} - {rollback_error}")
        rolled_back = False

    if data_written and not rolled_back:
        import_state.state.rollback_failed = True
        FWOLogger.error(
            f"the data of import {import_state.state.import_id!s} could not be rolled back, "
            "the import stays locked until it is rolled back in the ui"
        )
        return True
    if data_written and not fwo_globals.shutdown_requested:
        return True
    try:
        import_state.delete_import()
    except Exception as delete_error:
        FWOLogger.error(f"Error while removing the import: {type(delete_error).__name__} - {delete_error}")
    return False


def get_config_top_level(
    import_state: ImportStateController,
    in_file: str | None = None,
    gateways: list[Gateway] | None = None,
) -> tuple[bool, FwConfigManagerListController]:
    config_from_file = FwConfigManagerListController.generate_empty_config()
    if gateways is None:
        gateways = []
    config_uri = get_config_uri(import_state)
    file_name = in_file or config_uri
    if file_name is not None:
        ### getting config from file ######################
        _, config_from_file = import_from_file(import_state, file_name)
        if not config_from_file.is_native_non_empty():
            config_has_changes = True
            return config_has_changes, config_from_file
        # else we feed the native config back into the importer process for normalization
    ### getting config from firewall manager API ######
    return get_config_from_api(import_state, config_from_file)


def import_from_file(
    import_state: ImportStateController, file_name: str = ""
) -> tuple[bool, FwConfigManagerListController]:
    FWOLogger.debug(f"import_management - not getting config from API but from file: {file_name}")

    config_changed_since_last_import = True

    set_filename(import_state, file_name=file_name)

    config_from_file = fwo_file_import.read_json_config_from_file(import_state.state)

    return config_changed_since_last_import, config_from_file


def get_importer_module_factories() -> dict[str, Callable[[], FwCommon]]:
    """Return the product-specific importer modules by package name (see get_module_package_name)."""
    return {
        "ciscoasa9": CiscoAsa9Common,
        "fortiadom5ff": FortiAdom5ffCommon,
        "checkpointR8x": CheckpointR8xCommon,
        "fortiosmanagementREST": FortiosManagementRESTCommon,
        "opnsensestandalone25ff": OPNsense25common,
        "genericfirewallmanagement1.0": GenericFirewallCommon,
        "azure2022ff": Azure2022ffCommon,
        "guardicoremanagementREST": GuardicoreManagementRESTCommon,
        PALO_ALTO_PACKAGE_NAME: PaloAltoManagement2023ffCommon,
        NSX_PACKAGE_NAME: Nsx4ffCommon,
        CISCO_FIREPOWER_PACKAGE_NAME: CiscoFirepowerDomain7ffCommon,
    }


def has_importer_module(import_state: ImportState) -> bool:
    """Return whether a product-specific importer module exists for the device type of the management."""
    return get_module_package_name(import_state) in get_importer_module_factories()


def get_module(import_state: ImportState) -> FwCommon:
    # pick product-specific importer:
    pkg_name = get_module_package_name(import_state)
    module_factory = get_importer_module_factories().get(pkg_name)
    if module_factory is None:
        raise FwoImporterError(f"import_management - no fwcommon module found for package name {pkg_name}")
    return module_factory()


def get_config_from_api(
    import_state: ImportStateController, config_in: FwConfigManagerListController
) -> tuple[bool, FwConfigManagerListController]:
    try:  # pick product-specific importer:
        fw_module = get_module(import_state.state)
    except Exception:
        FWOLogger.exception(
            "import_management - error while loading product specific fwcommon module",
            traceback.format_exc(),
        )
        raise

    # check for changes from product-specific FW API, if we are importing from file we assume config changes
    # TODO: implement real change detection
    config_changed_since_last_import = fw_module.has_config_changed(
        config_in, import_state, import_state.state.force_import
    )
    if config_changed_since_last_import:
        FWOLogger.info(
            "has_config_changed: changes found or forced mode -> go ahead with getting config, Force = "
            + str(import_state.state.force_import)
        )
    else:
        FWOLogger.info("has_config_changed: no new changes found")

    if config_changed_since_last_import or import_state.state.force_import:
        # get config from product-specific FW API
        _, native_config = fw_module.get_config(config_in, import_state)
    else:
        native_config = FwConfigManagerListController.generate_empty_config(
            import_state.state.mgm_details.is_super_manager
        )
    if config_in.native_config is None:
        raise FwoImporterError("import_management: get_config returned no config")

    # a run without changes fetched no config, the dump of the last fetched config is kept
    if config_changed_since_last_import or import_state.state.force_import:
        write_native_config_to_file(import_state.state, config_in.native_config)

    FWOLogger.debug(
        "import_management: get_config completed (including normalization), duration: "
        + str(int(time.time()) - import_state.state.start_time)
        + "s"
    )

    return config_changed_since_last_import, native_config


# transform device name and type to correct package name
def get_module_package_name(import_state: ImportState) -> str:
    shared_package_name = SHARED_PACKAGE_DEVICE_TYPES.get(
        (import_state.mgm_details.device_type_name, import_state.mgm_details.device_type_version)
    )
    if shared_package_name is not None:
        return shared_package_name
    if import_state.mgm_details.device_type_name.lower().replace(" ", "") == "checkpoint":
        pkg_name = import_state.mgm_details.device_type_name.lower().replace(
            " ", ""
        ) + import_state.mgm_details.device_type_version.replace(" ", "").replace("MDS", "")
    elif import_state.mgm_details.device_type_name.lower() == "fortimanager":
        pkg_name = (
            import_state.mgm_details.device_type_name.lower()
            .replace(" ", "")
            .replace("fortimanager", "FortiAdom")
            .lower()
            + import_state.mgm_details.device_type_version.replace(" ", "").lower()
        )
    elif import_state.mgm_details.device_type_name == "Cisco Asa on FirePower":
        pkg_name = "ciscoasa" + import_state.mgm_details.device_type_version
    else:
        pkg_name = f"{import_state.mgm_details.device_type_name.lower().replace(' ', '')}{import_state.mgm_details.device_type_version}"

    return pkg_name


def set_filename(import_state: ImportStateController, file_name: str = ""):
    # set file name in importState
    if file_name == "":
        # if the host name is an URI, do not connect to an API but simply read the config from this URI
        config_uri = get_config_uri(import_state)
        if config_uri is not None:
            import_state.set_import_file_name(config_uri)
    else:
        import_state.set_import_file_name(file_name)


def get_config_uri(import_state: ImportStateController) -> str | None:
    mgm_details = import_state.state.mgm_details
    if string_is_uri(mgm_details.hostname):
        return mgm_details.hostname
    if mgm_details.domain_name and string_is_uri(mgm_details.domain_name):
        return mgm_details.domain_name
    return None
