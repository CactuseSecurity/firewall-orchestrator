from __future__ import annotations

import traceback
from typing import TYPE_CHECKING, Any

import fwo_const
import fwo_globals
from fwo_api import FwoApi
from fwo_base import find_all_diffs
from fwo_enums import ConfigAction
from fwo_exceptions import FwoImporterError, ImportInterruptionError
from fwo_log import FWOLogger
from model_controllers.check_consistency import FwConfigImportCheckConsistency
from model_controllers.fwconfig_import_gateway import FwConfigImportGateway
from model_controllers.fwconfig_import_label import FwConfigImportLabel
from model_controllers.fwconfig_import_object import FwConfigImportObject
from model_controllers.fwconfig_import_rule import FwConfigImportRule
from model_controllers.fwconfig_import_rule_label import FwConfigImportRuleLabel
from model_controllers.fwconfigmanagerlist_controller import FwConfigManagerListController
from model_controllers.management_controller import (
    ConnectionInfo,
    CredentialInfo,
    DeviceInfo,
    DomainInfo,
    ManagementController,
    ManagerInfo,
)
from models.fwconfig_normalized import FwConfigNormalized
from models.fwconfigmanager import FwConfigManager
from models.rulebase_link import RulebaseLinkUidBased
from services.global_state import GlobalState
from services.service_provider import ServiceProvider

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from services.global_state import GlobalState


