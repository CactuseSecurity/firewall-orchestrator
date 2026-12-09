from __future__ import annotations

from typing import NamedTuple

GC_AUTH_ENDPOINT = "/api/v3.0/authenticate"
GC_LABELS_ENDPOINT = "/api/v4.0/labels"
GC_LABEL_GROUPS_ENDPOINT = "/api/v4.0/label-groups"
GC_RULES_ENDPOINT = "/api/v4.0/visibility/policy/rules"
GC_ASSETS_ENDPOINT = "/api/v4.0/assets"
GC_PAGE_SIZE = 1000  # the list endpoints return at most 1024 objects per page
GC_MAX_PAGES = 10000  # guards against an endless paging loop if the API keeps returning full pages
GC_TOKEN_KEYS = ("access_token", "token")
GC_MAX_ERROR_LOCATION_LENGTH = 200  # characters of a redirect target named in an error message
# without criteria_limit the label list returns at most 128 criteria per label (Centra v52.8), while the counters
# (e.g. dynamic_criteria_counter) name the real number; the limit is far above any real label
GC_LABEL_CRITERIA_LIMIT = 100000
GC_LABEL_CRITERIA_LISTS = ("dynamic_criteria", "static_criteria", "implicit_criteria")
GC_CRITERIA_COUNTER_SUFFIX = "_counter"


class GcPaging(NamedTuple):
    """The query parameters of a list endpoint that name the first object of a page and the page size."""

    start_params: tuple[str, ...]
    size_params: tuple[str, ...]


# paging parameters as the Centra API v4 documents them per list endpoint; labels and rules also get offset/limit,
# which older Centra releases read instead of start_at/max_results
GC_PAGING_LABELS_AND_RULES = GcPaging(("start_at", "offset"), ("max_results", "limit"))
GC_PAGING_ASSETS = GcPaging(("start_at",), ("max_results",))
GC_PAGING_LABEL_GROUPS = GcPaging(("offset",), ("limit",))

# dynamic label criteria that describe IP addresses, e.g. {"field": "numeric_ip_addresses", "op": "SUBNET", ...}
GC_IP_CRITERIA_FIELD = "numeric_ip_addresses"
GC_IP_CRITERIA_OPS = frozenset({"SUBNET", "EQUALS"})
GC_IP_RANGE_CRITERIA_OP = "RANGE"

GC_LABEL_NAME_SEPARATOR = ": "
GC_AND_LABEL_NAME_SEPARATOR = " & "
GC_AND_LABEL_UID_SEPARATOR = "&"
GC_ASSET_UID_PREFIX = "asset:"
# Centra keeps deleted assets in the asset list with this status and without labels; switched-off assets ("off") keep
# their labels and still count as members of them
GC_ASSET_STATUS_DELETED = "deleted"
GC_ANY_OBJECT_UID = "any"
GC_ANY_OBJECT_NAME = "Any"
GC_ANY_SERVICE_UID = "any"
GC_ANY_SERVICE_NAME = "Any"
GC_RULESET_NAME_NONE = ""
# device type id of Guardicore managements (stm_dev_typ, DeviceTypeIds.kGuardicoreManagement in C#)
GC_MANAGEMENT_DEVICE_TYPE_ID = 33
GC_GATEWAY_DEVICE_TYPE_NAME = "Guardicore Gateway"
# format of the rulesets FWO writes common services to (device specific setting commonServiceRulesetNameFormat, placeholders
# {name} and {id} of the app); their rulebases come first in a section
GC_COMMON_SERVICE_RULESET_FORMAT_SETTING_KEY = "commonServiceRulesetNameFormat"
GC_DEFAULT_COMMON_SERVICE_RULESET_FORMAT = "ComSvc {id}"
GC_RULESET_FORMAT_ID_PLACEHOLDER = "{id}"
GC_RULESET_FORMAT_NAME_PLACEHOLDER = "{name}"
# rule side fields the importer cannot express as addresses (e.g. processes, domains) become an empty placeholder
# group each, so that the side neither turns into "any" nor silently loses them
GC_UNSUPPORTED_UID_PREFIX = "unsupported:"
GC_UNSUPPORTED_NAME_PREFIX = "Unsupported: "
GC_UNSUPPORTED_COMMENT = "Guardicore rule side field the importer cannot resolve to addresses"


class GcSection(NamedTuple):
    prefix: str
    name: str


# the policy sections in the order the Centra API v4 lists them; the prefix keeps the alphabetical order of the rulebases
# equal to this order. The rulebase name is the uid of the rulebase, so a prefix must never change: renumbering would
# move every rule of the section to a new rulebase and record it as changed on the next import. A new section gets a
# letter after the prefix of the section it follows, as the Authenticate sections did with FWO 10.0.1.
GC_SECTIONS: dict[str, GcSection] = {
    "OVERRIDE_ALLOW": GcSection("01", "Override Allow"),
    "OVERRIDE_AUTHENTICATE": GcSection("01a", "Override Authenticate"),
    "OVERRIDE_ALERT": GcSection("02", "Override Alert"),
    "OVERRIDE_BLOCK": GcSection("03", "Override Block"),
    "ALLOW": GcSection("04", "Allow"),
    "AUTHENTICATE": GcSection("04a", "Authenticate"),
    "ALERT": GcSection("05", "Alert"),
    "BLOCK": GcSection("06", "Block"),
}

# rule states: a rule that is created, modified or deleted in Centra keeps its state until the next policy revision
GC_RULE_STATE_CREATED = "CREATED"
GC_RULE_STATE_MODIFIED = "MODIFIED"
GC_RULE_STATE_DELETED = "DELETED"

# the protocols of a rule that names none, as the Centra API v4 documents the default
GC_DEFAULT_IP_PROTOCOLS = ("TCP", "UDP")
# the network profile of a rule that names none: the rule applies in the corporate network
GC_DEFAULT_NETWORK_PROFILE = "CORPORATE"
GC_WORKSITE_ATTRIBUTE = "worksite"

GC_ACTION_ALLOW = "ALLOW"
GC_ACTION_ALLOW_AND_ENCRYPT = "ALLOW_AND_ENCRYPT"
GC_ACTION_ALERT = "ALERT"
GC_ACTION_BLOCK = "BLOCK"
GC_ACTION_BLOCK_AND_ALERT = "BLOCK_AND_ALERT"
GC_ALERTING_ACTIONS = frozenset({GC_ACTION_ALERT, GC_ACTION_BLOCK_AND_ALERT})

GC_ADDRESS_CLASSIFICATION_PRIVATE = "Private"
GC_ADDRESS_CLASSIFICATION_INTERNET = "Internet"
GC_PRIVATE_NETWORKS = ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")

IP_PROTO_ICMP = 1
IP_PROTO_TCP = 6
IP_PROTO_UDP = 17
IP_PROTO_ICMPV6 = 58
GC_IP_PROTOCOLS: dict[str, int] = {
    "ICMP": IP_PROTO_ICMP,
    "TCP": IP_PROTO_TCP,
    "UDP": IP_PROTO_UDP,
    "ICMPV6": IP_PROTO_ICMPV6,
}
GC_PORTED_PROTOCOLS = frozenset({IP_PROTO_TCP, IP_PROTO_UDP})
MIN_PORT = 0
MAX_PORT = 65535
