from __future__ import annotations

import time
from copy import deepcopy
from typing import TYPE_CHECKING, Any

import fwo_const
import fwo_globals
from fw_modules.checkpointR8x import (
    cp_change_detection,
    cp_const,
    cp_gateway,
    cp_getter,
    cp_nat,
    cp_network,
    cp_policy_layers,
    cp_rule,
    cp_service,
)
from fwo_enums import ConfigAction
from fwo_exceptions import FwLoginFailedError, FwoImporterError, ImportInterruptionError
from fwo_log import FWOLogger
from models.fw_common import FwCommon
from models.fwconfig_normalized import FwConfigNormalized
from models.fwconfigmanager import FwConfigManager
from utils.conversion_utils import convert_list_to_dict

if TYPE_CHECKING:
    from model_controllers.fwconfigmanagerlist_controller import (
        FwConfigManagerListController,
    )
    from model_controllers.import_state_controller import ImportStateController
    from model_controllers.management_controller import ManagementController
    from models.import_state import ImportState
    from models.rule_hit import RuleHit


class CheckpointR8xCommon(FwCommon):
    def has_config_changed(
        self,
        full_config: FwConfigManagerListController,
        import_state: ImportStateController,
        force: bool = False,
    ) -> bool:
        """
        Return whether the management has to be imported; see cp_change_detection for the conditions.

        A config passed in (read from a file) and a forced import are always imported.
        """
        if not full_config.has_empty_config() or force:
            return True

        managers_to_import = [
            manager_details
            for manager_details in create_ordered_manager_list(import_state.state)
            if not manager_details.import_disabled
        ]
        return cp_change_detection.has_changes_since_last_import(managers_to_import, import_state.api_call)

    def get_config(
        self,
        config_in: FwConfigManagerListController,
        import_state: ImportStateController,
    ) -> tuple[int, FwConfigManagerListController]:
        return get_config(config_in, import_state)

    def supports_rule_hits(self) -> bool:
        return True

    def get_rule_hits(self, import_state: ImportStateController) -> list[RuleHit]:
        # imported here: cp_rule_hits takes the manager order (create_ordered_manager_list) from this module
        from fw_modules.checkpointR8x import cp_rule_hits  # noqa: PLC0415

        return cp_rule_hits.get_rule_hits(import_state.state)


def get_config(
    config_in: FwConfigManagerListController, import_state: ImportStateController
) -> tuple[int, FwConfigManagerListController]:
    FWOLogger.debug("starting checkpointR8x/get_config")

    parsing_config_only = (
        not config_in.has_empty_config()
    )  # no native config was passed in, so getting it from FW-Manager

    if not parsing_config_only:  # get config from cp fw mgr
        starttime = int(time.time())
        initialize_native_config(config_in, import_state.state)

        start_time_temp = int(time.time())
        FWOLogger.debug("checkpointR8x/get_config/getting objects ...")

        if config_in.native_config is None:
            raise FwoImporterError("native_config is None in get_config")

        # IMPORTANT: cp api is expected to preserve order of refs in group objects (unlike refs in rules, which are sorted later)
        result_get_objects = get_objects(config_in.native_config, import_state.state)
        if result_get_objects > 0:
            raise FwLoginFailedError("checkpointR8x/get_config/error while gettings objects")
        FWOLogger.debug("checkpointR8x/get_config/fetched objects in " + str(int(time.time()) - start_time_temp) + "s")

        start_time_temp = int(time.time())
        FWOLogger.debug("checkpointR8x/get_config/getting rules ...")
        result_get_rules = get_rules(config_in.native_config, import_state.state)
        if result_get_rules > 0:
            raise FwLoginFailedError("checkpointR8x/get_config/error while gettings rules")
        FWOLogger.debug("checkpointR8x/get_config/fetched rules in " + str(int(time.time()) - start_time_temp) + "s")

        duration = int(time.time()) - starttime
        FWOLogger.debug("checkpointR8x/get_config - fetch duration: " + str(duration) + "s")

    if config_in.contains_only_native():
        normalized_config = normalize_config(import_state.state, config_in)
        FWOLogger.info("completed getting config")
        return 0, normalized_config
    # we already have a native config (from file import)
    return 0, config_in


