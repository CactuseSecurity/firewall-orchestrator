from __future__ import annotations

from enum import Enum
from typing import TYPE_CHECKING, Any

from fwo_exceptions import FwoImporterError

if TYPE_CHECKING:
    from services.uid2id_mapper import Uid2IdMapper


class RefType(Enum):
    # values mirror the Hasura mutation field base names (firewall schema) and are used
    # to build the insert_/update_ response keys dynamically (see add/remove rule refs)
    SRC = "firewall_rule_from"
    DST = "firewall_rule_to"
    SVC = "firewall_rule_service"
    NWOBJ_RESOLVED = "firewall_rule_nw_object_resolved"
    SVC_RESOLVED = "firewall_rule_nw_service_resolved"
    USER_RESOLVED = "firewall_rule_nw_user_resolved"
    SRC_ZONE = "firewall_rule_from_zone"
    DST_ZONE = "firewall_rule_to_zone"
    TIME = "firewall_rule_time"


def get_resolved_ref_remove_statement(
    uid2id_mapper: Uid2IdMapper, mgm_id: int, ref_type: RefType, rule_uid: str, ref_uid: str
) -> dict[str, Any]:
    """
    Build the remove filter for a rule_nw_[object|service|user]_resolved row.

    The only index of these tables is their primary key (mgm_id, rule_id, <ref id>, created). Filtering on
    mgm_id as well lets PostgreSQL use it instead of scanning the whole table for every chunk. The rows are
    inserted with the current management id (see get_ref_add_statement), so the filter matches the same rows.

    Args:
        uid2id_mapper (Uid2IdMapper): Maps the rule and ref uids to the ids before the update.
        mgm_id (int): The id of the current management.
        ref_type (RefType): One of the resolved ref types.
        rule_uid (str): The uid of the rule.
        ref_uid (str): The uid of the referenced network object, service or user.

    Returns:
        dict[str, Any]: The where clause of the remove mutation.

    """
    if ref_type == RefType.NWOBJ_RESOLVED:
        ref_condition = {"obj_id": {"_eq": uid2id_mapper.get_network_object_id(ref_uid, before_update=True)}}
    elif ref_type == RefType.SVC_RESOLVED:
        ref_condition = {"svc_id": {"_eq": uid2id_mapper.get_service_object_id(ref_uid, before_update=True)}}
    elif ref_type == RefType.USER_RESOLVED:
        ref_condition = {"user_id": {"_eq": uid2id_mapper.get_user_id(ref_uid, before_update=True)}}
    else:
        raise FwoImporterError(f"not a resolved ref type: {ref_type}")
    return {
        "_and": [
            {"mgm_id": {"_eq": mgm_id}},
            {"rule_id": {"_eq": uid2id_mapper.get_rule_id(rule_uid, before_update=True)}},
            ref_condition,
        ]
    }
