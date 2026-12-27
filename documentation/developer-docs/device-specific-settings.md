# Hierarchical device specific settings

Device specific settings were called provisioning settings before 9.7.4. They are not
limited to provisioning: importer-related values such as `importerHostName` live here as well.

Device specific setting values are stored as typed JSON in `device_specific_config_value`.
The hierarchy is Global > Device type > Manager > Gateway. An absent override
inherits the nearest ancestor value, or the compiled default. Override scope
restrictions apply to editing; inherited values remain available at descendant
levels through `DeviceSpecificSettingsManager.LoadEffectiveValueAsync`.

The settings page exposes the configuration contract for Guardicore integration.
The firewall write library writes groups to Guardicore as dynamic IP labels (operations
`LabelWrite` and `LabelDelete`); `labelCreation` decides where the network objects and
groups of Guardicore managements are implemented. Rules of modelled connections are written
to the Allow section, one rule per protocol (operations `RuleCreate`, `RuleDelete` and
`Publish`), found again by the connection marker in the rule comment. Path analysis remains
configured under General settings; access tasks of Guardicore managements skip it and get one
implementation task on the gateway of their management.

"Config levels" are the levels at which the API accepts an override. The settings
page offers a setting only down to its "UI levels"; an override stored deeper
remains effective and is shown as a dormant override that can be cleared there.

| Key | Type | Default | Config levels | UI levels |
| --- | --- | --- | --- | --- |
| installOn | enum | ANY | All | All |
| positioningAlgorithm | enum | DefaultEndOfRulebase | All | All |
| checkPointLayerGuardSectionNameTemplate | string | `[@@SOURCE_ZONE@@] -> [@@DESTINATION_ZONE@@]` | All | All |
| rulesetNameFormat | string | `{id}` | Global, device type, manager | Global to manager |
| commonServiceRulesetNameFormat | string | `ComSvc {id}` | Global, device type, manager | Global to manager |
| checkPointLayerGuardZoneNameReplacements | JSON object of strings | `{}` | All | All |
| ruleLoggingOverride | enum | log | All | All |
| serviceObjectCreation | enum | Supermanager | All | Global to manager |
| addressObjectCreation | enum | Supermanager | All | Global to manager |
| timeObjectCreation | enum | Supermanager | All | Global to manager |
| labelCreation | enum | supermanager | All | Global to manager |
| ruleType | enum | access | All | Global to manager |
| commonServiceSeparation | boolean | false | All | Global to manager |
| ruleZoneFromOverride | string | ANY | All | Global to manager (Fortinet only) |
| ruleZoneToOverride | string | ANY | All | Global to manager (Fortinet only) |
| implementationMode | enum | Automatic | All | All |
| implementationModeForRules | enum | Automatic | All | All |
| implementationModeForNewRules | enum | undefined (as for rules) | All | All |
| rerouteToExternalTicketSystem | enum (tufinSecureChange) | undefined | All | Global to manager |
| scUrl | string | empty | Global, device type, manager | Global to manager |
| scCredential | integer (credential ID) | undefined | Global, device type, manager | Global to manager |
| scLookupRequesterId | boolean | false | Global, device type, manager | Global to manager |
| requestResponseTimeout | integer (seconds) | 300 | Global, device type, manager | Global to manager |
| requestMaxAttempts | integer | 3 | Global, device type, manager | Global to manager |
| requestCyclesBetweenAttempts | integer | 5 | Global, device type, manager | Global to manager |
| securityProfiles | string array | [] | Device type, manager, gateway | Device type, manager |
| ownerIdCustomFieldName | string | OwnerId | Global, device type, manager | Global to manager |
| changeIdCustomFieldName | string | ChangeId | Global, device type, manager | Global to manager |
| importerHostName | string | empty (every importer is responsible) | Global, device type, manager | Global to manager |
| sshLegacyKeyExchange | bool | false | Global, device type, manager | Global to manager |
| autoPlanImplementation | boolean | true | All | All |
| autoPlanImplementationForRules | boolean | false | All | All |
| autoCompletePlanning | boolean | false | All | All |
| modellingCreateAppZones | boolean | true | Global, device type, manager | Global to manager |
| modellingImplementNetworkAreaObjects | boolean | false | Global, device type, manager | Global to manager |
| modellingDynIpLabelsVisibleAsGroups | boolean | true | Global, device type, manager | Global to manager |
| modellingConnectionIdField | enum | Name | Global, device type, manager | Global to manager |
| modellingConnectionIdTemplate | string | FWOC{ID} | Global, device type, manager | Global to manager |
| templates | string | {} | Device type | Device type |
| defaultOwner | integer (owner ID) | undefined | Device type | Device type (generic device types only) |
| provisioningExcludedObjectTypes | string array | [] | Global, device type, manager | Global to manager |
| resolveServiceGroups | boolean | true | Global, device type, manager | Global to manager, not for Guardicore |

