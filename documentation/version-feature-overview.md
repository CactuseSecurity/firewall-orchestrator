# Firewall Orchestrator – Version / Feature Overview

This document lists each Firewall Orchestrator version from **8.0** onwards and
the features it introduced. It is compiled from the
[revision history](revision-history.md).

Entries focus on newly introduced features and capabilities; pure bug fixes,
dependency bumps and Hasura/.NET maintenance upgrades are generally omitted. A
`(DEVELOP)` marker indicates a develop-branch interim release; unmarked versions
are `main` releases.

For a feature-centric, thematically grouped view see
[feature-catalogue.md](feature-catalogue.md).

---


### 8.0 — 19.02.2024
- New **Network Modelling** module: define the target state of all network connections per application (or other distributed ownerships).
- Scheduled import change notification with inline or attached change report (replaces the simple import notification from the import module).
- New look & feel: vanilla Bootstrap CSS v5.3.2.
- IP-based tenant filtering: `unfiltered_managements` / `unfiltered` devices and extended tenant-to-device mapping settings.
- Installer: introduction of venv for newer Ansible versions (breaking change).
- Hasura GraphQL API upgraded to 2.37.0.

### 8.1 — 10.04.2024
- Iconified modelling UI buttons (icons instead of text buttons, configurable per user).
- First version of the **VMware NSX** import module.
- API: customizing script for bulk configs.
- All database credentials are now encrypted (breaking change for developer debugging).
- Custom (user-defined) import fields (Check Point only initially).

### 8.2 — 30.04.2024
- New workflow for modelling: **interface request** (all imported modelling users added to local `uiuser` to enable email notification).
- Modelling: display NAs in Report LSB and export; count and display members of areas in selection list.
- Upgrade to .NET 8.0 (middleware and UI server).
- Encrypt emailPassword in config.

### 8.3 — 25.06.2024
- Start of **Tufin SecureChange** integration.
- Owner-filtering for new report type.
- New setting for email recipients.
- Owner-import custom script improvements.
- Workflow: external state handling.

### 8.4 — 30.09.2024
- Login page welcome message and settings.
- Last hit information in app-rule report.
- API upgraded to 2.43.0; various dotnet security upgrades.

### 8.4.1 — 30.10.2024
- Network Modelling: import of app server IP addresses via CSV upload.
- Import of multiple sources for area IP data.
- Email notification option: fall-back to main owner if group is empty.
- Importer: FortiNet hit counts and install-on information.

### 8.5 — 13.11.2024
- Network Modelling can be requested as a firewall change via an external ticketing tool (incl. all approle handling).
- Simple form of rule change request (always request all connections as rules).
- Owner LDAP selectable (internal / external).
- API Hasura upgrade to 2.44.0.

### 8.6 — 11.12.2024
- Modelling: create **Application Zones**.
- Monitoring of external requests for admins; re-initialization and consolidation of external requests.
- Optional access request on behalf of UI user.
- Live update of external task/ticket status.
- App server name handling rework (`NONAME` → `<prefix>_<IP address>`).
- Owner groups can now be external LDAP groups.
- Reporting: refined connection report (common service, app role, network area details).
- Importer: new VOIP service object and Internet object.

### 8.6.1 — 17.12.2024
- Network modelling hardening: locks on external requests, wait cycles after group changes, inherit/sanitize extra configs, UI interface search as filterable table.

### 8.7 — 03.03.2025
- PDF generation: engine replaced (wkhtml → Puppeteer).
- Modelling: sortable application-role objects (by IP or name); change requests added to history; option to name all app servers by reverse DNS with fall-back to prefix + IP.
- General UI pop-up unification and clean-up.

### 8.8 — 17.04.2025
- New API endpoint for getting rules.
- Variance report (first version).
- Prevention of using NA objects in connections.
- RSB enhancements; IP filter line observes negation in rules.
- Flexible LDAP group name templating.
- New customized app data import script with import stats.

### 8.8.2 — 07.05.2025 (DEVELOP)
- Displayed state via variance analysis.

### 8.8.3 — 15.05.2025 (DEVELOP)
- Deactivation of connections.

### 8.8.4 — 02.06.2025 (DEVELOP)
- Check Point importer support for DLP actions (ask, inform).

