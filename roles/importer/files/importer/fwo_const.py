from __future__ import annotations

import os
from typing import Any

BASE_DIR = "/usr/local/fworch"
IMPORTER_BASE_DIR = BASE_DIR + "/importer"

FW_MODULE_NAME = "fwcommon"  # the module start-point for product specific code
FULL_CONFIG_SIZE_LIMIT = 5000000  # native configs greater than 5 MB will not be stored in DB
LIST_DELIMITER = "|"
USER_DELIMITER = "@"
ANY_IP_IPV4 = "0.0.0.0/0"
ANY_IP_START = "0.0.0.0/32"
ANY_IP_END = "255.255.255.255/32"
ANY_IP_PROTOCOL_ID = -1
DUMMY_IP = "0.0.0.0/32"
DEFAULT_COLOR = "black"
NAT_POSTFIX = "_NatNwObj"
FWO_API_HTTP_IMPORT_TIMEOUT = 14400  # 4 hours
FWO_HTTP_CONNECT_TIMEOUT = 60  # max seconds to establish a connection before giving up on a stalled endpoint
# (connect, read) timeout tuple guarding outbound HTTP calls so a stalled endpoint cannot hang an importer worker
FWO_HTTP_TIMEOUT = (FWO_HTTP_CONNECT_TIMEOUT, FWO_API_HTTP_IMPORT_TIMEOUT)
# limits for reading a config file from a URL or the local file system (direct import), so a large,
# compressed or slow response cannot exhaust the importer's memory or block it for hours
CONFIG_FILE_MAX_BYTES = 256 * 1024 * 1024  # decompressed; the database cannot store a much larger config anyway
CONFIG_FILE_READ_TIMEOUT = 300  # max seconds to wait for the next chunk of a config file download
CONFIG_FILE_TOTAL_TIMEOUT = 1800  # max seconds for a complete config file download
CONFIG_FILE_CHUNK_SIZE = 1024 * 1024
IMPORTER_USER_NAME = "importer"  # TODO: move to config file?
FWO_CONFIG_FILENAME = BASE_DIR + "/etc/fworch.json"
MAIN_KEY_FILE = BASE_DIR + "/etc/secrets/main_key"
IMPORTER_PWD_FILE = BASE_DIR + "/etc/secrets/importer_pwd"
# SSH host keys of firewalls imported over SSH (Cisco ASA); maintained by the operator, created empty by the installer
SSH_KNOWN_HOSTS_FILE = BASE_DIR + "/etc/ssh_known_hosts"
# alert code for an SSH host key that is unknown or has changed, see AlertCode.SshHostKeyRejected in FWO.Data
ALERT_CODE_SSH_HOST_KEY_REJECTED = 19
IMPORT_TMP_PATH = BASE_DIR + "/tmp/import"  # noqa: S108
DEFAULT_SECTION_HEADER_TEXT = "section without name"
_graphql_query_path = os.getenv("FWO_GRAPHQL_QUERY_PATH", BASE_DIR + "/fwo-api-calls/")
if not _graphql_query_path.endswith("/"):
    _graphql_query_path += "/"
GRAPHQL_QUERY_PATH = _graphql_query_path

# possible ConfigFormat values: normalized|checkpoint|fortimanager|fortioOS|azure|ciscoFirePower
# info legacy : barracuda|junos|netscreen

# how many objects (network, services, rules, ...) should be sent to the FWO API in one go?
# should be between 500 and 2.000 in production (results in a max obj number of max. 5 x this value - nwobj/svc/rules/...)
# the database has a limit of 255 MB per jsonb
# https://stackoverflow.com/questions/12632871/size-limit-of-json-data-type-in-postgresql
# >25.000 rules exceed this limit
API_CALL_CHUNK_SIZE = 1000
RULE_NUM_NUMERIC_STEPS = 1024.0
# import_errors is shown in a table cell in the monitoring ui, so a full traceback is truncated
MAX_IMPORT_ERROR_LENGTH = 2000
# a failed import is rolled back once more after a short pause, e.g. to bridge a brief API outage
ROLLBACK_ATTEMPTS = 2
ROLLBACK_RETRY_DELAY_SECONDS = 5
# appended to the error of a failed import whose data could not be rolled back
ROLLBACK_FAILED_NOTE = (
    " - the rollback of the imported data failed as well: the import stays locked"
    " until it is rolled back on the import status page"
)

# importer setting: skip rules with features the normalized model cannot represent (default) instead of failing
IMPORT_SKIP_UNSUPPORTED_RULES_KEY = "importSkipUnsupportedRules"

# import_control.import_type_id (table stm_import): configuration import and rule hit import
IMPORT_TYPE_RULE = 1
IMPORT_TYPE_RULE_HIT = 5
# unique index allowing a single running import (stop_time null) per management: violating it means "locked"
IMPORT_LOCK_INDEX_NAME = "uidx_import_control_only_one_null_stop_time_per_mgm_when_null"
# alert code of an import error (AlertCode.ImportErrorUnspecific)
ALERT_CODE_IMPORT_ERROR_UNSPECIFIC = 14

EMPTY_NORMALIZED_FW_CONFIG_JSON_DICT: dict[str, list[Any]] = {  # TYPING: DO NOT USE THIS!!!!
    "network_objects": [],
    "service_objects": [],
    "user_objects": [],
    "zone_objects": [],
    "rules": [],
    "gateways": [],
}
