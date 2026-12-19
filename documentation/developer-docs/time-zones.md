# Time zones and calendar dates

## Choose the type before writing a value

| Meaning | Database and GraphQL | Application boundary |
| --- | --- | --- |
| Event or validity boundary | `timestamptz` | Send a UTC instant with `Z` or an explicit offset. Let PostgreSQL set both import clocks. |
| Deadline, decommission date or next recertification | `date` | Use `DateOnly` and the installation calendar. Serialize as `YYYY-MM-DD`. |
| Recurring schedule | `timestamp` or a clock in configuration | Combine the reading with `installationTimeZone` on each occurrence. |

Use `TimeProvider.GetUtcNow()` or `DateTime.UtcNow` in C# and `datetime.now(timezone.utc)` in Python. Use `FwoTime` to normalize instants. The GraphQL client reads timestamps as UTC. Avoid converting dates through midnight UTC. A local midnight can belong to a different calendar day in another zone.

The installation setting is an IANA identifier such as `Europe/Berlin`. Personal settings select a display zone and numeric format independently of the language. Empty user zones follow the installation. Use `FormatTime` for instants, `FormatDate` for dates and `FormatWallClock` for schedule definitions. Use an explicit ISO 8601 offset for CSV and JSON. For a day in a report, convert both local midnights separately. The interval can span 23 or 25 hours. Report templates with a legacy unlabelled fixed reading use the installation clock.

For missing local times in the spring gap, `FwoTime.ToInstant` advances to the first valid minute. During the autumn overlap it picks the earlier occurrence. Polling intervals measure elapsed time. Calendar jobs use the installation clock. Vendor times with an explicit offset keep their instant. For unlabelled FortiManager and Check Point values, the importer uses the effective device-specific `managementTimeZone`, falling back to the installation zone. The settings page and the settings import only accept an IANA name or an empty value for it (`DeviceSpecificSettingValueRules`).

Texts read by several people, such as notification mails, interface decommission notes and generated report names, use the calendar day or the clock of the installation zone. Notification mails and decommission notes write that day in the installation's default date format, never in the author's personal format. Comments and other per-user views use the reader's display zone and format.

Validity bounds of time objects (target begin and end of request tasks, time elements of object tasks) are instants. The request editor applies the configured time-object precision once, on the clock of the zone the bound is entered in. A date-precision bound starts at 00:00 and ends at the default end time of the entered day. A bound kept from an earlier value never keeps a hidden time of day. Flow creation keeps these approved instants unchanged when it computes the time-object hash, looks up an existing Flow time object and inserts a new one. It never truncates them on the UTC clock. Bounds that do not come from the editor, for example from the REST API or a selected Flow time object, are kept as they are. A generated time-object name is persisted and read by several people, so it shows the bounds on the clock of the installation zone. The approval and planning views show the same name, and the bounds themselves in the reader's display zone and date format.

## Upgrading from 10.2

Back up the database, stop writers and reserve a maintenance window. Check free space for rewritten tables, indexes and WAL. Review integrations before upgrading. REST ticket and audit timestamps now use UTC. In GraphQL, change variables for events from `timestamp` to `timestamptz` and for calendar fields to `date`. Consumers must accept offsets other than zero from Hasura. Workflow target begin and end fields still carry the full time of day. The report schedule seed remains a clock reading.

The database role derives `installation_time_zone` from the database host. Set the following inventory variables before the upgrade if clocks differed. Use IANA names and check each historical writer's settings. Changing the display preference later cannot correct an incorrectly interpreted historical timestamp.

```yaml
installation_time_zone: Europe/Berlin
historical_database_time_zone: Europe/London
historical_importer_time_zone: America/New_York
```

Both historical overrides default to the installation zone. The upgrade uses explicit sources in [10.3.0.sql](../../roles/database/files/upgrade/10.3.0.sql). It groups conversions by table, rebuilds known dependent views and preserves their grants, owners and indexes. An unexpected dependency stops the transaction. Resolve it before retrying. Already converted columns are skipped.