### 8.8.5 — 17.06.2025 (DEVELOP)
- New enum values for Request Element Field Types.

### 8.8.6 — 22.07.2025
- Check Point importer: `stm_track` "extended log" and "detailed log".
- Stricter automated quality-control checks.

### 8.8.8 — 23.08.2025
- Read-only DB user `fwo_ro`.
- Hardening: apache config, listener restriction (Hasura, Postgres), log sanitisation.

### 8.8.9 — 27.08.2025 (DEVELOP)
- Notification service.
- Decommissioning of interfaces.
- Iconification of modelling and related modules.
- Tables/settings prepared for owner recert + first-throw recert popup.

### 8.8.10 — 07.09.2025 (DEVELOP)
- New report type: owner-recertification.

### 8.9.1 — 02.10.2025
- Owner-recertification.

### 8.9.2 — 17.10.2025
- Add `ownerLifeCycleState` and a manageable lifecycle-state menu.

### 8.9.4 — 09.12.2025
- New custom scripts for IIQ and CMDB import.

### 8.9.6 — 05.01.2026
- New parameters for notifications.

### 9.0 — 27.01.2026
- Complete 80K-line rework of FWO:
  - Database changes to deduplicate rules (rule-to-gateway mapping now 1:n via `rulebase` and `rulebase_link` tables).
  - Import module migrated from mixed python/pgsql to pure python.

### 9.0.1 — 07.02.2026
- `rule_owner` table for REST API.
- `import_control` reworked for flexible tracking of different import types.
- Generalized owner responsibles with configurable responsible types.
- `allow_write_access` on responsible types (controls modelling and recertification).

### 9.0.3 — 12.02.2026 (DEVELOP)
- Interface permissions.

### 9.0.5 — 18.02.2026 (DEVELOP)
- `rule_owner` mapping for `custom_field` via button and service/job.

### 9.0.6 — 20.02.2026 (DEVELOP)
- Import of time objects.

### 9.0.7 — 25.02.2026 (DEVELOP)
- `changelog_owner` table.

### 9.0.8 — 25.02.2026 (DEVELOP)
- New config value for removed app-server handling.

### 9.0.10 — 28.02.2026 (DEVELOP)
- New config value for user synchronization in owner data import.

### 9.0.11 — 04.03.2026 (DEVELOP)
- New config value for requesting only own objects.

### 9.0.12 — 12.03.2026 (DEVELOP)
- New config values for rule-expiry notification.

### 9.0.13 — 12.03.2026 (DEVELOP)
- Mark lifecycle states as active.

### 9.0.14 — 17.03.2026 (DEVELOP)
- Owner decommission notification (preparation).

### 9.0.16 — 26.03.2026
- Move from Docker to Podman.
- Full re-initialize of RuleOwner mapping for IP-based rules; `matched_objects` field in `rule_owner`.

### 9.0.18 — 03.04.2026 (DEVELOP)
- New column `automatic_only` on workflow states.

### 9.0.19 — 09.04.2026 (DEVELOP)
- Owner `additional_info` JSONB field incl. owner edit UI support.

### 9.0.20 — 11.04.2026 (DEVELOP)
- Extended notification handling.

### 9.0.23 — 27.04.2026 (DEVELOP)
- Notifications by BCC.
- Display-only workflow label report column option.
- Default template for workflow tickets approved last week.

### 9.0.24 — 27.04.2026 (DEVELOP)
- New modelling integration mode: WorkflowNotifications.

### 9.1.0 — 20.05.2026 (DEVELOP)
- JWT refresh token.
- Introduce flow schema.

### 9.1.1 — 21.05.2026 (DEVELOP)
- Workflow: configurable execution order for actions assigned to states.

### 9.1.3 — 27.05.2026 (DEVELOP)
- Optional workflow flow merging for Flow DB creation.

### 9.1.5 — 05.06.2026 (DEVELOP)
- Asynchronous initial JWT bootstrap in the UI.
- Subscription-aware reconnect logic after JWT refresh; separate GraphQL subscription client path.

### 9.1.7 — 08.06.2026 (DEVELOP)
- Security-hardening release: restricted app-data import file/script paths, safer installer secret handling, tightened Hasura config permissions, LDAP/install idempotency, removal of the obsolete webhook role.
- Importer/customizing-script HTTP calls now use connect/read timeouts.
- FortiOS (REST) VIP/destination-NAT objects normalized to their external IP.
- Explicit `[Authorize]` on the password-change REST endpoint.