Booleans are stored as JSON `true`/`false`. `installOn` offers `ANY` and `gatewaysInPath`.
`ruleType` additionally offers `accessAndNat`, `accessAndIPS`, `accessNatIPS`, and
`AppSecurity`. Logging offers `log`, `log_track`, and `none`. Time objects and labels
can additionally be `ignore`; service and address objects cannot. Labels use
lowercase manager names.

Implementation modes are `Automatic`, `Manual`, and
`reroute_to_external_ticket_system`; the rule override uses `Automatic`, `Manual`,
and `rerouteToExternalTicketSystem`. `rerouteToExternalTicketSystem` stores the
positive ID of a configured external ticket system (JSON integer); undefined is not
stored, so the level inherits instead.

`implementationModeForNewRules` applies to access tasks (new rules) only and accepts `Automatic` and `Manual`.
Undefined is not stored, so the level inherits; if no level sets it, the effective `implementationModeForRules`
applies, so existing installations behave as before. rule_modify and rule_delete always follow
`implementationModeForRules`. While `implementationModeForRules` is `rerouteToExternalTicketSystem`, the external
ticket system takes over the new rules as well, as it takes over whole managements. The value decides both whether
"Create implementation tasks" creates an implementation task on a gateway for an access task and whether the
provisioning writes it; e.g. Check Point with rules `Automatic` and new rules `Manual` writes rule changes and
deletions, while new rules are left to a person.

Positioning offers `DefaultEndOfRulebase`, `cpInlineLayerPerZonePair`, `endOfZone`,
`endOfAppSection`, `endOfAppSectionDistinguishCommonServices`, and
`allowCategoryEndOfAppSectionDistinguishCommonServices`.

For the Check Point LayerGuard algorithm, `checkPointLayerGuardSectionNameTemplate`
defines the firewall section name. It accepts only the exact placeholders
`@@SOURCE_ZONE@@` and `@@DESTINATION_ZONE@@`; either may be omitted or repeated any
number of times. Unknown placeholders and unmatched `@@` delimiters invalidate the
configuration. Only the referenced sides are resolved: each must have complete
coverage and exactly one persisted zone. A fixed template therefore needs no zone
matrix lookup. The rendered name is trimmed and uppercased once, while interior
whitespace remains significant. The value inherits through Global > device type >
manager > gateway like the other settings.

`checkPointLayerGuardZoneNameReplacements` optionally abbreviates substrings in the
resolved source and destination zone names before the section template is rendered.
Matching is literal and case-insensitive. The original zone name is scanned once from
left to right; when several keys match at one position, the longest wins. Replacement
text is appended without being scanned again, so replacements cannot cascade. Blank
keys or values and keys that differ only by case are rejected. The default is an empty
object and the value uses the same Global > device type > manager > gateway inheritance.

On firewalls that group rules by ruleset (Guardicore), `rulesetNameFormat` names the
ruleset the rules of a modelled connection are written to, with the placeholders
`{name}` and `{id}` of the app of the connection (e.g. `{name} ({id})` for
`Exchange (COM-1611)`; default `{id}`, the external app id). With the positioning
algorithm `gcEndOfAppRulesetCommonSvc` the rules of common services go to a ruleset
of their own named by `commonServiceRulesetNameFormat` (default `ComSvc {id}`); the
Guardicore importer reads this format (importer role) to show these rulesets first
within a section. Both formats follow the rules of `LabelValueFormat` (`{id}` exactly
once and delimited, `{name}` at most once, at most 100 characters); the settings page
and the import reject other formats, and an empty or invalid stored format falls back
to the default. The firewall writer and the variance analysis read them with the
effective settings of every task and analysis, so a change applies without a
middleware restart, and rules in another ruleset are moved with the next request of
their connection. The roles that run the variance analysis may read both formats and
`positioningAlgorithm`.