The installer stops the API, middleware and UI only after the database upgrade, so these services may still read the tables. Before the first rewrite, the migration drops the dependent views and locks all target tables. If a lock wait exceeds five seconds or a deadlock occurs, the migration rolls back that attempt and retries after two seconds.

After 30 failed attempts, the migration stops without changes. The error lists sessions holding locks on the target tables or views **after the last attempt rolled back**. A session that was waiting for the migration can acquire a lock during rollback and appear in the list. Retry the upgrade. If contention persists, verify which transactions are blocking the migration before pausing any clients, such as the API or a reporting tool.

| Source | Legacy columns |
| --- | --- |
| PostgreSQL session | `device.dev_create/dev_update`, `management.mgm_create/mgm_update`, `tenant_network.tenant_net_create`, `import_control.start_time`, `log_data_issue.issue_timestamp`, `alert.alert_timestamp`, `change_history.change_time`, `compliance.policy.created_date`, `creation_date` on modelling nwgroup, connection and service_group, `ext_request.create_date`, `request.approval.date_opened`, `request.ticket.date_created` |
| Application clock | `tenant.tenant_create` uses the installation zone because the middleware and UI supplied local times. Rows created with the database default carry no writer marker and receive the same conversion. If the zones differed, identify those rows from deployment records and correct their clock readings before upgrading. |
| Importer host | `management.last_import_attempt`, `change_time` on import_changelog and changelog_object, changelog_service, changelog_user, changelog_rule |
| UTC | `firewall.rule_metadata.rule_first_hit/rule_last_hit` |
| Mixed | `import_control.stop_time` uses UTC for types 2, 3 and 4, importer time for 1 and 5, and installation time otherwise. `alert.ack_timestamp` has no reliable writer identifier and uses installation time. |
| Installation clock | `notification.last_sent`, the four changelog `docu_time` fields, `modelling.connection.removal_date`, `owner.last_recert_check/last_recertified`, both `recert_date` fields, `ext_request.finish_date`, `report_template.report_template_create`, `report.report_start_time/report_end_time`, `request.reqtask.last_recert_date`, `start/stop/target_begin_date/target_end_date` on request and implementation tasks, `request.approval.approval_date`, `request.ticket.date_completed`, `request.comment.creation_date` |
| Preserve calendar day | `owner.decomm_date`, `next_recert_date` on owner, recertification and owner_recertification, `request.ticket.ticket_deadline`, `request.approval.approval_deadline` |
| Preserve wall clock | `report_schedule.report_schedule_start_time` |

A historical clock reading alone cannot identify the original offset during an autumn overlap. PostgreSQL uses its own zone rules for historical conversions. Hosts that changed zones, mixed writers, manual updates and multiple importer zones can leave ambiguous rows. Audit negative durations and known reference events after upgrading. The upgrade never clamps a duration to hide such discrepancies.

Report templates and archived reports keep JSON copies of owners and recertifications. Up to 10.3.0 these copies held `next_recert_date` and `decomm_date` as date-time readings, which the calendar date type refuses. The 10.3.1 upgrade rewrites them in `report_template.report_parameters` and `report.report_json` to the calendar day of the reading (#6098). When a column changes its type, also look for JSON copies of the object that holds it.

## Verify the clocks

On every host run `timedatectl status` and check its synchronization service. On the database run `SHOW TimeZone` and `SELECT now(), current_setting('TimeZone')`. Run the latter through the Hasura SQL interface as an administrator to inspect its session. Compare instants with explicit offsets. The operating system zones can differ.

On the Ubuntu 24.04 reference installation the OS, PostgreSQL and Hasura all used Europe/Berlin. The original schema had 60 unlabelled timestamp columns and 48 offset-aware columns. A five-minute owner import under the old conventions appeared to last minus 115 minutes in July and minus 55 minutes in December. After migrating, expect six new date fields, 53 new instant fields and the one remaining wall-clock schedule seed.
