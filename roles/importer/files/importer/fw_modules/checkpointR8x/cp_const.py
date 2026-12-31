details_level = "standard"
details_level_objects = "standard"
details_level_group_objects = "full"
use_object_dictionary = True
# hits are read by the rule hit import only (cp_rule_hits.py), not by the regular import
with_hits = False

dummy_ip = "0.0.0.0/32"

# the following is the static across all installations unique any obj uid
# cannot fetch the Any object via API (<=1.7) at the moment
# therefore we have a workaround adding the object manually (as svc and nw)
any_obj_uid = "97aeb369-9aea-11d5-bd16-0090272ccb30"
none_obj_uid = "97aeb36a-9aea-11d5-bd16-0090272ccb30"
internet_obj_uid = "f99b1488-7510-11e2-8668-87656188709b"
# TODO: read this from config (from API 1.6 on it is fetched)

original_obj_uid = "85c0f50f-6d8a-4528-88ab-5fb11d8fe16c"
# used for nat only (both svc and nw obj)

# special objects added to the object tables of these types (in this order), see add_special_objects_to_global_domain
special_obj_uids_per_obj_type: dict[str, list[str]] = {
    "networks": [original_obj_uid, any_obj_uid, none_obj_uid, internet_obj_uid],
    "services-other": [original_obj_uid, any_obj_uid, none_obj_uid],
}

local_nw_obj_table_names = [
    "hosts",
    "networks",
    "groups",
    "address-ranges",
    "multicast-address-ranges",
    "groups-with-exclusion",
    "gateways-and-servers",
    "simple-gateways",
    "dns-domains",
    "interoperable-devices",
    "security-zones",
    "access-roles",
]

# VoIP domain objects use the legacy Cpmi* type names on older management API versions
# and voip-domain-* type names (e.g. voip-domain-sip-proxy) on newer ones
voip_domain_legacy_obj_types = [
    "CpmiVoipSipDomain",
    "CpmiVoipMgcpDomain",
    "CpmiVoipSkinnyDomain",
    "CpmiVoipGkDomain",
    "CpmiVoipGwDomain",
]
voip_domain_obj_type_prefix = "voip-domain-"

# objects that are neither returned by show-objects nor by a type specific show command
# they are only found in the rulebase objects dictionary and have to be added to the native config manually
object_dictionary_only_obj_types = [*voip_domain_legacy_obj_types, "gsn_handover_group"]

time_obj_table_names = ["times"]

# the global objects need to be fetched only once per super manager
global_nw_obj_table_names = ["updatable-objects", "dynamic-objects"]

nw_obj_table_names = local_nw_obj_table_names + global_nw_obj_table_names

# simple as in: no groups
simple_svc_obj_types = [
    "services-tcp",
    "services-udp",
    "services-dce-rpc",
    "services-rpc",
    "services-other",
    "services-icmp",
    "services-icmp6",
    "services-sctp",
    "services-gtp",
]

local_group_svc_obj_types = ["service-groups"]
global_group_svc_obj_types = ["application-site-categories", "application-sites"]
group_svc_obj_types = local_group_svc_obj_types + global_group_svc_obj_types

local_svc_obj_table_names = local_group_svc_obj_types + simple_svc_obj_types  # + [ 'CpmiAnyObject' ]
global_svc_obj_table_names = [*global_group_svc_obj_types, "CpmiAnyObject"]
svc_obj_table_names = local_svc_obj_table_names + global_svc_obj_table_names

local_api_obj_types = (
    local_nw_obj_table_names + local_svc_obj_table_names + time_obj_table_names
)  # all obj table names to look at during import
global_api_obj_types = (
    global_nw_obj_table_names + global_svc_obj_table_names
)  # all global obj table names to look at during import
api_obj_types = (
    nw_obj_table_names + svc_obj_table_names + time_obj_table_names
)  # all obj table names to look at during import

types_to_remove_globals_from = ["service-groups"]

# domain type of the layers of an assigned global policy, as listed in the package of a domain
GLOBAL_DOMAIN_TYPE = "global domain"

obj_types_full_fetch_needed = [
    "access-roles",
    "groups",
    "groups-with-exclusion",
    "updatable-objects",
    "gateways-and-servers",
    "services-other",
    *group_svc_obj_types,
    *time_obj_table_names,
]

cp_specific_object_types = [  # used for fetching enrichment data via "get object" separately (no specific API call)
    "simple-gateway",
    "simple-cluster",
    "CpmiVsClusterNetobj",
    "CpmiVsxClusterNetobj",
    "CpmiVsxClusterMember",
    "CpmiVsNetobj",
    "CpmiAnyObject",
    "CpmiVsxNetobj",
    "CpmiClusterMember",
    "CpmiGatewayPlain",
    "CpmiHostCkp",
    "CpmiGatewayCluster",
    "checkpoint-host",
    "cluster-member",
]


def is_voip_domain_obj_type(obj_type: str) -> bool:
    """Returns True for VoIP domain object types in both legacy and current naming."""
    return obj_type in voip_domain_legacy_obj_types or obj_type.startswith(voip_domain_obj_type_prefix)


def is_object_dictionary_only_obj_type(obj_type: str) -> bool:
    """Returns True for object types that can only be retrieved via the rulebase objects dictionary."""
    return obj_type in object_dictionary_only_obj_types or is_voip_domain_obj_type(obj_type)