`provisioningExcludedObjectTypes` lists the group types of `ModellingTypes.ModObjectType`
that the variance analysis does not request and the firewall write library does not write
for a management. Only `AppRole`, `AppZone`, `NetworkArea`, and `ServiceGroup`
(`GlobalDeviceSpecificSettings.ExcludableObjectTypes`) are accepted; app servers,
networks, and services are members of these groups and cannot be excluded, and stored
entries of other types are ignored. When writing, a group or label has the type of its
label key (name "key: value"), else the type its request task names in the additional
info `GrpType` (set by the variance analysis and the modelling notifications); the type is
never guessed from a naming convention prefix. The task of an excluded group is left out
with all its steps, including the member objects created for it. A group without such a
type (e.g. a service group from the createTicket API) is never left out. The roles that run the variance analysis (modeller,
recertifier, reporter, reporter-viewall) may read only this key, the modelling keys
`modellingCreateAppZones` and `modellingImplementNetworkAreaObjects`, `resolveServiceGroups`, and `fwWriteDeleteObjects`,
which decides whether obsolete labels are requested for deletion.

`resolveServiceGroups` decides whether the variance analysis requests the services of a service
group directly in the access request of a connection instead of the group (until 10.0.0 the
global modelling setting `modRolloutResolveServiceGroups`). Managements that write groups as
labels (Guardicore) know no service groups: they always get the services, so the setting is
not offered at or below their device type, and a stored value has no effect there. Service
group tasks that reach such a management in another way (e.g. createTicket API) are left out
with a note. As all ports of a Guardicore rule apply to all its protocols, a connection with
services of different protocols becomes one rule per protocol; the variance analysis compares
the connection with all rules of such a management that carry its ID together.
`modellingConnectionIdField` offers `Name`, `Comment`, and `CustomField`: the field of
a provisioned object that carries the ID of the modelling connection, formatted by
`modellingConnectionIdTemplate`.

`importerHostName` is the host name of the server whose importer imports the
managements of a level; it replaces the former column `management.importer_hostname`.
The importer resolves it for each management along Global > device type > management
(query `deviceSpecificSettings/getImporterSettings.graphql`; the Hasura role `importer`
may read only the keys of this query: `commonServiceRulesetNameFormat`, `defaultOwner`, `importerHostName`,
`managementTimeZone` and `sshLegacyKeyExchange`). An importer imports a management if the effective value is
empty or equals its own host name. The compiled default is empty, so with a single
importer nothing has to be configured; with several distributed importers set the host
on the levels that each importer is responsible for.

`sshLegacyKeyExchange` makes the Cisco ASA importer offer the SHA-1 key exchange
`diffie-hellman-group14-sha1` in addition to the OpenSSH defaults. It is off by default since
9.8.6; before, every ASA connection offered it. A device that offers nothing else fails with an
error naming this setting.

`defaultOwner` is the owner of the generic config items of a device type that name no owner, or one that does not exist
(`documentation/developer-docs/importer/generic-config-items.md`, *Default owner*). The settings page offers it only for
generic device types (IDs above 1000) and only while the module `GenericRecertification` is available. It selects active
owners; a stored owner that was deactivated later stays visible, but the importer does not use it. There is no foreign key:
the pages that delete owners refuse to delete the default owner of a device type that has managements. The settings page
does not show device types without managements, so their setting is removed together with the owner
(`OwnerDeletionGuard.PrepareDeletion`). Owner IDs differ between installations, so export
packages and snapshots hold the external app ID of the owner, or its name if it has none; an import refuses a value that
fits no owner or more than one.

## Automatic completion of the planning

`autoCompletePlanning` lets the action "Create implementation tasks" finish the planning by itself: after creating the
implementation tasks, it promotes an approved request task that is still in an active planning phase to the end state
of that phase (e.g. 149 "Planned"), if the request task has implementation tasks and the target of each of them (the
gateway of a rule task, the management of an object or group task) resolves `autoCompletePlanning` to `true`. The
promotion is commented on the request task. Implementation tasks without target, task types without targets and request
tasks without active planning phase are not promoted, so the planning stays a manual step there. With "Create external
requests" attached after "Create implementation tasks" at the state that ends the approval, the request task is then
written in the same run; for request tasks planned by a person, attach "Create external requests" to the end state of
the planning as well. Example: `true` for the Guardicore device type and `false` (default) elsewhere plans and writes
access tasks on Guardicore fully automatically, while a planner confirms those on Check Point.

## Upgrade to 9.7.4

