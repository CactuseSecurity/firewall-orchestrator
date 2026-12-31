from __future__ import annotations

from typing import NamedTuple

# device types of the Illumio Core PCE (stm_dev_typ, DeviceTypeIds.kIllumioManagement / kIllumioGateway in C#)
IL_MANAGEMENT_DEVICE_TYPE_ID = 35
IL_GATEWAY_DEVICE_TYPE_NAME = "Illumio Gateway"
IL_VENDOR_NAME = "Illumio"

# REST API v2 of the PCE; the API key (key id and secret) authenticates by HTTP basic auth
IL_API_BASE_PATH = "/api/v2"
IL_PRODUCT_VERSION_ENDPOINT = "/product_version"  # needs an API key, but no org
IL_ORG_PATH_FORMAT = "/orgs/{org_id}"
IL_LABELS_ENDPOINT = "/labels"

# the org id is taken from the config path of the management; an empty config path means the first org (on-premises)
IL_DEFAULT_ORG_ID = 1
IL_MAX_ORG_ID = 2**31 - 1

# error messages quote at most this many characters of an answer body of the PCE
IL_MAX_ERROR_BODY_LENGTH = 500
# error messages quote at most this many characters of a location the PCE names
IL_MAX_ERROR_LOCATION_LENGTH = 200

# collections of the org; policy objects are read in the active (provisioned) version, as only that is enforced
IL_LABEL_DIMENSIONS_ENDPOINT = "/label_dimensions"
IL_ACTIVE_POLICY_PATH = "/sec_policy/active"
IL_LABEL_GROUPS_ENDPOINT = "/label_groups"
IL_IP_LISTS_ENDPOINT = "/ip_lists"
IL_SERVICES_ENDPOINT = "/services"
IL_WORKLOADS_ENDPOINT = "/workloads"
IL_RULE_SETS_ENDPOINT = "/rule_sets"
IL_POLICY_VERSIONS_ENDPOINT = "/sec_policy"
IL_PENDING_CHANGES_ENDPOINT = "/sec_policy/pending"

# a synchronous GET returns at most this many objects; larger collections are read as asynchronous job
IL_SYNC_MAX_RESULTS = 500
IL_TOTAL_COUNT_HEADER = "X-Total-Count"
IL_ASYNC_PREFER_HEADER = {"Prefer": "respond-async"}
IL_JOB_STATUS_DONE = "done"
IL_JOB_STATUS_FAILED = "failed"
# the PCE asks for up to 30 seconds between polls of a job that is done within seconds, so the wait is capped
IL_JOB_MIN_POLL_SECONDS = 1
IL_JOB_MAX_POLL_SECONDS = 5
IL_JOB_TIMEOUT_SECONDS = 1800

IL_LABEL_NAME_SEPARATOR = ": "
IL_FQDN_UID_PREFIX = "fqdn:"
IL_LABEL_COMMENT = "Illumio label"
IL_LABEL_GROUP_COMMENT = "Illumio label group"
IL_WORKLOAD_UID_PREFIX = "workload:"
IL_WORKLOAD_COMMENT = "Illumio workload"

# services: proto -1 is any protocol; ports range from 0 to 65535
IL_ANY_PROTOCOL = -1
IL_ANY_SERVICE_NAME = "any"
IP_PROTO_ICMP = 1
IP_PROTO_TCP = 6
IP_PROTO_UDP = 17
IP_PROTO_ICMPV6 = 58
IL_PORTED_PROTOCOLS = frozenset({IP_PROTO_TCP, IP_PROTO_UDP})
IL_ICMP_PROTOCOLS = frozenset({IP_PROTO_ICMP, IP_PROTO_ICMPV6})
IL_PROTOCOL_NAMES: dict[int, str] = {
    IP_PROTO_ICMP: "icmp",
    IP_PROTO_TCP: "tcp",
    IP_PROTO_UDP: "udp",
    IP_PROTO_ICMPV6: "icmpv6",
}
MIN_PORT = 0
MAX_PORT = 65535

# rules: rule sides and scopes
IL_ACTORS_ALL_WORKLOADS = "ams"
IL_ALL_WORKLOADS_UID = "ams"
IL_ALL_WORKLOADS_NAME = "All Workloads"
IL_UNSUPPORTED_UID_PREFIX = "unsupported:"
IL_AND_LABEL_UID_SEPARATOR = "&"
IL_AND_LABEL_NAME_SEPARATOR = " & "
IL_SIDE_CONSUMERS = "consumers"
IL_SIDE_PROVIDERS = "providers"
IL_RESOLVE_AS_WORKLOADS = "workloads"
IL_DEFAULT_NETWORK_TYPE = "brn"
# label groups may contain label groups; deeper nesting is not followed
IL_MAX_LABEL_GROUP_DEPTH = 100
# a rule is not imported if the labels of one of its sides, combined with the scopes of its rule set, expand to more
# AND-groups; each AND-group becomes a network object
IL_MAX_AND_GROUPS = 1000
# an intra-scope rule of a rule set with several scopes becomes one rule per scope, uid "<rule href>@scope:<scope key>";
# the scope key names the labels and label groups of the scope by their last two path segments, e.g. "labels/3&labels/5"
IL_SCOPE_RULE_UID_SEPARATOR = "@scope:"
IL_SCOPE_KEY_PATH_SEGMENTS = 2
IL_GLOBAL_SCOPE_KEY = "all"
IL_SCOPE_EXCLUSIONS_NOTE = "scope label exclusions not imported, the scope is broader"


class IlRuleKind(NamedTuple):
    """Kind of rule: prefix and name of its rulebases, which keep the evaluation order, and the key of its uid."""

    prefix: str
    name: str
    key: str


# rulebases: one per rule kind and rule set, in evaluation order: override deny, deny, allow
IL_RULE_KIND_OVERRIDE_DENY = IlRuleKind("1", "Override Deny", "override_deny")
IL_RULE_KIND_DENY = IlRuleKind("2", "Deny", "deny")
IL_RULE_KIND_ALLOW = IlRuleKind("3", "Allow", "allow")