def initialize_native_config(config_in: FwConfigManagerListController, import_state: ImportState) -> None:
    """
    Create domain structure in nativeConfig
    """
    manager_details_list = create_ordered_manager_list(import_state)
    if config_in.native_config is None:
        raise FwoImporterError("native_config is None in initialize_native_config")
    config_in.native_config.update({"domains": []})
    for manager_details in manager_details_list:
        config_in.native_config["domains"].append(
            {
                "domain_name": manager_details.domain_name,
                "domain_uid": manager_details.domain_uid,
                "is-super-manager": manager_details.is_super_manager,
                "management_name": manager_details.name,
                "management_uid": manager_details.uid,
                "objects": [],
                "rulebases": [],
                "nat_rulebases": [],
                "gateways": [],
            }
        )


def normalize_config(
    import_state: ImportState,
    config_in: FwConfigManagerListController,
) -> FwConfigManagerListController:
    native_and_normalized_config_dict_list: list[dict[str, Any]] = []

    if config_in.native_config is None:
        raise FwoImporterError("Did not get a native config to normalize.")

    ensure_native_domains(config_in.native_config, import_state)

    # in case of mds, first nativ config domain is global
    is_global_loop_iteration = False
    native_config_global: dict[str, Any] = {}
    normalized_config_global = {}
    if config_in.native_config["domains"][0]["is-super-manager"]:
        native_config_global = config_in.native_config["domains"][0]
        is_global_loop_iteration = True

    for native_conf in config_in.native_config["domains"]:
        normalized_config_dict = deepcopy(fwo_const.EMPTY_NORMALIZED_FW_CONFIG_JSON_DICT)
        normalize_single_manager_config(
            native_conf,
            native_config_global,
            normalized_config_dict,
            normalized_config_global,
            import_state,
            is_global_loop_iteration,
        )

        native_and_normalized_config_dict_list.append({"native": native_conf, "normalized": normalized_config_dict})

        if is_global_loop_iteration:
            normalized_config_global = normalized_config_dict
            is_global_loop_iteration = False

    for native_and_normalized_config_dict in native_and_normalized_config_dict_list:
        normalized_config = FwConfigNormalized(
            action=ConfigAction.INSERT,
            network_objects=convert_list_to_dict(
                native_and_normalized_config_dict["normalized"]["network_objects"],
                "obj_uid",
            ),
            service_objects=convert_list_to_dict(
                native_and_normalized_config_dict["normalized"]["service_objects"],
                "svc_uid",
            ),
            zone_objects=convert_list_to_dict(
                native_and_normalized_config_dict["normalized"]["zone_objects"],
                "zone_name",
            ),
            time_objects=convert_list_to_dict(
                native_and_normalized_config_dict["normalized"]["time_objects"],
                "time_obj_uid",
            ),
            rulebases=native_and_normalized_config_dict["normalized"]["policies"],
            gateways=native_and_normalized_config_dict["normalized"]["gateways"],
        )
        manager = FwConfigManager(
            manager_name=native_and_normalized_config_dict["native"]["management_name"],
            manager_uid=native_and_normalized_config_dict["native"]["management_uid"],
            is_super_manager=native_and_normalized_config_dict["native"]["is-super-manager"],
            sub_manager_ids=[],
            domain_name=native_and_normalized_config_dict["native"]["domain_name"],
            domain_uid=native_and_normalized_config_dict["native"]["domain_uid"],
            configs=[normalized_config],
        )
        config_in.ManagerSet.append(manager)

    return config_in


def ensure_native_domains(native_config: dict[str, Any], import_state: ImportState) -> None:
    if "domains" in native_config:
        return

    native_config["domains"] = [
        {
            "domain_name": import_state.mgm_details.domain_name,
            "domain_uid": import_state.mgm_details.domain_uid,
            "is-super-manager": import_state.mgm_details.is_super_manager,
            "management_name": import_state.mgm_details.name,
            "management_uid": import_state.mgm_details.uid,
            "objects": native_config.get("objects", []),
            "rulebases": native_config.get("rulebases", []),
            "nat_rulebases": native_config.get("nat_rulebases", []),
            "gateways": native_config.get("gateways", []),
            "policies": native_config.get("policies", []),
        }
    ]