The upgrade renames the tables `provisioning_config_node`, `provisioning_config_value` and
`provisioning_config_backup` (with their constraints, indexes and sequence) to
`device_specific_config_*`. It saves the original setting rows once in `public.device_specific_config_backup`
under version `9.7.4` before making any changes. It renames
`logging`, `zoneFrom`, and `zoneTo` and converts the old enum member names to the
wire values above. If old and canonical keys both exist, the canonical key wins.
`FwoAuto` becomes `Automatic` and `TufinSc` the external-ticket mode; `None` becomes
`Manual` with planning set to `false` unless an explicit planning override already
exists. The other old modes always planned the implementation: a level that overrides
`FwoAuto`, `Manual` or `TufinSc` and would inherit the disabled planning of a `None`
level above it gets `planImplementation` set to `true`. Only a level that still has the old
`None` mode counts, so a repeated upgrade leaves planning that was disabled after the upgrade
unchanged. If exactly one Tufin SecureChange
system is configured in the external ticket systems, former `TufinSc` levels reroute to
it via `rerouteToExternalTicketSystem`; otherwise select the ticket system on those
levels after upgrading. `ruleCategory` becomes `commonServiceSeparation` (`common_service`
is `true`, `app` is `false`).

### Automatic creation of implementation tasks (since 9.8.3)

`autoPlanImplementation` and `autoPlanImplementationForRules` (formerly `planImplementation` and
`planImplementationOverrideForRules`, renamed by the 9.8.3 upgrade with their values) decide which implementation
tasks the state action "Create implementation tasks" creates; nothing else creates them automatically, and the
planning phase plays no role for it. Rule tasks (access, rule_modify, rule_delete) need both settings, every other
task type `autoPlanImplementation`. The action resolves the values of the gateway (access and rule changes) or the
target management (object tasks) along the hierarchy above; without gateway the global values apply.

The 9.8.3 upgrade translates the former workflow option `reqAutoCreateImplTasks` into `reqDeviceInput` and the path
analysis algorithm only (`reqDeviceInput` becomes `never` where the planning phase of access tasks is active, as the
request form hid the device field there); it does not derive the auto plan settings from the planning phases. Stored values are kept
under the new names, otherwise the defaults apply (`autoPlanImplementation` Yes, `autoPlanImplementationForRules`
No), and an administrator sets them. Levels that the 9.7.4 upgrade set to `planImplementation = false` (former mode
`None`) are planned manually afterwards. If the action cannot read the settings, these defaults apply.

The former option `afterPathAnalysis` ran `RoutingBasedPathAnalyzer` regardless of `pathAnalysisAlgorithm`. It becomes
`reqDeviceInput = never` and keeps the configured algorithm, which is `None` (1) unless changed, so no gateway is
found. Select `Network Zone Tree`, or attach a `PathAnalysis` action with `WriteToDeviceList` before "Create
implementation tasks": devices in the request take precedence over the algorithm. `forEachDevice` and
`onlyForOneDevice` overwrite `pathAnalysisAlgorithm` with 3 or 4; a configured `Network Zone Tree` then no longer serves
as default of `resolvePathDevices`. Installation and upgrade provide
the action unless one of this type already exists, but do not attach it; an administrator attaches it to a state,
e.g. "approved".

The upgrade moves `management.importer_hostname` into `importerHostName` and then drops
the column. The most common non-empty host name becomes the global value (unless a global
value already exists), and each management whose host name differs from the value it
would inherit gets its own override, creating its device type and management nodes if
needed. Managements without a host name inherit the global value; previously no importer
imported them unless forced, so disable their import if that is still wanted. The old
column values are saved once in `public.device_specific_config_backup` under version
`9.7.4 management.importer_hostname`.

Templates outside the device type level and custom install-on targets other than the
two permitted choices are removed from active device specific settings data. Before upgrading,
review global, manager and gateway templates; after upgrading, reconfigure them at
device type level where appropriate. The backup retains their node IDs, types, object
keys and values so no original setting data is lost. Re-running the migration
preserves the original backup and the converted values. The archive is intentionally
absent from Hasura metadata, so anonymous and ordinary GraphQL roles cannot read it.
Administrators can inspect it through PostgreSQL:

```sql
SELECT config_values FROM public.device_specific_config_backup WHERE version = '9.7.4';
```

The migration regression probe `roles/tests-integration/files/database/test-upgrade-9.7.4.sql`
uses temporary tables and rolls back its transaction. The database integration tests
(`roles/tests-integration/tasks/test-database.yml`) run it with the upgrade file inserted at
its two `-- @run-upgrade-9.7.4` markers.

## Upgrade to 9.9.4: implementation modes

The backup entries keep the label `9.8.7 …` of the first version of this upgrade, so a system that already ran it is
not migrated a second time.