# this class is used for importing a config into the FWO API
class FwConfigImport:
    import_state: ImportStateController
    normalized_config: FwConfigNormalized | None

    _fw_config_import_rule: FwConfigImportRule
    _fw_config_import_object: FwConfigImportObject
    _fw_config_import_gateway: FwConfigImportGateway
    _global_state: GlobalState

    @property
    def fwconfig_import_object(self) -> FwConfigImportObject:
        return self._fw_config_import_object

    def __init__(self) -> None:
        service_provider = ServiceProvider()
        self._global_state = service_provider.get_global_state()
        self.import_state = self._global_state.import_state

        self.normalized_config = self._global_state.normalized_config

        self._fw_config_import_object = FwConfigImportObject()
        self._fw_config_import_rule = FwConfigImportRule()
        self._fw_config_import_gateway = FwConfigImportGateway()

    def import_single_config(self, single_manager: FwConfigManager) -> None:
        # current implementation restriction: assuming we always get the full config (only inserts) from API
        mgm_id = self.import_state.state.lookup_management_id(single_manager.manager_uid)
        if mgm_id is None:
            raise FwoImporterError(f"could not find manager id in DB for UID {single_manager.manager_uid}")
        previous_config = self.get_latest_config_from_db()
        previous_global_config: FwConfigNormalized | None = None
        self._global_state.previous_config = previous_config
        if single_manager.is_super_manager:
            self._global_state.previous_global_config = previous_config
        else:
            # only set global config for sub managers
            previous_global_config = self._global_state.previous_global_config

        self.check_and_fix_db_consistency(previous_config, previous_global_config)

        # calculate differences and write them to the database via API
        self.update_diffs(previous_config, previous_global_config, single_manager)

    def import_management_set(self, service_provider: ServiceProvider, mgr_set: FwConfigManagerListController) -> None:
        self.import_state.state.rollback_required = True
        paused_sub_manager_uids = self.get_paused_sub_manager_uids()
        # the super manager goes first: its config is the global config the sub-manager configs refer to
        for manager in sorted(mgr_set.ManagerSet, key=lambda m: not m.is_super_manager):
            if manager.manager_uid in paused_sub_manager_uids:
                FWOLogger.info(f"skipping sub-manager {manager.manager_uid} as its import is disabled")
                continue
            """
            the following loop is a preparation for future functionality
            we might add support for multiple configs per manager
            e.g. one config only adds data, one only deletes data, etc.
            currently we always only have one config per manager
            """
            for config in manager.configs:
                self.import_config(service_provider, manager, config)
        self.update_removed_managers(mgr_set.ManagerSet)

    def import_config(
        self, service_provider: ServiceProvider, manager: FwConfigManager, config: FwConfigNormalized
    ) -> None:
        global_state = service_provider.get_global_state()
        global_state.normalized_config = config
        if manager.is_super_manager:
            # store global config as it is needed when importing sub managers which might reference it
            global_state.global_normalized_config = config
        mgm_id = self.import_state.state.lookup_management_id(manager.manager_uid)
        if mgm_id is None:
            raise FwoImporterError(f"could not find manager id in DB for UID {manager.manager_uid}")
        # TODO: clean separation between values relevant for all managers and those only relevant for specific managers - see #3646
        self.import_state.state.mgm_details.current_mgm_id = mgm_id
        self.import_state.state.mgm_details.current_mgm_is_super_manager = manager.is_super_manager
        # the uid mappings live for the whole import: drop those of the manager imported before this one
        uid2id_mapper = service_provider.get_uid2id_mapper(self.import_state.state.import_id)
        uid2id_mapper.clear_local_mappings()
        config_importer = FwConfigImport()  # TODO: strange to create another import object here - see #3154
        config_importer.import_single_config(manager)
        config_importer.consistency_check_config_against_db()
        config_importer.write_latest_config()
        if manager.is_super_manager:
            uid2id_mapper.make_local_mappings_global()

    def get_paused_sub_manager_uids(self) -> set[str]:
        """
        Returns the UIDs of the sub-managers whose import is disabled. Their configs are not fetched, or fetched
        empty, so importing them would mark all their rules and objects removed. A forced import fetches them,
        and clearing a management deliberately removes the data of all its sub-managers.
        """
        if self.import_state.state.force_import or self.import_state.state.is_clearing_import:
            return set()
        return {
            sub_manager.uid
            for sub_manager in self.import_state.state.mgm_details.sub_managers
            if sub_manager.import_disabled
        }

    def update_removed_managers(self, mgr_set: list[FwConfigManager]) -> None:
        """
        Sets removed flag on all db entries associated with sub-managers which are not part of the current import set.
        Sub-managers whose import is disabled are paused, not removed, and keep their entries.
        """
        if not self.import_state.state.mgm_details.is_super_manager:
            return  # nothing to do for single management imports
        get_sub_mgrs_query = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "device/getSubManagerUids.graphql"]
        )
        query_variables: dict[str, Any] = {"mgmId": self.import_state.state.mgm_details.mgm_id}
        try:
            query_result = self.import_state.api_connection.call(get_sub_mgrs_query, query_variables=query_variables)
            if "errors" in query_result:
                raise FwoImporterError(
                    f"failed to get sub manager UIDs for super manager mgm id {self.import_state.state.mgm_details.mgm_id!s}: {query_result['errors']!s}"
                )
            mgrs_in_db = query_result["data"]["management"]
        except Exception:
            FWOLogger.exception(
                f"failed to get sub manager UIDs for super manager mgm id {self.import_state.state.mgm_details.mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to get the sub manager UIDs") from None
        mgr_uids_in_db = {mgr["mgm_uid"] for mgr in mgrs_in_db if not mgr.get("do_not_import", False)}
        mgr_uids_in_import = {mgr.manager_uid for mgr in mgr_set}
        mgr_uids_to_remove = list(mgr_uids_in_db - mgr_uids_in_import)
        if not mgr_uids_to_remove:
            return  # nothing to do
        FWOLogger.info(f"marking all entries associated with sub-managers {mgr_uids_to_remove!s} as removed")
        mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "device/markManagersRemoved.graphql"]
        )
        query_variables: dict[str, Any] = {
            "mgmIds": [mgr["mgm_id"] for mgr in mgrs_in_db if mgr["mgm_uid"] in mgr_uids_to_remove],
            "importId": self.import_state.state.import_id,
        }
        try:
            result = self.import_state.api_connection.call(mutation, query_variables=query_variables)

            affected_tables = {key: value["affected_rows"] for key, value in result["data"].items()}
            FWOLogger.debug(f"marked sub-managers {mgr_uids_to_remove!s} as removed in tables: {affected_tables!s}")
            FWOLogger.info(
                f"marked {sum(affected_tables.values())!s} entries as removed for sub-managers {mgr_uids_to_remove!s}"
            )
            self.import_state.state.stats.statistics.network_object_delete_count += affected_tables.get(
                "update_firewall_nw_object", 0
            )
            self.import_state.state.stats.statistics.service_object_delete_count += affected_tables.get(
                "update_firewall_nw_service", 0
            )
            self.import_state.state.stats.statistics.user_object_delete_count += affected_tables.get(
                "update_firewall_nw_user", 0
            )
            self.import_state.state.stats.statistics.zone_object_delete_count += affected_tables.get(
                "update_firewall_zone", 0
            )
            self.import_state.state.stats.statistics.rule_delete_count += affected_tables.get("update_firewall_rule", 0)
            self.import_state.state.stats.statistics.rulebase_delete_count += affected_tables.get(
                "update_firewall_rulebase", 0
            )
        except Exception:
            FWOLogger.exception(
                f"failed to mark sub-managers as removed for super manager mgm id {self.import_state.state.mgm_details.mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to mark sub-managers as removed") from None

    def clear_management(self) -> FwConfigManagerListController:
        FWOLogger.info('this import run will reset the configuration of this management to "empty"')
        config_normalized = FwConfigManagerListController()
        mgm_details = self.import_state.state.mgm_details
        # Reset management
        config_normalized.add_manager(
            manager=FwConfigManager(
                manager_uid=mgm_details.uid,
                manager_name=mgm_details.name,
                is_super_manager=mgm_details.is_super_manager,
                sub_manager_ids=mgm_details.sub_manager_ids,
                domain_name=mgm_details.domain_name,
                domain_uid=mgm_details.domain_uid,
                configs=[],
            )
        )
        if len(self.import_state.state.mgm_details.sub_manager_ids) > 0:
            # Read config
            fwo_api = self.import_state.api_connection

            # Reset submanagement
            for sub_manager_id in self.import_state.state.mgm_details.sub_manager_ids:
                # Fetch sub management details
                mgm_controller = ManagementController(
                    mgm_id=int(sub_manager_id),
                    uid="",
                    devices=[],
                    device_info=DeviceInfo(),
                    connection_info=ConnectionInfo(),
                    importer_hostname="",
                    credential_info=CredentialInfo(),
                    manager_info=ManagerInfo(),
                    domain_info=DomainInfo(),
                )
                mgm_details_raw = mgm_controller.get_mgm_details(fwo_api, sub_manager_id)
                mgm_details = ManagementController.from_json(mgm_details_raw)
                config_normalized.add_manager(
                    manager=FwConfigManager(
                        manager_uid=mgm_details.uid,
                        manager_name=mgm_details.name,
                        is_super_manager=mgm_details.is_super_manager,
                        sub_manager_ids=mgm_details.sub_manager_ids,
                        domain_name=mgm_details.domain_name,
                        domain_uid=mgm_details.domain_uid,
                        configs=[],
                    )
                )
        # Reset objects
        for management in config_normalized.ManagerSet:
            management.configs.append(
                FwConfigNormalized(
                    action=ConfigAction.INSERT,
                    network_objects={},
                    service_objects={},
                    users={},
                    zone_objects={},
                    rulebases=[],
                    gateways=[],
                )
            )
        self.import_state.state.is_clearing_import = True  # the now following import is a full one

        return config_normalized

    def update_diffs(
        self,
        prev_config: FwConfigNormalized,
        prev_global_config: FwConfigNormalized | None,
        single_manager: FwConfigManager,
    ) -> None:
        if self.normalized_config is not None:
            label_import = FwConfigImportLabel(self.import_state.api_call)
            label_import.upsert_labels(FwConfigImportLabel.collect_labels(self.normalized_config))

        self._fw_config_import_object.update_object_diffs(prev_config, prev_global_config, single_manager)

        if fwo_globals.shutdown_requested:
            raise ImportInterruptionError("Shutdown requested during updateObjectDiffs.")

        self._fw_config_import_rule.update_rulebase_diffs(prev_config)

        if fwo_globals.shutdown_requested:
            raise ImportInterruptionError("Shutdown requested during updateRulebaseDiffs.")

        self._fw_config_import_gateway.update_gateway_diffs()

    def write_latest_config(self) -> None:
        if self.import_state.state.import_version > 8:  # noqa: PLR2004
            if self.import_state.state.import_file_name != "" or self.import_state.state.is_clearing_import:
                self.drop_latest_config_instead_of_unfetched_config()
                return
            if self.normalized_config is None:
                raise FwoImporterError("cannot write latest config: NormalizedConfig is None")
            # convert FwConfigImport to FwConfigNormalized
            self.normalized_config = FwConfigNormalized(
                action=self.normalized_config.action,
                network_objects=self.normalized_config.network_objects,
                service_objects=self.normalized_config.service_objects,
                users=self.normalized_config.users,
                zone_objects=self.normalized_config.zone_objects,
                rulebases=self.normalized_config.rulebases,
                gateways=self.normalized_config.gateways,
                ConfigFormat=self.normalized_config.ConfigFormat,
            )

            self.delete_latest_config_of_management()
            insert_mutation = FwoApi.get_graphql_code(
                [fwo_const.GRAPHQL_QUERY_PATH + "import/storeLatestConfig.graphql"]
            )
            try:
                query_variables: dict[str, Any] = {
                    "mgmId": self.import_state.state.mgm_details.current_mgm_id,
                    "importId": self.import_state.state.import_id,
                    "config": self.normalized_config.model_dump_json(),
                }
                import_result = self.import_state.api_call.call(insert_mutation, query_variables=query_variables)
                if "errors" in import_result:
                    FWOLogger.exception(
                        "fwo_api:storeLatestConfig - error while writing importable config for mgm id "
                        + str(self.import_state.state.mgm_details.current_mgm_id)
                        + ": "
                        + str(import_result["errors"])
                    )
                    FWOLogger.warning(
                        f"error while writing latest config for import_id {self.import_state.state.import_id}, mgm_id: {self.import_state.state.mgm_details.mgm_id}, mgm_uid: {self.import_state.state.mgm_details.uid}"
                    )
                else:
                    _ = import_result["data"]["insert_latest_config"]["affected_rows"]
            except Exception:
                FWOLogger.exception(
                    f"failed to write latest normalized config for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
                )
                raise

    def drop_latest_config_instead_of_unfetched_config(self) -> None:
        """
        Remove the latest config of the management instead of writing a config that was not fetched from it.

        The latest config marks the last config fetched from the management, from which the change detection
        (Check Point) checks for changes. A config read from a file or URI can be older than the config on the
        management, and a clearing import writes an empty config; in both cases the next import has to fetch the
        config.
        """
        mgm_id = self.import_state.state.mgm_details.current_mgm_id
        source = "an empty config of a clearing import" if self.import_state.state.is_clearing_import else "a file"
        FWOLogger.debug(f"config of mgm id {mgm_id} is {source}, it is not stored as its latest config")
        if not self.delete_latest_config_of_management():
            raise FwoImporterError(f"could not delete the latest config of mgm id {mgm_id} after an import of {source}")

    def delete_latest_config_of_management(self) -> bool:
        """Delete the latest config of the management; returns whether this succeeded."""
        delete_mutation = FwoApi.get_graphql_code(
            [fwo_const.GRAPHQL_QUERY_PATH + "import/deleteLatestConfigOfManagement.graphql"]
        )
        try:
            query_variables: dict[str, Any] = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
            import_result = self.import_state.api_call.call(delete_mutation, query_variables=query_variables)
            if "errors" in import_result:
                FWOLogger.exception(
                    "fwo_api:import_latest_config - error while deleting last config for mgm id "
                    + str(self.import_state.state.mgm_details.current_mgm_id)
                    + ": "
                    + str(import_result["errors"])
                )
                return False
            _ = import_result["data"]["delete_latest_config"]["affected_rows"]
        except Exception:
            FWOLogger.exception(
                f"failed to delete latest normalized config for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            return False
        return True

    def get_latest_import_id(self) -> int | None:
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/getLastSuccessImport.graphql"])
        query_variables: dict[str, Any] = {"mgmId": self.import_state.state.mgm_details.mgm_id}
        try:
            query_result = self.import_state.api_connection.call(query, query_variables=query_variables)
            if "errors" in query_result:
                raise FwoImporterError(
                    f"failed to get latest import id for mgm id {self.import_state.state.mgm_details.mgm_id!s}: {query_result['errors']!s}"
                )
            if len(query_result["data"]["import_control"]) == 0:
                return None
            return query_result["data"]["import_control"][0]["control_id"]
        except Exception:
            FWOLogger.exception(
                f"failed to get latest import id for mgm id {self.import_state.state.mgm_details.mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to get the latest import id")

    # return previous config or empty config if there is none; only returns the config of a single management
    def get_latest_config(self) -> FwConfigNormalized:
        mgm_id = self.import_state.state.mgm_details.current_mgm_id
        prev_config = FwConfigNormalized()

        latest_import_id = self.get_latest_import_id()
        if latest_import_id is None:
            FWOLogger.info(f"first import - no existing import was found for mgm id {mgm_id}")  # TODO: change msg
            return prev_config

        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "import/getLatestConfig.graphql"])
        query_variables: dict[str, Any] = {"mgmId": mgm_id}
        try:
            query_result = self.import_state.api_connection.call(query, query_variables=query_variables)
            if "errors" in query_result:
                raise FwoImporterError(
                    f"failed to get latest config for mgm id {self.import_state.state.mgm_details.mgm_id!s}: {query_result['errors']!s}"
                )
            if len(query_result["data"]["latest_config"]) > 0:  # do we have a prev config?
                if query_result["data"]["latest_config"][0]["import_id"] == latest_import_id:
                    return FwConfigNormalized.model_validate_json(query_result["data"]["latest_config"][0]["config"])
                FWOLogger.warning(
                    f"fwo_api:import_latest_config - latest config for mgm id {mgm_id} did not match last import id {latest_import_id}"
                )
            FWOLogger.info("fetching latest config from DB as fallback")
            return self.get_latest_config_from_db()
        except Exception:
            FWOLogger.exception(
                f"failed to get latest normalized config for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to get the previous config")

    def get_latest_config_from_db(self) -> FwConfigNormalized:
        params: dict[str, Any] = {"mgm-ids": [self.import_state.state.mgm_details.current_mgm_id]}
        result = self.import_state.api_connection.call_endpoint("POST", "api/NormalizedConfig/Get", params=params)
        try:
            return FwConfigNormalized.model_validate(result)
        except Exception:
            FWOLogger.exception(
                f"failed to get latest normalized config from db for mgm id {self.import_state.state.mgm_details.mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to get the latest config")

    def _sort_lists(self, config: FwConfigNormalized) -> None:
        # sort lists in config to have consistent ordering for diff checks
        config.rulebases.sort(key=lambda rb: rb.uid)
        if any(gw.Uid is None for gw in config.gateways):
            raise FwoImporterError(
                "found gateway without UID while sorting gateways for consistency check - this should not happen"
            )
        config.gateways.sort(key=lambda gw: gw.Uid or "")
        for gw in config.gateways:
            gw.RulebaseLinks.sort(key=lambda rbl: f"{rbl.from_rulebase_uid}-{rbl.from_rule_uid}-{rbl.to_rulebase_uid}")
            if gw.EnforcedPolicyUids is not None:
                gw.EnforcedPolicyUids.sort()
            if gw.EnforcedNatPolicyUids is not None:
                gw.EnforcedNatPolicyUids.sort()
            # TODO: interfaces and routing as soon as they are implemented

    def consistency_check_config_against_db(self) -> None:
        normalized_config = self.normalized_config
        if normalized_config is None:
            raise FwoImporterError("cannot perform consistency check: NormalizedConfig is None")
        normalized_config_from_db = self.get_latest_config_from_db()
        self._sort_lists(normalized_config)
        self._sort_lists(normalized_config_from_db)
        # filter gateways from DB which are not part of the current import (e.g. in case of import_disabled)
        normalized_config_from_db.gateways = [
            gw
            for gw in normalized_config_from_db.gateways
            if any(gw.Uid == imported_gw.Uid for imported_gw in normalized_config.gateways)
        ]
        # labels are global and not part of the config read back from the database
        all_diffs = find_all_diffs(
            normalized_config.model_dump(exclude={"labels"}),
            normalized_config_from_db.model_dump(exclude={"labels"}),
            strict=True,
        )
        if len(all_diffs) > 0:
            FWOLogger.warning(
                f"normalized config for mgm id {self.import_state.state.mgm_details.current_mgm_id} is inconsistent to database state: {all_diffs[0]}"
            )
            FWOLogger.debug(f"all {len(all_diffs)} differences:\n\t" + "\n\t".join(all_diffs))
            # TODO: long-term this should raise an error:

    def check_and_fix_db_consistency(
        self,
        previous_config: FwConfigNormalized,
        previous_global_config: FwConfigNormalized | None,
    ) -> None:
        """
        Check consistency of the latest config (=previous config) built from database state before import.
        If inconsistencies are found, they will be fixed in the database by marking objects/rules/links as removed.
        """
        consistency_checker = FwConfigImportCheckConsistency(self.import_state.state)
        consistency_checker.check_config_consistency(previous_config, previous_global_config, fix_config=True)
        self.fix_objects_in_db(
            consistency_checker.network_objects_to_remove,
            consistency_checker.service_objects_to_remove,
            consistency_checker.user_objects_to_remove,
        )
        self.fix_rules_in_db(consistency_checker.rules_to_remove)
        self.fix_rulebase_links_in_db(previous_config)
        self.fix_rule_to_gw_refs_in_db(previous_config, previous_global_config)
        self.fix_ref_tables_in_db()
        self.fix_changelog_rule()

    def fix_objects_in_db(self, nwobj_uids: list[str], svcobj_uids: list[str], user_uids: list[str]) -> None:
        """
        Sets removed flag on network objects, service objects and user objects with the given UIDs in the database
        to fix consistency issues.
        """
        if not nwobj_uids and not svcobj_uids and not user_uids:
            return  # nothing to do

        mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "allObjects/upsertObjects.graphql"]
        )

        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
            "importId": self.import_state.state.import_id,
            "newNwObjects": [],
            "newSvcObjects": [],
            "newUsers": [],
            "newZones": [],
            "removedNwObjectUids": nwobj_uids,
            "removedSvcObjectUids": svcobj_uids,
            "removedUserUids": user_uids,
            "removedZoneUids": [],
        }

        try:
            result = self.import_state.api_call.call(mutation, query_variables=query_variables, analyze_payload=True)

            removed_nwobj_ids = result["data"]["update_firewall_nw_object"]["returning"]
            removed_nwsvc_ids = result["data"]["update_firewall_nw_service"]["returning"]
            removed_user_ids = result["data"]["update_firewall_nw_user"]["returning"]
            FWOLogger.info(
                f"removed {len(removed_nwobj_ids)!s} network objects, {len(removed_nwsvc_ids)!s} service objects and {len(removed_user_ids)!s} user objects from DB to fix consistency issues"
            )
            self.import_state.state.stats.statistics.inconsistent_nwobj_delete_count += len(removed_nwobj_ids)
            self.import_state.state.stats.statistics.inconsistent_svcobj_delete_count += len(removed_nwsvc_ids)
            self.import_state.state.stats.statistics.inconsistent_userobj_delete_count += len(removed_user_ids)
        except Exception:
            FWOLogger.exception(
                f"failed to fix object consistency issues for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to fix object consistency issues") from None

    def fix_rules_in_db(self, rule_uids: list[str]) -> None:
        """
        Sets removed flag on rules with the given UIDs in the database to fix consistency issues.
        """
        if not rule_uids:
            return  # nothing to do

        mutation = """
            mutation markRulesRemoved($importId: bigint!, $mgmId: Int!, $uids: [String!]!) {
                update_firewall_rule(where: {removed: { _is_null: true }, rule_uid: {_in: $uids}, mgm_id: {_eq: $mgmId}}, _set: {removed: $importId}) {
                    affected_rows
                    returning { rule_id rule_src_labels rule_dst_labels }
                }
            }
        """
        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
            "importId": self.import_state.state.import_id,
            "uids": rule_uids,
        }
        try:
            result = self.import_state.api_call.call(mutation, query_variables=query_variables, analyze_payload=True)

            removed_rule_ids = result["data"]["update_firewall_rule"]["returning"]
            FWOLogger.info(f"marked {len(removed_rule_ids)!s} rules as removed in DB to fix consistency issues")
            self.import_state.state.stats.statistics.inconsistent_rule_delete_count += len(removed_rule_ids)
            self.close_label_assignments_of_fixed_rules(removed_rule_ids)
        except Exception:
            FWOLogger.exception(
                f"failed to fix rule consistency issues for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to fix rule consistency issues") from None

    def close_label_assignments_of_fixed_rules(self, removed_rules: list[dict[str, Any]]) -> None:
        """
        Close the label assignments of the rule versions the consistency fix marked as removed, as update_rulebase_diffs
        does for the rule versions it removes. Nothing is written if none of them carried labels.

        Args:
            removed_rules (list[dict[str, Any]]): The removed rule versions with rule_id, rule_src_labels and rule_dst_labels.

        """
        labelled_rule_ids: list[int] = [
            int(rule["rule_id"]) for rule in removed_rules if rule.get("rule_src_labels") or rule.get("rule_dst_labels")
        ]
        if len(labelled_rule_ids) == 0:
            return
        rule_label_import = FwConfigImportRuleLabel(self.import_state.api_call, self.import_state.state.import_id)
        rule_label_import.write_rule_label_assignments({}, labelled_rule_ids)

    def fix_rulebase_links_in_db(self, previous_config: FwConfigNormalized) -> None:
        """
        Removes inconsistent rulebase links from the database to fix consistency issues.
        """
        mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/removeInconsistentRulebaseLinks.graphql"]
        )
        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
            "importId": self.import_state.state.import_id,
        }
        try:
            result = self.import_state.api_call.call(mutation, query_variables=query_variables)

            removed_links: int = result["data"]["update_firewall_rulebase_link"]["affected_rows"]
            if removed_links > 0:
                FWOLogger.info(
                    f"removed {removed_links!s} inconsistent rulebase links from DB to fix consistency issues"
                )
            self.import_state.state.stats.statistics.inconsistent_rulebase_link_delete_count += removed_links
        except Exception:
            FWOLogger.exception(
                f"failed to remove inconsistent rulebase links for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to remove inconsistent rulebase links") from None

        if not removed_links:
            return  # nothing to do

        # if we removed any links, we need to update the previous config to reflect the changes
        rb_link_query = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/getRulebaseLinksByMgmId.graphql"]
        )
        mgm_id = self.import_state.state.mgm_details.current_mgm_id
        rb_link_query_variables: dict[str, Any] = {
            "mgmId": mgm_id,
        }
        try:
            rb_link_result = self.import_state.api_call.call(rb_link_query, query_variables=rb_link_query_variables)
            if "errors" in rb_link_result:
                raise FwoImporterError(
                    f"failed to fetch rulebase links for mgm id {mgm_id!s}: {rb_link_result['errors']!s}"
                )
            # update the previous config with the new rulebase links
            rb_links_by_device = {
                device["dev_uid"]: [
                    RulebaseLinkUidBased(
                        from_rulebase_uid=link["rulebaseByFromRulebaseId"]["uid"]
                        if link["rulebaseByFromRulebaseId"]
                        else None,
                        from_rule_uid=link["rule"]["rule_uid"] if link["rule"] else None,
                        to_rulebase_uid=link["rulebase"]["uid"],
                        link_type=link["stm_link_type"]["name"],
                        is_initial=link["is_initial"],
                        is_global=link["is_global"],
                        is_section=link["is_section"],
                    )
                    for link in device["rulebase_links"]
                ]
                for device in rb_link_result["data"]["device"]
            }

            for gw in previous_config.gateways:
                if gw.Uid not in rb_links_by_device:
                    raise FwoImporterError(
                        f"gateway with UID {gw.Uid!s} not found in rulebase links fetched from DB for mgm id {mgm_id!s}"
                    )
                gw.RulebaseLinks = rb_links_by_device[gw.Uid]
        except Exception:
            FWOLogger.exception(f"failed to fetch rulebase links for mgm id {mgm_id!s}: {traceback.format_exc()!s}")
            raise FwoImporterError("error while trying to fetch rulebase links") from None

    def get_rule_owner_mgm_ids(self) -> list[int]:
        """Return the management whose rules are looked up and, for a sub-manager, its super manager."""
        mgm_details = self.import_state.state.mgm_details
        mgm_ids = [mgm_details.current_mgm_id]
        if mgm_details.is_super_manager and mgm_details.current_mgm_id != mgm_details.mgm_id:
            mgm_ids.append(mgm_details.mgm_id)
        return mgm_ids

    @staticmethod
    def map_active_rules_by_uid(rules: list[dict[str, Any]], mgm_id: int) -> dict[str, tuple[int, int]]:
        """
        Map rule uids to the id and create import of their active version. A rule of the management itself takes
        precedence over a rule of its super manager with the same uid.
        """
        ordered_rules = sorted(rules, key=lambda rule: rule.get("mgm_id") == mgm_id)
        return {rule["rule_uid"]: (rule["rule_id"], rule["rule_create"]) for rule in ordered_rules}

    def _insert_missing_rule_to_gw_refs_in_db(self, refs_to_add: set[tuple[str, str]]) -> None:
        """Inserts missing rule enforced on gateway references to the database to fix consistency issues."""
        if not refs_to_add:
            return  # nothing to do
        mgm_id = self.import_state.state.mgm_details.current_mgm_id
        fetch_rule_ids_query = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/getRulesByUidsWithCreate.graphql"]
        )
        fetch_rule_ids_variables: dict[str, Any] = {
            "mgmId": mgm_id,
            # gateways of a sub-manager also enforce rules of their super manager (e.g. Global or shared rules)
            "mgmIds": self.get_rule_owner_mgm_ids(),
            "uids": sorted({rule_uid for rule_uid, _gw_uid in refs_to_add}),
        }
        try:
            fetch_rule_ids_result = self.import_state.api_call.call(
                fetch_rule_ids_query, query_variables=fetch_rule_ids_variables, analyze_payload=True
            )
            if "errors" in fetch_rule_ids_result:
                raise FwoImporterError(
                    f"failed to fetch rule ids for rule UIDs {fetch_rule_ids_variables['uids']!s} for mgm id {mgm_id!s}: {fetch_rule_ids_result['errors']!s}"
                )
            rule_uid_to_id_create = self.map_active_rules_by_uid(fetch_rule_ids_result["data"]["firewall_rule"], mgm_id)
        except Exception:
            FWOLogger.exception(
                f"failed to fetch rule ids for rule UIDs {fetch_rule_ids_variables['uids']!s} for mgm id {mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to fetch rule ids for rule UIDs") from None
        refs_with_active_rule = sorted(ref for ref in refs_to_add if ref[0] in rule_uid_to_id_create)
        for rule_uid in sorted({rule_uid for rule_uid, _gw_uid in refs_to_add} - rule_uid_to_id_create.keys()):
            # e.g. a shared rule that the import of the super manager has just removed: the diff of this
            # management removes its references
            FWOLogger.warning(f"rule {rule_uid} has no active version; its missing gateway references are not added")
        if not refs_with_active_rule:
            return
        mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/insertRuleEnforcedOnGateway.graphql"]
        )
        query_variables: dict[str, Any] = {
            "rulesEnforcedOnGateway": [
                {
                    "rule_id": rule_uid_to_id_create[rule_uid][0],
                    "dev_id": self.import_state.state.gateway_map[mgm_id][gw_uid],
                    "created": rule_uid_to_id_create[rule_uid][1],
                }
                for rule_uid, gw_uid in refs_with_active_rule
            ],
        }
        try:
            result = self.import_state.api_call.call(mutation, query_variables=query_variables, analyze_payload=True)

            added_refs = result["data"]["insert_firewall_rule_enforced_on_gateway"]["affected_rows"]
            FWOLogger.info(
                f"added {added_refs!s} missing rule enforced on gateway references to DB to fix consistency issues"
            )
        except Exception:
            FWOLogger.exception(
                f"failed to add missing rule enforced on gateway references for mgm id {mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to add missing rule enforced on gateway references") from None

    def fix_rule_to_gw_refs_in_db(
        self, previous_config: FwConfigNormalized, previous_global_config: FwConfigNormalized | None
    ) -> None:
        """
        Set inconsistent rule_enforced_on_gateway entries removed and insert missing ones.
        """
        mgm_id = self.import_state.state.mgm_details.current_mgm_id
        if mgm_id not in self.import_state.state.gateway_map:
            # no gateways assigned to management (e.g. super-mgr)
            return
        gw_ids = list(self.import_state.state.gateway_map[mgm_id].values())
        query = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/getRulesEnforcedOnGateways.graphql"]
        )
        query_variables: dict[str, Any] = {
            "gwIds": gw_ids,
        }
        try:
            result = self.import_state.api_call.call(query, query_variables=query_variables)
            if "errors" in result:
                raise FwoImporterError(
                    f"failed to get rules enforced on gateways for mgm id {mgm_id!s}: {result['errors']!s}"
                )
            rules_enforced_on_gw = result["data"]["firewall_rule_enforced_on_gateway"]
        except Exception:
            FWOLogger.exception(
                f"failed to get rules enforced on gateways for mgm id {mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError("error while trying to get rules enforced on gateways") from None
        # need to set removed flag on active refs referencing removed rule
        ref_with_removed_rule_exists = any(ref for ref in rules_enforced_on_gw if ref["rule"]["removed"] is not None)
        # comparing expected refs from config with existing refs to *active* rules to determine missing refs to add
        expected_refs = FwConfigImportRule.get_rule_to_gw_refs(
            previous_config.rulebases,
            previous_global_config.rulebases if previous_global_config else None,
            previous_config.gateways,
        )
        refs_in_db_active_rule = {
            (ref["rule"]["rule_uid"], ref["device"]["dev_uid"])
            for ref in rules_enforced_on_gw
            if ref["rule"]["removed"] is None
        }
        refs_to_add = expected_refs - refs_in_db_active_rule
        # Note: incorrect entries referencing *active* rules will not be fixed here.
        unexpected_refs_in_db = sum(
            1
            for ref in rules_enforced_on_gw
            if ref["rule"]["removed"] is None
            and (ref["rule"]["rule_uid"], ref["device"]["dev_uid"]) not in expected_refs
        )
        if unexpected_refs_in_db > 0:
            FWOLogger.warning(
                f"{unexpected_refs_in_db} inconsistent rule enforced on gateway refs cannot be removed as they reference active rules"
            )
        if ref_with_removed_rule_exists:
            mutation = FwoApi.get_graphql_code(
                file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/removeInconsistentEnforcedOnGateways.graphql"]
            )
            query_variables: dict[str, Any] = {
                "gwIds": gw_ids,
                "importId": self.import_state.state.import_id,
            }
            try:
                result = self.import_state.api_call.call(mutation, query_variables=query_variables)
                if "errors" in result:
                    raise FwoImporterError(
                        f"failed to remove inconsistent rule enforced on gateway references for mgm id {mgm_id!s}: {result['errors']!s}"
                    )
                removed_refs = result["data"]["update_firewall_rule_enforced_on_gateway"]["affected_rows"]
                FWOLogger.info(
                    f"removed {removed_refs!s} inconsistent rule enforced on gateway references from DB to fix consistency issues"
                )
                self.import_state.state.stats.statistics.inconsistent_ref_delete_count += removed_refs
            except Exception:
                FWOLogger.exception(
                    f"failed to remove inconsistent rule enforced on gateway references for mgm id {mgm_id!s}: {traceback.format_exc()!s}"
                )
                raise FwoImporterError(
                    "error while trying to remove inconsistent rule enforced on gateway references"
                ) from None

        if refs_to_add:
            self._insert_missing_rule_to_gw_refs_in_db(refs_to_add)

    def fix_ref_tables_in_db(self) -> None:
        """
        Check ref tables for active references to objects/rules which were marked as removed and remove these
        references to fix consistency issues.
        """
        mutation = FwoApi.get_graphql_code(file_list=[fwo_const.GRAPHQL_QUERY_PATH + "allObjects/fixRefTables.graphql"])
        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
            "importId": self.import_state.state.import_id,
        }
        try:
            result = self.import_state.api_call.call(mutation, query_variables=query_variables)

            affected_rows = {key: value["affected_rows"] for key, value in result["data"].items()}
            if sum(affected_rows.values()) > 0:
                FWOLogger.info(
                    f"fixed references to removed objects/rules in ref tables to fix consistency issues: {affected_rows!s}"
                )
            self.import_state.state.stats.statistics.inconsistent_ref_delete_count += sum(affected_rows.values())
        except Exception:
            FWOLogger.exception(
                f"failed to fix references to removed objects/rules in ref tables for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError(
                "error while trying to fix references to removed objects/rules in ref tables"
            ) from None

    def fix_changelog_rule(self) -> None:
        """
        Fix changelog entries with old_rule_id == new_rule_id (both containing new_rule_id due to a bug in the past)
        """
        get_changelog_entries_query = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/getChangelogRulesCForMgm.graphql"]
        )
        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
        }
        try:
            result = self.import_state.api_call.call(get_changelog_entries_query, query_variables=query_variables)
            if "errors" in result:
                raise FwoImporterError(
                    f"failed to get changelog entries for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {result['errors']!s}"
                )
            changelog_entries = result["data"]["changelog_rule"]
            entries_to_fix = [
                entry
                for entry in changelog_entries
                if entry["new_rule_id"] is not None
                and entry["old_rule_id"] is not None
                and entry["new_rule_id"] == entry["old_rule_id"]
            ]
            if not entries_to_fix:
                return  # nothing to fix
            FWOLogger.info(
                f"found {len(entries_to_fix)!s} changelog entries with identical new and old rule id for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}, fixing these entries now"
            )
            # get correct old rule ids
            get_rule_ids_mutation = FwoApi.get_graphql_code(
                file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/getRulesByUidsForMgm.graphql"]
            )
            get_rule_ids_variables: dict[str, Any] = {
                "mgmId": self.import_state.state.mgm_details.current_mgm_id,
                "ruleUids": list({entry["rule"]["rule_uid"] for entry in entries_to_fix}),
            }
            get_rule_ids_result = self.import_state.api_call.call(
                get_rule_ids_mutation, query_variables=get_rule_ids_variables, analyze_payload=True
            )
            if "errors" in get_rule_ids_result:
                raise FwoImporterError(
                    f"failed to get rule ids for UIDs of changelog entries to fix for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {get_rule_ids_result['errors']!s}"
                )
            correct_old_rule_ids: dict[int, int] = {}
            for entry in entries_to_fix:
                rule_uid = entry["rule"]["rule_uid"]
                new_rule_id = entry["new_rule_id"]
                correct_old_rule_id = max(
                    rule["rule_id"]
                    for rule in get_rule_ids_result["data"]["firewall_rule"]
                    if rule["rule_uid"] == rule_uid and rule["rule_id"] < new_rule_id
                )
                correct_old_rule_ids[entry["log_rule_id"]] = correct_old_rule_id
            changelog_rule_updates = {
                "updates": [
                    {"where": {"log_rule_id": {"_eq": log_rule_id}}, "_set": {"old_rule_id": old_rule_id}}
                    for log_rule_id, old_rule_id in correct_old_rule_ids.items()
                ]
            }
            update_changelog_entries_mutation = FwoApi.get_graphql_code(
                file_list=[fwo_const.GRAPHQL_QUERY_PATH + "rule/updateChangelogRuleEntries.graphql"]
            )
            update_result = self.import_state.api_call.call(
                update_changelog_entries_mutation, query_variables=changelog_rule_updates, analyze_payload=True
            )
            if "errors" in update_result:
                raise FwoImporterError(
                    f"failed to update changelog entries with correct old rule ids for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {update_result['errors']!s}"
                )
            updated_entries = sum(
                update["affected_rows"] for update in update_result["data"]["update_changelog_rule_many"]
            )
            FWOLogger.info(
                f"updated {updated_entries!s} changelog entries with correct old rule ids for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}"
            )
        except Exception:
            FWOLogger.exception(
                f"failed to fix changelog entries with identical new and old rule id for mgm id {self.import_state.state.mgm_details.current_mgm_id!s}: {traceback.format_exc()!s}"
            )
            raise FwoImporterError(
                "error while trying to fix changelog entries with identical new and old rule id"
            ) from None