def normalize_single_manager_config(
    native_config: dict[str, Any],
    native_config_global: dict[str, Any],
    normalized_config_dict: dict[str, Any],
    normalized_config_global: dict[str, Any],
    import_state: ImportState,
    is_global_loop_iteration: bool,
):
    # groups of a domain may have predefined or global members, which are in the config of the super manager only
    cp_network.normalize_network_objects(
        native_config,
        normalized_config_dict,
        import_state.import_id,
        mgm_id=import_state.mgm_details.mgm_id,
        global_nw_objects=normalized_config_global.get("network_objects"),
    )
    FWOLogger.info("completed normalizing network objects")
    cp_service.normalize_service_objects(
        native_config,
        normalized_config_dict,
        import_state.import_id,
        global_svc_objects=normalized_config_global.get("service_objects"),
    )
    FWOLogger.info("completed normalizing service objects")
    cp_network.normalize_time_objects(
        native_config, normalized_config_dict, import_state.mgm_details.management_time_zone
    )
    FWOLogger.info("completed normalizing time objects")
    cp_gateway.normalize_gateways(native_config, import_state, normalized_config_dict)

    cp_rule.normalize_rulebases(
        native_config,
        native_config_global,
        import_state,
        normalized_config_dict,
        normalized_config_global,
        is_global_loop_iteration,
    )
    cp_nat.normalize_nat_rules(native_config, import_state, normalized_config_dict)
    FWOLogger.info("completed normalizing rulebases")


def get_rules(native_config: dict[str, Any], import_state: ImportState) -> int:
    """
    Main function to get rules. Divided into smaller sub-tasks for better readability and maintainability.
    """
    show_params_policy_structure: dict[str, Any] = {
        "limit": import_state.fwo_config.api_fetch_size,
        "details-level": "full",
    }

    global_assignments, global_policy_structure, global_domain, global_sid = (
        None,
        None,
        None,
        None,
    )
    manager_details_list = create_ordered_manager_list(import_state)
    cp_manager_api_base_url = import_state.mgm_details.build_fw_api_string()
    try:
        for manager_index, manager_details in enumerate(manager_details_list):
            if manager_details.import_disabled and not import_state.force_import:
                continue

            if manager_details.is_super_manager:
                global_assignments, global_policy_structure, global_domain, global_sid = handle_super_manager(
                    manager_details,
                    cp_manager_api_base_url,
                    show_params_policy_structure,
                )
                if len(manager_details.devices) == 0:
                    # the multi-domain server has no gateways of its own: its policies are the global ones,
                    # which were already fetched, so neither they nor its gateways are fetched a second time
                    native_config["domains"][manager_index].update({"policies": global_policy_structure or []})
                    continue

            with cp_getter.api_session(manager_details) as sid:
                policy_structure: list[dict[str, Any]] = []
                cp_getter.get_policy_structure(
                    cp_manager_api_base_url,
                    sid,
                    show_params_policy_structure,
                    manager_details,
                    policy_structure=policy_structure,
                )
                gateways_and_servers = cp_getter.get_gateways_and_servers(sid, cp_manager_api_base_url)

                process_devices(
                    manager_details,
                    policy_structure,
                    global_assignments,
                    global_policy_structure,
                    global_domain,
                    global_sid,
                    cp_manager_api_base_url,
                    sid,
                    native_config["domains"][
                        manager_index
                    ],  # globalSid should not be None but is when the first manager is not supermanager
                    native_config["domains"][0],
                    import_state,
                    gateways_and_servers,
                )
            native_config["domains"][manager_index].update({"policies": policy_structure})
    finally:
        # the global domain session is shared by all sub-managers and ends with the last of them
        if global_sid:
            cp_getter.logout_quietly(cp_manager_api_base_url, global_sid)

    return 0


