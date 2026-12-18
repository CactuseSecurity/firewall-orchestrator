from models.rule import RuleAction

# XML API (key generation and version query) and REST API (objects and policies)
PALO_XML_API_PATH = "/api/"
PALO_REST_API_PATH = "/restapi"
PALO_API_KEY_HEADER = "X-PAN-KEY"
PALO_XML_STATUS_SUCCESS = "success"
PALO_REST_STATUS_SUCCESS = "success"
# oldest supported PAN-OS release: its REST API paths carry the version with a "v" (/restapi/v9.1/...), which 9.0, the
# first release with a REST API, does not (/restapi/9.0/...)
PALO_MIN_REST_API_VERSION = (9, 1)
# upper bound for the size of an XML answer of the key generation or version query
PALO_MAX_XML_RESPONSE_BYTES = 1024 * 1024

# REST resources
PALO_ADDRESSES = "Objects/Addresses"
PALO_ADDRESS_GROUPS = "Objects/AddressGroups"
PALO_SERVICES = "Objects/Services"
PALO_SERVICE_GROUPS = "Objects/ServiceGroups"
PALO_ZONES = "Network/Zones"
PALO_SECURITY_RULES = "Policies/SecurityRules"
PALO_SECURITY_PRE_RULES = "Policies/SecurityPreRules"
PALO_SECURITY_POST_RULES = "Policies/SecurityPostRules"

# locations of objects and policies
PALO_LOCATION_SHARED = "shared"
PALO_LOCATION_VSYS = "vsys"
PALO_LOCATION_DEVICE_GROUP = "device-group"
PALO_DEFAULT_VSYS = "vsys1"
# the device type of a device group of a Panorama, which is also the type of a stand-alone firewall management
PALO_SUB_MANAGEMENT_TYPE = "Palo Alto Management"
PALO_SUPER_MANAGEMENT_TYPE = "Palo Alto Panorama"
PALO_SHARED_SCOPE_NAME = "shared"

# keys of the rulebases of a scope
PALO_RULEBASE_PRE = "pre"
PALO_RULEBASE_POST = "post"
PALO_RULEBASE_LOCAL = "security"

# reserved and predefined names
PALO_ANY = "any"
PALO_APPLICATION_DEFAULT = "application-default"
PALO_APPLICATION_DEFAULT_NOTE = "service application-default (only the default ports of the applications)"
PALO_UNIMPORTED_CRITERIA_NOTE = "criteria not imported: "
PALO_YES = "yes"
PALO_NO = "no"
PALO_APPLICATION_UID_PREFIX = "application:"
PALO_PORT_LIST_SEPARATOR = ","
PALO_SCOPE_UID_SEPARATOR = "/"
# separates the parts of generated uids, e.g. "<service uid>:tcp:80"; PAN-OS object names cannot contain it
PALO_GENERATED_UID_SEPARATOR = ":"

PALO_IP_PROTOCOL_NUMBERS: dict[str, int] = {"tcp": 6, "udp": 17, "sctp": 132}
# predefined services of PAN-OS: name -> (protocol, ports)
PALO_PREDEFINED_SERVICES: dict[str, tuple[str, str]] = {
    "service-http": ("tcp", "80,8080"),
    "service-https": ("tcp", "443"),
}

PALO_RULE_ACTIONS: dict[str, RuleAction] = {
    "allow": RuleAction.ACCEPT,
    "deny": RuleAction.DROP,
    "drop": RuleAction.DROP,
    "reset-client": RuleAction.REJECT,
    "reset-server": RuleAction.REJECT,
    "reset-both": RuleAction.REJECT,
}
