from __future__ import annotations

from typing import TYPE_CHECKING, Any

from fwo_log import FWOLogger

if TYPE_CHECKING:
    from model_controllers.import_state_controller import ImportStateController
import fwo_const
from fwo_api import FwoApi
from fwo_exceptions import FwoImporterError
from services.enums import Services
from services.service_provider import ServiceProvider


class Uid2IdMap:
    """
    A simple data structure to hold UID to ID mappings.
    Includes current and outdated, local and global mappings.
    """

    def __init__(self) -> None:
        self.local: dict[str, int] = {}
        self.outdated_local: dict[str, int] = {}
        self.global_map: dict[str, int] = {}
        self.outdated_global: dict[str, int] = {}

    def get(self, uid: str, before_update: bool = False, local_only: bool = False) -> int | None:
        if before_update:
            # the management's own entry wins over a global one, also when only the global one was updated
            if uid in self.outdated_local or uid in self.local:
                return self.outdated_local.get(uid, self.local.get(uid))
            return self.outdated_global.get(uid, self.global_map.get(uid))
        if local_only:
            return self.local.get(uid)
        return self.local.get(uid) or self.global_map.get(uid)

    def clear_local(self) -> None:
        """Forget the entries of the previous management, keeping the global ones."""
        self.local = {}
        self.outdated_local = {}

    def reset(self) -> None:
        """Forget all entries."""
        self.clear_local()
        self.global_map = {}
        self.outdated_global = {}

    def promote_local_to_global(self) -> None:
        """Make the entries of the management global, so that the following managements can refer to them."""
        self.global_map.update(self.local)
        self.outdated_global.update(self.outdated_local)

    def set(self, uid: str, db_id: int, is_global: bool = False) -> None:
        target_map = self.global_map if is_global else self.local
        outdated_map = self.outdated_global if is_global else self.outdated_local
        if uid in target_map:
            outdated_map[uid] = target_map[uid]
        target_map[uid] = db_id

    def update(self, new_mappings: dict[str, int], is_global: bool = False) -> None:
        target_map = self.global_map if is_global else self.local
        outdated_map = self.outdated_global if is_global else self.outdated_local
        for uid, db_id in new_mappings.items():
            if uid in target_map:
                outdated_map[uid] = target_map[uid]
            target_map[uid] = db_id


