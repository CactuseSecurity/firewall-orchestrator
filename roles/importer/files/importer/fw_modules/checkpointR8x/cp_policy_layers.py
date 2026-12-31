"""
Policy layers of a Check Point gateway: finds the policy of a gateway, fetches its ordered layers (and the global
layers of a domain) and registers the rulebase links that chain them.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from fw_modules.checkpointR8x import cp_const, cp_getter
from fwo_exceptions import FwoImporterError
from fwo_log import FWOLogger

if TYPE_CHECKING:
    from model_controllers.management_controller import ManagementController
    from models.import_state import ImportState


def get_policy_for_device(
    device: dict[str, Any],
    gateways_and_servers: list[dict[str, Any]],
    policy_structure: list[dict[str, Any]],
) -> dict[str, Any] | None:
    found_gateway = next((gw for gw in gateways_and_servers if gw["uid"] == device["uid"]), None)
    if found_gateway is None:
        FWOLogger.warning("Could not find gateway for device, skipping: " + str(device["uid"]))
        return None

    if "policy" not in found_gateway:
        FWOLogger.warning("Could not find policy in gateway, skipping: " + str(device["uid"]))
        return None

    gateway_policy = found_gateway["policy"]
    if "access-policy-name" not in gateway_policy:
        FWOLogger.warning("Could not find access policy for gateway, skipping: " + str(device["uid"]))
        return None

    return next(
        (policy for policy in policy_structure if policy["name"] == gateway_policy["access-policy-name"]),
        None,
    )


def initialize_device_config(device: dict[str, Any]) -> dict[str, Any]:
    if "name" in device and "uid" in device:
        return {"name": device["name"], "uid": device["uid"], "rulebase_links": []}
    raise FwoImporterError(f"Device missing name or uid: {device}")


def handle_global_rulebase_links(
    manager_details: ManagementController,
    import_state: ImportState,
    device_config: dict[str, Any],
    global_assignments: list[Any] | None,
    global_policy_structure: list[dict[str, Any]] | None,
    global_domain: str | None,
    global_sid: str | None,
    ordered_layer_uids: list[str],
    native_config_global_domain: dict[str, Any],
    cp_manager_api_base_url: str,
) -> int:
    """
    Searches for global access policy for current device policy,
    adds global ordered layers and defines global rulebase link
    """
    if global_assignments is None:
        raise FwoImporterError("Global assignments is None in handle_global_rulebase_links")

    if global_policy_structure is None:
        raise FwoImporterError("Global policy structure is None in handle_global_rulebase_links")

    assigned_global_policies = get_assigned_global_access_policies(
        global_assignments, global_policy_structure, manager_details.get_domain_string()
    )
    for global_policy in assigned_global_policies:
        global_ordered_layer_uids = get_ordered_layer_uids(global_policy, device_config, global_domain)

        if len(global_ordered_layer_uids) <= 1:
            FWOLogger.warning(f"No access layer for global policy: {global_policy['name']}")
            continue

        define_initial_rulebase_links(
            device_config,
            global_policy,
            is_global=True,
            native_config_domain=native_config_global_domain,
        )

        global_ordered_layer_count = len(global_ordered_layer_uids)
        global_policy_rulebases_uid_list = add_ordered_layers_to_native_config(
            global_ordered_layer_uids,
            get_rules_params(import_state),
            cp_manager_api_base_url,
            global_sid,
            native_config_global_domain,
            device_config,
            is_global=True,
            global_ordered_layer_count=global_ordered_layer_count,
        )
        define_global_rulebase_link(
            device_config,
            ordered_layer_uids,
            native_config_global_domain,
            global_policy_rulebases_uid_list,
        )

        return global_ordered_layer_count

    return 0


def get_assigned_global_access_policies(
    global_assignments: list[Any], global_policy_structure: list[dict[str, Any]], domain_uid: str | None
) -> list[dict[str, Any]]:
    """
    Return the global policies whose access policy is assigned to the domain, in the order of the assignments.

    An assignment without global access policy only assigns a global threat prevention policy, which is not imported.
    """
    assigned_policies: list[dict[str, Any]] = []
    for global_assignment in global_assignments:
        global_access_policy = global_assignment["global-access-policy"]
        if global_assignment["dependent-domain"]["uid"] != domain_uid or global_access_policy is None:
            continue
        assigned_policies.extend(policy for policy in global_policy_structure if policy["name"] == global_access_policy)
    return assigned_policies


def define_global_rulebase_link(
    device_config: dict[str, Any],
    ordered_layer_uids: list[str],
    native_config_global_domain: dict[str, Any],
    global_policy_rulebases_uid_list: list[str],
):
    """
    Links placeholder rules for global rulebases.

    The initial rulebase link is registered by the caller (define_initial_rulebase_links) before the
    global ordered layers are fetched, so it is not repeated here.

    Raises:
        FwoImporterError: The domain has layers of its own, but no global layer has a placeholder to link the first
            of them from. Without that link its rules would count as removed, so the import fails instead.

    """
    local_layer_uids = ordered_layer_uids[1:]
    placeholder_rulebase_uids = get_placeholder_rulebase_uids(
        native_config_global_domain, global_policy_rulebases_uid_list
    )
    if len(local_layer_uids) > 0 and len(placeholder_rulebase_uids) == 0:
        raise FwoImporterError(
            f"no placeholder found in the global layers {global_policy_rulebases_uid_list} to link the domain layer "
            f"{local_layer_uids[0]} from"
        )

    # we might find more than one placeholder, may be unequal to number of domain ordered layers
    for placeholder_index, placeholder_rulebase_uid in enumerate(placeholder_rulebase_uids):
        ordered_layer_uid = local_layer_uids[placeholder_index] if placeholder_index < len(local_layer_uids) else ""
        device_config["rulebase_links"].append(
            {
                "from_rulebase_uid": placeholder_rulebase_uid,
                "from_rule_uid": None,
                "to_rulebase_uid": ordered_layer_uid,
                "type": "domain",
                "is_global": False,
                "is_initial": False,
                "is_section": False,
            }
        )


def get_placeholder_rulebase_uids(
    native_config_global_domain: dict[str, Any], global_policy_rulebases_uid_list: list[str]
) -> list[str | None]:
    """Return the rulebases (layer or section) of the placeholder rules of the global rulebases, in their order."""
    placeholder_rulebase_uids: list[str | None] = []
    for global_rulebase_uid in global_policy_rulebases_uid_list:
        for rulebase in native_config_global_domain["rulebases"]:
            if rulebase["uid"] != global_rulebase_uid:
                continue
            placeholder_rule_uid, placeholder_rulebase_uid = cp_getter.get_placeholder_in_rulebase(rulebase)
            if placeholder_rule_uid:
                placeholder_rulebase_uids.append(placeholder_rulebase_uid)
    return placeholder_rulebase_uids


def define_initial_rulebase_links(
    device_config: dict[str, Any],
    policy: dict[str, Any],
    is_global: bool,
    native_config_domain: dict[str, Any],
    is_initial: bool = True,
):
    """
    Registers the policy-level rulebase node/link for a gateway.

    is_initial marks the graph entry point RuleTreeBuilder starts traversal from, and at most
    one such link may exist per gateway. For a super-manager gateway whose device is covered by
    a global policy, the global call site sets is_initial=True and the local (is_global=False)
    call site must pass is_initial=False, even though the local link itself still needs to exist
    (cp_nat uses it to resolve the gateway's own policy uid).
    """
    if not any(rb["uid"] == policy["uid"] for rb in native_config_domain["rulebases"]):
        native_config_domain["rulebases"].append({"uid": policy["uid"], "name": policy["name"], "chunks": []})

    device_config["rulebase_links"].append(
        {
            "from_rulebase_uid": None,
            "from_rule_uid": None,
            "to_rulebase_uid": policy["uid"],
            "type": "policy",
            "is_global": is_global,
            "is_initial": is_initial,
            "is_section": False,
        }
    )


def get_rules_params(import_state: ImportState) -> dict[str, Any]:
    return {
        "limit": import_state.fwo_config.api_fetch_size,
        "use-object-dictionary": cp_const.use_object_dictionary,
        "details-level": "standard",
        "show-hits": cp_const.with_hits,
    }


def add_ordered_layers_to_native_config(
    ordered_layer_uids: list[str],
    show_params_rules: dict[str, Any],
    cp_manager_api_base_url: str,
    sid: str | None,
    native_config_domain: dict[str, Any],
    device_config: dict[str, Any],
    is_global: bool,
    global_ordered_layer_count: int,
) -> list[str]:
    """
    Fetches ordered layers and links them
    """
    policy_rulebases_uid_list = []
    for ordered_layer_index, ordered_layer_uid in enumerate(ordered_layer_uids):
        show_params_rules.update({"uid": ordered_layer_uid})

        policy_rulebases_uid_list = cp_getter.get_rulebases(
            cp_manager_api_base_url,
            sid,
            show_params_rules,
            native_config_domain,
            device_config,
            policy_rulebases_uid_list,
            is_global=is_global,
            access_type="access",
            rulebase_uid=ordered_layer_uid,
        )

        # link to next ordered layer
        # in case of mds: domain ordered layers are linked once there is no global ordered layer counterpart
        if (
            (is_global or ordered_layer_index >= global_ordered_layer_count - 1)
            and (ordered_layer_index < len(ordered_layer_uids) - 1)
            and not any(
                link["to_rulebase_uid"] == ordered_layer_uids[ordered_layer_index + 1]
                for link in device_config["rulebase_links"]
            )
        ):
            device_config["rulebase_links"].append(
                {
                    "from_rulebase_uid": ordered_layer_uid,
                    "from_rule_uid": None,
                    "to_rulebase_uid": ordered_layer_uids[ordered_layer_index + 1],
                    "type": "ordered",
                    "is_global": is_global,
                    "is_initial": False,
                    "is_section": False,
                }
            )

    return policy_rulebases_uid_list


def get_ordered_layer_uids(policy: dict[str, Any], device_config: dict[str, Any], domain: str | None) -> list[str]:
    """
    Get UIDs of ordered layers for policy of device
    """
    ordered_layer_uids: list[str] = [policy["uid"]] if "uid" in policy else []

    if is_policy_targeting_device(policy, device_config):
        ordered_layer_uids.extend(
            [
                access_layer["uid"]
                for access_layer in policy["access-layers"]
                if access_layer["domain"] == domain or domain == ""
            ]
        )

    return list(dict.fromkeys(ordered_layer_uids))


def is_policy_targeting_device(policy: dict[str, Any], device_config: dict[str, Any]) -> bool:
    return any(target["uid"] == device_config["uid"] or target["uid"] == "all" for target in policy["targets"])


def get_global_layer_uids(policy: dict[str, Any], device_config: dict[str, Any]) -> list[str]:
    """
    Return the UIDs of the layers of the global policy assigned to a domain, as listed in the policy of the domain.

    A stand-alone management and a domain without assigned global access policy have none.
    """
    if not is_policy_targeting_device(policy, device_config):
        return []
    global_layer_uids = [
        access_layer["uid"]
        for access_layer in policy["access-layers"]
        if access_layer.get("domain-type") == cp_const.GLOBAL_DOMAIN_TYPE
    ]
    return list(dict.fromkeys(global_layer_uids))


def add_global_layers_of_domain(
    policy: dict[str, Any],
    device_config: dict[str, Any],
    ordered_layer_uids: list[str],
    native_config_domain: dict[str, Any],
    show_params_rules: dict[str, Any],
    cp_manager_api_base_url: str,
    sid: str,
) -> int:
    """
    Fetch and link the global layers of the policy of a domain that is imported on its own, without its MDS.

    The domain session reads the layers of its assigned global policy like its own layers. As for a domain of an
    imported MDS, the global layers follow the policy and their placeholder rules link to the ordered layers of the
    domain (ordered_layer_uids, starting with the policy). Unlike there, the global rules belong to the config of the
    domain, so none of the links is global.

    Returns:
        The number of global ordered layers including the policy (as handle_global_rulebase_links counts them), so
        that the domain layers are only chained after them; 0 if the policy has no global layers.

    """
    global_layer_uids = get_global_layer_uids(policy, device_config)
    if not global_layer_uids:
        return 0

    global_ordered_layer_uids = [policy["uid"], *global_layer_uids]
    global_rulebase_uids = add_ordered_layers_to_native_config(
        global_ordered_layer_uids,
        show_params_rules,
        cp_manager_api_base_url,
        sid,
        native_config_domain,
        device_config,
        is_global=False,
        global_ordered_layer_count=0,
    )
    define_global_rulebase_link(device_config, ordered_layer_uids, native_config_domain, global_rulebase_uids)
    return len(global_ordered_layer_uids)