def create_ordered_manager_list(
    import_state: ImportState,
) -> list[ManagementController]:
    """
    Creates list of manager details, supermanager is first
    """
    manager_details_list: list[ManagementController] = [deepcopy(import_state.mgm_details)]
    if import_state.mgm_details.is_super_manager:
        manager_details_list.extend([deepcopy(sub_manager) for sub_manager in import_state.mgm_details.sub_managers])  # type: ignore TODO: why we are adding submanagers as ManagementController?
    return manager_details_list


def handle_super_manager(
    manager_details: ManagementController,
    cp_manager_api_base_url: str,
    show_params_policy_structure: dict[str, Any],
) -> tuple[list[Any], list[dict[str, Any]], Any | None, str]:
    # global assignments are fetched from mds domain
    with cp_getter.api_session(manager_details) as mds_sid:
        global_assignments = cp_getter.get_global_assignments(
            cp_manager_api_base_url, mds_sid, show_params_policy_structure
        )
    # without global assignments the domains have no global policies, only their local ones: an empty structure,
    # not None, which handle_global_rulebase_links rejects as missing data
    # (get_policy_structure fills the list it is given)
    global_policy_structure: list[dict[str, Any]] = []
    global_domain = None
    global_sid = ""
    # import global policies if at least one global assignment exists

    if len(global_assignments) > 0:
        if "global-domain" in global_assignments[0] and "uid" in global_assignments[0]["global-domain"]:
            global_domain = global_assignments[0]["global-domain"]["uid"]

            # policy structure is fetched from global domain
            manager_details.domain_uid = global_domain
            # stays open for the sub-managers; the caller logs it out, or this function does when it fails
            global_sid: str = cp_getter.login(manager_details)
            try:
                cp_getter.get_policy_structure(
                    cp_manager_api_base_url,
                    global_sid,
                    show_params_policy_structure,
                    manager_details,
                    policy_structure=global_policy_structure,
                )
            except Exception:
                cp_getter.logout_quietly(cp_manager_api_base_url, global_sid)
                raise
        else:
            raise FwoImporterError(f"Unexpected global assignments: {global_assignments!s}")

    return global_assignments, global_policy_structure, global_domain, global_sid


def process_devices(
    manager_details: ManagementController,
    policy_structure: list[dict[str, Any]],
    global_assignments: list[Any] | None,
    global_policy_structure: list[dict[str, Any]] | None,
    global_domain: str | None,
    global_sid: str | None,
    cp_manager_api_base_url: str,
    sid: str,
    native_config_domain: dict[str, Any],
    native_config_global_domain: dict[str, Any],
    import_state: ImportState,
    gateways_and_servers: list[dict[str, Any]],
) -> None:
    fetched_nat_policy_uids: set[str] = set()
    for device in manager_details.devices:
        prepared = prepare_device(
            device, manager_details, policy_structure, gateways_and_servers, native_config_domain, import_state
        )
        if prepared is None:
            continue
        device_config, policy, ordered_layer_uids = prepared

        global_ordered_layer_count = 0
        if import_state.mgm_details.is_super_manager:
            global_ordered_layer_count = cp_policy_layers.handle_global_rulebase_links(
                manager_details,
                import_state,
                device_config,
                global_assignments,
                global_policy_structure,
                global_domain,
                global_sid,
                ordered_layer_uids,
                native_config_global_domain,
                cp_manager_api_base_url,
            )

        cp_policy_layers.define_initial_rulebase_links(
            device_config,
            policy,
            is_global=False,
            native_config_domain=native_config_domain,
            is_initial=global_ordered_layer_count == 0,
        )

        if not import_state.mgm_details.is_super_manager:
            # a domain imported on its own (without its MDS) holds the global rules of its policy itself
            global_ordered_layer_count = cp_policy_layers.add_global_layers_of_domain(
                policy,
                device_config,
                ordered_layer_uids,
                native_config_domain,
                cp_policy_layers.get_rules_params(import_state),
                cp_manager_api_base_url,
                sid,
            )

        cp_policy_layers.add_ordered_layers_to_native_config(
            ordered_layer_uids,
            cp_policy_layers.get_rules_params(import_state),
            cp_manager_api_base_url,
            sid,
            native_config_domain,
            device_config,
            is_global=False,
            global_ordered_layer_count=global_ordered_layer_count,
        )

        if policy["uid"] not in fetched_nat_policy_uids:
            handle_nat_rules(native_config_domain, sid, import_state, policy)
            fetched_nat_policy_uids.add(policy["uid"])

        native_config_domain["gateways"].append(device_config)


