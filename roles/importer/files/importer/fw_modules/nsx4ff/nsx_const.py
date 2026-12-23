from models.rule import RuleAction

NSX_POLICY_API_PATH = "/policy/api/v1"
NSX_DEFAULT_DOMAIN = "default"
NSX_PAGE_SIZE = 1000
# upper bound for following cursor pages of a single list call
NSX_MAX_PAGES = 1000

NSX_ANY = "ANY"
# both IP families: the only value of a rule's ip_protocol that restricts nothing
NSX_IP_PROTOCOL_BOTH = "IPV4_IPV6"
NSX_UNIMPORTED_CRITERIA_NOTE = "criteria not imported: "
NSX_PATH_SEPARATOR = "/"
NSX_DYNAMIC_MEMBER_SUFFIX = "#dynamic"

# distributed firewall categories in processing order, policies of unknown categories follow them
NSX_CATEGORY_ORDER: tuple[str, ...] = ("Ethernet", "Emergency", "Infrastructure", "Environment", "Application")

# group expressions with static members, all other expressions select members at runtime
NSX_IP_ADDRESS_EXPRESSION = "IPAddressExpression"
NSX_PATH_EXPRESSION = "PathExpression"
NSX_CONJUNCTION_OPERATOR = "ConjunctionOperator"

# service entries
NSX_L4_PORT_SET_ENTRY = "L4PortSetServiceEntry"
NSX_ICMP_TYPE_ENTRY = "ICMPTypeServiceEntry"
NSX_IP_PROTOCOL_ENTRY = "IPProtocolServiceEntry"
NSX_IGMP_TYPE_ENTRY = "IGMPTypeServiceEntry"
NSX_ALG_TYPE_ENTRY = "ALGTypeServiceEntry"
NSX_NESTED_SERVICE_ENTRY = "NestedServiceServiceEntry"

NSX_L4_PROTOCOLS: dict[str, int] = {"TCP": 6, "UDP": 17}
NSX_ICMP_PROTOCOLS: dict[str, int] = {"ICMPv4": 1, "ICMPv6": 58}
NSX_IGMP_PROTOCOL = 2
NSX_ALG_PROTOCOLS: dict[str, int] = {
    "FTP": 6,
    "ORACLE_TNS": 6,
    "SUN_RPC_TCP": 6,
    "MS_RPC_TCP": 6,
    "TFTP": 17,
    "SUN_RPC_UDP": 17,
    "MS_RPC_UDP": 17,
    "NBNS_BROADCAST": 17,
    "NBDG_BROADCAST": 17,
}

# JUMP_TO_APPLICATION ends the evaluation of the environment category and continues with the application category,
# it neither allows nor drops the traffic, like a check of an inner layer
NSX_RULE_ACTIONS: dict[str, RuleAction] = {
    "ALLOW": RuleAction.ACCEPT,
    "DROP": RuleAction.DROP,
    "REJECT": RuleAction.REJECT,
    "JUMP_TO_APPLICATION": RuleAction.INNERLAYER,
}
