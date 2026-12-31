from models.rule import RuleAction

FMC_API_PATH = "/api"
FMC_TOKEN_RESOURCE = "/fmc_platform/v1/auth/generatetoken"  # noqa: S105 - api path, no secret
FMC_REFRESH_RESOURCE = "/fmc_platform/v1/auth/refreshtoken"
FMC_REVOKE_RESOURCE = "/fmc_platform/v1/auth/revokeaccess"
FMC_CONFIG_DOMAIN_PATH = "/fmc_config/v1/domain/"
FMC_ACCESS_TOKEN_HEADER = "X-auth-access-token"  # noqa: S105 - header name, no secret
FMC_REFRESH_TOKEN_HEADER = "X-auth-refresh-token"  # noqa: S105 - header name, no secret
FMC_DOMAINS_HEADER = "DOMAINS"
FMC_GLOBAL_DOMAIN_NAME = "Global"
FMC_DOMAIN_NAME_SEPARATOR = "/"

# the FMC returns at most 1000 items per page
FMC_PAGE_SIZE = 1000
# upper bound for the pages of a single list call
FMC_MAX_PAGES = 1000
# the FMC allows three refreshes of an access token (valid 30 minutes each)
FMC_MAX_TOKEN_REFRESHES = 3
# a new token is generated when the refreshes of a token are used up, so a long import is not cut off
FMC_MAX_LOGINS = 4
# the FMC allows 120 calls per minute, calls beyond are answered with HTTP 429
FMC_MAX_RATE_LIMIT_RETRIES = 5
FMC_DEFAULT_RETRY_SECONDS = 5
FMC_MAX_RETRY_SECONDS = 60

# object resources
FMC_NETWORK_OBJECT_RESOURCES: tuple[str, ...] = ("object/hosts", "object/networks", "object/ranges")
FMC_FQDN_RESOURCE = "object/fqdns"
FMC_NETWORK_GROUP_RESOURCE = "object/networkgroups"
FMC_PORT_OBJECT_RESOURCES: tuple[str, ...] = (
    "object/protocolportobjects",
    "object/icmpv4objects",
    "object/icmpv6objects",
)
FMC_PORT_GROUP_RESOURCE = "object/portobjectgroups"
FMC_SECURITY_ZONE_RESOURCE = "object/securityzones"
FMC_DEVICE_RESOURCE = "devices/devicerecords"
FMC_ACCESS_POLICY_RESOURCE = "policy/accesspolicies"

FMC_ANY = "any"
# the device type of an FMC domain, which is also the type of a stand-alone FMC
FMC_SUB_MANAGEMENT_TYPE = "Cisco Firepower Domain"
FMC_SUPER_MANAGEMENT_TYPE = "Cisco Firepower Management Center"
FMC_UNIMPORTED_CRITERIA_NOTE = "criteria not imported: "
FMC_APPLICATION_FILTER_UID_PREFIX = "application-filter:"
FMC_APPLICATION_UID_PREFIX = "application:"
FMC_ICMP_UID_PREFIX = "icmp"
FMC_ICMPV6_UID_PREFIX = "icmp6"

FMC_PROTOCOL_NUMBERS: dict[str, int] = {"TCP": 6, "UDP": 17, "ICMP": 1, "IPV6-ICMP": 58, "SCTP": 132}
FMC_ICMPV4_PROTOCOL = 1
FMC_ICMPV6_PROTOCOL = 58
FMC_ICMPV4_TYPES: frozenset[str] = frozenset({"ICMPV4Object", "ICMPv4PortLiteral"})
FMC_ICMPV6_TYPES: frozenset[str] = frozenset({"ICMPV6Object", "ICMPv6PortLiteral"})

# MONITOR rules only log matching traffic and go on with the next rule, they are no access rules
FMC_MONITOR_ACTION = "MONITOR"
FMC_RULE_ACTIONS: dict[str, RuleAction] = {
    "ALLOW": RuleAction.ACCEPT,
    "TRUST": RuleAction.ACCEPT,
    "BLOCK": RuleAction.DROP,
    "BLOCK_INTERACTIVE": RuleAction.DROP,
    "BLOCK_RESET": RuleAction.REJECT,
    "BLOCK_RESET_INTERACTIVE": RuleAction.REJECT,
}
