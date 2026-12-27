# Generic (non-firewall) config items

Since 10.6.0 Firewall Orchestrator imports and recertifies rule-like config items of devices that are not firewalls,
for example proxy or load balancer rules (#5786). This page explains the data model and how to add a new device type.

## Config item

Every importer module delivers its items as `models.generic_config.GenericConfigItem`. The core fields mean the same
for all device types, so reports and the recertification page show the same columns for all of them:

| Field | Content | Skyhigh rule | F5 virtual server |
|---|---|---|---|
| `uid` (required) | stable unique ID within the management | rule ID | `virtual:<fullPath>` |
| `name` | display name | rule name | name |
| `scope` | where the item lives on the device | rule set > group path | partition / folder |
| `order` | position; without it the position in the delivered list is used | - | - |
| `enabled` | in effect, including everything inherited | rule set, groups and rule enabled | enabled / disabled |
| `match` | readable form of what the item applies to | effective condition | destination address:port, protocol, restrictions |
| `action` | readable form of what the item does | block, redirect, ... | pool, otherwise iRules and policies |
| `description` | free text | description | description |
| `owner` | owner name or external app ID | `owner:` tag in the description | metadata entry `owner`, otherwise `owner:` tag |
| `last_used` | last use (timestamps without time zone are taken as UTC) | - | - |
| `attributes` | vendor-specific normalized values | rule set, rule and group condition | `kind`, `pool`, `members`, `irules`, ... |
| `raw` | original object of the device | rule element of the export | virtual server and all objects it uses |

The item without `order` and `last_used` is stored as `config_line`. The reports show uid, name, owner, scope, enabled,
match and action as columns; the details of an item show the whole config line.

## Data model (schema `generic`)

| Table | Content |
|---|---|
| `generic.device_type_key_config` | Per device type settings, see below. |
| `generic.config_item` | One item per row, versioned like `firewall.rule` (`created` / `removed` import IDs). Only one active version per `(mgm_id, item_uid)`. |
| `generic.recertification` | Recertification decisions, append-only. `config_item_id` is the certified version; the decision applies to the item (`mgm_id`, `item_uid`) across its versions. No due date is stored, see *Recertification state*. |
| `generic.owner_recertification` | Owner-level recertification of all generic items of an owner, written together with the decisions of its items in one transaction. |
| `generic.responsible_type_dev_type` | Generic device types the responsibles of an owner responsible type may recertify, for their own owner (#5788). A responsible type without rows may not recertify generic items. |

Views (`roles/database/files/sql/idempotent/fworch-views-generic.sql`, read-only in Hasura):

| View | Content |
|---|---|
| `generic.latest_recertification` | The latest decision per item (`mgm_id`, `item_uid`). Readers use it instead of the whole decision history. |
| `generic.recert_responsible_dev_type` | Each owner responsible of an active, recertifying responsible type with its owner and the generic device types the type allows. |
| `generic.config_item_recert_responsible` | The owner responsibles that may recertify a config item: responsibles of the item's owner whose type allows the device type of the item's management. |

### Recertification state

The due date of an item is computed when reading, from the latest decision (`GenericRecertCalculator`):

- no decision: the initial recertification period after the item was first seen,
- recertified: the owner's recertification interval (or the general recertification period) after `recert_date`,
  which the database sets,
- decertified: the decertification date. A decertified item that is still active stays due, so it remains in the
  recertification page, report 62 and the daily notification until it is removed from the device or recertified.

Key configuration columns:

- `owner_match` (`name` or `ext_id`): the `owner` of an item is mapped to an owner by owner name or external app ID,
  see *Default owner* for items without a match
- `has_last_used`: the device type delivers `last_used`; only then its items appear in the unused items report
- `reportable_fields`: keys (or dot-separated paths) of `attributes` shown as additional report columns, after the core columns

### Default owner

An item without owner cannot be recertified by anyone. If an item has no `owner`, or one that matches no owner, the
importer assigns the default owner of the device type, if one is set:

- The default owner is the device specific setting `defaultOwner` (owner ID, device type level only), selected in
  Settings > Device specific settings at the device type (`documentation/developer-docs/device-specific-settings.md`).
  It applies to all managements of the device type. There is no default per management and no IP-based owner matching.
- `generic.config_item.owner_by_default` marks these items. Without it, they could not be told apart from items whose
  tag names the same owner. The owner column of the reports and of the recertification page shows the mark, the JSON
  export contains `owner_by_default`.
- The setting takes effect at the next import. A changed owner or mark creates a new version of the item, e.g. when the
  owner named by the tag is created later. The recertification state of the item is kept.
- An owner that does not exist or is inactive is not used; the importer logs a warning and leaves the items unassigned.
- The importer logs a warning with the number of items without tag and of items whose tag matches no owner.
- An owner that is set as default cannot be deleted in the UI while the device type has managements, as the setting
  references it by value. Without managements, deleting the owner also removes the setting.
- The responsible types of the default owner need the device type assigned as well (`generic.responsible_type_dev_type`),
  otherwise its responsibles cannot recertify these items.
- Firewall rules without owner have a default owner of their own, `owner.is_default` (Settings > Further
  settings > Recertification). It is independent of the default owners of the generic device types.

## Import

1. The importer module returns all items of the management (`GenericConfigCommon.get_config_items`).
2. `model_controllers/generic_config_import.py` maps them to `generic.config_item` and compares with the active items:
   - new item: new row
   - changed item (config line, name, owner or `owner_by_default`): new version, the old one gets `removed`
   - vanished item: `removed`
   - order and last-used value only: updated in place
3. The writes go in one mutation (`generic/updateGenericConfigItems.graphql`), or in several of about 20 MB each if the
   changed items are larger; the old and the new version of an item are always in the same one. A failed or interrupted
   import is rolled back by `import/rollbackImport.graphql`. The active items are read in pages of 200. Recertification
   data is never touched by the import.

## Firewall and generic device types

Generic device types are kept apart from firewall device types by their `stm_dev_typ.dev_typ_id`:

| Range | Device types |
| --- | --- |
| 1 to 1000 | firewall (and router) device types, rules in the `rule` tables |
| above 1000 | generic (non-firewall) device types, items in `generic.config_item` |

- Database: check constraints refuse a generic key configuration or responsible type assignment for an id up to 1000.
- Importer: `common.is_generic_device_type` decides by the id (`fwo_const.MAX_FIREWALL_DEV_TYP_ID`). A management
  of a generic device type only uses the modules of `get_generic_importer_module_factories` and the generic import
  step, a firewall management only the modules of `get_importer_module_factories`.
- API queries: management lists of firewall functions return firewall managements only
  (`dev_typ_id: { _lte: 1000 }`): `device/getManagementNames`, `device/getDevicesByManagement`,
  `device/getManagementsForRulebaseReporting`, `device/getManagementsWithRulebases`,
  `import/getManagementsForRuleHitImport` and `flow/getFlowSelectableManagements`. So rule reports, rule
  recertification, compliance, modelling, workflow, the rule hit import and the Flow settings do not offer generic
  managements. Functions for all managements use `device/getAllManagementNames` (monitoring, alerts, removing the
  demo data) and `device/getAllDevicesByManagement` (tenant settings); the management settings use the unfiltered
  management detail queries. New management lists are firewall-only unless they serve both kinds.

## Adding a device type

1. Add the device type to `stm_dev_typ` and its key configuration to `generic.device_type_key_config`
   (`fworch-fill-stm.sql` for fresh installs, a new upgrade script for existing ones). Generic device types use
   the next free `dev_typ_id` above 1000 (Skyhigh Web Gateway is 1001, F5 BIG-IP is 1002); ids up to 1000 are reserved for firewall
   device types. Check constraints on `generic.device_type_key_config` and `generic.responsible_type_dev_type`
   refuse ids up to 1000.
2. Create `roles/importer/files/importer/fw_modules/<name><version>/` with a `fwcommon.py` whose class derives from
   `models.fw_common.GenericConfigCommon` and implements `get_config_items`, mapping each device object to the
   core fields of `GenericConfigItem`.
   Use the management's import credential and `import_state.state.verify_certs` for the device connection.
3. Map the package name to the class in `common.get_generic_importer_module_factories`, not in
   `get_importer_module_factories` (firewall modules only). If the package name does not follow from name and version of
   the device type, add it to `common.SHARED_PACKAGE_DEVICE_TYPES`.
4. Leave out values that change without a configuration change, and secrets. `utils/generic_items.py` reads the
   `owner:` tag of a description, `utils/secret_redaction.py` keeps credentials out of error messages.
5. Add unit tests with sample data under `roles/importer/files/importer/test/`. `test/mock_servers/https_mock.py` is the
   base for a mock of the device API; add it to `demo_device_mocks` (`inventory/group_vars/all.yml`) to run it on demo
   installations.

No UI or report change is needed: reports and the recertification page show the core fields and the reportable
attributes from the key configuration.

## Skyhigh Web Gateway (device type 1001)

The module `skyhighwebgateway12ff` uses the Konfigurator REST API (`https://<host>:<port>/Konfigurator/REST/`):
login with basic auth, list the top-level rule sets, export each rule set and log out. Each rule becomes one item:

- `scope` is the path of rule groups, starting with the top-level rule set.
- `enabled` is only true if the rule set, all rule groups above the rule and the rule itself are enabled.
- `match` is the effective condition: the conditions of all rule groups above the rule and the rule's own
  condition, joined with AND. `attributes` hold the rule set name, the rule's own condition (`rule_condition`) and
  the group part alone (`group_condition`).
- `raw` is the rule element of the rule set export as parsed by xmltodict. Referenced lists appear with their
  name only, not with their entries.
- The owner is taken from a line `owner: <external app id>` in the rule description.

Links to other hosts in the rule set list are ignored, as the session cookie would be sent there.

### Testing without a Skyhigh gateway

There is no public Skyhigh test system. `test/mock_servers/skyhigh_konfigurator_mock.py` in the importer directory
mocks the four Konfigurator calls the module uses (login, rule set list, rule set export, logout) with a cookie
session over HTTPS, following the Skyhigh documentation of the REST interface. It serves the rule set exports in
`test/data/skyhigh_mock/` (see the README there for the owner tags used).

```console
cd /usr/local/fworch/importer
SKYHIGH_MOCK_PASSWORD=<password> importer-venv/bin/python -m test.mock_servers.skyhigh_konfigurator_mock --host 127.0.0.1 --port 4712
```

Without `--cert`/`--key` a self-signed certificate is created and its path is logged. Create a management of type
"Skyhigh Web Gateway" with host and port of the mock and an import credential with user `mockadmin` (or `--user`)
and the password, and either trust the certificate or switch off the certificate check for firewall connections.
The mock only proves that the module matches our reading of the documentation; it does not replace a test against
a real gateway.

## F5 BIG-IP (device type 1002)

The module `f5bigip15ff` reads the local traffic configuration (LTM) of a BIG-IP with TMOS 15 or later through iControl
REST (`https://<host>:<port>/mgmt/`): token login, reading the collections page by page, deleting the token. It changes
nothing on the device. Use an import credential with the role `auditor` for all partitions; a role limited to some
partitions gives only the items of these.

| Kind | `uid` | `match` | `action` |
|---|---|---|---|
| virtual server | `virtual:<fullPath>` | destination, protocol, restrictions to sources and VLANs, e.g. `10.1.2.3%2:443 tcp from 10.0.0.0/8` | `pool <path>`; without pool the forwarding type, or iRules and policies |
| self IP address | `self-ip:<fullPath>` | address and VLAN | port lockdown, e.g. `allow tcp:443` |
| route | `route:<fullPath>` | network | gateway, pool, interface or `blackhole` |
| SNAT | `snat:<fullPath>` | origins and VLANs | translation |
| NAT | `nat:<fullPath>` | originating address | translation |

- A virtual server is one item with everything it uses. A change of a used object, e.g. of a shared iRule, gives a new
  version of each virtual server using it. Objects that no virtual server or route uses are not imported.
- `enabled` is only true if the virtual server and its virtual address are enabled.
- `scope` is the partition with the folder, e.g. `Common` or `Common/shop.app`.
- `attributes` hold `kind` and, for a virtual server, `protocol`, `pool`, `members` (of the pool, marked if disabled or
  forced offline), `irules`, `policies`, `snat` and `metadata`.
- `raw` holds, for a virtual server, `virtual`, `virtual_address`, `pool` (with members, their nodes and monitors),
  `further_pools`, `irules` (`code_lines`, one entry per line), `policies` (published ones, no drafts), `profiles`,
  `persistence`, `snatpool` and `datagroups`. Virtual servers with address or port lists also have
  `traffic_matching_criteria`, `address_lists` and `port_lists`; `match` then names the lists.
- `further_pools` are the pools a policy selects, clone pools, the last hop pool, and the pools named in the code of an
  iRule. The same way, `datagroups` are the internal data groups that a policy compares with or an iRule names. Searching
  the code is a heuristic: names built at run time are not found, and a name in a comment counts as well.
- Profiles, monitors and persistence profiles only list the `settings` that differ from the built-in one they are derived
  from, including those of a custom parent in between. A change of a built-in profile itself (e.g. of `/Common/http`) is
  not visible.
- Values that change without a configuration change are left out: `generation`, links, time stamps, the state found by
  health checks, and pool members created by resolving a host name.

Not imported: AFM, ASM, APM and GTM, `sys` settings, content of external data groups, the default port lockdown list
(`net self-allow`), procedures an iRule calls from another iRule, certificate expiry and the last use. The two units
of a sync-failover pair have the same configuration: import only one of them, otherwise each item has to be
recertified twice.

### Owner

The owner of an item is an external app ID, taken from the first of these places:

1. the metadata entry `owner` of the object (virtual servers and SNATs):
   `tmsh modify ltm virtual web_shop metadata add { owner { value 123 } }`; in an AS3 declaration, the
   services take `"metadata": { "owner": { "value": "123" } }`,
2. a line `owner: 123` in its description; NATs, self IP addresses and routes have no metadata.

Otherwise the item gets the default owner of the device type, see *Default owner*.

### Secrets

Everyone who sees an item in a report sees its whole `raw` value. The importer replaces the values of settings whose
name points to a secret (password, passphrase, secret, pre-shared key, token, ...), all values encrypted by the device
(`$M$...`), metadata entries, data group records and inserted headers with such a name, and credentials in the requests
of health checks by `***`. A changed secret is therefore not visible.

**iRule code and descriptions are stored as they are.** Do not write credentials into them.

### Testing without a BIG-IP

`test/mock_servers/f5_icontrol_mock.py` mocks the iControl REST calls the module uses, following the F5 documentation.
It serves the objects in `test/data/f5_mock/` (see the README there) and changes the volatile values in every answer. Start
it like the Skyhigh mock, with the module `test.mock_servers.f5_icontrol_mock` and the password in `F5_MOCK_PASSWORD`
(default port 4713). The integration test `roles/tests-integration/tasks/test-f5-import.yml` imports from it on demo
installations.

The module has not been tested against a real BIG-IP yet. To check there first: whether one request for the policies
returns their rules with conditions and actions, the destination of IPv6 wildcard virtual servers, the `origins` of a
SNAT, and whether the role `auditor` may read all collections.

## Demo installations

With demo data (`add_demo_data`, set by `testkeys=yes`) the installer sets up both device types without further steps:

- every importer host runs the mocks as services `fworch-skyhigh-mock` (`127.0.0.1:4712`) and `fworch-f5-mock`
  (`127.0.0.1:4713`), see `demo_device_mocks` in `inventory/group_vars/all.yml`, with a server certificate of the internal CA
  (profile `demo-mock-server`), so the default certificate check of firewall connections passes,
- the managements `skyhigh_demo` and `f5_demo` (credentials `credential_skyhigh_demo` and `credential_f5_demo`) import
  from them,
- the sample objects carry the owner tags of the demo owners (`ownerF_demo` = `123`, `ownerD_demo` = `234`); `ownerF_demo`
  is the default owner of the F5 device type, so it gets the F5 items without a matching tag,
- main responsibles may recertify both device types, and both demo tenants see the managements, so `user1_demo`
  recertifies the items of `ownerF_demo` and `user2_demo` those of `ownerD_demo`.

Installations without demo data remove mock services left from an earlier demo installation.

## Switching the feature on and off

Generic recertification is the module `GenericRecertification` (7) in `availableModules` (Settings > Further
settings > Available Modules). Without it:

- the generic items section on the recertification page is not shown,
- the generic report types (61-63) cannot be selected, whatever `availableReportTypes` or a per-role override says,
- the daily recertification check adds no generic items to its notifications,
- Settings > Responsibles neither shows nor changes the generic device types of the responsible types,
- Settings > Device specific settings does not show the default owner of the device types, but a stored one stays in
  effect.

Fresh installations offer the module. The upgrade to 10.6.0 leaves an existing module list unchanged, so the module
stays off until an admin enables it; a missing or empty list (meaning "all modules") is pinned to the modules 1-6.
Import and storage of the items, and their GraphQL permissions, do not depend on the module: it only hides the feature.

## Access

- Config items are written by the `importer` role only.
- `recertifier` may only add decisions for items and owners in `x-hasura-recertifiable-owners`, with `user_dn` equal
  to its own DN (`x-hasura-uuid`), and only if one of the owner responsibles in `x-hasura-generic-recert-responsibles`
  belongs to the item's owner and its responsible type allows the item's device type
  (`config_item.recert_responsibles`). The decision must name the item's owner, and an owner recertification it belongs
  to must be of the same owner. `recert_date` is set by the database; there is no writable due date.
- An owner recertification needs a responsible of this owner in `x-hasura-generic-recert-responsibles`; its item
  decisions are inserted with it (nested insert), so a rejected decision rejects the whole owner recertification.
- `x-hasura-generic-recert-responsibles` is derived at login and token refresh: the IDs of the owner responsibles of
  the user or one of the user's groups whose active, recertifying responsible type is assigned generic device types
  (settings, owner responsible types). The device types apply per owner: a user may recertify proxies for owner A
  and load balancers for owner B, and a type without device types allows no generic items for its owner even if
  the user may recertify that owner through another type.
- `reporter` sees items of its visible managements, `recertifier` and `modeller` additionally only items of their owners.
- The daily recertification check (rule-by-rule mode) adds due generic items to the rule recertification notification.

No middleware REST endpoint exists for generic items or their recertification state (decision of #5792): the
UI, the reports and the daily check read them through GraphQL with the permissions above, and no external system
needs them yet. A future endpoint has to follow the REST rules (`fwo-rest-api`: rate limit, `limit` / `offset` /
`X-Has-More`, bounded inputs) and must not widen what a caller may see.

The permissions are checked against a running installation by the integration test
`roles/tests-integration/tasks/test-generic-recert.yml` (decisions per owner, device type and DN, the default owner, owner
recertifications in one transaction, read filters per role, the latest decision per item, and the responsibles
claim at login and token refresh).