`implementationMode` applies to objects, `implementationModeForRules` (formerly `implementationModeOverrideForRules`,
renamed by the upgrade with its values) to rules; neither falls back to the other. Every level that only had the
object mode gets it as rule mode as well, as 9.7.4 migrated the object mode only.

The routing of the former setting "Firewall config changes - General" (`fwConfigChangeMgmSettings`) moves into these
settings, per management and change category (objects, rules):

| Former target | Becomes |
| --- | --- |
| Tufin SecureChange system | external ticket system mode, `rerouteToExternalTicketSystem` = that system (the system of the rules wins if both categories use different systems) |
| Check Point system | Automatic (written by the firewall write library) |
| Internal Work, Disabled, disabled management, other or unknown ticket system | Manual |
| no target (category of a listed management) | Manual, as FWO did not implement it before |
| management missing in the setting | unchanged, inherited |

As the former setting decided the routing, it wins over a differing device specific setting. A value is only stored on
the management if the value in effect there (own, device type or global) differs. The former setting and the previous
values are backed up, then the setting is removed; the backup also marks the migration as done, so a repeated upgrade
keeps later changes:

```sql
SELECT config_values FROM public.device_specific_config_backup WHERE version = '9.8.7 implementation modes';
```

The regression probe `roles/tests-integration/files/database/test-upgrade-9.9.4-impl-mode.sql` runs like the 9.7.4
probe, with the upgrade file inserted at its two `-- @run-upgrade-9.9.4` markers.

## Upgrade to 9.9.4: request settings

`requestResponseTimeout`, `requestMaxAttempts` and `requestCyclesBetweenAttempts` set the response timeout and retries of
the external requests of a management, for Tufin SecureChange and firewall writes alike; before, they were part of each
ticket system. The upgrade gives each management the values of the ticket system it uses: the external ticket system
selected for it, otherwise the Check Point system the former setting "Firewall config changes - General" routed it to.
The values of the system most managements use become global where they differ from the defaults; a management using
another system gets its differing values. The values of the ticket systems are backed up, which also marks the migration
as done:

```sql
SELECT config_values FROM public.device_specific_config_backup WHERE version = '9.8.7 request settings';
```

The regression probe `roles/tests-integration/files/database/test-upgrade-9.9.4-request-settings.sql` runs like the
other 9.9.4 probe.

## Upgrade to 9.9.4: Tufin SecureChange connection

`rerouteToExternalTicketSystem` names the kind of external ticket system (`tufinSecureChange`) instead of an entry of
the ticket system list, and the connection to Tufin SecureChange is set by `scUrl`, `scCredential` and
`scLookupRequesterId`, next to the SecureChange ticket templates. A request to SecureChange is built from the settings of
the management of its request task; when sending or polling, the credential currently configured for that management is
used as long as the URL is unchanged, so a changed password applies to open requests as well. Credentials referenced by
`scCredential` cannot be deleted.

The upgrade converts a selected Tufin SecureChange system into `tufinSecureChange`. A level selecting another or an
unknown system loses the selection, and its implementation modes in effect for external ticket systems become `Manual`.
The connection of the system most managements use becomes global, a management using another one gets its differing
values. A system without credential (legacy authorization) inherits the credential of the global system only on the same
server; on another server it is not taken over, like an unknown system, so that no credential is sent to that server, and
the implementation modes of its levels in effect for external ticket systems become `Manual`. The previous selections are
backed up, which also marks the migration as done:

```sql
SELECT config_values FROM public.device_specific_config_backup WHERE version = '9.8.7 securechange connection';
```

The regression probe `roles/tests-integration/files/database/test-upgrade-9.9.4-sc-connection.sql` runs like the
other 9.9.4 probes.

The ticket system list (`extTicketSystems`) and its settings page are removed by the same upgrade; the list is backed
up as `'9.8.7 extTicketSystems'` without authorization values. Open external requests of the former Check Point ticket path
are discarded by the external request sender with the reason, as they would fail in every cycle and block their ticket. Request job timing and the certificate check of the
ticket systems are set under Workflow - Customizing.

### Adding an external ticket system

Only Tufin SecureChange is supported. Another system needs a value in `ExternalTicketSystemKind`, its own device
specific settings group (connection, templates), an `ExternalTicket` implementation and a branch in
`ExternalTicketFactory`. Type IDs for AlgoSec (3) and ServiceNow (4) were reserved in `BuiltInExternalTicketSystemTypes`
(`FWO.Data/ExternalTicketSystem.cs`) until 9.9.4 but never implemented (`git log -S AlgoSecId`).