### 9.2.0 — 10.07.2026
- Updated supported operating systems: Ubuntu 22.04/24.04/26.04, Debian 11/12/13, Red Hat 9, and Rocky 9.
- Ubuntu versions older than 22.04 and Debian versions older than 11 are no longer supported.

### 9.2.1 — 12.07.2026 (DEVELOP)
- Migrated firewall tables to the firewall schema.

### 9.2.2 — 15.07.2026 (MAIN)
- Added generic firewall import.
- Enabled Azure 2022 firewall support for normalized config import.

### 9.2.3 — 17.07.2026 (DEVELOP)
- Standard rules report generation now scopes flat rule paging to selected rulebases and adds a supporting database index.

### 9.3 — 30.07.2026 (MAIN)
- New OPNsense standalone (25ff) import module: imports OPNsense firewall configs via the full config.xml core backup API.

### 9.4.5 — 27.08.2026
- Compliance diff reports can optionally show only rules that newly became non-compliant.

### 9.6.1 — 01.10.2026 (DEVELOP)
- The Rules report can show management rulebases instead of gateways: start rulebases are selected per management, including rulebases without a gateway link, and reported together with the layers and sections following them.
- Configurable default rules report view (gateway rules or management rulebases), globally and personally. Personal settings override the global gateway-based default; saved report templates retain their view.

### 9.8.2 — 24.10.2026
- Workflow configuration transfer supports selected-phase exports, custom file names, imports into existing configurations, and safe state-definition validation.

### 9.8.3 — 26.10.2026
- Implementation tasks are created by the state action "Create implementation tasks"; the device specific settings "Auto plan implementation" and "Auto plan implementation for rules" decide per gateway and management which tasks it creates. Workflow Customizing offers the device input in the request and the path analysis algorithms "For each device" and "First device (if available)".

### 9.8.4 — 29.10.2026
- Every list endpoint of the middleware REST API is paged (`limit`, `offset`, `X-Has-More`) with one central page size, the new setting "Max objects per REST API response page" (`maxRestResponseObjectLimit`, default 10000).
- Admins see a warning on every page while certificate checking is switched off for firewall connections, external ticket systems or the email server, and the upgrade lists the unchecked connection types.
- The Cisco ASA importer checks the SSH host key of the device against a known hosts file on the importer host; admins see the managements whose key is unknown or changed together with instructions.
- Hardening of report filters, the Report/Get REST call, external ticket and notification email templates, HTML report exports and firewall API error logging; the network syslog receiver is no longer opened.

### 9.8.5 — 30.10.2026
- The installer handles operating system upgrades: it stops with migration instructions when PostgreSQL moved to a new major version, and rebuilds the python venvs of the importer and the customizing scripts for a new python version.
- The Docker role was removed; upgrades start from 9.0.16 or newer, older installations upgrade with v9.8.4 first.
- The Tufin SecureChange ticket templates are device specific settings that can be adapted globally, per device type and per management; the upgrade moves the templates stored with the ticket systems.

### 9.8.6 — 02.11.2026
- The compliance check fails closed: a criterion that cannot be evaluated makes the rule not assessable instead of compliant, also in the conditional auto-promote of the workflow.
- The Cisco ASA importer offers the SHA-1 SSH key exchange only when the new device specific setting "Allow SHA-1 SSH key exchange" is switched on.
- Security hardening of the API permissions, password policy enforcement in the middleware, CSV and HTML exports, installer secrets and local privileges (database, LDAP, browser location, sudoers handling).
- Updated NuGet packages; the sort, hide, clear search and column filter labels of the FancyTable based tables are shown in the user's language.

### 9.8.7 — 02.11.2026
- Rule positioning calculates and persists semantic positions for Check Point access-rule implementation tasks, including placement at the end of a uniquely matched zone-pair section.
- Auto-calculated undefined-internal zones cover complete IPv6 networks, and shared IP range parsing accepts dotted IPv4 netmasks.