def prepare_device(
    device: dict[str, Any],
    manager_details: ManagementController,
    policy_structure: list[dict[str, Any]],
    gateways_and_servers: list[dict[str, Any]],
    native_config_domain: dict[str, Any],
    import_state: ImportState,
) -> tuple[dict[str, Any], dict[str, Any], list[str]] | None:
    """
    Return config, policy and ordered layer uids (starting with the policy) of a device whose rules are to be fetched.

    None if the device is skipped: a disabled device (unless the import is forced), or a gateway without policy or
    without ordered layers, which is still added to the gateways of the domain, without rulebase links.
    """
    if device["importDisabled"] and not import_state.force_import:
        return None

    device_config: dict[str, Any] = cp_policy_layers.initialize_device_config(device)
    policy = cp_policy_layers.get_policy_for_device(device, gateways_and_servers, policy_structure)
    if not policy:
        FWOLogger.warning("Could not find policy structure for device, skipping: " + str(device["uid"]))
        native_config_domain["gateways"].append(device_config)
        return None

    ordered_layer_uids: list[str] = cp_policy_layers.get_ordered_layer_uids(
        policy, device_config, manager_details.get_domain_string()
    )
    if len(ordered_layer_uids) <= 1:
        FWOLogger.warning(f"No ordered layers found for device: {device_config['name']}")
        native_config_domain["gateways"].append(device_config)
        return None

    return device_config, policy, ordered_layer_uids


def handle_nat_rules(
    native_config_domain: dict[str, Any],
    sid: str,
    import_state: ImportState,
    policy: dict[str, Any],
):
    show_params_rules: dict[str, Any] = {
        "limit": import_state.fwo_config.api_fetch_size,
        "use-object-dictionary": cp_const.use_object_dictionary,
        "details-level": "standard",
        "package": policy["name"],
    }
    FWOLogger.debug(f"Getting NAT rules for package: {policy['name']}", 4)
    nat_rules = cp_getter.get_nat_rules_from_api_as_dict(
        import_state.mgm_details.build_fw_api_string(),
        sid,
        show_params_rules,
        native_config_domain=native_config_domain,
    )
    if nat_rules:
        nat_rules["policy_uid"] = policy["uid"]
        native_config_domain["nat_rulebases"].append(nat_rules)
    else:
        native_config_domain["nat_rulebases"].append({"nat_rule_chunks": [], "policy_uid": policy["uid"]})


def get_objects(native_config_dict: dict[str, Any], import_state: ImportState) -> int:
    show_params_objs = {"limit": import_state.fwo_config.api_fetch_size}
    manager_details_list = create_ordered_manager_list(import_state)
    # the special objects are the same in every domain, so they are fetched only once per import
    special_objects: dict[str, dict[str, Any]] = {}

    # loop over sub-managers in case of mds; the index of a manager is the index of its native config domain,
    # also when managers before it are skipped
    for manager_index, manager_details in enumerate(manager_details_list):
        if manager_details.import_disabled and not import_state.force_import:
            continue

        is_stand_alone_manager = len(manager_details_list) == 1
        if is_stand_alone_manager and not manager_details.is_super_manager:
            obj_type_array = cp_const.api_obj_types
        else:
            obj_type_array = cp_const.local_api_obj_types

        if manager_details.is_super_manager:
            # for super managers we need to get both the global domain data and the Check Point Data (perdefined objects)

            # Check Point Data (perdefined objects)
            manager_details.domain_name = ""
            manager_details.domain_uid = ""  # Check Point Data
            get_objects_per_domain(
                manager_details,
                native_config_dict["domains"][0],
                obj_type_array,
                show_params_objs,
                special_objects,
                is_stand_alone_manager=is_stand_alone_manager,
            )

            # global domain containing the manually added global objects; the global object types (e.g. updatable
            # objects) are visible here as well, so they are fetched in this domain only and not once per domain
            manager_details.domain_name = "Global"
            manager_details.domain_uid = "Global"
            get_objects_per_domain(
                manager_details,
                native_config_dict["domains"][0],
                cp_const.api_obj_types,
                show_params_objs,
                special_objects,
                is_stand_alone_manager=is_stand_alone_manager,
            )
        else:
            get_objects_per_domain(
                manager_details,
                native_config_dict["domains"][manager_index],
                obj_type_array,
                show_params_objs,
                special_objects,
                is_stand_alone_manager=is_stand_alone_manager,
            )

    return 0