class Uid2IdMapper:
    """
    A class to map unique identifiers (UIDs) to IDs.
    This class is used to maintain a mapping between UID and relevant ID in the database.
    """

    import_state: ImportStateController

    nwobj_uid2id: Uid2IdMap
    svc_uid2id: Uid2IdMap
    user_uid2id: Uid2IdMap
    zone_name2id: Uid2IdMap
    timeobj_uid2id: Uid2IdMap
    rule_uid2id: Uid2IdMap
    rulebase_uid2id: Uid2IdMap

    @property
    def api_connection(self) -> FwoApi:
        return self.import_state.api_connection

    def __init__(self) -> None:
        """
        Initialize the Uid2IdMapper.
        """
        global_state = ServiceProvider().get_service(Services.GLOBAL_STATE)
        self.import_state = global_state.import_state
        self.nwobj_uid2id = Uid2IdMap()
        self.svc_uid2id = Uid2IdMap()
        self.user_uid2id = Uid2IdMap()
        self.zone_name2id = Uid2IdMap()
        self.timeobj_uid2id = Uid2IdMap()
        self.rule_uid2id = Uid2IdMap()
        self.rulebase_uid2id = Uid2IdMap()
        self._previous_was_super_manager = False

    def _all_maps(self) -> list[Uid2IdMap]:
        return [
            self.nwobj_uid2id,
            self.svc_uid2id,
            self.user_uid2id,
            self.zone_name2id,
            self.timeobj_uid2id,
            self.rule_uid2id,
            self.rulebase_uid2id,
        ]

    def start_management(self, is_super_manager: bool) -> None:
        """
        Scope the mappings to the management whose import starts now.

        All managements of one import (a super manager and its sub-managers) share this mapper. A super manager
        starts from scratch. A sub-manager keeps only the global entries, that is the entries of the super manager,
        and never sees the entries of a sibling sub-manager, so a uid that two sub-managers share cannot resolve to
        the other management's row.

        Args:
            is_super_manager (bool): True if the management is a super manager.

        """
        for uid_map in self._all_maps():
            if is_super_manager:
                uid_map.reset()
            else:
                if self._previous_was_super_manager:
                    uid_map.promote_local_to_global()
                uid_map.clear_local()
        self._previous_was_super_manager = is_super_manager

    def get_network_object_id(self, uid: str, before_update: bool = False, local_only: bool = False) -> int:
        """
        Get the ID for a given network object UID.

        Args:
            uid (str): The UID of the network object.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the network object.

        """
        nwobj_id = self.nwobj_uid2id.get(uid, before_update, local_only)
        if nwobj_id is None:
            raise KeyError(f"Network object UID '{uid}' not found in mapping.")
        return nwobj_id

    def get_service_object_id(self, uid: str, before_update: bool = False, local_only: bool = False) -> int:
        """
        Get the ID for a given service object UID.

        Args:
            uid (str): The UID of the service object.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the service object.

        """
        svc_id = self.svc_uid2id.get(uid, before_update, local_only)
        if svc_id is None:
            raise KeyError(f"Service object UID '{uid}' not found in mapping.")
        return svc_id

    def get_user_id(self, uid: str, before_update: bool = False, local_only: bool = False) -> int:
        """
        Get the ID for a given user UID.

        Args:
            uid (str): The UID of the user.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the user.

        """
        user_id = self.user_uid2id.get(uid, before_update, local_only)
        if user_id is None:
            raise KeyError(f"User UID '{uid}' not found in mapping.")
        return user_id

    def get_zone_object_id(self, name: str, before_update: bool = False, local_only: bool = False) -> int:
        """
        Get the ID for a given zone UID.

        Args:
            name (str): The name of the zone.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the zone

        """
        zone_id = self.zone_name2id.get(name, before_update, local_only)
        if zone_id is None:
            raise KeyError(f"Zone Name '{name}' not found in mapping.")
        return zone_id

    def get_time_object_id(self, uid: str, before_update: bool = False, local_only: bool = False) -> int:
        """
        Get the ID for a given time object UID.

        Args:
            uid (str): The UID of the time object.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the time object.

        """
        time_obj_id = self.timeobj_uid2id.get(uid, before_update, local_only)
        if time_obj_id is None:
            raise KeyError(f"Time object UID '{uid}' not found in mapping.")
        return time_obj_id

    def get_rule_id(self, uid: str, before_update: bool = False) -> int:
        """
        Get the ID for a given rule UID.

        Args:
            uid (str): The UID of the rule.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the rule.

        """
        rule_id = self.rule_uid2id.get(uid, before_update)
        if rule_id is None:
            raise KeyError(f"Rule UID '{uid}' not found in mapping.")
        return rule_id

    def get_rulebase_id(self, uid: str, before_update: bool = False) -> int:
        """
        Get the ID for a given rulebase UID.

        Args:
            uid (str): The UID of the rulebase.
            before_update (bool): If True, use the outdated mapping if available.

        Returns:
            int: The ID of the rulebase.

        """
        rulebase_id = self.rulebase_uid2id.get(uid, before_update)
        if rulebase_id is None:
            raise KeyError(f"Rulebase UID '{uid}' not found in mapping.")
        return rulebase_id

    def add_network_object_mappings(self, mappings: list[dict[str, Any]], is_global: bool = False):
        """
        Add network object mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'obj_uid' and 'obj_id' keys.

        """
        for mapping in mappings:
            if "obj_uid" not in mapping or "obj_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'obj_uid' and 'obj_id'.")
            self.nwobj_uid2id.set(mapping["obj_uid"], mapping["obj_id"], is_global)

        FWOLogger.debug(f"Added {len(mappings)} {'global ' if is_global else ''}network object mappings.")

    def add_service_object_mappings(self, mappings: list[dict[str, Any]], is_global: bool = False):
        """
        Add service object mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'svc_uid' and 'svc_id' keys.

        """
        for mapping in mappings:
            if "svc_uid" not in mapping or "svc_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'svc_uid' and 'svc_id'.")
            self.svc_uid2id.set(mapping["svc_uid"], mapping["svc_id"], is_global)

        FWOLogger.debug(f"Added {len(mappings)} {'global ' if is_global else ''}service object mappings.")

    def add_user_mappings(self, mappings: list[dict[str, Any]], is_global: bool = False):
        """
        Add user object mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'user_uid' and 'user_id' keys.

        """
        for mapping in mappings:
            if "user_uid" not in mapping or "user_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'user_uid' and 'user_id'.")
            self.user_uid2id.set(mapping["user_uid"], mapping["user_id"], is_global)

        FWOLogger.debug(f"Added {len(mappings)} {'global ' if is_global else ''}user mappings.")

    def add_zone_mappings(self, mappings: list[dict[str, Any]], is_global: bool = False):
        """
        Add zone object mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing Name and ID mappings.
                    Each dictionary should have 'zone_name' and 'zone_id' keys.

        """
        for mapping in mappings:
            if "zone_name" not in mapping or "zone_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'zone_name' and 'zone_id'.")
            self.zone_name2id.set(mapping["zone_name"], mapping["zone_id"], is_global)

        FWOLogger.debug(f"Added {len(mappings)} {'global ' if is_global else ''}zone mappings.")

    def add_time_object_mappings(self, mappings: list[dict[str, Any]], is_global: bool = False):
        """
        Add time object mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'time_obj_uid' and 'time_obj_id' keys.

        """
        for mapping in mappings:
            if "time_obj_uid" not in mapping or "time_obj_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'time_obj_uid' and 'time_obj_id'.")
            self.timeobj_uid2id.set(mapping["time_obj_uid"], mapping["time_obj_id"], is_global)

        FWOLogger.debug(f"Added {len(mappings)} {'global ' if is_global else ''}time object mappings.")

    def add_rule_mappings(self, mappings: list[dict[str, Any]]):
        """
        Add rule mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'rule_uid' and 'rule_id' keys.

        """
        for mapping in mappings:
            if "rule_uid" not in mapping or "rule_id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'rule_uid' and 'rule_id'.")
            self.rule_uid2id.set(mapping["rule_uid"], mapping["rule_id"])

        FWOLogger.debug(f"Added {len(mappings)} rule mappings.")

    def add_rulebase_mappings(self, mappings: list[dict[str, Any]]):
        """
        Add rulebase mappings to the internal mapping dictionary.

        Args:
            mappings (list[dict]): A list of dictionaries containing UID and ID mappings.
                    Each dictionary should have 'uid' and 'id' keys.

        """
        for mapping in mappings:
            if "uid" not in mapping or "id" not in mapping:
                raise ValueError("Invalid mapping format. Each mapping must contain 'uid' and 'id'.")
            self.rulebase_uid2id.set(mapping["uid"], mapping["id"])

        FWOLogger.debug(f"Added {len(mappings)} rulebase mappings.")

    def update_network_object_mapping(self, uids: list[str] | None = None, is_global: bool = False) -> None:
        """
        Update the mapping for network objects based on the provided UIDs.

        Args:
            uids (list[str]): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "networkObject/getMapOfUid2Id.graphql"])

        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("Network object mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating network object mapping: {response['errors']}")
            self.nwobj_uid2id.update(
                {obj["obj_uid"]: obj["obj_id"] for obj in response["data"]["firewall_nw_object"]},
                is_global,
            )
            FWOLogger.debug(f"Network object mapping updated for {len(response['data']['firewall_nw_object'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating network object mapping: {e}")

    def update_service_object_mapping(self, uids: list[str] | None = None, is_global: bool = False) -> None:
        """
        Update the mapping for service objects based on the provided UIDs.

        Args:
            uids (list[str] | None): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "networkService/getMapOfUid2Id.graphql"])
        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("Service object mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating service object mapping: {response['errors']}")
            self.svc_uid2id.update(
                {obj["svc_uid"]: obj["svc_id"] for obj in response["data"]["firewall_nw_service"]},
                is_global,
            )
            FWOLogger.debug(
                f"Service object mapping updated for {len(response['data']['firewall_nw_service'])} objects"
            )
        except Exception as e:
            raise FwoImporterError(f"Error updating service object mapping: {e}")

    def update_user_mapping(self, uids: list[str] | None = None, is_global: bool = False) -> None:
        """
        Update the mapping for users based on the provided UIDs.

        Args:
            uids (list[str] | None): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "user/getMapOfUid2Id.graphql"])
        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("User mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating user mapping: {response['errors']}")
            self.user_uid2id.update(
                {obj["user_uid"]: obj["user_id"] for obj in response["data"]["firewall_nw_user"]},
                is_global,
            )
            FWOLogger.debug(f"User mapping updated for {len(response['data']['firewall_nw_user'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating user mapping: {e}")

    def update_zone_mapping(self, names: list[str] | None = None, is_global: bool = False) -> None:
        """
        Update the mapping for zones based on the provided names.

        Args:
            names (list[str] | None): A list of zone names to update the mapping for. If None, all zones for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "zone/getMapOfName2Id.graphql"])
        if names is not None:
            if len(names) == 0:
                FWOLogger.debug("Zone mapping updated for 0 objects")
                return
            variables = {"names": names}
        else:
            # If no names are provided, fetch all zones for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating zone mapping: {response['errors']}")
            self.zone_name2id.update(
                {obj["zone_name"]: obj["zone_id"] for obj in response["data"]["firewall_zone"]},
                is_global,
            )
            FWOLogger.debug(f"Zone mapping updated for {len(response['data']['firewall_zone'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating zone mapping: {e}")

    def update_time_object_mapping(self, uids: list[str] | None = None, is_global: bool = False) -> None:
        """
        Update the mapping for time objects based on the provided UIDs.

        Args:
            uids (list[str] | None): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "time/getMapOfUid2Id.graphql"])
        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("Time object mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating time object mapping: {response['errors']}")
            self.timeobj_uid2id.update(
                {obj["time_obj_uid"]: obj["time_obj_id"] for obj in response["data"]["time_object"]},
                is_global,
            )
            FWOLogger.debug(f"Time object mapping updated for {len(response['data']['time_object'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating time object mapping: {e}")

    def update_rule_mapping(self, uids: list[str] | None = None) -> None:
        """
        Update the mapping for rules based on the provided UIDs.

        Args:
            uids (list[str] | None): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "rule/getMapOfUid2Id.graphql"])
        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("Rule mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating rule mapping: {response['errors']}")
            self.rule_uid2id.update({obj["rule_uid"]: obj["rule_id"] for obj in response["data"]["firewall_rule"]})
            FWOLogger.debug(f"Rule mapping updated for {len(response['data']['firewall_rule'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating rule mapping: {e}")

    def update_rulebase_mapping(self, uids: list[str] | None = None) -> None:
        """
        Update the mapping for rulebases based on the provided UIDs.

        Args:
            uids (list[str] | None): A list of UIDs to update the mapping for. If None, all UIDs for the Management will be fetched.

        """
        query = FwoApi.get_graphql_code([fwo_const.GRAPHQL_QUERY_PATH + "rulebase/getMapOfUid2Id.graphql"])
        if uids is not None:
            if len(uids) == 0:
                FWOLogger.debug("Rulebase mapping updated for 0 objects")
                return
            variables = {"uids": uids}
        else:
            # If no UIDs are provided, fetch all UIDs for the Management
            variables = {"mgmId": self.import_state.state.mgm_details.current_mgm_id}
        try:
            response = self.import_state.api_connection.call(query, variables)
            if "errors" in response:
                raise FwoImporterError(f"Error updating rulebase mapping: {response['errors']}")
            self.rulebase_uid2id.update({obj["uid"]: obj["id"] for obj in response["data"]["firewall_rulebase"]})
            FWOLogger.debug(f"Rulebase mapping updated for {len(response['data']['firewall_rulebase'])} objects")
        except Exception as e:
            raise FwoImporterError(f"Error updating rulebase mapping: {e}")