### 9.9.0 — 02.11.2026
- Azure Firewall import module fetches firewall policies (network rules) and IP groups directly via the Azure Resource Manager API (api version 2026-01-01 with fallback to 2024-05-01).
- Azure parent policies (policy hierarchy) are imported; their rules precede the rules of the child policy.
- Azure gateway autodiscovery: finds the Azure Firewalls of the subscription and maps each to its firewall policy.
- New importer setting "Skip unsupported rules": rules that cannot be represented (currently Azure geo-location filters) are skipped with a warning or fail the import.

### 9.9.1 — 09.11.2026
- Workflow state matrices can configure whether phases after request are promoted from the ticket, from individual tasks, or both. The request phase remains ticket-driven.
- Access-task elements reference their ticket-local object-create task, keeping object changes consistent.
- Approval-phase tickets provide a consolidated task-details view with read-only, technical and resolved task displays, configurable field editing, and task-specific editors for access, object, group and time-object tasks.
- The promotion-mode setting supports an action-buttons-only option in addition to ticket, task and combined promotion.

### 9.9.2 — 10.11.2026
- Rule hit import: a separate, scheduled import run refreshes the last hit of all rules, also for unchanged configurations; the regular import no longer reads hits. Last hits are stored per gateway (Check Point per gateway, FortiManager per policy package).

### 9.9.4 - 17.11.2026
- New state action **"Create external requests"** implements a ticket step by step: request tasks of a management with the implementation mode external ticket system go to Tufin SecureChange, implementation tasks with mode automatic are written directly to the firewall; manual targets are left to a person, can be released by button.
- Direct firewall write of rules on Check Point: new rules at the calculated position (also within sections) with install-on along the setting "Install on"; rules to modify or delete addressed in their imported layer; new rules of one request task in the same layer written once for all their gateways.
- The routing of firewall config changes moves from "Firewall config changes - General" to the device specific settings (implementation modes for objects and rules, external ticket system, Tufin SecureChange connection, response timeout and retries); the ticket system list is removed.
- Tasks nobody implements (e.g. no rule position, vendor without rule writing, inconsistent target management) raise a workflow alert; a rejected write rejects the open tasks of the ticket with the reason in their history.

### 9.9.5 - 23.11.2026
- Notifications: an email priority (Low, Normal, High) can be set per notification; Low and High set the Importance, Priority and X-Priority headers, which common email clients show as a marker.

### 9.9.6 - 30.11.2026
- Workflow monitoring shows tickets in a paged tree table with their request tasks, implementation tasks and approvals; column filters (state, id, name, requester, start/end date) and sorting run in the database across all tickets, the pager shows the total number of matching tickets, and the state column shows an icon for each default workflow state.
- The provisioning only starts by the state action "Create external requests", no longer directly by the modelling rollout; the action "Create implementation tasks" promotes approved request tasks of an external ticket system to a configurable state (recommended: the state "Create external requests" is attached to), so Tufin can no longer overtake earlier tasks written to the firewall.
- Device specific settings can be exported as file, imported into another installation and stored as named snapshots. Levels are addressed by name instead of database IDs, credentials by name, secrets are never exported; the import validates the whole file, previews the changes per level and writes them in one transaction (merge or replace). The same functions are available through the middleware REST API under `/api/DeviceSpecificSettings`.
- Workflow configurations can be listed, exported and imported (as new configuration or merged into an existing one) through the middleware REST API under `/api/WorkflowConfiguration`, with the same packages as on the workflow settings page.
- New state action event "While set": the middleware performs the auto-forward (scope ticket) periodically (configurable interval, default 10 minutes) as long as a ticket is in the state.
- The conditional auto-forward offers a "Rollout check" (all involved managements imported after the implementation), an optional error state that a timeout sets only if the check has not passed, and the target "Remain in state".

### 9.9.8 - 01.12.2026
- The state action **"Create external requests"** waits for tasks a person implements (mode manual, not writable, without implementation tasks) instead of skipping them, so that no later task overtakes them; it continues once they are done, a rejection rejects the following tasks. The wait is visible as an external request marked with "WaitForPerson".
- A manual task is written to the firewall only by a button: on that implementation task, or on the ticket or request task if the action is set to "Also write implementation tasks on targets set to manual"; otherwise such a button starts the implementation like the state does.
- "Create implementation tasks" raises an alert for each target set to manual of a request task whose other targets get implementation tasks.