def get_objects_per_domain(
    manager_details: ManagementController,
    native_domain: dict[str, Any],
    obj_type_array: list[str],
    show_params_objs: dict[str, Any],
    special_objects: dict[str, dict[str, Any]],
    is_stand_alone_manager: bool = True,
) -> None:
    cp_url = manager_details.build_fw_api_string()
    with cp_getter.api_session(manager_details) as sid:
        for obj_type in obj_type_array:
            object_table = get_objects_per_type(obj_type, show_params_objs, sid, cp_url)
            add_special_objects_to_global_domain(object_table, obj_type, sid, cp_url, special_objects)
            if not is_stand_alone_manager and not manager_details.is_super_manager:
                remove_predefined_objects_for_domains(object_table)
            native_domain["objects"].append(object_table)


def remove_predefined_objects_for_domains(object_table: dict[str, Any]) -> None:
    """
    Removes the objects that do not belong to the domain itself (predefined and global objects) from an object table
    of a domain. These objects are part of the config of the super manager, which the domain configs refer to.
    """
    if (
        "chunks" in object_table
        and "type" in object_table
        and object_table["type"] in cp_const.types_to_remove_globals_from
    ):
        return

    for chunk in object_table["chunks"]:
        if "objects" in chunk:
            # a new list, as removing elements from the list that is iterated skips the element after each removal
            chunk["objects"] = [
                obj for obj in chunk["objects"] if obj.get("domain", {}).get("domain-type", "") == "domain"
            ]


def get_objects_per_type(
    obj_type: str,
    show_params_objs: dict[str, Any],
    sid: str,
    cp_manager_api_base_url: str,
) -> dict[str, Any]:
    if fwo_globals.shutdown_requested:
        raise ImportInterruptionError("Shutdown requested during object retrieval.")
    if obj_type in cp_const.obj_types_full_fetch_needed:
        show_params_objs.update({"details-level": cp_const.details_level_group_objects})
    else:
        show_params_objs.update({"details-level": cp_const.details_level_objects})
    object_table: dict[str, Any] = {"type": obj_type, "chunks": []}
    current = 0
    total = current + 1
    show_cmd = "show-" + obj_type
    FWOLogger.debug("obj_type: " + obj_type, 6)

    while current < total:
        show_params_objs["offset"] = current
        objects = cp_getter.cp_api_call(cp_manager_api_base_url, show_cmd, show_params_objs, sid)
        if fwo_globals.shutdown_requested:
            raise ImportInterruptionError("Shutdown requested during object retrieval.")

        object_table["chunks"].append(objects)
        if "total" in objects and "to" in objects:
            total = objects["total"]
            current = objects["to"]
            FWOLogger.debug(obj_type + " current:" + str(current) + " of a total " + str(total), 6)
        else:
            current = total

    return object_table


def add_special_objects_to_global_domain(
    object_table: dict[str, Any],
    obj_type: str,
    sid: str,
    cp_api_url: str,
    special_objects: dict[str, dict[str, Any]],
) -> None:
    """
    Appends special objects Original, Any, None and Internet to the network and services-other object tables.

    The objects are only fetched for these two tables and only once per import: special_objects keeps the fetched
    objects by uid. Each table gets its own copy, as the normalization changes the objects.
    """
    special_obj_uids = cp_const.special_obj_uids_per_obj_type.get(obj_type, [])
    for special_obj_uid in special_obj_uids:
        if special_obj_uid not in special_objects:
            special_objects[special_obj_uid] = cp_getter.get_object_details_from_api(
                special_obj_uid, sid=sid, apiurl=cp_api_url
            )["chunks"][0]
        object_table["chunks"].append(deepcopy(special_objects[special_obj_uid]))
