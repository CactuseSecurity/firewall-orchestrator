from __future__ import annotations

import datetime as dt
import traceback
from enum import Enum
from typing import TYPE_CHECKING, Any

import fwo_const
from fwo_api_call import FwoApi
from fwo_exceptions import FwoDuplicateKeyViolationError, FwoImporterError
from fwo_log import ChangeLogger, FWOLogger
from models.networkobject import NetworkObjectForImport
from models.serviceobject import ServiceObjectForImport
from models.time_object import TimeObject, TimeObjectForImport
from services.service_provider import ServiceProvider

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
    from models.fwconfig_normalized import FwConfigNormalized
    from models.fwconfigmanager import FwConfigManager
    from services.group_flats_mapper import GroupFlatsMapper
    from services.uid2id_mapper import Uid2IdMapper


class Type(Enum):
    NETWORK_OBJECT = "network_object"
    SERVICE_OBJECT = "service_object"
    USER = "user"


# this class is used for importing a config into the FWO API
class FwConfigImportObject:
    import_state: ImportStateController
    normalized_config: FwConfigNormalized | None = None
    global_normalized_config: FwConfigNormalized | None = None
    prev_global_normalized_config: FwConfigNormalized | None = None
    group_flats_mapper: GroupFlatsMapper
    prev_group_flats_mapper: GroupFlatsMapper
    uid2id_mapper: Uid2IdMapper

    def __init__(self):
        # Get state, config and services.
        service_provider = ServiceProvider()
        global_state = service_provider.get_global_state()
        self.import_state = global_state.import_state
        self.normalized_config = global_state.normalized_config
        self.global_normalized_config = global_state.global_normalized_config
        self.group_flats_mapper = service_provider.get_group_flats_mapper(self.import_state.state.import_id)
        self.prev_group_flats_mapper = service_provider.get_prev_group_flats_mapper(self.import_state.state.import_id)
        self.uid2id_mapper = service_provider.get_uid2id_mapper(self.import_state.state.import_id)

    def update_object_diffs(
        self,
        prev_config: FwConfigNormalized,
        prev_global_config: FwConfigNormalized | None,
        single_manager: FwConfigManager,
    ):
        change_logger = ChangeLogger()
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.update_object_diffs")
        # groups of a sub-manager may contain objects of the super manager, see is_member_unchanged
        self.prev_global_normalized_config = prev_global_config
        # calculate network object diffs
        # here we are handling the previous config as a dict for a while
        deleted_nw_obj_uids: list[str] = list(
            prev_config.network_objects.keys() - self.normalized_config.network_objects.keys()
        )
        new_nw_obj_uids: list[str] = list(
            self.normalized_config.network_objects.keys() - prev_config.network_objects.keys()
        )
        nw_obj_uids_in_both: list[str] = list(
            self.normalized_config.network_objects.keys() & prev_config.network_objects.keys()
        )

        # For correct changelog and stats.
        changed_nw_objs: list[str] = []
        changed_svcs: list[str] = []

        # decide if it is prudent to mix changed, deleted and added rules here:
        for nw_obj_uid in nw_obj_uids_in_both:
            if self.normalized_config.network_objects[nw_obj_uid] != prev_config.network_objects[nw_obj_uid]:
                new_nw_obj_uids.append(nw_obj_uid)
                deleted_nw_obj_uids.append(nw_obj_uid)
                changed_nw_objs.append(nw_obj_uid)

        # calculate service object diffs
        deleted_svc_obj_uids: list[str] = list(
            prev_config.service_objects.keys() - self.normalized_config.service_objects.keys()
        )
        new_svc_obj_uids: list[str] = list(
            self.normalized_config.service_objects.keys() - prev_config.service_objects.keys()
        )
        svc_obj_uids_in_both: list[str] = list(
            self.normalized_config.service_objects.keys() & prev_config.service_objects.keys()
        )

        for svc_obj_uid in svc_obj_uids_in_both:
            if self.normalized_config.service_objects[svc_obj_uid] != prev_config.service_objects[svc_obj_uid]:
                new_svc_obj_uids.append(svc_obj_uid)
                deleted_svc_obj_uids.append(svc_obj_uid)
                changed_svcs.append(svc_obj_uid)

        # calculate user diffs
        deleted_user_uids: list[str] = list(prev_config.users.keys() - self.normalized_config.users.keys())
        new_user_uids: list[str] = list(self.normalized_config.users.keys() - prev_config.users.keys())
        user_uids_in_both: list[str] = list(self.normalized_config.users.keys() & prev_config.users.keys())
        for user_uid in user_uids_in_both:
            if self.normalized_config.users[user_uid] != prev_config.users[user_uid]:
                new_user_uids.append(user_uid)
                deleted_user_uids.append(user_uid)

        # initial mapping of object uids to ids. needs to be updated, if more objects are created in the db after this point
        # TODO: only fetch objects needed later. Esp for !isFullImport. but: newNwObjIds not enough!
        # -> newObjs + extract all objects from new/changed rules and groups, flatten them. Complete?
        self.uid2id_mapper.update_network_object_mapping(is_global=single_manager.is_super_manager)
        self.uid2id_mapper.update_service_object_mapping(is_global=single_manager.is_super_manager)
        self.uid2id_mapper.update_user_mapping(is_global=single_manager.is_super_manager)
        self.uid2id_mapper.update_zone_mapping(is_global=single_manager.is_super_manager)

        self.group_flats_mapper.init_config(self.normalized_config, self.global_normalized_config)
        self.prev_group_flats_mapper.init_config(prev_config, prev_global_config)

        # need to do this first, since we need the old object IDs for the group memberships
        # TODO: computationally expensive? Even without changes, all group objects and their members are compared to the previous config.
        self.remove_outdated_memberships(prev_config, Type.NETWORK_OBJECT)
        self.remove_outdated_memberships(prev_config, Type.SERVICE_OBJECT)
        self.remove_outdated_memberships(prev_config, Type.USER)

        # calculate zone object diffs
        deleted_zone_names: list[str] = list(
            prev_config.zone_objects.keys() - self.normalized_config.zone_objects.keys()
        )
        new_zone_names: list[str] = list(self.normalized_config.zone_objects.keys() - prev_config.zone_objects.keys())
        zone_names_in_both: list[str] = list(
            self.normalized_config.zone_objects.keys() & prev_config.zone_objects.keys()
        )
        changed_zones: list[str] = []

        for zone_name in zone_names_in_both:
            if self.normalized_config.zone_objects[zone_name] != prev_config.zone_objects[zone_name]:
                new_zone_names.append(zone_name)
                deleted_zone_names.append(zone_name)
                changed_zones.append(zone_name)

        # add newly created objects
        (
            new_nw_obj_ids,
            new_svc_obj_ids,
            new_user_ids,
            new_zone_ids,
            removed_nw_obj_ids,
            removed_svc_obj_ids,
            _,
            _,
        ) = self.update_objects_via_api(
            single_manager,
            new_nw_obj_uids,
            new_svc_obj_uids,
            new_user_uids,
            new_zone_names,
            deleted_nw_obj_uids,
            deleted_svc_obj_uids,
            deleted_user_uids,
            deleted_zone_names,
        )
        self.update_time_objs_via_api(
            prev_config.time_objects, self.normalized_config.time_objects, is_global=single_manager.is_super_manager
        )

        self.uid2id_mapper.add_network_object_mappings(new_nw_obj_ids, is_global=single_manager.is_super_manager)
        self.uid2id_mapper.add_service_object_mappings(new_svc_obj_ids, is_global=single_manager.is_super_manager)
        self.uid2id_mapper.add_user_mappings(new_user_ids, is_global=single_manager.is_super_manager)
        self.uid2id_mapper.add_zone_mappings(new_zone_ids, is_global=single_manager.is_super_manager)

        # insert new and updated group memberships
        self.add_group_memberships(prev_config, Type.NETWORK_OBJECT)
        self.add_group_memberships(prev_config, Type.SERVICE_OBJECT)
        self.add_group_memberships(prev_config, Type.USER)

        # these objects have really been deleted so there should be no refs to them anywhere! verify this

        # TODO: calculate user diffs
        # TODO: write changelog for zones
        # Get Changed Ids.

        change_logger.create_change_id_maps(
            self.uid2id_mapper,
            changed_nw_objs,
            changed_svcs,
            removed_nw_obj_ids,
            removed_svc_obj_ids,
        )

        # Seperate changes from adds and removes for changelog and stats.

        new_nw_obj_ids = [
            new_nw_obj_id
            for new_nw_obj_id in new_nw_obj_ids
            if new_nw_obj_id["obj_id"] not in list(change_logger.changed_object_id_map.values())
        ]
        removed_nw_obj_ids = [
            removed_nw_obj_id
            for removed_nw_obj_id in removed_nw_obj_ids
            if removed_nw_obj_id["obj_id"] not in list(change_logger.changed_object_id_map.keys())
        ]
        new_svc_obj_ids = [
            new_svc_obj_id
            for new_svc_obj_id in new_svc_obj_ids
            if new_svc_obj_id["svc_id"] not in list(change_logger.changed_service_id_map.values())
        ]
        removed_svc_obj_ids = [
            removed_svc_obj_id
            for removed_svc_obj_id in removed_svc_obj_ids
            if removed_svc_obj_id["svc_id"] not in list(change_logger.changed_service_id_map.keys())
        ]

        # Write change logs to tables.

        self.add_changelog_objs(new_nw_obj_ids, new_svc_obj_ids, removed_nw_obj_ids, removed_svc_obj_ids)

        # note changes:
        self.import_state.state.stats.increment_network_object_add_count(len(new_nw_obj_ids))
        self.import_state.state.stats.increment_network_object_delete_count(len(removed_nw_obj_ids))
        self.import_state.state.stats.increment_network_object_change_count(
            len(change_logger.changed_object_id_map.items())
        )
        self.import_state.state.stats.increment_service_object_add_count(len(new_svc_obj_ids))
        self.import_state.state.stats.increment_service_object_delete_count(len(removed_svc_obj_ids))
        self.import_state.state.stats.increment_service_object_change_count(
            len(change_logger.changed_service_id_map.items())
        )

    # TODO: split into multiple functions again, as large queries are not handled efficiently in some scenarios
    def update_objects_via_api(
        self,
        single_manager: FwConfigManager,
        new_nw_object_uids: list[str],
        new_svc_obj_uids: list[str],
        new_user_uids: list[str],
        new_zone_names: list[str],
        removed_nw_object_uids: list[str],
        removed_svc_object_uids: list[str],
        removed_user_uids: list[str],
        removed_zone_names: list[str],
    ) -> tuple[
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
        list[dict[str, Any]],
    ]:
        """
        Update objects via FWO API.

        Args:
            single_manager (FwConfigManager): The manager for which the objects are being updated.
            new_nw_object_uids (list[str]): List of UIDs for new network objects to be added.
            new_svc_obj_uids (list[str]): List of UIDs for new service objects to be added.
            new_user_uids (list[str]): List of UIDs for new users to be added.
            new_zone_names (list[str]): List of names for new zones to be added.
            removed_nw_object_uids (list[str]): List of UIDs for network objects to be removed.
            removed_svc_object_uids (list[str]): List of UIDs for service objects to be removed.
            removed_user_uids (list[str]): List of UIDs for users to be removed.
            removed_zone_names (list[str]): List of names for zones to be removed.

        Returns:
            tuple: A tuple containing lists of dictionaries for new and removed objects' IDs.

        """
        # here we also mark old objects removed before adding the new versions
        new_nwobj_ids = []
        new_nwsvc_ids = []
        new_user_ids = []
        new_zone_ids = []
        removed_nwobj_ids = []
        removed_nwsvc_ids = []
        removed_user_ids = []
        removed_zone_ids = []
        this_managements_id = self.import_state.state.lookup_management_id(single_manager.manager_uid)
        if this_managements_id is None:
            raise FwoImporterError(
                f"failed to update objects in updateObjectsViaApi: no management id found for manager uid '{single_manager.manager_uid}'"
            )
        import_mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "allObjects/upsertObjects.graphql"]
        )
        query_variables: dict[str, Any] = {
            "mgmId": this_managements_id,
            "importId": self.import_state.state.import_id,
            "newNwObjects": self.prepare_new_nwobjs(new_nw_object_uids, this_managements_id),
            "newSvcObjects": self.prepare_new_svcobjs(new_svc_obj_uids, this_managements_id),
            "newUsers": self.prepare_new_userobjs(new_user_uids, this_managements_id),
            "newZones": self.prepare_new_zones(new_zone_names, this_managements_id),
            "removedNwObjectUids": removed_nw_object_uids,
            "removedSvcObjectUids": removed_svc_object_uids,
            "removedUserUids": removed_user_uids,
            "removedZoneUids": removed_zone_names,
        }

        FWOLogger.debug(f"fwo_api:importNwObject - import_mutation: {import_mutation}", 9)

        try:
            import_result = self.import_state.api_call.call(
                import_mutation, query_variables=query_variables, analyze_payload=True
            )
            if "errors" in import_result:
                raise FwoImporterError(f"failed to update objects in updateObjectsViaApi: {import_result['errors']!s}")
            _ = (
                int(import_result["data"]["insert_firewall_nw_object"]["affected_rows"])
                + int(import_result["data"]["insert_firewall_nw_service"]["affected_rows"])
                + int(import_result["data"]["insert_firewall_nw_user"]["affected_rows"])
                + int(import_result["data"]["update_firewall_nw_object"]["affected_rows"])
                + int(import_result["data"]["update_firewall_nw_service"]["affected_rows"])
                + int(import_result["data"]["update_firewall_nw_user"]["affected_rows"])
                + int(import_result["data"]["update_firewall_zone"]["affected_rows"])
            )
            new_nwobj_ids = import_result["data"]["insert_firewall_nw_object"]["returning"]
            new_nwsvc_ids = import_result["data"]["insert_firewall_nw_service"]["returning"]
            new_user_ids = import_result["data"]["insert_firewall_nw_user"]["returning"]
            new_zone_ids = import_result["data"]["insert_firewall_zone"]["returning"]
            removed_nwobj_ids = import_result["data"]["update_firewall_nw_object"]["returning"]
            removed_nwsvc_ids = import_result["data"]["update_firewall_nw_service"]["returning"]
            removed_user_ids = import_result["data"]["update_firewall_nw_user"]["returning"]
            removed_zone_ids = import_result["data"]["update_firewall_zone"]["returning"]
        except Exception:
            raise FwoImporterError(f"failed to update objects: {traceback.format_exc()!s}")
        return (
            new_nwobj_ids,
            new_nwsvc_ids,
            new_user_ids,
            new_zone_ids,
            removed_nwobj_ids,
            removed_nwsvc_ids,
            removed_user_ids,
            removed_zone_ids,
        )

    def update_time_objs_via_api(
        self, previous_time_objs: dict[str, TimeObject], current_time_objs: dict[str, TimeObject], is_global: bool
    ) -> None:
        """
        Insert new time objects and update removed time objects via FWO API.
        Also updates uid2id mapping for time objects and import statistics.
        """
        self.uid2id_mapper.update_time_object_mapping(is_global=is_global)
        import_mutation = FwoApi.get_graphql_code(
            file_list=[fwo_const.GRAPHQL_QUERY_PATH + "time/upsertTimeObjects.graphql"]
        )
        new_uids = list(current_time_objs.keys() - previous_time_objs.keys())
        removed_uids = list(previous_time_objs.keys() - current_time_objs.keys())
        # changed time objects will be set to removed and re-added with new data
        changed_uids = [
            uid
            for uid in current_time_objs.keys() & previous_time_objs.keys()
            if current_time_objs[uid] != previous_time_objs[uid]
        ]
        query_variables: dict[str, Any] = {
            "mgmId": self.import_state.state.mgm_details.current_mgm_id,
            "importId": self.import_state.state.import_id,
            "newTimeObjects": [
                TimeObjectForImport.from_normalized(
                    current_time_objs[uid],
                    self.import_state.state.mgm_details.current_mgm_id,
                    self.import_state.state.import_id,
                ).model_dump()
                for uid in new_uids + changed_uids
            ],
            "removedTimeObjectIds": [self.uid2id_mapper.get_time_object_id(uid) for uid in removed_uids + changed_uids],
        }
        try:
            import_result = self.import_state.api_call.call(
                import_mutation, query_variables=query_variables, analyze_payload=True
            )
            if "errors" in import_result:
                raise FwoImporterError(f"failed to update time objects: {import_result['errors']!s}")
            insert_count = int(import_result["data"]["insert_time_object"]["affected_rows"])
            update_count = int(import_result["data"]["update_time_object"]["affected_rows"])
            self.uid2id_mapper.add_time_object_mappings(
                import_result["data"]["insert_time_object"]["returning"], is_global=is_global
            )
            self.import_state.state.stats.statistics.time_object_add_count += len(new_uids)
            self.import_state.state.stats.statistics.time_object_delete_count += len(removed_uids)
            self.import_state.state.stats.statistics.time_object_change_count += len(changed_uids)
            FWOLogger.debug(
                f"fwo_api:importTimeObject - updated time objects via API. Inserted: {insert_count}, Updated: {update_count}"
            )
        except Exception:
            raise FwoImporterError(f"failed to update time objects: {traceback.format_exc()!s}")

    def prepare_new_nwobjs(self, new_nwobj_uids: list[str], mgm_id: int) -> list[dict[str, Any]]:
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.prepare_new_nwobjs")
        new_nwobjs: list[dict[str, Any]] = []
        for nwobj_uid in new_nwobj_uids:
            new_nwobj = NetworkObjectForImport(
                nw_object=self.normalized_config.network_objects[nwobj_uid],
                mgm_id=mgm_id,
                import_id=self.import_state.state.import_id,
                color_id=self.import_state.state.lookup_color_id(
                    self.normalized_config.network_objects[nwobj_uid].obj_color
                ),
                typ_id=self.import_state.state.lookup_network_obj_type_id(
                    self.normalized_config.network_objects[nwobj_uid].obj_typ
                ),
            )
            new_nwobj_dict = new_nwobj.to_dict()
            new_nwobjs.append(new_nwobj_dict)
        return new_nwobjs

    def prepare_new_svcobjs(self, new_svcobj_uids: list[str], mgm_id: int) -> list[dict[str, Any]]:
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.prepare_new_svcobjs")
        return [
            ServiceObjectForImport(
                svc_object=self.normalized_config.service_objects[uid],
                mgm_id=mgm_id,
                import_id=self.import_state.state.import_id,
                color_id=self.import_state.state.lookup_color_id(self.normalized_config.service_objects[uid].svc_color),
                typ_id=self.import_state.state.lookup_service_obj_type_id(
                    self.normalized_config.service_objects[uid].svc_typ
                ),
            ).to_dict()
            for uid in new_svcobj_uids
        ]

    def prepare_new_userobjs(self, new_user_uids: list[str], mgm_id: int) -> list[dict[str, Any]]:
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.prepare_new_userobjs")
        return [
            {
                "user_uid": uid,
                "mgm_id": mgm_id,
                "user_create": self.import_state.state.import_id,
                "usr_typ_id": self.import_state.state.lookup_user_obj_type_id(
                    self.normalized_config.users[uid]["user_typ"]
                ),
                "user_name": self.normalized_config.users[uid]["user_name"],
            }
            for uid in new_user_uids
        ]

    def prepare_new_zones(self, new_zone_names: list[str], mgm_id: int) -> list[dict[str, Any]]:
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.prepare_new_zones")

        return [
            {
                "mgm_id": mgm_id,
                "zone_create": self.import_state.state.import_id,
                "zone_name": self.normalized_config.zone_objects[uid]["zone_name"],
            }
            for uid in new_zone_names
        ]

    def get_config_objects(self, typ: Type, prev_config: FwConfigNormalized) -> tuple[dict[str, Any], dict[str, Any]]:
        if self.normalized_config is None:
            raise FwoImporterError("no normalized config available in FwConfigImportObject.get_config_objects")
        return self.get_objects_of_type(typ, prev_config), self.get_objects_of_type(typ, self.normalized_config)

    @staticmethod
    def get_objects_of_type(typ: Type, config: FwConfigNormalized) -> dict[str, Any]:
        """Return the network objects, service objects or users of a config."""
        if typ == Type.NETWORK_OBJECT:
            return config.network_objects
        if typ == Type.SERVICE_OBJECT:
            return config.service_objects
        return config.users

    def find_member(
        self, typ: Type, uid: str, config_objects: dict[str, Any], global_config: FwConfigNormalized | None
    ) -> Any | None:
        """Look a group member up in the objects of the manager, then in those of its super manager."""
        if uid in config_objects:
            return config_objects[uid]
        if global_config is None:
            return None
        return self.get_objects_of_type(typ, global_config).get(uid)

    def is_member_unchanged(
        self, typ: Type, uid: str, prev_config_objects: dict[str, Any], current_config_objects: dict[str, Any]
    ) -> bool:
        """
        Whether a group member exists in both configs unchanged. A group of a sub-manager may contain an object of the
        super manager (e.g. a Global object of an FMC or a shared object of a Panorama), which only the global configs
        hold.
        """
        prev_member = self.find_member(typ, uid, prev_config_objects, self.prev_global_normalized_config)
        current_member = self.find_member(typ, uid, current_config_objects, self.global_normalized_config)
        return prev_member is not None and prev_member == current_member

    def get_id(self, typ: Type, uid: str, before_update: bool = False) -> int:
        if typ == Type.NETWORK_OBJECT:
            return self.uid2id_mapper.get_network_object_id(uid, before_update)
        if typ == Type.SERVICE_OBJECT:
            return self.uid2id_mapper.get_service_object_id(uid, before_update)
        return self.uid2id_mapper.get_user_id(uid, before_update)

    def get_local_id(self, typ: Type, uid: str, before_update: bool = False) -> int:
        if typ == Type.NETWORK_OBJECT:
            return self.uid2id_mapper.get_network_object_id(uid, before_update, local_only=True)
        if typ == Type.SERVICE_OBJECT:
            return self.uid2id_mapper.get_service_object_id(uid, before_update, local_only=True)
        return self.uid2id_mapper.get_user_id(uid, before_update, local_only=True)

    def is_group(self, typ: Type, obj: Any) -> bool | None:
        if typ == Type.NETWORK_OBJECT:
            return obj.obj_typ == "group"
        if typ == Type.SERVICE_OBJECT:
            return obj.svc_typ == "group"
        return obj.get("user_typ", None) == "group"

    def get_refs(self, typ: Type, obj: Any) -> str | None:
        if typ == Type.NETWORK_OBJECT:
            return obj.obj_member_refs
        if typ == Type.SERVICE_OBJECT:
            return obj.svc_member_refs
        return obj.get("user_member_refs", None)

    def get_members(self, typ: Type, refs: str | None) -> list[str]:
        if typ == Type.NETWORK_OBJECT:
            return (
                [member.split(fwo_const.USER_DELIMITER)[0] for member in refs.split(fwo_const.LIST_DELIMITER) if member]
                if refs
                else []
            )
        return refs.split(fwo_const.LIST_DELIMITER) if refs else []

    def get_flats(self, typ: Type, uid: str) -> set[str]:
        if typ == Type.NETWORK_OBJECT:
            return self.group_flats_mapper.get_network_object_flats([uid])
        if typ == Type.SERVICE_OBJECT:
            return self.group_flats_mapper.get_service_object_flats([uid])
        return self.group_flats_mapper.get_user_flats([uid])

    def get_prev_flats(self, typ: Type, uid: str) -> set[str]:
        if typ == Type.NETWORK_OBJECT:
            return self.prev_group_flats_mapper.get_network_object_flats([uid])
        if typ == Type.SERVICE_OBJECT:
            return self.prev_group_flats_mapper.get_service_object_flats([uid])
        return self.prev_group_flats_mapper.get_user_flats([uid])

    def get_prefix(self, typ: Type):
        if typ == Type.NETWORK_OBJECT:
            return "objgrp"
        if typ == Type.SERVICE_OBJECT:
            return "svcgrp"
        return "usergrp"

    def get_group_gql_table(self, prefix: str) -> str:
        # GraphQL root/type base name (firewall schema) for a group prefix. The _flat
        # tables stay in the public schema, so they keep their prefix-based names.
        return {
            "objgrp": "firewall_nw_object_group",
            "svcgrp": "firewall_nw_service_group",
            "usergrp": "firewall_nw_user_group",
        }.get(prefix, prefix)

    def remove_outdated_memberships(self, prev_config: FwConfigNormalized, typ: Type) -> None:
        removed_members: list[dict[str, Any]] = []
        removed_flats: list[dict[str, Any]] = []

        prev_config_objects, current_config_objects = self.get_config_objects(typ, prev_config)
        prefix = self.get_prefix(typ)
        gql = self.get_group_gql_table(prefix)

        for uid in prev_config_objects:
            self.find_removed_objects(
                current_config_objects,
                prev_config_objects,
                removed_members,
                removed_flats,
                prefix,
                uid,
                typ,
            )
        # remove outdated group memberships; flat members can change alone, e.g. when a nested group of the super
        # manager stays unchanged but one of its members gets a new id
        if not removed_members and not removed_flats:
            return

        import_mutation = f"""
            mutation removeOutdated{prefix.capitalize()}Memberships($importId: bigint!, $removedMembers: [{gql}_bool_exp!]!, $removedFlats: [{prefix}_flat_bool_exp!]!) {{
                update_{gql}(where: {{_and: [{{_or: $removedMembers}}, {{removed: {{_is_null: true}}}}]}},
                    _set: {{
                        removed: $importId,
                        active: false
                    }}
                ) {{
                    affected_rows
                }}
                update_{prefix}_flat(where: {{_and: [{{_or: $removedFlats}}, {{removed: {{_is_null: true}}}}]}},
                    _set: {{
                        removed: $importId,
                        active: false
                    }}
                ) {{
                    affected_rows
                }}
            }}
            """
        query_variables: dict[str, Any] = {
            "importId": self.import_state.state.import_id,
            "removedMembers": removed_members,
            "removedFlats": removed_flats,
        }
        # a failure here has to fail the import: it would otherwise end successfully with stale group memberships
        try:
            import_result = self.import_state.api_call.call(
                import_mutation, query_variables=query_variables, analyze_payload=True
            )
            if "errors" not in import_result:
                # a response without the expected counts did not do what was asked either
                _ = int(import_result["data"][f"update_{gql}"]["affected_rows"]) + int(
                    import_result["data"][f"update_{prefix}_flat"]["affected_rows"]
                )
        except Exception:
            raise FwoImporterError(f"failed to remove outdated group memberships for {typ}: {traceback.format_exc()!s}")
        if "errors" in import_result:
            raise FwoImporterError(
                f"fwo_api:importNwObject - error in removeOutdated{prefix.capitalize()}Memberships: {import_result['errors']!s}"
            )

    def find_removed_objects(
        self,
        current_config_objects: dict[str, Any],
        prev_config_objects: dict[str, Any],
        removed_members: list[dict[str, Any]],
        removed_flats: list[dict[str, Any]],
        prefix: str,
        uid: str,
        typ: Type,
    ) -> None:
        if not self.is_group(typ, prev_config_objects[uid]):
            return
        db_id = self.get_id(typ, uid, before_update=True)
        prev_member_uids = self.get_members(typ, self.get_refs(typ, prev_config_objects[uid]))
        prev_flat_member_uids = self.get_prev_flats(typ, uid)
        member_uids = []  # all members need to be removed if group deleted or changed
        flat_member_uids: set[str] = set()
        # group not removed and group not changed -> check for changes in members
        if uid in current_config_objects and current_config_objects[uid] == prev_config_objects[uid]:
            member_uids = self.get_members(typ, self.get_refs(typ, current_config_objects[uid]))
            flat_member_uids = self.get_flats(typ, uid)
        for prev_member_uid in prev_member_uids:
            if prev_member_uid in member_uids and self.is_member_unchanged(
                typ, prev_member_uid, prev_config_objects, current_config_objects
            ):
                continue  # member was not removed or changed
            prev_member_id = self.get_id(typ, prev_member_uid, before_update=True)
            removed_members.append(
                {
                    "_and": [
                        {f"{prefix}_id": {"_eq": db_id}},
                        {f"{prefix}_member_id": {"_eq": prev_member_id}},
                    ]
                }
            )
        for prev_flat_member_uid in prev_flat_member_uids:
            if prev_flat_member_uid in flat_member_uids and self.is_member_unchanged(
                typ, prev_flat_member_uid, prev_config_objects, current_config_objects
            ):
                continue  # flat member was not removed or changed
            prev_flat_member_id = self.get_id(typ, prev_flat_member_uid, before_update=True)
            removed_flats.append(
                {
                    "_and": [
                        {f"{prefix}_flat_id": {"_eq": db_id}},
                        {f"{prefix}_flat_member_id": {"_eq": prev_flat_member_id}},
                    ]
                }
            )

    def add_group_memberships(self, prev_config: FwConfigNormalized, obj_type: Type):
        """
        Function is used to update group memberships for nwobjs, services or users in the database.
        It adds group memberships and flats for new and updated members.

        Args:
            prev_config (FwConfigNormalized): The previous normalized config.

        """
        new_group_members: list[dict[str, Any]] = []
        new_group_member_flats: list[dict[str, Any]] = []
        prev_config_objects, current_config_objects = self.get_config_objects(obj_type, prev_config)
        prefix = self.get_prefix(obj_type)
        for uid in current_config_objects:
            if not self.is_group(obj_type, current_config_objects[uid]):
                continue
            member_uids = self.get_members(obj_type, self.get_refs(obj_type, current_config_objects[uid]))
            prev_member_uids = []  # all members need to be added if group added or changed
            prev_flat_member_uids: set[str] = set()
            if uid in prev_config_objects and current_config_objects[uid] == prev_config_objects[uid]:
                # group not changed -> check for changes in members
                prev_member_uids = self.get_members(obj_type, self.get_refs(obj_type, prev_config_objects[uid]))
                prev_flat_member_uids = self.get_prev_flats(obj_type, uid)

            group_id = self.get_id(obj_type, uid)

            self.collect_group_members(
                group_id,
                current_config_objects,
                new_group_members,
                member_uids,
                obj_type,
                prefix,
                prev_member_uids,
                prev_config_objects,
            )
            flat_member_uids = self.get_flats(obj_type, uid)
            self.collect_flat_group_members(
                group_id,
                current_config_objects,
                new_group_member_flats,
                flat_member_uids,
                obj_type,
                prefix,
                prev_flat_member_uids,
                prev_config_objects,
            )

        if not new_group_members and not new_group_member_flats:
            return

        self.write_member_updates(new_group_members, new_group_member_flats, prefix)

    def collect_flat_group_members(
        self,
        group_id: int,
        current_config_objects: dict[str, Any],
        new_group_member_flats: list[dict[str, Any]],
        flat_member_uids: set[str],
        obj_type: Type,
        prefix: str,
        prev_flat_member_uids: set[str],
        prev_config_objects: dict[str, Any],
    ):
        for flat_member_uid in sorted(flat_member_uids):  # deterministic order for better debugging and testing
            if flat_member_uid in prev_flat_member_uids and self.is_member_unchanged(
                obj_type, flat_member_uid, prev_config_objects, current_config_objects
            ):
                continue  # flat member was not added or changed
            flat_member_id = self.get_id(obj_type, flat_member_uid)
            new_group_member_flats.append(
                {
                    f"{prefix}_flat_id": group_id,
                    f"{prefix}_flat_member_id": flat_member_id,
                    "import_created": self.import_state.state.import_id,
                }
            )

    def collect_group_members(
        self,
        group_id: int,
        current_config_objects: dict[str, Any],
        new_group_members: list[dict[str, Any]],
        member_uids: list[str],
        obj_type: Type,
        prefix: str,
        prev_member_uids: list[str],
        prev_config_objects: dict[str, Any],
    ):
        added_member_ids: set[int] = set()
        for member_uid in member_uids:
            if member_uid in prev_member_uids and self.is_member_unchanged(
                obj_type, member_uid, prev_config_objects, current_config_objects
            ):
                continue  # member was not added or changed
            member_id = self.get_id(obj_type, member_uid)
            if member_id in added_member_ids:
                continue  # avoid duplicate entries for same member and group (e.g. if same member is contained twice)
            added_member_ids.add(member_id)
            new_group_members.append(
                {
                    f"{prefix}_id": group_id,
                    f"{prefix}_member_id": member_id,
                    "import_created": self.import_state.state.import_id,
                }
            )

    def write_member_updates(
        self,
        new_group_members: list[dict[str, Any]],
        new_group_member_flats: list[dict[str, Any]],
        prefix: str,
    ):
        gql = self.get_group_gql_table(prefix)
        import_mutation = f"""
            mutation update{prefix.capitalize()}Groups($groups: [{gql}_insert_input!]!, $groupFlats: [{prefix}_flat_insert_input!]!) {{
                insert_{gql}(objects: $groups) {{
                    affected_rows
                }}
                insert_{prefix}_flat(objects: $groupFlats) {{
                    affected_rows
                }}
            }}
        """
        query_variables = {
            "groups": new_group_members,
            "groupFlats": new_group_member_flats,
        }
        try:
            import_result = self.import_state.api_call.call(
                import_mutation, query_variables=query_variables, analyze_payload=True
            )
            if "errors" in import_result:
                FWOLogger.exception(f"fwo_api:addGroupMemberships: {import_result['errors']!s}")
                if "duplicate" in import_result["errors"]:
                    raise FwoDuplicateKeyViolationError(str(import_result["errors"]))
                raise FwoImporterError(str(import_result["errors"]))
            _ = int(import_result["data"][f"insert_{gql}"]["affected_rows"]) + int(
                import_result["data"][f"insert_{prefix}_flat"]["affected_rows"]
            )
        except Exception:
            FWOLogger.exception(f"failed to write new objects: {traceback.format_exc()!s}")
            raise

    def prepare_changelog_objects(
        self,
        nw_obj_ids_added: list[dict[str, int]],
        svc_obj_ids_added: list[dict[str, int]],
        nw_obj_ids_removed: list[dict[str, int]],
        svc_obj_ids_removed: list[dict[str, int]],
    ) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
        """
        Insert into stm_change_type (change_type_id,change_type_name) VALUES (1,'factory settings');
        insert into stm_change_type (change_type_id,change_type_name) VALUES (2,'initial import');
        insert into stm_change_type (change_type_id,change_type_name) VALUES (3,'in operation');
        """
        # TODO: deal with object changes where we need old and new obj id

        nw_objs: list[dict[str, Any]] = []
        svc_objs: list[dict[str, Any]] = []
        import_time = dt.datetime.now(dt.timezone.utc).isoformat()
        change_typ = 3  # standard
        change_logger = ChangeLogger()

        if self.import_state.state.is_initial_import or self.import_state.state.is_clearing_import:
            change_typ = 2  # initial - to be ignored in change reports

        # Write changelog for network objects.

        nw_objs = [
            change_logger.create_changelog_import_object(
                "obj", self.import_state.state, "I", change_typ, import_time, nw_obj_id
            )
            for nw_obj_id in [nw_obj_ids_added_item["obj_id"] for nw_obj_ids_added_item in nw_obj_ids_added]
        ]

        nw_objs.extend(
            [
                change_logger.create_changelog_import_object(
                    "obj",
                    self.import_state.state,
                    "D",
                    change_typ,
                    import_time,
                    nw_obj_id,
                )
                for nw_obj_id in [nw_obj_ids_removed_item["obj_id"] for nw_obj_ids_removed_item in nw_obj_ids_removed]
            ]
        )

        for old_nw_obj_id, new_nw_obj_id in change_logger.changed_object_id_map.items():
            nw_objs.append(
                change_logger.create_changelog_import_object(
                    "obj",
                    self.import_state.state,
                    "C",
                    change_typ,
                    import_time,
                    new_nw_obj_id,
                    old_nw_obj_id,
                )
            )

        # Write changelog for Services.

        svc_objs.extend(
            [
                change_logger.create_changelog_import_object(
                    "svc", self.import_state.state, "I", change_typ, import_time, svc_id
                )
                for svc_id in [svc_ids_added_item["svc_id"] for svc_ids_added_item in svc_obj_ids_added]
            ]
        )

        svc_objs.extend(
            [
                change_logger.create_changelog_import_object(
                    "svc", self.import_state.state, "D", change_typ, import_time, svc_id
                )
                for svc_id in [svc_ids_removed_item["svc_id"] for svc_ids_removed_item in svc_obj_ids_removed]
            ]
        )

        for old_svc_id, new_svc_id in change_logger.changed_service_id_map.items():
            svc_objs.append(
                change_logger.create_changelog_import_object(
                    "svc",
                    self.import_state.state,
                    "C",
                    change_typ,
                    import_time,
                    new_svc_id,
                    old_svc_id,
                )
            )

        return nw_objs, svc_objs

    def add_changelog_objs(
        self,
        nwobj_ids_added: list[dict[str, int]],
        svc_obj_ids_added: list[dict[str, int]],
        nw_obj_ids_removed: list[dict[str, int]],
        svc_obj_ids_removed: list[dict[str, int]],
    ):
        nwobjs_changed, svcobjs_changed = self.prepare_changelog_objects(
            nwobj_ids_added, svc_obj_ids_added, nw_obj_ids_removed, svc_obj_ids_removed
        )
        changelog_mutation = """
            mutation updateObjChangelogs($nwObjChanges: [changelog_object_insert_input!]!, $svcObjChanges: [changelog_service_insert_input!]!) {
                insert_changelog_object(objects: $nwObjChanges) {
                    affected_rows
                }
                insert_changelog_service(objects: $svcObjChanges) {
                    affected_rows
                }
            }
        """

        query_variables = {
            "nwObjChanges": nwobjs_changed,
            "svcObjChanges": svcobjs_changed,
        }

        if len(nwobjs_changed) + len(svcobjs_changed) > 0:
            # an incomplete changelog has to fail the import instead of being reported as a successful one
            try:
                changelog_result = self.import_state.api_call.call(
                    changelog_mutation,
                    query_variables=query_variables,
                    analyze_payload=True,
                )
            except Exception:
                raise FwoImporterError(
                    f"fatal error while adding changelog entries for objects: {traceback.format_exc()!s}"
                )
            if "errors" in changelog_result:
                raise FwoImporterError(
                    f"error while adding changelog entries for objects: {changelog_result['errors']!s}"
                )
