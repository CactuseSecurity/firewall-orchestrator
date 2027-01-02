# Firewall Orchestrator Revision History

## 10.4.0 - Unreleased
- Illumio integration, part 1 (#5927): device types Illumio Management / Illumio Gateway (35 / 36, REST) and importer module `illumiomanagementREST`
  - the importer logs in to the PCE (REST API v2, default port 8443) with an API key as HTTP basic auth (key id as import user, secret as password); the org id is read from the config path of the management, empty for org 1
  - an unreachable PCE, a rejected API key (HTTP 401) and an org the key may not read (HTTP 403 / 404) give distinct import errors with the status and at most 500 characters of the answer, never the secret
  - the importer follows no redirect of the PCE (nor of the Guardicore management): a redirect answer fails the import and names its target, so that credentials go to the configured host only; credentials in URLs (e.g. of a proxy) are removed from the texts of transport errors
  - as for Guardicore, the importer registers a dummy gateway grouping the policies enforced on the workloads; the importer's insert permission on devices now allows the Guardicore and the Illumio gateway type
  - upgrade: the db upgrade adds the two device types
- Illumio importer, part 2 (#5928): labels, label groups, IP lists and services
  - labels (key = label dimension, e.g. env: Production) are written to the labelling tables and become network object groups (uid = href); their members, the workloads carrying them, follow with #5931. Labels that are deleted or belong to a deleted dimension are left out
  - label groups, IP lists and services are read in the active (provisioned) policy, as only that is enforced; draft changes not provisioned yet are named in a warning, and the importer reads the version of the active policy
  - label groups become groups of their labels and label groups; nested label groups are expanded once each, also when nested on several paths or in a cycle; IP lists groups of their addresses without the excluded ones (named in the comment), as host, network or range objects, and of their FQDNs as domain objects; services become service groups of their port entries (any protocol, port ranges, ICMP type and code, other protocols, Windows services and processes)
  - a collection is read synchronously (at most 500 objects); a larger one is read again as asynchronous job of the PCE, and the import fails if the objects read do not match the total the PCE names
- Illumio importer, part 3 (#5931): workloads
  - every workload that is not deleted becomes a network object group (uid "workload:<id>") of its interface addresses, managed or unmanaged, online or offline, also with a suspended VEN, as it keeps its labels; the comment names managed state, VEN status, enforcement mode and online state
  - the label groups now hold the workloads carrying the label, so labels and label groups resolve to their addresses; workloads are read as asynchronous job above 500
- Illumio importer, part 4 (#5929, #5930): rule sets and rules
  - each rule set of the active policy becomes one rulebase per rule kind, "1 Override Deny <rule set>", "2 Deny <rule set>" and "3 Allow <rule set>" (uid "<kind>:<href>"), chained in evaluation order: all override deny rules, then all deny rules, then all allow rules; within a rulebase the rules are sorted by href, as Illumio rules have no order. Disabled rule sets and rules are imported disabled, custom iptables rules are not imported (warning)
  - consumers are the source, providers the destination; allow rules accept, deny rules drop. Services are the service objects of the rule, its inline port entries, or any
  - rule labels (#5531 format): labels of one dimension are ORed, of different dimensions ANDed, label groups expanded, so each rule side is a list of ORed AND-groups; each AND-group becomes a network object group (uid "href&href", name "key: value & key: value") of the workloads carrying all its labels, a single label its label group
  - the scope of the rule set is ANDed with both sides of an intra-scope rule, and with the providers only of an extra-scope rule; "All Workloads" becomes the scope, or the group of all workloads (managed and unmanaged) in the global scope. An intra-scope rule of a rule set with several scopes becomes one rule per scope (uid "<href>@scope:<scope key>", the key naming the labels and label groups of the scope, e.g. "labels/3&label_groups/7", so that the uids stay when scopes are added or removed), so that no connection between the scopes is shown as allowed. IP lists are not restricted by the scope; a named workload outside the scope is left out (warning), as the PCE does not match it either
  - actors FWO cannot resolve to addresses (e.g. virtual services, label exclusions, labels resolved as virtual services) become empty placeholder groups "<kind> (not imported)"; rule properties FWO cannot express (extra-scope, SecureConnect, stateless, machine authentication, network type, workload subnets, egress services) are named in the rule comment. A rule is left out with a warning if the labels of one of its sides, combined with the scopes of its rule set, expand to more than 1000 AND-groups, counted over all scopes; label exclusions in a scope are left out with a warning and named in the comment of every rule of the rule set ("scope label exclusions not imported, the scope is broader"); a scope of only label exclusions becomes the global scope
  - the label and scope semantics were verified with the policy check of the lab PCE (#5937)
- Illumio as provisioning target, part 1 (#5932): app roles, app zones and network areas as IP lists
  - groups are written as IP lists of the draft policy (`/sec_policy/draft/ip_lists`), named like the Guardicore labels ("AppRole: <value in the configured group label value format>"), so the label variance analysis applies: missing, changed (compared by address) and renamed IP lists, and obsolete ones if deleting objects is switched on
  - FWO marks the IP lists it creates with the external data set `FWO` and changes, renames or deletes only these; an IP list of the same name that FWO did not create fails the task. An IP list is compared by its addresses without the excluded ones, as the importer imports it; exclusions are kept unless they take out addresses the list is to hold
  - FWO changes and deletes an IP list only at an href the PCE names for a draft IP list of the org (`/orgs/<org>/sec_policy/draft/ip_lists/<id>`); any other href fails the task before a call is sent
  - after the IP list steps, exactly the IP lists the task changed are provisioned (`change_subset`, ticket and task as update description); drafts of IP lists FWO did not create stay unprovisioned; a failed task reverts its draft changes (`PUT /sec_policy/delete`)
  - if a task left a draft change unprovisioned (failed revert, crash), the next task provisions it: an FWO IP list that is already as requested, but only in the draft (`update_type` create or update), and one to be deleted that is pending deletion in the draft (`update_type` delete; the draft lookup returns it, verified on the lab PCE) are added to the provisioned IP lists; an FWO IP list to be written or renamed that is pending deletion has its deletion reverted first. So pending draft changes of FWO's IP lists, also those made by others in the PCE, are provisioned with the task, or reverted if it fails
  - App labels (#5935) are not written yet: such implementation tasks fail as unsupported before anything is sent, to be implemented manually
  - the switch "writes labels" of the firewall vendors is split into "host based" (Guardicore, Illumio: requested without external management data, groups compared by address, service groups resolved), "writes label rules" (Guardicore, Illumio since #5933) and "assigns App labels" (Guardicore only for now)
- Illumio as provisioning target, part 2 (#5933): modelled connections as rules
  - a connection is written as one allow rule (all protocols and ports as inline ingress services; ports only for TCP and UDP, other protocols such as ICMP without ports) of the draft rule set of its app, named by the ruleset name formats as for Guardicore (the positioning algorithm "end of app ruleset, common services separate" now also applies to Illumio); the description of the rule is the connection marker, by which FWO finds it again; consumers are the source, providers the destination
  - a missing rule set is created as FWO's (external data set `FWO`) with the App label of the app as scope (key `appLabelKey`, else the `app` dimension, value by `appLabelValueFormat`); a missing App label is created. FWO writes only to rule sets it created: a rule set of the same name that FWO did not create fails the task, as does one pending deletion in the draft
  - rule sides are IP lists: app roles, app zones and network areas are the IP lists of their name (#5932), the addresses of a side (app servers, networks) go to an IP list of the rule ("FWOC123 consumers" / "FWOC123 providers"), which is deleted once the side has no addresses any more; an IP list the rule needs that does not exist fails the task and is named; label groups as rule sides: see part 3
  - an existing rule of the connection in the target rule set is changed in place (PUT) if it differs, else the rule is created; the other rules of the connection in FWO's rule sets are deleted (e.g. after the app was renamed); a rule whose deletion answers "not found" only counts as deleted if reading it answers "not found" as well. While new rules are provisioned disabled, a changed rule keeps its enabled state
  - a rule with the connection marker in a rule set FWO did not create (e.g. a connection implemented by hand) fails rule and rule_delete tasks before anything is written to rule sets, naming the rule set: FWO neither changes nor deletes it, but the variance analysis counts it, so the connection would be requested again and again
  - the changed rule sets are provisioned with the IP lists of the task (`change_subset` with `rule_sets`), with all pending draft changes of these rule sets; a failed task reverts them. The draft rule sets are read once per task; at least 500 of them are read as asynchronous job of the PCE, whose job and result paths must be plain paths of the org (letters, digits, `-` and `_` only)
  - new runtime placeholder `@@RULESET_ID@@`; the shipped Illumio templates now include rule create (`POST /sec_policy/draft/rule_sets/@@RULESET_ID@@/sec_rules`) and rule delete
  - the variance analysis reads the Illumio allow rulebases ("3 Allow <rule set>") as the section FWO writes to; the comparison of connections split into several rules: see part 5
- Illumio as provisioning target, part 3 (#5934): label groups as rule sides
  - an Illumio actor list ORs the labels of one key and ANDs different keys, so a label-based side (an OR of AND-groups) is split into actor sets: the IP lists of the side (app roles, app zones, network areas, the address IP list) are one set, each label group is a set of its own, and groups that differ in the values of one key only are merged (e.g. "App: A & OS: Linux" and "App: A & OS: Windows"). The connection gets one rule per combination of a source and a destination actor set, each with the connection marker; the rule steps are named "<marker> (n/count)" when there are several
  - the App label of the app is the scope of the rule set (#5933) and no actor: a group with it lies in the scope, a group of only that label is "all workloads" (`{"actors":"ams"}`). A source label group without the App label makes its rule an extra-scope rule (`unscoped_consumers: true`, new placeholder `@@RULE_UNSCOPED_CONSUMERS@@` in the shipped rule template; IP lists are not restricted by the scope and stay intra-scope). Providers always lie in the scope, so a destination label group without the App label fails the task as unsupported, as does an AND-group with two labels of one key (Illumio would OR them)
  - labels are written as `{"label":{"href":...}}`, looked up by key and value once per task (a full answer of 500 labels, as the value filter matches parts of values, is read again as job of the PCE); FWO does not create labels of rules: a missing label, or a key the PCE refuses as no label dimension, fails the step and is named
  - with several rules per connection, a rule step keeps the rule that already is as requested, changes one with the same sides (consumers, providers, unscoped consumers) if its services differ, and else creates its rule; it never rewrites the rule of another combination, so a reviewed (enabled) rule keeps its flow and its uid. A connection of a single rule still changes any rule of the connection in place
  - an existing FWO rule set must still be scoped to exactly the App label of the app (rules leave that label out of their actors); a rule set whose scope was changed in the PCE, or whose App label no longer is the app's, fails the step and is named
  - the rule template must use `@@RULE_UNSCOPED_CONSUMERS@@` for extra-scope rules: a customized template without it fails such a rule instead of writing it restricted to the scope
- Illumio as provisioning target, part 4 (#5935): App labels on workloads
  - the variance analysis requests the App label of an app on Illumio managements as on Guardicore (label-based modelling, App label key set); the import shows workloads as groups "workload:<id>", which count as the assets of the app servers
  - the firewall write assigns the App label to exactly the workloads with an interface address among the app servers of the app and takes it from other workloads (one PUT per workload with all its labels; only the label of the App key changes). Workload labels have no draft, so changes apply at once and are not reverted when a later step fails. A missing App label is created as FWO's, one of a former value is renamed in place, so that the rule set it scopes keeps it
  - a workload holds one label per key: a workload of the app servers carrying the App label of another app keeps it and is named in the result (logged as warning); the variance analysis does not request it either, so it is not requested again and again. App servers without a workload are named; FWO creates no workloads
  - deleting the App label of a deactivated app takes it from all workloads; the label stays, as it scopes the rule set of the app, and a label no workload carries is not requested again
  - a workload counts as carrying another app's label only for a real label of another app: AND-groups of rule sides (e.g. "app: APP-1 & role: web") and labels of a former value of the app are no such labels, and a workload already carrying the app's label stays its member. Which label a workload carries is taken from the members of the imported label groups (`obj_member_refs`, now read by the variance analysis), not from its addresses, so a workload sharing an address with a workload of another app still gets the label If a label of a former value still exists besides the current one (e.g. a rename failed before the rule set created the current label), the task names it and the writer moves the workloads from it
  - app roles, app zones and network areas stay IP lists holding only their own addresses: the further addresses of a workload (e.g. a second interface) are only kept for the App label, which the whole workload carries
- Illumio as provisioning target, part 5 (#5936): variance analysis of split connections
  - Illumio splits the sides of a connection into one rule per combination of a source and a destination actor set (part 3), each with all services; the variance analysis now compares the rules of a connection together (new vendor profile flag `SplitsSidesIntoRules`): the sources and destinations of all rules together with those of the connection (missing objects are shown at the first rule, surplus objects at every rule holding them), each rule with exactly the services of the connection (a TCP or UDP service without port covers the port services of its protocol, which the writer leaves out), and the rules have to be exactly the combinations of their distinct sources and destinations, each once, so that a rule removed or duplicated in the PCE is a difference although the sides together are complete: a missing combination is named as missing at the first rule, a repeated rule is marked surplus. A surplus object is marked on its side only. All rules have to be active allow rules. Guardicore (one rule per protocol, each with all sides) is compared as before
- Illumio as provisioning target, part 6 (#5938): end-to-end provisioning test
  - new unit test `IllumioProvisioningChainTest` runs the whole chain with the real code against a simulated PCE (`SimulatedIllumio`: labels and workloads, draft and active policy, provisioning and revert by change subset, and the import of the active policy as the importer imports it): modelled connection → variance analysis → request and implementation tasks → firewall write → re-import, which shows the connection in sync. It covers a new, repeated, changed and deleted connection, a failed task (its draft changes are reverted, nothing is provisioned), draft changes of others (neither provisioned nor reverted), a source label group split into rules, and the App label on the workloads of the app servers
- Illumio as provisioning target, part 7 (#5939): isolation by modellers - with the new device-specific setting `ownerIsolation` (off by default, offered for managements that isolate workloads, so far Illumio) admins and the modellers of an app may isolate the app (`POST api/AppIsolation`): the workloads carrying its App label are set to enforcement mode `full` via `bulk_update`, and on revert the workloads in `full` back to `visibility_only` (a mode such as `selective` set in the PCE stays); each call is written to the audit log with the caller
- Illumio as provisioning target, part 8 (#5940): danger zone for test managements - with the new device-specific setting `testManagementResetAllowed` (set per management only, offered for managements that support it, so far Illumio) admins can remove FWO's objects in the management settings: a preview (`POST api/TestManagementReset/Preview`, paged) lists the rules with a connection marker in FWO's rule sets, those rule sets when they hold no other rule, FWO's IP lists that no remaining rule uses, and optionally the workloads carrying labels FWO created; after typing the management name, `POST api/TestManagementReset/Execute` deletes exactly the previewed objects that still are FWO's (at most 5000 per run) in the draft policy and provisions exactly these changes (reverted if provisioning fails), then takes the labels off the workloads; audit log entry and alert (code 62)
- fix: rule owner mapping by name field for managements that write labels (Guardicore, Illumio)
  - their rules are named by the ruleset and carry the marker of the modelled connection in the comment, which the mapping did not read; so these rules got no owner and no App label (`labelling.rule_label`). The mapping now reads the comment of their rules, as the variance analysis does, in full and incremental runs; rules of other managements are still mapped by their name
  - as in the variance analysis, only rules in the section FWO writes to are mapped (Guardicore: Allow; Illumio: allow rules), so a deny rule that names a connection in its comment gets no owner
  - an owner import no longer logs a warning for every rule that carries the marker of a connection of another owner (all managements); rule imports and full runs still warn about markers without active owner
  - existing rules are mapped when they change; to map all of them at once, recalculate the owner mapping in the settings. If this adds mappings, an alert says once that the incremental mapping missed these changes, and the monitoring page shows a deviation. This is expected here: acknowledge the alert and recalculate once more, which finds no deviation and resets the monitoring page
- fix: reports show the labels of connections in the HTML and PDF export (#6170)
  - source and destination of the connection, recertification, recertification event and variance reports listed only objects, so a side with labels only was empty; labels are now shown in the notation of the UI, e.g. "(Stage: Prod AND OS: Linux) OR (Stage: Test)", also those taken over from a used interface
  - reports that were already created stay as they are
- fix: danger zone, isolation and App labels on Illumio, and the priority filter of tickets (#6171)
  - the danger zone takes an App label off the workloads only if no remaining rule set or rule uses it (also disabled ones, and as excluded label or within a label group), read from the PCE after the provisioning; before, a failed provisioning or a rule set that had to stay left rules that no longer applied to the workloads. Workloads that keep their labels are reported as failed with the reason
  - only one removal runs on a management at a time (`POST api/TestManagementReset/Execute` answers 409 meanwhile), and the UI waits up to 4 hours (as the web servers do) for the result of a preview, a removal or an isolation instead of giving up after 100 seconds
  - a rule written to an FWO rule set that is disabled in the PCE fails the task and names the rule set, as the rule would have no effect
  - with a label value format ending in the name (e.g. `{id} {name}`) the variance analysis of Guardicore and Illumio took the AND-group of a rule side for a label of a former name and requested the label again and again; AND-groups are no labels now
  - the isolation uses the label key `app` if no App label key is configured, as the firewall write does
  - ticket overview: the filter "is empty" on the priority also finds tickets without priority
  - help: the PCE also changes the enforcement mode of unmanaged workloads

## 10.3.5 - 02.01.2027
## 10.3.6 - Unreleased
- workflow: the approval and planning pages resolve the groups of a request task: groups ordered in the ticket and Flow catalog groups (e.g. app roles, network areas, read through the middleware) show their members in the list, card and resolved views and in the details popup of an element; network and service groups are resolved by the same rules, nested groups are expanded
- workflow: the routing based path analysis analyzes the members of groups instead of finding no gateway for them; its popup lists the analyzed addresses per element
- workflow: an open page shows a rule position that is recalculated after it was loaded (e.g. after a device change), and reads it again while the calculation is pending
- workflow: the routing based path analysis of a request task checks at most a configurable number of source/destination address pairs (new setting "Max. paths per path analysis" in Settings > Workflow customizing, default 1000); groups count with all their members
  - with more pairs, e.g. between two large catalog groups, no path is analyzed and the user is told, instead of an incomplete gateway list or thousands of sequential database queries: the path analysis popup shows the message, and "create implementation tasks", "write to device list" and the check of the implementation tasks change nothing
  - database: upgrade script 10.3.6 adds the config value `reqPathAnalysisMaxPaths`
- workflow: the path analysis routes the effective members of a group ordered in the ticket, as rule positioning does: a member replaced or removed again by the group change gives no path
- workflow: clean-zone bundling leaves out a task with a Flow catalog group whose members could not be read (failed request, also after other groups of the same task were read), instead of bundling it by the zones of the groups that were read
- workflow approval and planning views: a group nested in a group of the ticket that the Flow catalog does not return is shown by its name instead of being left out; a catalog group returned without members still gives no row
- workflow planning views: a Flow catalog group used only by an implementation task (e.g. after a planner changed the task to another group) is resolved as well, so the resolved view shows its members
- workflow: "Create implementation tasks" resolves the addresses of a request task, and with them the members of Flow catalog groups through the middleware, only for a path analysis algorithm that uses them; with "None", "First device" or "For each device" the state change no longer waits for these lookups
- workflow: the details popup of a source, destination or service shows the element clicked last, also if the group lookup of an element clicked before ends later; closing the popup while a lookup runs keeps it closed
- workflow: an element whose Flow group was selected by id stands for a group task of the ticket only if the task orders the same Flow group (task info `GroupId`), not for a task ordering another group of the same name; it is then resolved through the Flow catalog. Group tasks without that id are still matched by name, but only if no task of the ticket orders the selected Flow group. This applies to network and service groups, e.g. in the path analysis and the zone display
- workflow: if the members of a Flow catalog group behind a source or destination cannot be read (failed lookup, no group resolver, or a group the catalog does not return), the routing based path analysis is not run and the user is told: "write to device list" keeps the device list, "create implementation tasks" and the check of the implementation tasks change nothing, instead of taking the paths without the group as the complete result (new text `path_analysis_groups_unresolved`); a catalog group read without members still gives no path and leaves the result complete
- workflow: the automatic creation of implementation tasks with the network zone tree algorithm creates no task for an access task, not even the one without gateway, if the members of a Flow catalog group behind a source or destination cannot be read, and tells the user (new text `auto_plan_groups_unresolved`); before, it created the tasks of the other gateways only, and the existing tasks kept a later run from adding the missing ones
- workflow: if the routing based path analysis query of a path fails, the result is incomplete and the user is told how many paths failed: "write to device list" keeps the device list, "create implementation tasks" and the check of the implementation tasks change nothing, instead of taking the gateways of the other paths as the complete list (new text `path_analysis_paths_failed`)
- workflow: the members of a group task are folded without comparing added members (create, addAfterCreation) to the members before them; a group of 1000 new members no longer needs about 500,000 comparisons
- help: the workflow help (approval and planning phase) and the release highlights explain how groups are resolved, what "No address resolved" in the path analysis means, and that the routing based path analysis checks the first address of each displayed range

## 10.3.5 - Unreleased
- dependencies: update GitHub Action actions/create-github-app-token from 3.4.0 to 3.5.0

## 10.3.4 - 30.12.2026
- dependencies: update NuGet packages (AngleSharp to 1.11.3, Anthropic to 13.25.0, HtmlAgilityPack to 1.13.2, MailKit to 5.2.0, MimeKit to 5.2.0); MailKit and MimeKit contain security fixes for MIME parsing, S/MIME verification and NTLM authentication
- dependencies: remove the unused, deprecated NuGet package Microsoft.Rest.ClientRuntime
- dependencies: remove the unused NuGet packages Microsoft.Agents.AI.Hosting.AspNetCore, Microsoft.AspNetCore.Http and Microsoft.AspNetCore.WebUtilities
- CI: the install jobs no longer fail on GitHub runners where port 443 is already in use (actions/runner-images#15496), see documentation/developer-docs/github/test-install-workflow.md
- middleware: at most 8 requests wait for the refresh of the same token (before: 32); further ones are answered at once with a retryable 503
- compliance: the fixed criterion ForbiddenService also finds forbidden services in requested rules of the workflow policy check and in flow requests
  - port/protocol entries are compared by protocol number. The criterion editor offers the protocols of `stm_ip_proto` (TCP, UDP and SCTP first) instead of a free-text protocol, stores the number (`22/6`, `20-23/6`) and shows the name (`22/TCP`)
  - protocols without ports (all but TCP, UDP and SCTP) are forbidden as a whole (`*/47`); a port for such a protocol (`22/ICMP`) is invalid. A service without destination port stands for all ports of its protocol
  - invalid entries (`22/SSH`, invalid port or port range such as `1024-/6`, port for a protocol without ports) make the rule not assessable for the criterion instead of being ignored silently; the valid entries are still checked, and stored violations they no longer find are removed. The editor marks invalid entries and saves the criterion only once they are removed, and the UID mode refuses entries in port/protocol form
  - upgrade: protocol names in existing port/protocol entries are converted to numbers (`443/TCP` -> `443/6`); invalid entries stay unchanged
- compliance: maintaining fixed criteria and policies
  - editing a criterion stores the new version, moves all policy links to it and removes the old version in one transaction (new database function `compliance.replace_criterion`, Hasura mutation for the admin role only); before, only enabled policies were moved and a failure could leave a half-done edit. If the criterion was changed or deleted in the meantime, e.g. in a second browser tab or by another admin, saving is refused; before, it created another active version that no policy used
  - deleting a criterion also removes it from its policies; the confirmation names these policies. Deleted criteria are no longer checked, also when they are still linked from before
  - a criterion can be added to a policy only once (`compliance.policy_criterion` gets a unique index on active links); the check evaluates a criterion linked twice only once, and violations stored twice are removed down to one on the next check
  - the criterion and policy editors save only once at a time; a double click on Save created several active versions of a criterion
  - upgrade: links to deleted criteria and duplicate links are marked as removed
- installer: the Ansible collections are installed from GitHub at pinned commits instead of from galaxy.ansible.com, which has been offline since a security incident in December 2026. The collection versions are unchanged. The installing host needs `git` and access to github.com; galaxy.ansible.com is no longer used

## 10.3.3 - 23.12.2026
- middleware: the path analysis algorithm, the designated zone matrix and the request settings apply to `resolvePathDevices`, `createTicket`, `getTicket`, `getTicketStatus` and the zone calls of the designated zone matrix without a restart of the middleware (#6129)
  - `resolvePathDevices` reads the path analysis algorithm and the designated zone matrix on every call; before, it kept the values of the middleware start and, e.g. after a switch from "for each device" to "network zone tree", answered "No default path analysis algorithm is configured" until a restart. The answer now names the configured algorithm that analyses no path
  - `createTicket` reads the settings once per call, also for the actions of the initial state: "Create implementation tasks" there planned with the path analysis algorithm of the middleware start, e.g. one implementation task per gateway although "network zone tree" was configured. `getTicket` and `getTicketStatus` read whether the workflow is visibility based on every call
  - the zone calls of the designated zone matrix (`designatedZoneMatrix/zones`, `designatedZoneMatrix/resolveAddressZones`, `resolveZonesForObjects`) read the designated zone matrix on every call
- workflow planning list view, remaining items (#5884)
  - ticket prefix: new setting `reqTicketPrefix` (Settings > Customizing, default `FWOT`, up to 16 letters, digits, `-` or `_`; empty shows plain numbers). Ticket ids are shown with the prefix in the UI, in workflow emails (`@@TICKET_ID@@`) and in texts handed to the firewall or to external ticket systems; the id filters of the workflow monitor and of the ticket tables (tickets, reports, external requests, modelling requests, requested interfaces) and the ticket routes (`/request/tickets/FWOT123`) accept the id with and without prefix; a prefix of digits only is refused, as plain ids could not be told from prefixed ones. The stored id stays numeric, CSV exports stay numeric
  - gateways: new column `device.cluster_dev_id` (the cluster a gateway is a member of, another gateway of the same management; no nesting), set in Settings > Gateways. Cluster members are no longer offered as gateways in request tasks, in implementation tasks and in the planning phase; a member already chosen stays selectable. Deleting a cluster makes its members stand-alone gateways; a cluster with members cannot be moved to another management. The importers do not fill the column yet (Check Point auto discovery already leaves cluster members out)
  - planning: when creating the implementation tasks of an access request task, several gateways can be selected at once; one implementation task is created per gateway; without a management on the task or request task each task gets the management of its gateway, a management chosen by hand restricts the gateways offered next, a changed selection keeps the tasks of gateways still selected with their changes, and a task is stored together with its elements or not at all, and one the database did not store is not counted as saved
  - planning and approval details show a hint when the zone columns stay empty because no designated zone matrix is set
  - approval details: failing to load rule actions, trackings or protocols is logged as warning instead of being ignored

## 10.3.2 - 23.12.2026
- workflow task list views: each user's column layout of the list views is saved per phase and table (#5993): the order set by drag and drop, the column widths and the hidden columns are restored when the view is opened again; stored in the new personal setting `reqTaskListUserColumnLayouts` (added to `config_user_key`, so every workflow role may write its own row). Columns the user has not arranged yet, e.g. new ones, appear at the position of the admin default

## 10.3.1 - 22.12.2026
- network modelling: connections can be limited in time by time objects (valid from/until, to the day). Time objects are listed in the object library of the connection editor, get a generated name from the end date (naming settings in the modelling settings: date format, optional prefix, counter on collisions with other time objects in FWO or foreign objects on a firewall), can be shared by connections and can only be changed while no connection of another app uses them; deleting one only marks it removed (`modelling.time_object.removed`, `removal_date`), so that removed connections keep referring to it and its name stays taken, and creating one with the same period again reactivates it; time objects are only offered in the fully integrated mode, otherwise a connection can only remove the one it has; a new time object or a changed end date may not lie in the past; they are selected and dragged into the time object field of a connection like other library objects, and the library of an app holds the time objects it created or took over (`modelling.selected_time_objects`) until they are removed from the list, which is offered instead of deleting while only other apps use one; a second prefix for time objects defined by approvers can already be stored, but has no effect yet (#5744)
- variance analysis (switch "time objects on connections", fully integrated mode): time objects and the time of rules are requested on Check Point managements; a changed end date gives a new time object and rule changes, a changed start an object change naming the affected rules; a time object set on a rule by hand is only noted; a connection with a time object is never requested without its time: it is not requested on managements that cannot write time objects or hand rules to an external ticket system, nor with the switch off or in the workflow notification mode (#5744)
- variance analysis (switch "request services as separate object tasks", on for new installations, off after an upgrade; fully integrated mode): services missing on a management are requested in object tasks of their own before the rule tasks, named by protocol and port (tcp_8080, udp_1000-1010, icmp_all; other protocols than TCP, UDP, ICMP and ESP by number, e.g. 47_all) in object tasks, rules and service groups; rule changes keep the names of services the rule already has with the same values, unless the rule recognition regards service names; managements handing tasks to an external ticket system or writing labels keep the modelled names; with service groups that are not resolved, missing members get object tasks of their own and the group task only adds them; workflow and REST requests without a service name get the same names (#5744)
- service groups get an id string like app roles (pattern, default "SG", app part and free part), the name of the group on the firewall; the upgrade gives existing groups an id. Upgrade note: where `resolveServiceGroups` is off and service groups were implemented by hand under their modelled name, rename them on the firewall to their id string (shown in the service group dialog), else a second group is requested. Service groups that are not resolved are created or changed like app roles, and the REST call `getAvailableInterfacesForApp` returns their `idString` (#5744)
- firewall write Check Point: time objects (`add-time`, `set-time`, `delete-time`), the time of new rules (`@@RULE_TIMES@@`) and of changed rules (`@@RULE_TIME_FIELD@@` in the same call, only if the task adds or removes a time object), services of other protocols than TCP/UDP (`add-service-other`) and service groups (`add-service-group`, `set-service-group`); a rule with a time object or a time change is never written by a template without the time placeholder; a new service whose port another service already uses is created all the same (`ignore-warnings`); time object names are checked for the Check Point limit of 11 characters; objects present as requested count as created (#5744)
- firewall write: a rule referencing a modelled service group now references the group by its name instead of a name built from protocol and port (#5744)
- rule positioning no longer makes workflow actions fail in the UI with "request timed out" and no longer silently leaves implementation tasks without a position (#6057)
  - one configurable time limit per workflow action for all its implementation tasks (new setting `rulePositioningTimeout`, default 60 s, max 3600 s); the UI waits for the middleware 100 s longer than this limit
  - gateways of the same request task that share the same rulebase graph are positioned only once; network and service resolution is done once per request task
  - new columns `rule_positioning_status`, `rule_positioning_failure`, `rule_positioning_attempts`, `rule_positioning_time` on `request.impltask`; the task list and task details show pending, failed and timed out positionings
  - a middleware job retries timed out positionings every 5 minutes with a longer time limit (10× the setting, at most 2 h), at most 5 attempts per task; a timeout log line names the step that was still running
  - new index `idx_rule_rulebase_order` on `rule (rulebase_id, rule_num_numeric, rule_id)` for reading rulebases in rule order
- importer Check Point MDS (#3220, #3389, #6077)
  - the import loop imports a multi-domain server again, together with its domains whose import is enabled (since 10.0.0 it left the MDS out, so neither it nor its domains were imported on schedule)
  - global-only object types (e.g. updatable objects) are fetched once in the Global domain, and the special objects (Original, Any, None, Internet) once per import, instead of once per domain
  - fixed: objects of a domain after a disabled domain went to the wrong domain, predefined objects were only removed in part, an MDS without global assignments failed the import of its domain gateways, threat-prevention-only global assignments failed the import, the MDS was not imported before its domains, and policy packages and global assignments were fetched endlessly when there was more than one page; a page that does not advance now fails the import
  - auto discovery looks up and writes the UID of an MDS only when it is missing, not on every run
  - fixed: service groups of a domain whose members are predefined or global services failed the import of the whole MDS, as these members are part of the MDS config only; group members of a domain are now also looked up in the MDS config (network groups named such members `ERROR: uid "…" not found`), and the last group of a list gets its member names as well
  - a domain imported on its own (without its MDS) also imports the global rules of its policies: the domain session reads the global layers its package lists (`domain-type` "global domain"), and they head the policy with the domain layers below the global placeholder rule, as in the import of the whole MDS; the rule hits of such a domain include the global rules as well
  - fixed: the rule hit import tried to read the policy package as rulebase (Check Point answers "PolicyPackage incompatible with RulebaseEntity")
  - firewall write: new rules of a gateway below a global policy go to the first layer of the domain (the target of the domain link) also when the domain is imported without its MDS, where the first ordered layer of the package is the global one
  - firewall write: tasks of the MDS management itself (which has no domain in FWO) are written into the Global domain; before, they went to the MDS level (System Data), where no policy uses the objects
  - a failed answer for a rulebase (e.g. a global layer) fails the import instead of being read as an empty rulebase, whose rules would count as removed; a global layer without placeholder for the domain layers fails the import as well
  - firewall write: below a global policy with several layers (one placeholder each) the first layer of the domain is ambiguous, so a new rule without layer in its rule position is refused before anything is sent
  - fixed: firewall write traced a global rule after the placeholder of a global policy to the placeholder instead of its global layer, so changing or deleting it failed ("object not found"); the layer lookup now also follows the links below the placeholder
- importer Check Point: change detection skips the import when nothing changed since the last import that fetched the config: on the MDS level, in the Global domain and in every enabled domain (`show-changes`, from the start of that import minus 10 minutes). It imports when there is no such import, when a gateway was added, enabled or disabled in FWO, when the last import is older than 24 hours, and whenever the check fails or gets an incomplete answer; a shutdown during the check ends the import without fetching the config. An import from a file and a clearing import remove the latest config of the management, so the next import fetches the config. Runs without changes keep the debug dumps of the last fetched config. The start is sent as reading of the management clock (`show-changes` rejects an offset; time zone of the imported management, as its domains run on its clock), the failed task "Unable to build the diff reply" counts as no change, and in a domain with fewer than two published sessions (often the MDS level and Global) the last published session decides (`show-last-published-session`); when Check Point shows none, the import runs, as the answer is the same when the permission profile hides it (the MDS level has none, so a multi-domain server is imported on every run)
- network matrix: the auto-calculated undefined-internal zone works independently of the internet zone; both zones are calculated from the defined zones and the selected internal address ranges (Settings > Internet)
  - a matrix import may define the undefined-internal zone (`AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL`) with communications but without subnets, and other zones may reference it in `communication_to`, while it is enabled
  - the matrix view shows and edits the communications of the undefined-internal zone like those of any other zone; before, its cells were read-only and always shown as disallowed
  - recalculation updates both auto-calculated zones in place, so they keep their id and their communications when zones are edited in the UI; the warning that these communications are removed is gone
  - an import that omits an auto-calculated zone or leaves its `communication_to` empty removes its outgoing communications
  - installations with the internet zone disabled and the undefined-internal zone enabled (default) get an undefined-internal zone at the next recalculation
- scheduled reports, the report template list and the schedule page work again after the upgrade to 10.3.0 (#6098)
  - report templates with a modelling filter and archived reports still held `next_recert_date` and `decomm_date` of owner and recertification copies as date-time readings, which the 10.3.0 calendar date type refused; one such template stopped all scheduled reports
  - the upgrade rewrites these copies in `report_template.report_parameters` and `report.report_json` to the calendar day of the reading, as 10.3.0 did for the columns; the recertification event report reads its archived recertification again
- dependencies: update NuGet packages (AngleSharp 1.11.2, Anthropic 13.23.0, MailKit 5.1.1, Markdig 1.8.0, Microsoft.Playwright 1.66.1, MimeKit 5.1.1, ModelContextProtocol.AspNetCore 2.5.0, ModelContextProtocol.Core 2.5.0, OllamaSharp 5.5.7, PuppeteerSharp 26.3.0, Scalar.AspNetCore 3.6.0, SoPro.FancyTable 1.8.1)
- dependencies: update NUnit to 5.0.0 (major update, test projects only: async assertions are awaited, `TestDelegate` replaced by `Action`)
- flow sync fix (naming): flow objects get their names in one step after all managements of a flow sync are synchronized, from the leading object of the highest-ranked management that has an object mapped to them; so far the management synchronized first named them, and a sub-management ranked above its super-management never named their shared global objects (#5924)
  - without a saved ranking the managements rank by id, also on Settings > Flow > General; so far new flow objects stayed unnamed until the ranking was saved (#5889)
  - blank names count as missing; flow objects with a blank name and unnamed flow objects that cannot be named are logged as warnings
  - "Save" on Settings > Flow > General uses the same naming and reports how many names changed
  - the Hasura role `middleware-server` may update the name of flow objects; the naming loads only unnamed flow objects and writes in batches of 500
  - the flow sync classes moved to the namespace `FWO.Services.Flow`
- flow naming feature: existing flow objects can be renamed after a ranking or leading-object change (#5902)
  - "Rename flow objects" on Settings > Flow > General (replaces "Recalculate flow names") lists the name changes of the ranking shown, with the count per mode: soft renames only flow objects whose name equals the name of a mapped object, hard also names chosen by hand and asks first; after saving a changed ranking the dialog opens by itself if names would change
  - after "Make leading", also in the duplicate resolver, the name follows the new leading object if its management ranks highest among the mappings: a name taken from a mapped object right away, a name chosen by hand after a confirmation; a missing name is filled in as before
  - a name is only written if the flow object still has the old name, and renaming named flow objects is written to the audit log (one line with the old and new name for a single object, otherwise a summary with the counts per kind and one line with the old and new name for each replaced name chosen by hand; names are written as JSON strings, with characters the log would drop as `\uXXXX`); the flow sync still only fills missing names
  - new indices on the flow object id columns of `nw_object`, `nw_service` and `time_object`: loading the mapped objects of all flow objects took 16 s for 10,000 flow network objects and now takes 0.1 s, which also speeds up the flow catalogs

## 10.3.0 - 17.12.2026
- Installation and personal time zones, independent display formats and DST-aware schedules.
- Breaking API change. GraphQL instant variables now use `timestamptz` and REST returns ISO 8601 instants with offsets. Calendar deadlines and due dates use `date`. See [time handling and upgrade guidance](developer-docs/time-zones.md).
- AI chat: the AI uses the tools of external MCP servers (Streamable HTTP over HTTPS) that an admin adds in Settings > AI Settings > External MCP servers
  - new table `ai_external_mcp_server`; the AI harness (role `ai-harness`) reads only the enabled servers and the credentials assigned to them through the new view `v_ai_external_mcp_server`, at the settings refresh of the harness
  - new entries are disabled; the tools of an enabled server are offered to every user who may use the chat, named `mcp_ext_<server>__<tool>__<hash>`, so the model can pass FWO and chat data to them. Enable trusted servers only
  - authentication none or OAuth 2.0 client credentials (client id as user name of an FWO credential): token endpoint by discovery with an expected issuer or as manual token URL, optional scope, resource identifier (default: the MCP endpoint) and HTTP Basic at the token endpoint; redirects are not followed
  - OAuth discovery results and access tokens are kept per server configuration and shared by the chat runs; they are resolved again after one hour, after a failed token request or a token the server refused, and when the configuration changes
  - loading the tools of all external servers is limited to 8 seconds per run; a server that does not answer by then, or fails, is left out of the run. An external tool call ends after 30 seconds
- AI harness: tool approvals are bound to the request: the harness keeps each pending approval for five minutes for the user, chat thread, tool call, tool name and arguments, and accepts its answer once. An answer for an external server that was disabled or changed in the meantime is rejected. A user has at most 32 pending approvals, a new one replaces the user's oldest; when all users together have 512, the answer to a new one is rejected instead of ending the run
- AI chat: answers are rendered as Markdown (headings, lists, tables, code, task lists) with the new NuGet package Markdig 1.6.0. Raw html in an answer stays text. The text sets no attributes, classes or ids, apart from the encoded title of a link; code blocks get no class from their language. An answer nested too deeply for Markdown is shown as plain text. Images are never loaded, and only links to pages of FWO stay links: other links are shown as text with their address. Links to the online help open in a new tab, so the conversation is kept. In the narrow chat panel headings keep the size of the text (bold, level 1 in a shade of the heading colour), blocks, lists and tables are spaced compactly, and inline code stays readable in the dark themes. Line breaks in the questions of the user are kept as before.
- AI chat: the AI assistant is called BeO. The agent instructions (MCP prompt `fwo_agent_instructions`) name it, and the UI shows the name with a logo, a hill myna (German "Beo") drawn as SVG in the colours of the bird (new theme values `--fwo-beo-*`), in the navigation bar, in the title of the chat and next to each answer. An empty chat suggests example questions; a click puts one into the input without sending it. The help and the texts of the chat speak of BeO; the setting and the help page keep the name "AI chat"
- api: upgrade hasura graphql API to 2.51.10. Hasura no longer takes PostgreSQL `COMMENT`s into the GraphQL schema; descriptions now come from the metadata only (FWO defines none, so the API is unchanged).
- UI: ordered lists are rearranged by dragging a row to the desired position instead of moving it one step at a time with arrow buttons; a line shows where the row will land, and releasing it outside the list or pressing Escape keeps the order. Applies to the management order for flow naming (settings > flows > general), the actions of a workflow state, the sort priorities of request tasks and the list view columns (settings > customizing). The flow naming order shows "Unsaved changes" until the new order is saved (#6051)

## 10.2.1 - 15.12.2026
- Guardicore labels: further addresses of assets carrying a label (a second network interface, a container bridge such as 172.17.0.1) no longer fail label writes. The variance analysis no longer requests removing addresses of assets that carry the label through a modelled address, unless another asset carrying the label holds them too; the firewall writer lets addresses no IP criterion holds leave the label with assets that no longer match it after the write and only fails the task, naming the addresses and assets, for assets that still carry the label
- README: the build status badge works again; it pointed to the workflow by its former name "Build" and showed nothing since the workflow was renamed; it now refers to the workflow file `test-install.yml` and links to its runs (#5872)
- modelling fix: leaving the modelling page while a ticket update of a connection is being processed no longer queries the ticket with the API role of the next page, which logged "field 'ext_request' not found"; ticket updates that arrive after the page was left are ignored (#5968)

- middleware REST API: users with the role `requester` may call `POST /api/workflow/createTicket` (so far admin only); the requester of the new ticket is the caller from the JWT, who is also stored as `actualRequester` (DN, else user name) in the additional info of the ticket next to the freely chosen `requestorName` / `requestorId`; unless each of them that is given names the caller itself (user name or DN), the requester display (ticket list and dialog, reports, notification emails, `getTicket.requesterName`) appends the creating user as `name (id) [login]`. A caller who is not admin gets the configured API ticket initial state only if it lies in the phase a request starts in, else the start state of that phase, and gets 400 while `access` is not an available task type. `getTicketStatus` and `getTicket` are also open to requesters, but only for tickets they requested themselves, and with a visibility based workflow only with the parts the request view shows them; other tickets answer 404 like an unknown `ticketId`. Approver, planner, implementer and reviewer still get 403 (#5863)
- workflow REST API: `createTicket` changes the members of existing Flow address and service groups (NET-4031, NET-4032, #5755)
  - new optional `predicate` on `addressGroups` and `serviceGroups` entries (default `create`); `modify` takes the positive id of an existing Flow group and only the change: `addMemberIds` (positive ids: existing Flow objects, negative ids: objects described in the same request) and `removeMemberIds` (Flow object ids of current members); `memberIds` stays for `create` and is rejected with `modify`
  - adding a current member and removing a non-member are ignored, so a retried request gives the same result; an id in both lists, a request that then changes nothing and a request that would remove all members are rejected
  - the result is a `group_modify` request task with `unchanged`, `create` and `delete` member elements; an optional `name` must match the group, `delete` is not implemented yet
  - `rules` may be empty when the request modifies at least one group
  - a group that is hidden from the request module or removed cannot be modified
  - the action "Create flow" stores a `group_modify` as new Flow group: every live access that uses the old group gets a new version with the new group (state requested, same owner), request elements of the same run that name the old group by id use the new group, and the old group is no longer offered in the request module. The Hasura role `middleware-server` may now update `show_in_request_module` of Flow groups
  - if a Flow group already has exactly the members after the change, "Create flow" uses it only if it has the same name, e.g. when a change is undone, and offers it again if it was hidden or removed (new mutations `restoreFlowNwGroup`, `restoreFlowSvcGroup`); a group of another name is not taken over, the change is refused (`flow_creation_group_matches_other_group`)
  - known limitation: an object that an access uses directly and through the changed group is dropped from the new access version when the change removes it from the group, because the Flow DB does not keep direct members apart (#6005)
  - with `options.sortTasks` and task splitting, the remove half of a split `group_modify` keeps the added members as `unchanged`, so both halves list the complete member list
  - fix: when a ticket is saved, the members of a group task no longer stand in for the task's own request entity, so access elements keep their link to the object task of a new member
- integration test of the AI MCP server: every logged-in check (tools/list directly and through Apache, the online help) now runs as test user user2 with the temporary role reporter instead of the admin. The admin password file `ui_admin_pwd` is written only on a new install, so the test failed with HTTP 400 on upgraded systems whose admin password had been changed (#5975)
- workflow: new device specific setting `ignoreInWorkflows` (bool, default false; global, device type, management and gateway) that leaves a management or gateway out of all workflows while it is still imported and shown in reports and compliance (#5966)
  - not offered in the management and gateway selection of request tasks and implementation tasks (including the management and gateway editors of the planning views); one already stored in an open task stays selectable; gateways ignored in workflows are dropped from path analysis results (UI, auto plan and REST `resolvePathDevices`), and a comment on the request task names those dropped
  - gets no new implementation task (access, rule and object tasks via `ImplTaskManagementResolver`), no rerouting to an external ticket system, no requests of the modelling variance analysis and no delete ticket from reports; recertification and tasks of open tickets are unchanged
  - the modelling variance analysis does not compare with managements ignored in workflows at all: they are left out of the variance analysis report and of the variance state of the connections as well; all other reports and compliance are unchanged
  - Hasura: the workflow roles (requester, approver, planner, implementer, reviewer) may read this one setting and the settings nodes of their visible managements and gateways; the variance analysis roles may read it as well
- UI: themes with corporate design colours replace the colour scheme of the navigation bar
  - settings > defaults: six themes (FWO default, Graphite, Petrol, Violet, Night and The Ominous as dark themes); primary colour, navigation, headings, page background and table headers/bars adjustable, with live preview only for the admin until saved and a WCAG contrast hint below each hard-to-read colour
  - saved themes apply to all open sessions without reload; the help pages use the same theme
  - new global config keys `uiTheme`, `uiThemeBrand`, `uiThemeNav`, `uiThemeHeading`, `uiThemePageBg`, `uiThemeTableHead`; the upgrade removes `colorScheme` (a green, red or purple scheme becomes the default theme)
  - the default heading colour is darker (#2684be) to reach 3:1 contrast on the page background
  - new switch "eye-friendly status colours" (global config key `uiThemeSoftColors`, default off): green, yellow, red and blue buttons, badges, status markers and marked table rows are shown as a tinted area with coloured border and text instead of a full fill; save buttons, alerts, progress bars and the zone matrix keep their colours
  - status badges use `bg-*` instead of `text-bg-*`, so their text follows the theme; marked table rows (`table-*`) follow the theme in the eye-friendly mode
- dependencies: update NuGet packages (`AGUI.*` to 1.0.1, AngleSharp to 1.11.1, Anthropic to 13.20.0, Google.GenAI to 1.28.0, IPNetwork2 to 5.0.2, MailKit to 5.1.0, `Microsoft.AspNetCore.*` to 10.0.16, Microsoft.AspNetCore.Http and Microsoft.AspNetCore.WebUtilities to 2.3.15, Microsoft.Extensions.AI and Microsoft.Extensions.AI.OpenAI to 10.11.1, Microsoft.NET.Test.Sdk to 18.13.0, MimeKit to 5.1.0, `ModelContextProtocol.*` to 2.4.1, NUnit3TestAdapter to 6.4.0, OllamaSharp to 5.5.2, PuppeteerSharp to 26.1.0, Quartz to 4.10.0, Scalar.AspNetCore to 3.5.0, SonarAnalyzer.CSharp to 10.38.0.16364)
- dependencies: pin Microsoft.Bcl.Cryptography and Microsoft.Extensions.Validation to 10.0.16 (clears the NuGet advisories for CVE-2026-128145, CVE-2026-136568); the fix also needs the host's .NET runtime at 10.0.16 or later, which the installer now enforces (`dotnet_min_runtime_version`, #5692)
- dependencies: update NuGet packages (Microsoft.Agents.AI to 1.28.0, SoPro.FancyTable to 1.8.0)
- dependencies: update NuGet packages (Anthropic to 13.21.0, Microsoft.Agents.AI to 1.29.0, Microsoft.Extensions.AI and Microsoft.Extensions.AI.OpenAI to 11.1.0, OllamaSharp to 5.5.3)
- flow sync: the objects that keep rules out of the flow data are listed and can be mapped right away (#5181, #5848, #5881)
  - Settings > Flow > Network, Service and Time Objects: a table of the objects without flow object per management, also those that can be mapped and that no rule uses yet (they are needed for future rules and flow requests), most blocked rules first, with reason, number of blocked rules, number of rules only this object blocks, status ("not mapped", "mapped, rules follow with the next flow sync", "cannot be mapped") and the blocked rules; objects that cannot be mapped and objects that block no rule can be hidden; all blocking objects of a skipped rule are listed, also members of groups, not only the first one found
  - "Assign to existing" maps the object to an existing custom object with matching technical data (for services the same protocol); "Create new" opens the custom object dialog with the object selected for its management and its name, and objects with the same name and technical data in other managements selected as suggestions; time objects without start and end can now be mapped as well
  - new list of the custom objects per page with their mapped objects per management; "Mappings" shows which object leads in each management (flow_active, gives the name), and lets the admin choose another leading object or remove a wrong mapping; removing it also resets the flow access of the rules and the flow group of the groups that use the object (directly or through a group), so the next sync blocks them until the object is mapped again; if a reset group was the leading one and exactly one other group of that management stays mapped to the flow group, that one becomes leading (several stay a duplicate to resolve)
  - duplicate objects: one "Make leading" button per object instead of select and save
  - the page and section titles name the kind of object (e.g. "Flow Network Objects", "Network Objects without Flow Object", "Duplicate Network Objects", "Custom Flow Network Objects", "All Flow Network Objects"); dialogs label the name and the technical data of an object (e.g. "Name", "Port and Protocol") instead of showing both in one line, and columns that combine them say so in their title
  - catalog of all flow objects and flow groups: shown without searching first; "Mappings" shows the mapped objects or groups per management and lets the admin choose another leading one; a sortable column shows in how many and which managements a flow object is mapped, and a filter lists the flow objects missing in a management (e.g. two custom objects created for the same service of two firewalls that should be alike)
  - above the list, the page shows for which managements an update waits or runs, and when the last one finished or failed; once it finished, the page reloads; a failed check of the progress is retried
  - after a mapping (also when resolving duplicates), the affected managements are synchronized again once no mapping was saved for 2 minutes, at the latest 10 minutes after the first one, also if the flow sync after imports is off; "Update flow data now" starts the sync of all managements at once; with the flow sync enabled, every management is synchronized once after the middleware starts; while it is off (`flowSyncSleepTime` 0), the object pages say so, and the help text of the setting no longer claims that 0 disables the job
  - alert per management (code 91, source flowSync) with the number of blocked rules and objects and the 5 objects blocking the most rules, written only when this changes; it replaces the previous one, and is acknowledged when no rule is blocked any more; replaces the info entry under Monitoring > All
  - middleware log: start and end of each run and of each management with its duration and whether it was requested in Settings > Flow; one summary line per management (info), one line per object with example rules (debug)
  - database: new tables flow.sync_skip_cause, flow.sync_skip_cause_rule, flow.sync_request and flow.sync_status
- workflow fix: an implementation task stays within the management of its request task, i.e. that management with its
  super- and sub-managements; before, the path analysis could add gateways of other managements, e.g. the Guardicore
  dummy gateway for a Check Point access task from the modelling. Request tasks without management are not limited
  - "Create implementation tasks": the algorithms "For each device" and "First device" select among the gateways of that
    management, and the other algorithms and the selection of "all" devices keep only those; without such a gateway, one
    implementation task without gateway is created
  - a gateway of another management entered individually in the request gets no implementation task, but an alert
  - the path analysis button creates implementation tasks only on the found gateways of that management, and the path
    analysis action "write to device list" writes only those to the device list of the request task
  - a planner cannot add an implementation task outside of it or move one there (error E8021); without visibility of the
    managements the check is left to the provisioning
  - the provisioning writes no implementation task outside of it, also of tickets created before the upgrade, but reports
    it with an alert and waits for a person; this is checked again right before each firewall write, so a request queued
    before the upgrade, a retried request or a task changed since is not written either
- Check Point importer: ICMPv6 services get protocol 58 and SCTP services protocol 132; before, both were imported without protocol (#5181)
  - SCTP services with ports now reach the flow data automatically; ICMPv6 services can be mapped manually under Settings > Flow > Service Objects
  - the first import after the upgrade reports the existing ICMPv6 and SCTP services of each Check Point management as changed once
- installer: enforce a minimum .NET runtime (`dotnet_min_runtime_version`, currently 10.0.16, the .NET 10.0.16 security release) for middleware, UI and the AI services on install and upgrade (#5692). A host runtime below it is upgraded through apt/dnf, otherwise the installation stops with instructions (`dotnet_runtime_upgrade_below_minimum=false` never upgrades, `dotnet_runtime_allow_below_minimum=true` only warns). Middleware, UI and AI processes still running on an older runtime are restarted, also on a later run.
- flow sync fix: a network or service group whose members changed (e.g. a member got another IP address) is mapped to the flow group of its current members; before, it kept its old flow group, every new rule using it stayed out of the flow data, and Settings > Flow listed it as "Group without flow group although all members resolve". If the group then shares its flow group with other groups of the management, it is not leading there and the sync logs a warning, so that the leading group can be checked (#5989)
  - mapped groups whose flow group still matches are not written again; flow accesses of rules that are already in the flow data keep the old flow group
- Settings > Flow, "Create new" for an object without flow object: the selected objects come first in the table of their management, and for a service only services with its protocol are listed. The top of the dialog names the object it was opened for and, for a service, the protocol filter; that object is marked "source object" and stays selected (#5989)
- Workflow review: the firewall write reads the uid of every rule it creates, changes or deletes from the answer of the firewall and stores it in the implementation task (#5980)
  - new column `additional_info` (JSON object of strings) of `request.impltask`, key `ImplementedRuleUids`; written only by the middleware
  - the list view of the review phase shows the uids as the left column of the table; tasks implemented manually or before the upgrade show none

## 10.2.0 - 09.12.2026

- new AI MCP tools `list_help_pages` and `get_help_page` (read-only, every FWO user role): list the pages of the online help and return a page as Markdown in the requested language, with its texts (including customized texts, English where the language has none) read from the API with the JWT of the caller. The help pages of the UI are embedded into the MCP server when it is built, so the installer copies them to the middleware host (`HelpPages` next to `FWO.Ai.Mcp`). The agent instructions point the AI to the online help for questions on how to use FWO
- AI chat: every run names the page of the UI the user is on (AG-UI `forwardedProps.page`, path without query and fragment, at most 128 characters of letters, digits and `/-_.`, other values are refused). The AI harness appends a note naming it (`<ui_page>…</ui_page>`) to the new user message, which stays in the conversation, so the user can ask about "this page" and the model knows the page of every message
- AI chat: every run names the language the user has chosen in the UI (AG-UI `forwardedProps.language`). The AI harness passes it to the agent instructions (MCP prompt `fwo_agent_instructions`, new optional argument `language`), so the AI answers in it unless the user writes in another language
- CI: the version gate refresh no longer fails for pull requests whose gate run is older than 30 days, which GitHub no longer re-runs; a draft is only logged, any other pull request is named in a warning (#5866)
  - "Require branches to be up to date before merging" is now a required setting for `develop`, see documentation/developer-docs/github/version-gate-workflow.md
- post-quantum cryptography, phase 1 (#5896), see `documentation/cryptography.md`
  - the FWO web endpoints (UI, API, middleware) prefer the hybrid post-quantum TLS key exchange `X25519MLKEM768` on hosts whose OpenSSL offers it (OpenSSL >= 3.5, e.g. Debian 13); clients without it and hosts with older OpenSSL keep the classical key exchange. Switch: `apache_tls_hybrid_pq_key_exchange` (default true), group list: `tls_hybrid_pq_groups`; on Red Hat / Rocky the list replaces the groups of the crypto policy for Apache
  - LDAPS: slapd built with OpenSSL (Red Hat / Rocky) gets the same group list as `olcTLSECName` where OpenSSL >= 3.5, set and checked on every installer run (switch: `openldap_tls_hybrid_pq_key_exchange`, default true); a changed `tls_hybrid_pq_groups` is applied with the next run (FWO remembers the value it applied last); an `olcTLSECName` set by an administrator is left alone; slapd built with GnuTLS (Debian / Ubuntu) is unchanged
  - new opt-in `tls_crypto_policy_pq` (default false, Red Hat / Rocky only): adds the module `PQ` to the system wide crypto policy, so that the FWO clients (importer, middleware, UI, AI servers) offer the hybrid key exchange as well; never removed again by the installer, FIPS policies are left alone
  - the JWT signing key is an RSA key of at least `jwt_rsa_key_size` (3072) bits; the upgrade replaces a smaller key (all installations before 10.2 have RSA-2048) and its public key, so all users log in again after the upgrade. In distributed installations the API and UI hosts now copy the JWT public key from the middleware host on every installer run
  - the public JWT key is now derived again whenever it does not belong to the private key
- modelling rule report fix: the rules of an owner (`get_rulebase_for_owner`) now also contain rules whose source or destination is a plain host or network (no group) in a network of the owner, also when it is negated; so far only group members were matched, as the importer writes objgrp_flat rows for groups only. The unused device-level function `get_rules_for_owner(device, integer)` and its Hasura computed field on `device` are removed; the computed field `get_rules_for_owner` of `rulebase` stays
- workflow task list views: implementation tasks show their groups and objects like request tasks (groups resolved into one row per member, one IP per row)
  - the column order of the list views is configurable: an admin default per phase in Settings > Customizing (button next to the display mode of each phase with the list view selected; all phases stored in the new setting `reqTaskListColumns`; popup per table offering only the columns the table can show in the phase, also defining the columns hidden in the implementation task only view); users can still move the columns by drag and drop, but this order is not saved

## 10.1.0 - 08.12.2026
- request workflow: the new ticket action "Refresh request snapshots" (`RefreshRequestSnapshots`) explicitly refreshes ticket-local request snapshots from referenced object tasks
  - when both are ticket actions on the same automatic event, give refresh the lower sort order in the same state; before request-task-scoped creation refresh the ticket in an earlier state, and when offered as buttons trigger refresh first
  - installation and upgrade provide the action but do not attach it to a state or alter existing workflow assignments
- new AI MCP server (service `fworch-ai-mcp`, endpoint `/mcp` on the middleware host): offers FWO tools and prompts to MCP clients such as Claude Code or Codex, limited to what the roles of the calling user allow
- new AI harness (service `fworch-ai-harness`, endpoint `/agui`): runs an AI agent (Ollama, OpenAI, Anthropic or Google) on the MCP tools over AG-UI with the rights of the calling user; tools that change data need the user's confirmation
- both AI servers are installed by default on the middleware host; skip them with `install_ai_server=no`
- the AI servers log to `/var/log/fworch/ai-mcp.log` and `/var/log/fworch/ai-harness.log`, rotated like the audit and alert logs
- modelling: new button to let an AI assess the functional reason of a connection, an interface description or the reason of an interface usage (genuine, insufficient, not genuine), with questions to the requester and a proposal; activate it in the AI settings (`aiReasonCheck`)
- new settings page `Settings > AI settings` (admin, auditor read-only) for AI provider, model, endpoint, API key and agent loop limits; replaces the environment variables `Harness__Provider__*` and `Harness__Agent__*`
- the API key is stored as a credential; a credential the AI settings use cannot be deleted
- the AI harness reads its settings with the new technical LDAP user and role `ai-harness`, which may only read these settings and the credential they reference
- changes of the AI settings apply at once without a restart: after an admin saved them, or the credential they reference, the UI asks the AI harness to read them (new admin-only endpoint `POST /agui/settings/refresh`) and shows how the harness applied them; the harness still reads them every `ai_harness_settings_refresh_seconds` (default 30), e.g. for changes made in other ways or when the UI could not reach it
- the AI harness can log in at an OpenAI compatible server with OAuth 2.0 (client credentials) instead of an API key: new AI settings `aiAuthMethod` and `aiTokenUrl`, client id and secret are stored as credential; the access token is kept until shortly before it expires and renewed once if the server refuses it
- the Azure logins of the autodiscovery and of the firewall write library use the same new OAuth 2.0 client of FWO.Basics. The Entra ID login of the Azure firewall write client always checks the certificate of the token endpoint, also with `fwWriteCheckCertificates` switched off, so that the client secret is only sent to Entra ID; behind a TLS-inspecting proxy its CA must be in the trust store of the host, otherwise the login fails after the upgrade
- middleware: refuses to start if `middleware_native_uri` binds plain http to anything but `localhost` or a loopback address, as every caller sends its JWT to this listener; it logs the reason and exits with code 78; the installer binds it to loopback, so only installations that set `middleware_native_listener_address` or `middleware_native_uri` to another address or host name are affected
- the AI settings switch the AI functions chat (`aiChat`) and reason check (`aiReasonCheck`, moved from the modelling settings) on and off, both off by default; the AI harness refuses runs of a function that is switched off, also from clients other than the UI
- the AI settings can add HTTP headers to every request to the AI provider (`aiCustomHeaders`, JSON array of name and value, e.g. the profile name an API gateway in front of the model expects); not sent to the token URL, stored in plain text, so headers carrying credentials (`Authorization`, `x-api-key`, ...) or framing the message (`Host`, `Content-Type`, ...) are refused
- the AI settings limit each AI function to roles selected in a dropdown (`aiChatRoles`, `aiReasonCheckRoles`, every user if none is selected); the UI hides the function from other users and the AI harness refuses their runs, checking the roles of the user's JWT
- new AI chat in the UI: a navigation bar button opens a resizable panel docked on the right over every page, minimizes it and shows a badge for a running answer, a new answer or pending approvals; answers stream as plain text, tool calls (at most 2 in parallel) that change data need the approval of the user, the conversation lasts until reload, logout or "New Chat"; the footer messages are shown left of the open panel; online help page `/help/ai`
- "Cancel" in the AI chat discards the step the AI is working on: the AI harness gets a stop request (`POST /agui/stop`, own runs of the user only), cancels the model request at once and ends the run with what it finished, so the question and the tool calls that ran stay in the conversation, with a note for the model that the user stopped the answer; a running tool call gets `Harness__ToolStopGraceSeconds` (default 5) to finish, then it is cancelled through MCP
- AI chat: a run has no fixed time limit; the UI ends it only once the AI harness sent nothing for 60 seconds. While its agent sends nothing for 15 seconds (e.g. while a tool runs or the model reads a long conversation), the harness sends a keep-alive event (AG-UI `CUSTOM` event `keepalive`), so a slow model does not end the run; how long a request to the model may take is bounded by the request timeout of the AI settings (`aiRequestTimeoutSeconds`, default 600)
- AI harness: a streamed answer of the AI provider that holds an error (e.g. an API gateway refusing the request in an event of the stream) or ends without content and without finish reason (e.g. a page or JSON document an API gateway sent with HTTP 200 instead of an event stream) fails the run instead of ending it silently without answer; the AI chat and the reason check show that the AI provider sent no usable answer (E9045), and the harness log names the error text of the provider or, for an OpenAI compatible server, the status, content type and start of the answer
- new AI setting reasoning effort (`aiReasoningEffort`: provider default, none, low, medium, high, extra high) for every request to the AI provider (chat, reason check, summary of a long conversation); the provider default sends nothing. Set it to none for models behind an OpenAI compatible endpoint that refuse the tools of the chat together with reasoning on `/v1/chat/completions`, or use the Responses API. Not every model supports every value (many OpenAI models refuse none or extra high); an unsupported value makes every request fail, and the harness log names the reason of the provider
- new AI provider `OpenAiResponses` ("OpenAI (Responses)"): OpenAI or an OpenAI compatible server with the Responses API (`/v1/responses`) instead of the Chat Completions API of the provider `OpenAi` (now shown as "OpenAI (Chat Completions)"); the answers are not stored at the provider (`store: false`), every request carries the whole history, and the encrypted reasoning of a reasoning model is requested and sent back between the tool calls of a turn. OAuth 2.0, additional headers and the error log work as for `OpenAi`; errors the Responses API reports in the stream (`error`, `response.failed`) and an incomplete answer (`response.incomplete`, e.g. at `max_output_tokens` or a content filter) fail the run with E9045 and their text, or the reason why the model stopped, in the harness log. Timestamps with fractional seconds (`created_at`, `completed_at`), as some OpenAI compatible gateways send them, are rounded down to whole seconds, since the OpenAI SDK otherwise fails on the first event
- AI reason check: the verdict is shown as badge in the language of the user, as soon as the AI has written it; the English verdict line the AI writes for the UI to read is not shown
- API contract change (bug fix): `requesterName` of `POST /api/workflow/getTicket` now returns the requestor delivered with createTicket ("name (id)", or whichever of both was given), as the ticket dialog shows it, and the user name of the requester only for tickets without such a requestor. Example: a ticket created by the technical user `svc_api` with requestorName "Jane" and requestorId "J42" now returns "Jane (J42)" instead of "svc_api". Integrations that map the requester to FWO users use `requesterDn`, which still holds the stored requester.
- flow integration: new setting "Time object bounds" (`time_object_bounds` in `reqFlowIntegration`) for firewalls that do not support a start time; `start_and_end` (default) keeps the behaviour, `end_only` defines flow time objects by their end date only
  - the start date is neither asked for in the request and approval dialogs nor taken over into the Flow DB; picking a time object takes over only its end date
  - existing time objects with a start date stay valid and selectable; only their end date applies, so the restriction is effective from the implementation on, and the flow creation stores a new end-only time object for it
  - a flow-relevant task or time element with a start date but no end date is refused when the flow is created, nothing is written; requests without any time bound are still accepted
  - upgrade: no migration; a missing `time_object_bounds` value falls back to `start_and_end`, existing flow time objects keep their start date and hash
- importer fix (FortiManager): NAT policies with an Internet Service (ISDB) object as source or destination no longer make the import fail with `rulesWithEmptySrcOrDst`; their NAT rules now contain the Internet Service objects like the access rule does (#5903)
- Guardicore: align importer, firewall write and provisioning scripts with the Centra API v4 (#5900)
  - importer and firewall write read all criteria of a label (`criteria_limit`); before, the label list cut them off at 128, and writing such a label deleted the rest. A label read incompletely is not written, the importer warns
  - deleted assets are no longer imported as asset groups nor assigned App labels; label groups are imported in their published version, a never published one empty
  - rules created but not yet published are not imported, rules with an unpublished change or deletion are imported with a warning; rules are ordered by creation time within a rulebase; a rule without protocols has TCP and UDP; network profile and worksite are named in the rule comment
  - the Authenticate sections are imported, as rulebases "01a Override Authenticate" and "04a Authenticate"; the names (and uids) of the other rulebases stay as they are
  - upgrade note: on the first import of each Guardicore management after the upgrade, rules whose position changes by the new order by creation time are recorded once as moved
  - firewall write: publishes only the rulesets the task changed and names the revision number; a rule deleted but not yet published counts as absent; a rule differing only in excluded ports, ICMP matches, network profile, attributes or scope is replaced; after a failed task a replaced rule is reverted to its published version (one with unpublished changes is written back in edit format); labels with compound criteria fail with a clear message; label changes are not undone when a task fails

## 10.0.1 - 04.12.2026

- workflow fix: the source and destination zones of the task lists were empty for the workflow roles, which may not read the zone matrix; the middleware now resolves them against the designated zone matrix (#5905); requesters do not see these zones
  - elements without an address of their own now show the zones of the addresses they stand for: references to object and group tasks of the ticket, groups requested in the ticket by name, and existing groups such as app roles or network areas that are not changed in the ticket; the latter are resolved through the Flow catalog (only groups visible in the request module)
  - API: new middleware endpoint `POST /api/Compliance/designatedZoneMatrix/resolveAddressZones` (roles admin, auditor, approver, planner, implementer and reviewer, not requester, as the answers narrow down the zone boundaries; expensive rate limit; at most 500 address blocks; paged with `options.limit`/`options.offset` and `X-Has-More`); it returns the id and name of the zones each address block lies in, not their ranges
  - clean-zone task bundling uses the designated zone matrix as well, the same zones the task lists show, including those of such group elements, instead of the first matrix of a policy selected in the bundle action; the policy selection is removed, a stored `policy_id` is ignored and dropped when the action is saved again
  - clean zones can only be switched on while a designated zone matrix is set, otherwise the bundle action shows a warning; with clean zones on and no designated zone matrix no tasks are bundled and a workflow alert is raised (once while it is open)
- workflow fix: the conditional auto-forward with policy check no longer decides for the whole ticket at the scopes request task, approval and implementation task (#5869)
  - the related request task decides together with the request tasks bundled with it, so a compliant access task is no longer forwarded to the "not compliant" state because another task of the ticket violates a policy; at scope ticket, all access tasks still have to be compliant
  - the check result label is stored per request task with its own result
  - request tasks that request no rule (groups, objects, deletions, new interfaces) count as compliant; deciding tasks that are only deletions now pass the check (before: not compliant); generic tasks and requested rules without source, destination or service cannot be checked and count as not compliant
- installer: the database records which upgrade scripts were applied (table `db_upgrade_history`) and each installer run (table `installation_history`), both internal and not exposed through the API (#5838)
  - an upgrade also finds the upgrade scripts that are older than the installed version but were never applied, e.g. a script `develop` added below the version of a feature branch; test installations (`testkeys`) run them in version order, other installations list them in a warning until they are run or recorded as `skipped`, see `db_upgrade_run_missed_scripts` in documentation/installer/server-upgrade.md
  - each row stores the sha256 of its script file; an upgrade also finds older scripts whose file changed since they were applied and treats them like missed ones (run again on test installations, warning otherwise)
  - upgrade note: the first upgrade with tracking records every upgrade script older than the installed version as applied, as the installer assumed before; a script an installation already missed (e.g. `9.9.5.sql` on a feature branch installation of 10.0.0) still has to be run once by hand

## 10.0.0 - 30.10.2026
- database: add schema labelling for generic key/value labels (e.g. Guardicore labels, app roles, stages) as the
  basis of the Guardicore integration (issue #4949): label keys and values, a label change history
  (label_change_event, referencing import, ticket and connection) and label assignments to rules (source,
  destination, whole rule), connections (source, destination, whole connection), owner networks and access flows
- database: assignments keep their history - an assignment is closed by a removal event instead of being deleted,
  and only one active assignment per object and label is allowed
- database: add columns rule_src_labels and rule_dst_labels (jsonb) to firewall.rule for the labels of an imported rule
- api: track the labelling tables in Hasura with read access for auditor, importer and middleware-server and write
  access (no delete) for importer (labels, change events, rule assignments) and middleware-server
- importer: new module for Akamai Guardicore Segmentation (device types Guardicore Management / Guardicore Gateway,
  REST, issue #4945). Labels become network object groups of their IP addresses (IP criteria plus the IPs of the
  assets carrying the label), ANDed labels of a rule side become groups of the intersection of their IP addresses.
  Rules are split into chained rulebases named "<section number> <section> <ruleset>" so that their alphabetical
  order matches the Guardicore section order (override allow, override alert, override block, allow, alert, block).
  Services are built from protocols, ports, port ranges, excluded ports and ICMP matches; a protocol unknown to the
  importer becomes a service of that name without protocol number, so that the rule is kept. Rule side fields that
  cannot be expressed as addresses (e.g. processes, domains, user groups) become empty placeholder groups
  "Unsupported: <field>" instead of turning the side into "any". Paging follows the total the API reports, so a page
  size capped by the API does not truncate the lists, and the host CA bundle is used for the certificate check
- importer: the main loop imports every management with an importer module or a config URI instead of a fixed list of
  device types; Generic Firewall managements only with a config file or URI, and Check Point MDS managements are left
  to the import of their domains
- importer: create a dummy FWO gateway when importing a Guardicore management without a registered gateway.
  Guardicore enforces policies on hosts; this record only groups policy links and rule assignments in FWO.
  Existing gateways are reused. Deploy both the importer changes and Hasura metadata to enable registration
- importer: the normalized config takes an optional list of labels (key, value) that is upserted into
  labelling.label_key / labelling.label_value on every import
- importer, middleware: rules carry the labels of their source and destination in rule_src_labels / rule_dst_labels as
  list of ORed AND-groups [{"label-key": "label-value", ...}, ...], several values of one key in a group as array of
  values, null without labels (issue #5531); the groups are written sorted, and the normalized config of the
  middleware returns them, so that unchanged labels are not reported as rule changes
- database: the source and destination label assignments of rules and connections get the AND-group number and_group
  (part of the primary key and of the active unique index), so that the tables keep the ORed AND-groups (issue #5549)
- importer: the label assignment tables are the authoritative source of rule labels (rule_src_labels / rule_dst_labels
  are a copy). Every inserted rule version gets its assignments in labelling.rule_source_label /
  rule_destination_label, the assignments of removed rule versions are closed; one label change event per import
  (with import control id, origin import) covers all of them. Label values used by rules only are upserted as well
- app data import: app servers may carry labels ("labels": [{"label_key": "stage", "label_value": "prod"}]), written
  into labelling.owner_network_label. Missing labels leave the labels of the app server untouched, an empty list
  removes them; deleted app servers lose their labels, reactivated ones get the imported labels again. Unknown keys
  and values are created as imported; the keys AppRole and AppZone, several values of a single value key, more than
  50 labels per app server and keys/values longer than 100/250 characters are rejected with a log entry. All label
  changes of an import run share one label change event of the import control of the run, and a label change counts
  as change of the owner (changelog_owner)
- scripts: the app data csv helpers read app server labels from csv columns named "label:<key>"
- reporting: rule-based reports (rules, resolved / technical rules, unused rules, NAT rules, recertification, app rules
  and all change reports) show the labels of the rules in html, pdf, csv, json and the UI (issue #5550). Global
  settings under Settings - Labels: display of source / destination labels (own columns as default, instead of
  the label objects - the groups an importer built from the labels of the side - in their cell, together with the
  objects in one cell, or objects only) and showing the rule-level labels (labelling.rule_label, e.g. App).
  Labels of a group are joined with AND, groups with OR, json keeps the group structure. Rule-level
  labels are those active at the report time (via the import ids of their change events), in change reports those
  before / after the change. Label columns and fields only appear if a rule of the report has such labels, so reports
  without labels stay unchanged
- labelling: App label (issue #5551). The CMDB is the master: every rule and every app server gets the App label of
  its owner, the value being the external app id (app_id_external); Guardicore has to use the same key and values.
  The key name is a global setting (appLabelKey, default App, under Settings - Labels; empty switches App
  labels off). The key is kept imported, global and multi-valued, also if it was created before by an importer
  - rules: the rule owner mapping keeps labelling.rule_label in line with the active rule_owner rows of the
    configured mapping source, in full and incremental runs. The changes are stamped with the current relevant import
    of the management of the rule (its last successful import with changes, or that of its super-manager if newer),
    one label change event per import, so that rule reports show them right away; rules of managements without such
    an import get the import control id of the run. The first run of the middleware process, the one after a failed
    sync and the first one after the App key changed compare all rules, which also fills the App labels of the existing
    mappings after the upgrade. Every row of labelling.rule_label names its writer (label_source, app_sync for these
    App labels, import for the importer, which the API holds to its own rows); the sync closes only its own rows, so
    labels of a former App key are closed, without App key all of them, while labels of other writers are kept. Owners without app id are skipped. A changed app id saved in the owner
    settings is recorded as owner change (owner import with changelog entry), so the next incremental mapping run
    gives the rules of the owner the new App label
  - app servers: the app data import gives all active app servers of an imported owner the App label of the owner
    and closes other App labels; at the end of every run it does the same for the active owners that were not part of
    the import files (e.g. created in the UI), which also fills their App labels after the upgrade. App servers saved
    in the UI (by admins) and the app servers of an owner saved in the owner settings get it as well. Saving a changed
    App key closes the App labels of the app servers under the former key and assigns those of the new key
  - csv upload of app servers (Settings - App Data Import): optional header columns label:<key> import labels of the
    app servers with the rules of the app data import (rejections are shown as warnings), and the App label of the
    owners is assigned once per owner after the upload; the whole upload shares one label change event The App key is rejected in
    the labels of imported app servers, and imported labels never close the App label
- modelling: labels as source and destination of connections, interfaces and common services (issue #5552), while
  label-based modelling is switched on. A side may hold objects, labels or both; labels form AND-groups, the
  groups and the objects of a side are ORed. Labels of AppRole and AppZone are not offered, App labels only of
  own apps (also enforced by Hasura via the owner of the App label value, label_value.owner_id, and the relationship
  label_key.app_label_key_configs, which restrict only labels of the key stored in config entry appLabelKey; its
  default App is now stored on install and upgrade); App labels without owner (e.g. of a deleted app) are not offered,
  not even to admins. Changes are stored in
  labelling.connection_source_label / connection_destination_label with the AND-group number and recorded as
  label_change_event (origin UI, actor, actor_id of the uiuser, connection) and in the connection history. Connections using an interface
  show the labels of the interface side; while label-based modelling is off, assigned labels are shown read-only.
  The connection overview lists the labels of each side
- api: modeller may read, add and close the labels of connections of own apps and write UI label change events;
  recertifier may read connection labels. Hasura presets actor_id of a modeller's change event from the session, and a
  modeller adds and closes label assignments only with an own change event from the UI, closes only active ones, adds
  no AppRole / AppZone labels and adds labels only while label-based modelling is switched on
- modelling: configurable label modelling mode (labelModellingMode, issue #5857, Settings - Labels). Standard (default):
  each label group of the own sides of a connection or interface contains the App label of the current app (recognized
  by its external app id in the configured value format), so labels only narrow down the hosts of the own app; a new
  group starts with that App label, which cannot be removed while the group holds other labels, and the side of a used
  interface belongs to the app of the interface. AppBoundSide: one side restricted to an app (the behaviour before).
  Common services are exempt. Saving (E9033 / E9032) and the Guardicore rule write check the same rule
  (ConnectionLabelRules, AppBoundLabels.IsGroupOfApp); connections that no longer fit after a switch are flagged by the
  variance status analysis (ConState LabelsNotFittingMode, shown in the connection table)
- guardicore: FWO maintains the App labels in Guardicore (issue #5877). The importer imports every asset as group
  "asset:<id>" with its addresses (before only assets named by rules). While label-based modelling is on, the variance
  analysis requests the App label of the owner (configured key and value format) on every Guardicore management before
  the rules: created if missing (also without assets, so that rules naming it can be written), changed if the addresses
  of the assets carrying it differ from those of the assets of the app servers, renamed from a former name or format
  (GrpType AppLabel, GrpName the external app id). The firewall write checks that the app is an owner of the request
  task and the label is its App label, reads the app servers of the owner from the database and the assets from the
  Guardicore asset list, and assigns the label statically to exactly the assets with an address among the app servers
  (static criteria id EQUALS asset id), without IP criteria; criteria FWO does not manage are written back. A plain group
  task can no longer write a label of the App key. For a deactivated app without remaining connections and interfaces
  the variance analysis requests deleting its App label after the rule deletions, if the firewall write may delete
  objects; the firewall write deletes the App label of deactivated apps only
- settings: new page Settings - Modelling - Labels with all label settings: label-based modelling and the format of the
  group label values (before under Settings - Modelling), key and value format of the App label (before under
  Settings - App Data Import) and the display of labels in rule-based reports (before under Settings - Reporting)
- modelling: global setting labelBasedModelling ("Label-based Modelling" under Settings - Labels, default off,
  issue #5553). It switches the selection of labels as source and destination in modelling (#5552) on; when off,
  labels already assigned to connections stay stored and are shown read-only, and reports keep showing imported
  labels. Which firewalls get label-based configurations is set by the device specific setting labelCreation
- modelling, firewall write: a connection or interface with labels needs one side restricted to an app, so that an app
  owner cannot open flows between the hosts of all apps (e.g. "OS: Windows" to "OS: Windows"): the side holds only app
  servers, app roles and label groups containing an App label (key appLabelKey), and no network areas or other groups.
  Saving checks it (E9032); the Guardicore writer checks it again for each rule (each label group of one side contains
  an App, AppRole or AppZone label, addresses count as restricted) and fails the task otherwise. Common services are
  exempt
- api: modeller, recertifier, reporter and reporter-viewall may read labelling.rule_label, label_value, label_key
  (reporter and recertifier only for the rules they see) and id / import id / time of label_change_event
- provisioning: Guardicore as firewall write target (issue #4946). Groups are written as dynamic IP labels:
  app roles, app zones and network areas as labels AppRole, AppZone and NetworkArea with their id string as value and
  one IP criterion per member (SUBNET with a CIDR block, RANGE with start-end); a group named "key: value" writes that
  label. New firewall write operations LabelWrite and LabelDelete (endpoint and template per device type like the
  other operations), all through REST API v4.0 except the login (v3.0 only). Every label is looked up by key and
  value first: a missing label is created; an existing one that differs from the target gets its criteria replaced by
  the bulk update (override=true, append=false), keeping its IP criteria inside the target and all criteria FWO does
  not manage, so repeated tasks write nothing twice. Static asset assignments of AppRole, AppZone and NetworkArea
  labels are removed when FWO writes the label (the assets inside the target keep it through the IP criteria), those
  of other labels are kept. Addresses to remove that no IP criterion holds (e.g. a further address of an asset that
  matches the label through another one) fail the task and are named, instead of being requested again after every
  import;
  label values are only deleted while fwWriteDeleteObjects is on, label keys never. Network objects exist only as
  criteria of the labels (object tasks write nothing), rules see below (#5785). The device specific
  setting labelCreation now decides where network objects and groups of Guardicore managements are implemented
- variance analysis: on Guardicore managements app roles, app zones and network areas are compared with their labels
  (imported as groups "key: value" with one member per CIDR block) by their addresses; missing labels are created,
  changed ones get their members added and removed, app role, app zone and network area labels requested for the owner
  whose modelled object does not exist any more (deleted or renamed) are deleted while fwWriteDeleteObjects is on. Network area labels are requested while the device specific setting
  modellingImplementNetworkAreaObjects is on; the device specific setting modellingCreateAppZones now switches the
  app zone requests per management. Host based firewall managements (Guardicore) are always analysed and requested,
  other managements still only while they have external management data
- settings: new device specific setting provisioningExcludedObjectTypes (Global to manager): modelling group types
  (AppRole, AppZone, NetworkArea, ServiceGroup) left out of the variance analysis and of provisioning; when writing,
  groups have the type of their label key or the type their request task names (additional info GrpType, set by the
  variance analysis and the modelling notifications), and the task of an excluded group is left out with its member
  objects. The type is not guessed from a prefix of the naming convention, which may be empty or start other names;
  a Guardicore group of unknown type is only written if it is named "key: value"
- settings: the global modelling setting modRolloutResolveServiceGroups becomes the device specific setting
  resolveServiceGroups (Global to manager, default on, issue #5787), so service groups can be resolved per device type
  and management. The upgrade keeps a switched off value as global value and removes the config entry. Managements
  that write labels (Guardicore) know no service groups: there the variance analysis always requests the services of
  service groups, the setting is not offered, and service group tasks that reach them in another way (e.g. createTicket
  API) are left out with a note instead of failing. All ports of a Guardicore rule apply to all its protocols, so a
  connection with services of different protocols is implemented as one rule per protocol; the variance analysis
  compares the connection with all its rules on such a management together
- variance analysis: on managements that write labels (Guardicore) the sources and destinations of rules are compared
  by label and by address: app roles, app zones, other groups and network areas implemented as labels
  (modellingImplementNetworkAreaObjects) by the name of their label ("AppRole: AR504711-001"), whose members the label
  variance analysis compares; app servers and network areas without label as one address set, so a range and its CIDR
  blocks are equal. Labels and addresses the connection does not have are surplus
- firewall write: Guardicore rules (#5785). Access, rule_modify and rule_delete tasks of modelled connections are
  written to the Allow section, one rule per protocol, as all ports of a Guardicore rule apply to all its protocols:
  ruleset = external app id of the owner of the connection, comment = connection marker (request task additional info
  ConnMarker, set by the variance analysis). As several roles can change the request task data, the write checks that
  the marker is exactly the configured marker (modModelledMarker, which may contain digits) followed by the ConnId of
  the request task and that the connection belongs to an owner of the request task, else the task fails; a marker is
  only found as a whole word, so a shortened marker matches no rule, and the variance analysis reads the markers of
  such managements the same way (a comment like "XFWOC12" names no connection). The client lists the Allow rules carrying the marker, replaces the rule of
  each protocol (PUT on the rule path) unless it already is as requested, creates missing ones, deletes the other rules
  of the connection (all of them for rule_delete; POST on .../rules/delete/<rule id>, as the API offers no DELETE for
  rules) and publishes a policy revision only after a change. Labels in the
  sides are named "key: value" and replaced by their ids; a missing label fails the task and is named. Addresses are
  written as CIDR subnets. New placeholders @@RULE_PORTS@@, @@RULE_PORT_RANGES@@ and the runtime placeholder
  @@RULE_ID@@; new shipped Guardicore operations RuleCreate, RuleDelete and Publish. Guardicore rules need no rule
  position (new vendor property NewRulesNeedPosition). If a task fails, the client undoes its rule changes before
  anything is published (created rules are deleted, replaced ones restored, deleted ones undeleted with their ids)
- labelling: configurable label values (issue #5821). New global settings appLabelValueFormat and
  groupLabelValueFormat (Settings - Labels) with the placeholders {name} and {id}, e.g. "{name} ({id})"
  for "App: Billing (APP-4711)" or "AppRole: FWO-Produktion (AR5003080-005)"; the default {id} keeps the bare id.
  {id} has to occur once, {name} at most once, and {id} must be delimited: not directly next to {name}, a letter, a
  digit, "-", "_" or "." (E5603), so that the id can be read back; a value longer than 250 characters gets a shortened
  name.
  - App labels: the values record their owner in the new column labelling.label_value.owner_id (only the middleware
    and admins write it; the upgrade fills it for existing App labels whose value is the app id of an owner). Hasura
    lets modellers assign only App labels of their editable owners by this column instead of the former relationship
    label_value.owners_by_app_id, which is removed. A changed format moves the App labels of the app servers on saving
    and those of the rules with the next run of the rule owner mapping (full sync); if the format contains the name, a
    renamed owner is recorded as owner change in the owner settings and in the app data import
  - app roles, app zones and network areas: their labels get the value in the configured format. An existing label is
    recognised by the id in its value (a value of the configured format by the id according to the format only, any
    other value as the whole value or by its last parentheses), so a label of a renamed group, of a former format or
    written by others stands for the group, but a name ending with the id of another group does not; the variance analysis then requests a
    rename (group task with additional info LabelName and FormerLabelName), and the Guardicore writer renames the label
    in place (PUT /api/v4.0/labels/<id> with key and value, criteria kept), so the rules keep it. Rule sides and
    obsolete labels are compared by this id as well. An access task names an app role whose label the analysis does
    not rename (one of another owner while only own objects are requested, or while app roles are excluded from
    provisioning) by its existing label, which keeps its former name until a request of its owner renames it. As the
    request task data can be changed by several roles, the writer only writes and renames labels whose LabelName and
    FormerLabelName stand for the group of the task (GrpName) by the configured format
- Guardicore rule positioning by app ruleset (issue #5829): new device specific positioning algorithm
  gcEndOfAppRulesetCommonSvc. The rulesets are named by the new device specific settings rulesetNameFormat (default
  "{id}", the bare app id; e.g. "Exchange (COM-1611)" for "{name} ({id})") and, for the rules of common services with this
  algorithm, commonServiceRulesetNameFormat (default "ComSvc {id}", e.g. "ComSvc COM-1611"), set per device type or
  management with the placeholders {name} and {id} of the app; Guardicore creates a missing ruleset with its first rule
  and appends new rules at its end. The firewall writer and the variance analysis read the formats with every task and
  analysis, so a change applies without restart. The variance analysis requests a connection again if one of its rules
  lies in another ruleset (e.g. after switching the algorithm or a format, renaming the app or turning the connection
  into a common service; compared ignoring case, as the writer does), and the writer moves the rules there by replacing
  them. The roles running the variance analysis may now read positioningAlgorithm and both formats, so that the analysis
  of a modeller uses the algorithm of the management. The importer orders the rulebases of a section with the rulesets of
  the common service format first, then alphabetically
- Guardicore importer and firewall write: the label and rule lists are paged with start_at/max_results as the Centra API
  v4.0 documents them, together with offset/limit for older releases; the importer fails instead of importing objects
  twice if a page repeats objects read before, i.e. the management ignores the paging parameters. A label of a rule
  side that is missing from the label list is named by the key and value the rule gives it instead of by its id
- variance analysis: on managements that write labels the connection marker is read from the rule comment (their rule
  name is the ruleset) and the rule owner prefilter, which needs the marker in the rule name, is not used; app roles and
  network areas implemented as labels are requested by their label name, other network areas by their networks;
  a connection is requested for such a management whenever it has no rule there, even if a gateway already implements
  it; changed and deleted connections get one task per connection, which writes all their rules. Rules of other sections
  than Allow (by the rulebase name the import gives them, "04 Allow <ruleset>") are not modelled even if they carry a
  marker, as FWO never writes them; the report of rules of deleted connections also finds the marker in the comment
- variance analysis: label-based connections (#5555). While label-based modelling is on, the AND-groups of the labels of a
  connection side are compared with the label groups of the rules of managements that write labels, by name as the
  Guardicore import names them (labels sorted and joined by " & ", e.g. "OS: Linux & Stage: Prod"; one label is named
  like the label), as sets of groups in any order and without resolving them into addresses; app roles, app zones and
  network areas stay in the objects part. Access tasks for such managements request the label groups with one element
  per label (label as name, group as group name), so a label value containing " & " stays one label; the Guardicore
  writer writes them as AND-groups of label ids. Managements that write no labels get the objects of a mixed side
  only, and a connection with a side of labels only is not requested for them
- api: modeller, recertifier, reporter and reporter-viewall may read the device specific settings nodes and the
  values of modellingCreateAppZones, modellingImplementNetworkAreaObjects, provisioningExcludedObjectTypes,
  resolveServiceGroups and fwWriteDeleteObjects, which the variance analysis needs; modeller, recertifier and reporter only the global and device type nodes and the
  management and gateway nodes they may see
- workflow: the action "Create implementation tasks" creates exactly one implementation task for an access task of a
  management that writes labels (Guardicore), on the gateway of its management and without path analysis, which cannot
  find a host based firewall; without gateway the fallback task without gateway applies. Entered devices still take
  precedence, access tasks of other vendors keep all gateways of the path analysis
- device specific settings: new setting implementationModeForNewRules (Automatic or Manual, all levels) for access
  tasks (new rules); undefined (default) follows implementationModeForRules, so existing installations are unchanged,
  and while the rules are handed to an external ticket system it takes over new rules as well. "Create implementation
  tasks" and the provisioning apply it to access tasks, rule_modify and rule_delete keep implementationModeForRules,
  e.g. Check Point writes rule changes and deletions automatically while new rules are implemented manually
- device specific settings: new setting autoCompletePlanning (boolean, default false, all levels). The action "Create
  implementation tasks" promotes an approved request task in an active planning phase to the end state of the planning
  (with a comment) once it has implementation tasks whose targets (gateway of rule tasks, management of object and
  group tasks) all have the setting; e.g. true for Guardicore plans and writes access tasks fully automatically, while
  the planning stays a manual step for other device types
- workflow settings: the state definitions page warns about states whose action "Create external requests" runs before
  "Create implementation tasks" (OnSet, same scope, in execution order), at the top of the page with the affected
  states and in the edit dialog: the external requests then find no implementation tasks, write nothing and the
  ticket stays in the state
- modelling: the "request firewall changes" dialog shows the ticket id of the request in progress and the id of each
  of its request tasks, to find them in the workflow
- maintenance: fworch-cleanup.sql keeps the import controls referenced by rule owner mappings and label change
  events, which would otherwise be deleted with them (on delete cascade) or reopen the assignments they closed
- upgrade: db upgrade file adds the labelling schema, the rule label columns and the Guardicore
  device types to existing installations, and grants the read-only database user fwo_ro read access to the labelling
  schema
  
## 9.9.8 - 01.12.2026

- workflow fix: the compliance status of access tasks is shown to approvers and the other workflow roles again (#5873)
  - the UI lets the middleware check the stored ticket with the rights of the middleware server, as the workflow roles may not read the compliance policies
  - API: new middleware endpoint `POST /api/Workflow/RequestTaskCompliance` (roles admin, auditor and the workflow roles; expensive rate limit; paged with `options.limit`/`options.offset` and `X-Has-More`); callers other than admin and auditor need the same access to the ticket as for its workflow actions
  - a check that cannot be performed is shown as "check failed" instead of hiding the status
- workflow: the action "Create external requests" waits for tasks a person implements instead of skipping them, so that no later task overtakes them (#5773)
  - waited for: implementation tasks on targets set to manual, those that cannot be written (e.g. NAT, no rule position, no rule write for the vendor), those without gateway or target, and request tasks without implementation tasks; the other implementation tasks of the same request task are written first; generic and new interface tasks are not considered
  - the wait is an external request marked with `WaitForPerson` in its query variables (its task type is the one of the awaited task), shown in the monitoring of the external requests; the sender builds the work list anew in every cycle: once the task is done, or written by FWO after a changed setting, the implementation continues; if it is rejected, the following tasks are rejected as well; it also replaces the former stop at a request task still being planned
  - buttons: offered on a ticket or request task, "Create external requests" writes implementation tasks on targets set to manual only if its new action setting "Also write implementation tasks on targets set to manual" is set (default: no, the button starts the implementation like the state does); the button on a single implementation task always writes its task. While the ticket waits, such a button ends the wait, and the implementation continues afterwards; if such a write is rejected, the following tasks are rejected as in the order. The button on an implementation task only releases this task (before: its whole request task)
  - "Create implementation tasks" raises a workflow alert for each target set to manual of a request task whose other targets get implementation tasks, as nobody would notice it otherwise
  - API: new query `getSharedRuleWritesOfTicket`; `getUnfinishedRequestsOfTicket` also returns the query variables and lock
- workflow: a firewall write no longer waits the external request wait cycles after a group change; requests to Tufin SecureChange keep them (#5722)
- workflow fix: new rules shared by implementation tasks in the same layer (#5721)
  - if the task writing the shared rule was finished by hand, the open tasks share a rule of their own instead of each writing one
  - a covered task finished by hand no longer gets the rule installed on its gateway
- workflow fix: when the implementation of a ticket ends with a rejection (firewall write, Tufin SecureChange or a task a person rejected), the open implementation tasks of the following request tasks are rejected as well; with an active planning phase they stayed open before, so a reinit of the ticket or the button of such an implementation task could still write it
- UI fix: workflow ticket monitoring filtering and sorting work again (#5571)
  - tickets are shown in a paged tree table with their request tasks, implementation tasks and approvals; column filters (state, id, name, requester, start/end time) and sorting run in the database across all tickets instead of only the loaded page
  - the id filter only offers "equals" and "does not equal", since ids are only ever compared for equality; the name filter (ticket/task title, approval's approver group) offers "starts with" (preselected), "equals" and "does not equal"; the start and end time filters compare the day of the ticket's, task's or approval's date, only "is empty" and "is not empty" check the ticket's own date (e.g. "end time is empty" finds the open tickets)
  - the pager shows the total number of matching tickets; the count is cached and only queried again when the task type/state dropdowns or a column filter changes
  - the state column shows an icon for each default workflow state
- dependencies: update NuGet packages (Microsoft.IdentityModel.Tokens and System.IdentityModel.Tokens.Jwt to 8.25.0, Microsoft.Playwright to 1.65.2, PuppeteerSharp to 25.19.0, Quartz to 4.9.1, Scalar.AspNetCore to 3.4.1, SonarAnalyzer.CSharp to 10.37.0.15768)

## 9.9.7 - 30.11.2026

- build: Debug builds run Sonar's C# rules (`SonarAnalyzer.CSharp`) at the levels of `roles/SonarAnalyzer.globalconfig`; rules the code base is free of fail the build on a new finding, the others are suggestions until their findings are fixed, see documentation/developer-docs/github/sonarcloud-workflow.md
- workflow: the provisioning no longer writes the same implementation task again after a finished firewall write whose task is still not finished, e.g. because the external state ExtReqDone is mapped to an internal state below the end state of the implementation phase; it stops with a workflow alert naming the external state mapping
- workflow: a static external state (ExtReqDone, ExtReqRejected, ...) can be assigned to at most one internal state; the external states editor rejects a second one, manual external states can still be assigned to several internal states
  - database: new unique index `uidx_ext_state_static_name` on `request.ext_state`; the upgrade keeps the mapping of each static external state that was in effect (the one with the lowest id) and removes the others
  - upgrade note: each removed mapping to an internal state is logged as a warning `upgrade 9.9.7: ...` in the PostgreSQL log. Through the REST API, a ticket in an internal state that only a removed mapping named now reports the name of its internal state instead of the static external state. To report a fixed external name for it again, assign the internal state to a manual external state (Settings - State Definitions - External states); a static external state can name only one internal state
- database: the table `time_object` moves from the `public` to the `firewall` schema, like the other firewall configuration tables in 9.2.1 (#5493)
  - the GraphQL names (`time_object`, `time_objects`) stay unchanged, API clients are not affected
  - direct SQL access needs `firewall.time_object` instead of `public.time_object`; unqualified references still work through the search path of the database
- workflow fix: the approval task details no longer fail for workflow roles when loading the flow group lookup (since 9.9.1, #5864)
  - API: the workflow roles (requester, approver, planner, implementer, reviewer) can read `flow.nwgroup`, `flow.svcgroup` and their member tables, limited to offered, not retired, live entries like the flow objects; a member is visible only when its group and its object are
  - a failing catalog lookup in the elements editor is now reported, and the editor stays usable with the data loaded so far
- UI fix: popups no longer show a horizontal scrollbar when their content contains a Bootstrap row, and the "In Progress" popup no longer scrolls vertically (regression of 9.9.5)
  - the side padding of a popup belongs to its scrolling body again, where the negative margins of a row fit in; the body scrollbar is at the right edge of the popup again
  - extra small popups keep their minimum height again

## 9.9.6 - 30.11.2026

- CI: the install jobs replace the Ubuntu mirror of AWS-hosted runners, which is often very slow, by `archive.ubuntu.com` (#5776), see documentation/developer-docs/github/test-install-workflow.md
- dependencies: update NuGet packages (AngleSharp to 1.10.5, Microsoft.OpenApi to 2.13.1, Microsoft.Playwright to 1.65.1, Novell.Directory.Ldap.NETStandard to 4.1.0, PuppeteerSharp to 25.18.1, Quartz to 4.8.1, Scalar.AspNetCore to 3.2.0, SoPro.FancyTable to 1.7.1)
- dependencies: update NuGet packages (AngleSharp to 1.11.0)
- notifications: new placeholder `@@STATECHANGE_COMMENT@@` for workflow emails (subject and body) with the comment or reason entered together with the triggering state change
  - filled with the reason for rejecting an interface (reject popup in modelling, rejecting removed or orphaned requested interfaces), the comment of an approval and the comment of a ticket promotion
  - also available for actions executed in the middleware and for automatic promotions triggered by the state change
  - also available in bundled request task emails (requested connections with bundling of the same task type): a captured email keeps its placeholder values until the bundle is sent, except free text content of the caller, so the email still lists the requested connections; emails with different values are sent separately instead of being merged
  - `@@REASON@@` remains the reason of the request; `@@CONTENT@@` is unchanged
  - an interface rejection reason is no longer appended to the end of the email body when the body already shows it via `@@STATECHANGE_COMMENT@@`
- REST API: `owners/get` accepts the optional `exactMatch` flag (#5833); when `true`, plain text in the `name` and `appIdExternal` filters must match the whole value (case-insensitive) instead of being matched as contains; a blank text filter combined with `exactMatch` is rejected with 400
- UI fix: object links in change reports work (#2506); they pointed to management id 0 because the change report rule queries did not select `mgm_id`
  - change reports get a "Report" tab in the right sidebar listing the object versions of the reported changes (old and new rule versions, NAT translations, changed objects) and the members of their groups, fetched by id (new queries `getNetworkObjectDetailsByIds`, `getNetworkServiceDetailsByIds`, `getUserDetailsByIds`), including objects of a super manager; the links target this tab
  - the Report and Rule tabs of rule and change reports show the objects and group members as of the generated report, independent of the current time filter; before, the imports of the All tab were used, so users without this tab (e.g. reporters, or after selecting a tenant) got no rule details in the Rule tab
  - right sidebar tab order is All - Report - Rule; Report and Rule tab are only shown once a rule or change report has been generated
  - clicking a change report row shows the rule versions in the Rule tab (added: new version, deleted: old version, modified: before and after); this also works for NAT rules, whose detail query `getNatRuleDetails` was rejected by the API
  - the Rule tab shows the group members of rule objects; the fetched details replace the overview objects of the report instead of being added as duplicates
  - "Clear all" in the Rule tab (and other re-renders) no longer discards the objects already loaded into the Report tab; a failed fetch can be repeated by expanding the category again
  - links jump to the object on the first click: the scroll is repeated once lazily fetched objects are rendered; it is instant while objects are being fetched and smooth otherwise
- request workflow: start of the provisioning, so Tufin SecureChange no longer overtakes earlier tasks written to the firewall (#5750)
  - behaviour change: the provisioning only starts by the state action "Create external requests", the rollout of the modelling no longer starts it directly; after the upgrade an administrator has to attach the action, recommended at the end state of the last active phase before the implementation ("Approved" by default, "Planned" with planning phase; "To Implement" only works once transitions to it are added to the state matrices), otherwise nothing is handed to Tufin SecureChange or written to firewalls
  - the state action "Create implementation tasks" also promotes approved request tasks handed to an external ticket system to a configurable state (default: the lowest input state of the implementation, recommended: the state "Create external requests" is attached to; parameter `external_ticket_system_target_state_id`), as that system plans them itself, so they no longer hold the ticket in the planning; the editor refuses a state below the lowest input state of the implementation or the end state of an active planning or verification phase, and points out a missing state whose default would stay inside such a phase
  - responses of Tufin SecureChange only move the state of a request task forward, except for a rejection
  - the state "in progress" reported by Tufin SecureChange is taken over into the request tasks again (mapping of the external state `ExtReqInProgress`, optional); only a change of the state updates the ticket, a request staying in progress does not
  - middleware REST API: `POST ExternalRequest` (reinit of the external requests of a ticket) is restricted to admins; modellers no longer start the provisioning directly
  - with "Consider visibility" switched on, the state actions of a ticket (e.g. "Create implementation tasks", "Create external requests") act on the whole ticket, including request tasks hidden from the user who triggers them; before, such tasks (e.g. object tasks hidden from a member of an exclusive visibility group) got no implementation tasks and were not provisioned, and the actions were refused when the ticket state itself was hidden from the user. The user still has to see at least one task of the ticket or be assigned to one of its tasks or approvals, also through a group
- workflow UI: access task view, list view and planning view offer the configured task actions per task (card header, actions column; in the planning view also for implementation tasks), applied to all tasks of a bundle displayed as one; the action "Bundle tasks" is only offered on ticket level
- workflow UI: new planning edit mode "List view" showing request and implementation tasks as table rows in the tables of the approval list view (without compliance); a header button switches between all tasks and only implementation tasks, adapting the columns; bundles displayed as one form one row (list view) or card (planning view) together with the implementation tasks of all their tasks
- UI fix: the All tab of the right sidebar no longer lists several versions of the same object, service or user in rule reports (#4730)
  - the version removed by the latest import was returned in addition to the new one; change reports still list all versions of their time range
  - switching from a change report back to a rule report with report time "now" no longer keeps the time range of the change report
- UI fix: the right sidebar of the variance and connection reports shows the IP of network objects without a name instead of an empty row (#4972)
  - the header above the modelled objects of the variance report shows the owner name instead of being empty
- device specific settings: export, import and snapshots (#5797)
  - admins export the stored settings as JSON file (format `fwo-device-specific-settings`, version 1) with one entry per level, addressed by natural keys (device type name and version, management name, management and gateway name) instead of database ids; `scCredential` is exported as credential name, secrets are never exported; levels of deleted objects are left out and reported
  - the import validates the whole file before anything is written (known keys, allowed levels, values like the settings page, unknown levels and credentials reported, never created), shows the added, changed and removed overrides per level and writes them in one transaction; mode merge (only the values of the file) or replace (the file is the complete state of the levels it names); at most 1 MiB and 10000 levels
  - snapshots: named versions of the settings in the new table `device_specific_config_snapshot`, stored from the current settings and applied through the import preview, downloadable as file
  - exports and snapshots are held to the import limits (1 MiB as file, 10000 levels), so every export and snapshot can be imported again; larger settings answer 409
  - middleware REST API (admin): `GET /api/DeviceSpecificSettings` (export), `POST /api/DeviceSpecificSettings/Import` (`options.mode`, `options.dryRun`), `POST /api/DeviceSpecificSettings/Snapshots/List`, `GET /api/DeviceSpecificSettings/Snapshots/{id}`, `POST /api/DeviceSpecificSettings/Snapshots`; all with the expensive rate-limit policy
- workflow configurations: middleware REST API for the export and import of the workflow settings page, same package format (`fwo-workflow-configuration`, version 2)
  - admin and auditor: `POST /api/WorkflowConfiguration/List` (paged, filter on id, name, description, active flag), `POST /api/WorkflowConfiguration/Export` (`configurationId`, `options.includeVisibilityGroups`, `options.phases`)
  - admin: `POST /api/WorkflowConfiguration/Import` creates a new inactive configuration (`options.name`, default: name in the package) or merges into an existing one (`options.targetConfigurationId`); it writes with the caller's own admin rights, which are rebuilt from the directories, so the `middleware-server` role gets no write permissions on the workflow tables
  - all with the expensive rate-limit policy; packages with more than 10000 entries are not exported
- workflow: new state action event "While set" and rollout check of implemented tickets (#5717)
  - state actions with event "While set" are performed by a middleware job in a configurable interval (new setting on the state actions page, default 10 minutes, 0 disables) for every ticket in the state; only the auto-forward with scope ticket can use this event, other action types would send emails or write data on every run
  - the conditional auto-forward offers the new check "Rollout check": it passes when every management involved in the ticket has been imported successfully by a rule import started after the implementation was completed (latest stop date of the implementation tasks); sub-managements are covered by the import of their super management; the result is recorded as a ticket comment when the ticket is moved
  - the conditional auto-forward gets an optional error state with error conditions, which apply only when the check has not passed (a passed check always leads to the passed target); first condition is a timeout, measured from the recorded state change into the current state; the ticket comment records the timeout together with the check result, e.g. the managements still missing
  - new conditional target "Remain in state", e.g. to repeat a check with the event "While set" until it passes


## 9.9.5 - 23.11.2026
- security fix: a report schedule repeated with an offset below 1 (e.g. "every 0 days") made the scheduled report job loop endlessly, so no scheduled report ran any more (GHSA-6mh5-c5hj-qjwp)
  - the report job skips such a schedule and logs an error; the other schedules of the run are processed
  - the report job skips whole elapsed intervals of daily and weekly schedules instead of stepping through them one by one, so a start time far in the past no longer costs noticeable time on every check
  - the schedule page refuses to save a repeated schedule with an offset below 1
  - database: new constraint `report_schedule_repeat_positive` on `report_schedule`, default offset 1; the upgrade sets the offset of existing repeated schedules below 1 to 1 and deactivates them, so their owners review them before they run again
- importer: the total time limit of a config file download (30 minutes) is also enforced while a read is blocked (#5415)
  - covers the proxy and TLS handshakes, the response headers and the body, including compressed data that never decodes to any content
  - a download cut off at the limit is reported as a failed import, never processed truncated
  - a redirect is rejected without reading its body (GHSA-8xmf-c89r-584p)
- notifications: new setting email priority (Low, Normal, High) per notification (`notification.email_priority`, default Normal); Low and High set the email headers Importance, Priority and X-Priority, Normal sets none; applies to all notifications edited in the notification editor, including workflow action emails; report schedule emails stay at Normal
- UI: consistent settings layout, movable and resizable popups, login position
  - settings pages share a two-column row layout (new `SettingsRow` component): all inputs of a page are aligned, small Bootstrap controls with width presets, switches for yes/no settings, check box groups in a wrapping grid; migrated: defaults, personal, user, password, password policy, email, importer, logging, notifications, report, recertification, compliance, modelling notifications, modelling, workflow customizing, change trigger, app data import, internet, network matrix and the external request settings in workflow customizing; the edit dialogs behind list pages keep their layout for now
  - popups can be moved by their top strip and resized by a handle in the lower right corner (not for full screen popups, extra small popups only movable); a moved or resized popup is kept inside the window when the window shrinks; title and round close button stay visible while the popup body scrolls
  - the login form is placed in the upper third of the page; switches, check boxes and radio buttons show the pointer cursor
  - compliance settings: the labels "Elements per fetch" and "Available processors" are localized (new text keys)


## 9.9.4 - 17.11.2026
- middleware REST API: `Rule/GetRulesByFilter` accepts `RuleUid` as an exact third selector alongside `OwnerId` and `IpAddress`; all current non-removed matches are ordered by rule ID and use the existing paging and SIEM logging behavior
- middleware REST API: `Rule/GetRulesByFilter` gets the rule type filter `options.filter.ruleTypes` (`access` and/or `nat`) for all selectors (`OwnerId`, `IpAddress`, `RuleUid`), applied before paging
  - contract change: without the filter only access rules are returned. Before, `IpAddress` and `RuleUid` also returned NAT rules, including the separate translated row of a NAT rule. `OwnerId` is mostly unaffected: the full owner mapping rebuild only maps access rules, but the incremental custom field mapping does not filter by rule type, so a NAT rule mapped that way was returned before and now needs `nat`
  - every rule carries `ruleType`; NAT rules carry their translated source, destination and service in `translation`. The IP filter of a NAT rule checks its original source and destination
  - an empty list, more than two values or any other value is rejected with 400; selector, paging and filter errors are returned together, and the SIEM entry logs the requested rule types
- request workflow: new state action "Create external requests" (`CreateExtRequests`) implements a ticket step by step through external requests, ordered by request task and implementation task, at most one active request per ticket
  - a request task of a management with the implementation mode external ticket system is handed to Tufin SecureChange as a whole; implementation tasks with mode automatic are written directly to the firewall with the firewall write library (`ext_request.impltask_id`)
  - offered as a button, implementation tasks on targets set to manual are written as well within the scope of the action (ticket or request task); on an implementation task it writes only this one task
  - tasks nobody implements (e.g. external ticket system without selected system, rule without position) raise a workflow alert
- request workflow: the routing of firewall config changes moves from the setting "Firewall config changes - General" to the device specific settings: implementation mode for objects and for rules, external ticket system, Tufin SecureChange connection, response timeout and retries; the upgrade migrates the previous settings, the ticket system list page is removed
- firewall write: rules are written to Check Point
  - new rules at the position calculated by the rule positioning and with install-on along the setting "Install on" (ANY = Policy Targets, gateways in path = the gateways of the tasks)
  - new rules of one request task going to the same layer are written once, installed on the gateways of all of these tasks; the other tasks take over the result
  - rules to modify or delete are addressed in their layer according to the import (sections traced up to their layer); their implementation mode is the strictest one of all gateways they take effect on, a manual gateway is reported with an alert; a rule already deleted counts as done once its layer is verified
  - objects already present as requested count as created
  - new rules targeting a section are written at the top or bottom of that section
  - provisioning uses the shared target management of implementation tasks (the management of the gateway); a task whose stored management contradicts its gateway is reported with an alert instead of being written, and choosing a gateway in the implementation task view takes over its management
- flow compliance API (`getFlowComplianceState`): a service with protocol `any` or `-1` is checked as the canonical ANY service (ports ignored) and now violates every port/protocol entry of a ForbiddenService criterion, like imported ANY services do; previously it was reported as compliant
- logging: UI and middleware log the real client address of logins instead of `127.0.0.1` or the address of the UI server (#5659)
  - the UI evaluates the `X-Forwarded-For` and `X-Forwarded-Proto` headers of its local Apache reverse proxy, like the middleware already does; only the entry appended by that proxy is used. The UI vhosts now set `X-Forwarded-Proto`
  - the UI keeps the address of the browser per session and logs it with successful and failed logins, logouts and sessions ended after a revocation
  - the middleware logs issued tokens, failed logins (including the delegated logins `GetTokenPairForUser` and `GetForUser`) and logins refused by the login limits with the client address
  - middleware REST API: `GetTokenPair` (and the deprecated `Get`) accept `options.clientAddress`, the client a trusted frontend logs in for. It is only accepted from this host and the hosts in `login_trusted_client_hosts`; from any other caller it is ignored. A value that is not a single canonical IP address is answered with `400`
  - behaviour change: logins through the UI are limited per browser address (`login_client_attempts_per_minute`, default 30) instead of being exempt via the address of the UI server. Users behind one shared address (NAT, terminal server, a reverse proxy in front of the UI) share that limit: raise it, or add the proxy to `login_trusted_client_hosts`. The per-user failure limit is unchanged and stays counted per calling host
- settings: values of a single user are only stored for personal settings (#5734)
  - the new table `config_user_key` lists the keys of the personal settings (the settings of the personal settings page and `maxMessages`). The API accepts values of a user only for these keys and only in the user's own rows (insert and update permissions of all roles except admin and middleware-server); all other settings are only stored globally
  - upgrade: rows of a user in table `config` for keys that are not personal settings are removed, so the global value of these settings applies to every user
  - `unusedTolerance`, `creationTolerance`, `recertificationDisplayPeriod`, `overviewDisplayLines` and `resolveNetworkAreas` are now personal settings, as is `reportingPersonalPreferredCollapseState`, which has no global value: a value the user saved on the personal settings page is kept when an admin changes the global settings. So far a change of the global settings replaced it with the global value for the rest of the UI session
  - reports the middleware generates for a user (scheduled reports, `POST /api/Report/Get`, `POST /api/Compliance/Report`) now also use the user's values of these settings, as they already did for the other personal settings; so far the global values replaced them. Of these settings, only `resolveNetworkAreas` is read while generating a report (network objects of connection and variance analysis reports), so compliance reports are unchanged
  - the personal settings page saves only the settings changed on the page; a global value that changed while the page was open is no longer saved as the user's value
  - readers of global settings only read the global rows, as the API calls already do: the settings of a UI session and of the reports the middleware generates for a user apply rows of the user only for personal settings, and the rule ownership mode of the rule owner views (`v_rule_ownership_mode`, also replaced by the upgrade) and the encryption of the stored email password read only the global row
- workflow UI: the pre-workflow ticket reference is shown in ticket dialog, ticket list and task view headlines if a label (e.g. "ChangeId") is set in the new setting `reqPreWorkflowTicketReferenceLabel` (default empty = hidden)
- workflow UI: access task view opens full screen with access tasks first (other tasks start collapsed only next to access tasks); owner and management (access tasks) and reason (object and group tasks) use the space of fields hidden by the visibility settings, labels of all task types take less space
- workflow UI: new Workflow Customizing setting "Object and Group Task Field Visibility" (handler, assigned, management, reason) for object and group tasks in the approval views; so far they followed the access task field visibility (management, reason) or were always shown (handler, assigned)


## 9.9.3 - 14.11.2026
- workflow UI: the approval edit mode setting offers a new list view that shows the approval-task details with one request task (or one bundle displayed as one) per row of horizontally scrollable tables: access tasks (id, compliance status, task type, state, title, source/destination zone, source/destination with name and IP, service, time restriction, ..., handler, assigned), address tasks and service tasks (object, content or members, zone for addresses; object changes shown as "old → new", members of modified groups marked as added, removed or unchanged; no rule action or logging), and other tasks, with objects before groups; the compliance status (green "Ok" or red "not allowed" with the reasons as tooltip and popup; also shown at the end of the access task header in access-task view mode and in the actions column in classic mode) comes from the policy check of the conditional auto-promote action, which now also returns the violation reasons per request task; the result is stored per access task (additional info `compliance_ok`, written by the conditional auto-promote action and after relevant task changes), so only tasks that are not allowed or not checked yet are checked when displayed, a "recheck compliance" button checks all access tasks again, and an "only not allowed" button filters the access tasks to the not allowed ones; clicking a field that is editable according to the approver-allowed changes opens the respective editor; the actions column for task promotion is only shown if the promotion mode allows task-by-task promotion
- request workflow: the policy check of requested rules takes the selected rule action into account: actions that do not allow traffic are checked as drop rules instead of allow rules; an unknown rule action makes the task not assessable
- workflow UI: the access task field visibility settings can also hide the title, handler and assigned group of access tasks in the approval views (list and access-task view); in the list view the access task table shows title, task type and state just before the handler
- workflow UI: the approval-task details view shows the zone of access elements in all three displays; unresolved groups show the zones of their members
- request workflow: rule-positioning and firewall-write operations resolve gateway-bound implementation tasks against the gateway's management and reject inconsistent task data
- middleware REST API: `getAddressGroups` and `getServiceGroups` accept `filter.includeTechnicalDetails=true` to include each member's standalone address or service object fields; omitted, null or false keep the existing compact id/name response, and address details can be combined with separated zone groups
- CI: the version gate no longer loses its result when a pull request is pushed while the version gate refresh runs (#5674)
  - version-gate.yml has no concurrency group anymore, so a refresh re-run of an older head cannot cancel the gate of the current head
  - the refresh skips a pull request whose head moved since it read the pull request list
- CI: shorter pull request checks and less queueing on the shared runners (#5674), see documentation/developer-docs/github/test-install-workflow.md
  - a pull request installs on Ubuntu 24.04 only; Ubuntu 22.04 (ansible-core 2.18) is added when it changes Ansible files; every merge into develop or main installs on Ubuntu 22.04, 24.04 and 26.04
  - each install uses the system's own Python and the installer environment script like an installation, instead of a 15 job OS x Python matrix
  - Python unit tests run on Python 3.11 on a pull request, and on 3.10 - 3.14 after a merge and on Dependabot pip updates; pyright checks against Python 3.10 and 3.14 on every pull request
  - the installs no longer run the unit tests (new tag `unittests_run`); the C# unit tests run in the Sonar workflows only
  - each install of a pull request checks the version first and stops within seconds when it needs a bump; `test-install.yml` gets a read-only token by default
  - every merge into develop gets its own run, and a failure is commented on the merged pull request
  - removed the PDF test step of the install job, which only rebuilt the test project to skip the test on GitHub Actions
  - importer unit tests: the autouse service provider fixture builds its test doubles on first use only (about 7 times faster)
  - Dependabot groups minor and patch updates per directory into one pull request
- customizing script tests and scripts/performance/create_large_ruleset.py run on Python 3.10 again (no `typing.Self` and `datetime.UTC` imports)
- UI fix: links from rule report objects to the right sidebar work again on the first click and no longer jump to another page on a following click (#4919). The per-page API role is now determined from the current page with every request instead of a navigation handler, which had broken the browser's in-page navigation
- importer: last hits are read by a separate rule hit import instead of the regular import (#3297)
  - the regular import no longer reads or writes last hits (Check Point no longer requests hits), so unchanged Check Point configurations no longer leave last hits outdated
  - the new middleware scheduler "ImportRuleHitsJob" requests a rule hit import for every imported top-level management (table `rule_hit_import_request`); the responsible importer runs it right after the configuration import of the management and removes the request
  - schedule: new importer settings `importRuleHitsSleepTime`, `importRuleHitsSleepTimeUnit` (minutes, hours, days) and `importRuleHitsStartAt`; default once a day at 00:00, 0 switches it off
  - the run holds the import lock of the management as `import_control` row of the new import type 5 "rule hit", which never counts as configuration change; a management locked by a running import is skipped until the next request; failures raise an import error alert
  - last hits are stored per gateway in the new table `firewall.rule_hit`; `rule_metadata.rule_last_hit` keeps the latest hit across all gateways and never moves backwards, so reports and filters are unchanged
  - Check Point: hits are fetched per gateway (`hits-settings.target`); global layers of a multi-domain server are not covered. FortiManager: the last hit of the policy package is stored for every gateway using the package
  - manual run: `import_mgm.py -m <mgm_id> --rule_hits`
  - "last import" queries (rollback, import status, daily check, last complete/successful import) only consider configuration imports
- middleware REST API: new endpoint `POST /api/Rule/GetRuleLastHits` returns the last hits of the rules of a management, aggregated and per gateway (#5670)
  - roles: admin, auditor, reporter, reporter-viewall, recertifier. Callers other than admin, auditor and reporter-viewall only get managements and gateways visible to their tenant (a management that is not visible answers with an empty list); callers of a tenant other than tenant0 get no rule names
  - filters in `options.filter`: `mgmId`, `ruleUid`, `ruleName`, `lastHitAfter`, `lastHitBefore`, `neverHit`, `devId`, `gatewayName`; paging with `options.limit` / `options.offset` and the `X-Has-More` header, at most 1000 gateways per rule (`gatewaysTruncated`)
  - expensive rate-limit policy and request body size limit; validation returns all key-level errors together
- reports: rule reports show the last hit per gateway (#5669)
  - rules listed below a gateway (Rules, Resolved, Technical, NAT, Unused; UI and HTML/PDF export) show the last hit on that gateway instead of the latest hit across all gateways: "no hits" for a rule never hit on a gateway that reports hits, "unsupported" for a gateway whose management does not report hits. Where the hit on the gateway is not known, the latest hit across all gateways is shown as before: for a gateway without any imported hit (e.g. before the first rule hit import) and for a rule of another management (global rules) without a hit on the gateway. The management rulebases view, the recertification report, the `lasthit` filter and the unused-rules cut-off keep using the latest hit across all gateways
  - the rule details list the last hit of every gateway
  - new column `stm_dev_typ.dev_typ_supports_rule_hits`, set for Check Point R8x, Check Point MDS R8x, FortiADOM and FortiManager
  - Hasura: `firewall.rule_hit` is readable for auditor and reporter-viewall, and for reporter, recertifier and modeller restricted to their visible gateways (tenant0 sees all)
- installer: pin the .NET SDK to `dotnet_version` (10.0) with a `global.json` below `/usr/local/fworch`, so a newer major SDK installed alongside (e.g. .NET 11 on GitHub runners) no longer builds the middleware, UI and unit tests; the repository and the CI workflows use the same pin, and the test-install workflow checks that all pins match (#5700)
- importer (Cisco ASA): access-list entries with a source port no longer always fail the import (so far listed as "still not supported" since 9.7.1, GHSA-p8qh-59qx-rjj4)
  - permit entries are imported for all source ports, and a warning quoting the entry and its source port is logged. The imported rule is therefore more permissive than the real one
  - deny entries with a source port still fail the import, because a deny widened to all source ports would hide traffic the firewall permits
- installer: supported two-pass rotation of the internal CA without loss of connectivity between FWO components (#5130)
  - pass 1 (`-e "installation_mode=upgrade internalca_ca_rotation=prepare"`) stages the next CA on the CA host and makes every host trust both CAs - Apache client CA file, trust bundle and operating-system store - restarting the services that cache their anchors; nothing is re-signed, and the pass can be repeated until every host is reached
  - pass 2 (`internalca_ca_rotation=activate`) runs against the complete inventory only and refuses to start until every host has confirmed pass 1; it switches to the next CA, re-signs every FWO-managed identity, restarts its consumers and only then withdraws trust in the previous CA
  - interrupting either pass leaves a working installation and rerunning it resumes; pass 1 is accepted inside the critical CA expiry window, since it is the remedy for it
- installer: fixed reading the retired internal CA names once more than one is recorded - a second certificate reset, or a reset after a CA rotation, took every FWO-issued Apache and OpenLDAP identity for a customer certificate and stopped the upgrade
- installer: Apache proxies the UI and the API with `ProxyPass ... upgrade=websocket` instead of rewrite rules. `mod_proxy_http` tunnels the websocket connections itself (Apache 2.4.47 or later), so new installations no longer enable `proxy_wstunnel`; upgraded installations keep the module enabled, unused
  - API port: websocket connections are only proxied below `/api/`; so far a websocket upgrade request on any path reached `/v1/graphql`
  - API port: `/api` without a trailing slash is redirected to `/api/`, and requests below `/api/` reach Hasura without a doubled leading slash
- dependencies: update NuGet packages (AngleSharp 1.10.4, coverlet.collector 10.1.1, MailKit 5.0.0, MimeKit 5.0.0, Microsoft.NET.Test.Sdk 18.12.0, PuppeteerSharp 25.17.1, Scalar.AspNetCore 3.0.0, SoPro.FancyTable 1.7.0)


## 9.9.2 - 10.11.2026
- dependencies: update NuGet packages (AngleSharp 1.10.1, bunit 2.15.2, IPNetwork2 5.0.1, Microsoft.AspNetCore.Http 2.3.14, Microsoft.NET.Test.Sdk 18.11.1, Quartz 4.7.3, Scalar.AspNetCore 2.20.0, SoPro.FancyTable 1.5.0)
- dependencies: update ASP.NET Core packages to 10.0.15 (Microsoft.AspNetCore.Authentication.JwtBearer, Microsoft.AspNetCore.Components, Microsoft.AspNetCore.Mvc.Testing, Microsoft.AspNetCore.OpenApi), .NET 10.0.15 security release
- dependencies: update the graphql-core Python package of the importer and customizing scripts to 3.3.1 (security fix, FWO not exploitable).
- dependencies: update the graphql-core Python package of the importer and customizing scripts to 3.3.2 (denial-of-service fixes in validator and parser).
- workflow UI: planning-phase tickets can use a dedicated planning view that groups request tasks with their implementation tasks, keeps request-task details read-only, and allows planners to create, edit and delete implementation tasks; the view also supports configurable offered actions and optional owner changes


## 9.9.1 - 05.11.2026
- request workflow: access-task elements reference their ticket-local object-create task, so updates to the defining task remain consistent
- workflow UI: the promotion-mode setting now also supports action-buttons-only in addition to ticket, task and combined promotion
- workflow UI: approval-phase tickets provide a consolidated task-details view with read-only, technical and resolved task displays, configurable field editing, and task-specific editors for access, object, group and time-object tasks
- workflow UI: classic approval editing now respects the configured approver-allowed ticket and task fields
- workflow: object and service task references are preserved when approval-task elements are edited, and affected access-task snapshots are refreshed after changes to their defining tasks

## 9.9.0 - 04.11.2026
- Azure Firewall importer re-activated: fetches the network rules of firewall policies and the IP groups directly from the Azure Resource Manager API instead of only accepting normalized configs
  - login with a service principal (client credentials flow); client id and secret are taken from the additional credential, otherwise from the import credential; tenant and subscription from the management's cloud settings, the resource group from the config path
  - the firewall policy of a device is its local rulebase name, otherwise the device name; each policy becomes a rulebase, each device a gateway
  - uses api version 2026-01-01 and falls back to 2024-05-01 for clouds that do not support it yet; the version used is stored in the native config
  - imports network rules of filter rule collections incl. inline addresses, ranges, service tags, FQDNs, IP groups and Kubernetes selector groups; NAT and application rules are not imported yet
  - imports parent policies (policy hierarchy, also from other resource groups or subscriptions) as own rulebases; the gateway starts with the topmost parent's rulebase, followed by the child policies as sections, as Azure processes inherited rules first
  - IP groups are listed for the management's subscription; referenced IP groups of other subscriptions (e.g. of parent policies) are fetched individually by their resource id, so read access on these groups suffices
  - rules are ordered by rule collection group and rule collection priority
- Azure gateway autodiscovery: Azure managements can now be autodiscovered (scheduled and manually); the Azure Firewalls of the subscription whose firewall policy lies in the configured resource group are proposed as gateways with the policy name as local rulebase; firewalls with classic rules are skipped
- new importer setting "Skip unsupported rules" (`importSkipUnsupportedRules`, default active): rules with features that cannot be represented, currently Azure rules with geo-location filters, are skipped with a warning; if deactivated, the import fails on such a rule
- middleware REST API: `createTicket` rules accept an optional `logging` key naming the rule tracking (e.g. `log`, `none`, matched case-insensitively against the tracking types); omitted or `null` means `log`, unknown values are rejected at `rules[i].logging` (#5664)
- performance: database indices for the foreign key columns of the request and modelling schemas that the workflow and modelling relationships filter on (e.g. ticket tasks, request and implementation elements, comments, connection objects and services, interface usage), speeding up ticket and requested interfaces pages (#5644)
  - requested interfaces page: loads a slim interface list incl. the using connections and all ticket states with one chunked query instead of one query per interface and per ticket; interface details are loaded when an interface is opened
  - owner report implementation state: reads ticket states in batches without task metadata and stops after finding the newest completed ticket
- fix: scheduled middleware jobs no longer shift by one hour after a switch between summer and winter time (#5653)
  - intervals of whole days (e.g. app data import every 24 h, daily check, compliance check every 1440 min) run at the configured wall-clock time
  - whole-hour intervals that divide a day (2, 3, 4, 6, 8, 12 h) run at fixed wall-clock hours of each day; all other intervals keep a fixed interval in absolute time
  - existing daily schedules in the hour skipped in spring run at the first valid time after the gap (03:00), even when rescheduled shortly after the previous run; a future first run of a day schedule inside the gap is skipped to retain the configured time on later days; a start time in the hour repeated in autumn runs once
  - scheduled reports: a report due in the skipped hour is generated after the gap instead of being skipped, a report due in the repeated hour is generated only once
  - the "Trigger scheduled" log message shows the next run with its UTC offset
- request workflow: the Check Point LayerGuard section name is configurable at every device-specific-settings level with optional, repeatable source- and destination-zone placeholders; fixed names avoid zone-matrix resolution (#5626)
- request workflow: change history entries always name their authenticated author (GHSA-6g84, usergroupresolver-001). Readers no longer show the free-text changer of a row written by a user but the login name of its user id (preset from the session; the UI passes it for admin sessions), or the id when the reader may not see that user. The audit-proof REST endpoint (`workflow/getAuditProofCriticalChanges`) only reports flagged changes written by a known user other than the ticket's requester, and the modelling history shows the resolved name as well

## 9.8.7 - 04.11.2026
- request workflow: rule positioning can calculate and persist semantic positions for Check Point access-rule implementation tasks; the selectable layer-guard algorithm places new rules at the end of the uniquely matched zone-pair section
- compliance: auto-calculated undefined-internal zones now cover complete IPv6 networks instead of only the first address of each remaining network
- modelling and workflow: shared IP range parsing accepts dotted IPv4 netmasks such as `10.0.2.0/255.255.255.0` in addition to prefix lengths
- middleware REST API: resolvePathDevices takes sources and destinations in the shared address format `ipHost`, `ipNetwork` or the two-entry `ipRange`, up to 500 entries each (#5587)
  - breaking: `ipStart` and `ipEnd` are no longer accepted
- middleware REST API: getFlowComplianceState and getPolicyIds report all validation errors at once with the request path of each, in the format `{"errors": [{"path": ..., "message": ...}]}` (#5587)
  - breaking: the 400 body was plain text naming only the first error; an explicit `null` for `source`, `destination`, `service` or `policies` is now rejected
- path analysis: the routing based query passed source and destination to the swapped arguments of devices_in_path; the result is unchanged, as the function is symmetric (#5587)
- help: new page on the path analysis REST API (#5587)
- middleware REST API: new modelling endpoints (#5268)
  - `modelling/getAvailableInterfacesForApp`: published interfaces an application may use (public ones, restricted ones the
    application is permitted for, and its own), with app servers, app roles, network areas, other network groups, services
    and service groups resolved
  - `modelling/getAppRolesPerApp`: app roles of an application (without AppZones) with their app servers
  - `modelling/getNetworkAreas`: network areas with their subnets, filterable by id string with `*` and `?` wildcards
  - admins and auditors see every application, modellers only their own (other applications: 404); modellers get network
    areas only if one of their applications may use common services (otherwise 403). Addresses use compact notation (host
    IP, CIDR network, `ip1-ip2` range), services `port/protocol` or `portStart-portEnd/protocol`
  - API permissions: the middleware may read the permitted owners of restricted interfaces
- fix: owner active rule notification (daily check and app import) and rule expiry notification ignore disabled rules

## 9.8.6 - 02.11.2026
- dependencies: update NuGet packages (AngleSharp to 1.9.1, Quartz to 4.7.0, Scalar.AspNetCore to 2.18.7, SoPro.FancyTable to 1.1.0)
- UI (FancyTable): the new sort, hide, clear search and column filter labels of SoPro.FancyTable 1.1.0 are localized (German and English) instead of always showing English
- compliance: the check of a rule fails closed (GHSA-f36h-2vqp-p8fm). A criterion that throws, a criterion with invalid or empty content (MinimumCIDRLength, ForbidZonesAsSource/-Destination) and network objects whose IP address cannot be parsed now make the rule not compliant with a "not assessable" violation naming the criterion or object, instead of compliant; the remaining criteria are still checked. Stored violations of a criterion that could not be evaluated are kept instead of being marked removed. This also applies to the conditional auto-promote policy check of the workflow
- API: Hasura no longer infers function permissions (`api_HASURA_GRAPHQL_INFER_FUNCTION_PERMISSIONS` default `false`); every tracked SQL function lists the roles that may call it. Reporter and recertifier lose the select permission on `device_type`, so they can no longer list the devices and managements of other tenants via `get_visible_devices_per_tenant`/`get_visible_managements_per_tenant` (GHSA-8gr4-j8hq-4m35)
- importer (Cisco ASA): breaking: the SHA-1 SSH key exchange `diffie-hellman-group14-sha1` is only offered when the new device specific setting "Allow SHA-1 SSH key exchange" (`sshLegacyKeyExchange`, Global, device type, management, default off) is switched on. A device that offers nothing else fails to import with an error naming the setting; the upgrade lists the ASA managements
- installer: the loopback logins of the database roles `fwo_ro`, `fworch`, `dbbackupusers` and `confexporter` need a password (`md5` instead of `trust` in pg_hba.conf). These roles have no password by default, so local tools that connected over 127.0.0.1 without one (e.g. a `pg_dump -h localhost` backup as `dbbackup`) have to set a password or use the Unix socket
- installer: the read-only LDAP account can no longer read password hashes (`userPassword`); the upgrade changes the access rule offline with `slapmodify`
- installer: Chrome for the PDF generation moves from `/usr/local/fworch/bin` (writable for the fworch user) to the root owned `/usr/local/lib/fworch`; an existing installation is moved there by the upgrade. The installer no longer runs it as root, and `/etc/profile.d/custom_path.sh`, which put `/usr/local/fworch/bin` first in the path of every login shell, is removed
- installer: `scripts/run-playbook-with-sudo.sh` validates the temporary sudoers entry with visudo before installing it and always removes it again; secrets (importer password, main key, LDAP service passwords) no longer appear in installer output
- middleware: the password policy is enforced when users are added and passwords are changed or reset through the REST API, not only in the UI
- API permissions: reports, report schedules, report templates and report notifications created by non-admin roles always belong to the creating user, and updates can no longer hand them to another user
- modelling: imported distinguished names (app data import) are only assigned roles if they exist in the directory that owns them; the workflow action "Update modelling" only marks connections, app roles and service groups of the owners of the request tasks
- exports: all CSV exports double quotes and neutralise cells that start like a spreadsheet formula (=, +, -, @, tab, CR); the JSON rule export escapes section headers; customised start page texts are sanitised; tooltips encode their text
- importer: FortiOS API tokens are sent in the Authorization header instead of the URL; credential fields of FortiOS users, the ASA enable password hash and FortiManager session ids no longer reach the native config, error texts or logs; a failed FortiManager logout no longer discards a fetched configuration; Check Point MDS imports with global assignments keep the global policy structure; failed writes of group memberships and changelog entries fail the import
- robustness: an unparseable mail recipient no longer stops the mail to the others; invalid custom fields of a rule no longer abort the variance analysis; a failed full rule-owner reinitialisation restores the previous mappings; the FortiManager autodiscovery uses one API session
- login page: infrastructure errors are no longer shown before authentication; JWT key import errors no longer log the key; the CI version gate and the log data import escape line breaks of file names

## 9.8.5 - 29.10.2026
- installer: after an operating system upgrade to a new PostgreSQL major version (e.g. Debian 12 -> 13: 15 -> 17) the upgrade stops before changing PostgreSQL and names the steps to migrate the database (`pg_upgradecluster` on Debian/Ubuntu, `postgresql-setup --upgrade` on Red Hat/Rocky) instead of failing on a missing postgresql.conf; documentation/installer/server-upgrade.md describes the migration (#5598)
- installer: the importer and customizing script python venvs are rebuilt when they were created for another python version (e.g. 3.11 -> 3.13 after an operating system upgrade), instead of failing with `No module named 'pip'` or leaving the importer without its packages (#5599)
- installer: remove the unused Docker role, the move of the API from Docker to Podman and the Docker handling of upgrade and uninstall; the ignored parameter `docker_network` is gone (#5519)
  - breaking: upgrades have to start from 9.0.16 or newer (was 8.0). An installation from 8.0 to 9.0.15 upgrades with v9.8.4 first, which still moves the API to Podman; the installer stops such an upgrade before changing anything and names the way
  - an upgrade also stops while the API still runs in Docker (a running or enabled Docker API service, or a Docker container `fworch-api` next to an installed Docker engine - the `docker` command of `podman-docker` does not count, and an installed Docker engine that cannot be asked for the container stops it as well), which v9.8.4 leaves behind when it deferred the move to Podman; a stopped Docker API unit left by a completed move is removed
- installer tests: the check that the upgrade floor is not below the oldest database migration never failed, because the regex backreference it used arrived as a control character in the assertion
- installer tests: every task around an intended failure of a negative integration test starts with "expected to fail: ", directly before and after the red output, so the run log tells intended failures from real ones (#5545)
- importer (Check Point): transport errors of API calls name the reason (e.g. TLS handshake failure, certificate error, refused connection, unparsable proxy url) and whether certificate checking is on; user info in urls (`user:password@`, e.g. proxy credentials) is redacted from the error text, which ends up in alerts and logs
- request workflow: the Tufin SecureChange ticket templates move from the ticket system (Settings - External ticket templates) to the device specific settings
  - new settings `scTemplate<TaskType><Part>` per SecureChange task type (AccessRequest, NetworkObjectModify) and template part (ticket, tasks, object, object short, IP, network group, service, ICMP, IP protocol), on the levels Global, device type and management, in the new section "SecureChange ticket templates"
  - an empty template part uses the shipped template (only the AccessRequest ticket and task text are shipped, as before in the default ticket system), so a later correction of it applies
  - a SecureChange ticket uses the templates of the management of its request tasks; request tasks of managements with different templates are no longer bundled into one ticket. The templates are resolved when the external request is created and stored with it, as before
  - the ticket system dialog no longer shows or stores templates for SecureChange systems (URL, credentials, timeouts and requester lookup stay there); other ticket system types keep their templates
  - the upgrade moves the templates of the SecureChange systems: those of the system most managements route their changes to (Settings - Firewall config changes) become the global values, managements routing a change category to another SecureChange system get its differing templates on their own level. Parts equal to the shipped template are not stored. The ticket systems are backed up once in `device_specific_config_backup` (version `9.8.5 extTicketSystems`, without authorization values)
  - breaking: an AccessRequest template that was missing on a SecureChange system (ticket creation failed before) is now replaced by the shipped one
  - a task type whose ticket or task template is empty (no setting and no shipped template, e.g. NetworkObjectModify) is refused with a configuration error before a request is created, as when its template was missing before
  - service group tasks routed to SecureChange are refused with a configuration error; SecureChange only modifies groups of network objects. Before, they created a ticket without tasks. Their templates (NetworkServiceCreate, NetworkServiceUpdate) were never used and are not migrated; they remain in the backup
## 9.8.4 - 29.10.2026
- installer: no longer opens the unauthenticated rsyslog TCP receiver on port 514 and removes it from existing installations; no component used it. The rsyslog rules only route messages of local inputs into the fworch log files, so remote senders cannot forge audit or alert entries (GHSA-rfvm-mccf-7q26). Remote senders that pointed at port 514 have to be configured on a separate log server
- importer: sub-managements set to "do not import" are skipped by the import of their super manager instead of having all their rules and objects marked removed (FortiManager ADOMs, Check Point domains; GHSA-hj46-639g-mxq2). A forced import still imports them
- importer: remove the retention cleanup of old imports. It never worked since 9.0 and rolled back every import of a management that had not been imported within the data retention time; deleting old import_control rows would also cascade into rules and objects that are still in use. The data retention time remains unenforced, as the settings help already states
- report filter: nesting of brackets and not is limited to 100 levels and filters to 10000 characters, long and/or chains no longer use the stack; the REST call Report/Get validates its IP, service and text values and returns 400 for invalid values or filters (GHSA-cx2c-86rr-65r7)
- external ticket systems (Tufin SecureChange, Check Point): all values inserted into the JSON templates (reason, comments, subject, requester, group, object and service names, ...) are JSON-escaped, so quotes, backslashes or placeholder names in requester text can neither break the request nor add fields to it (GHSA-79jw-fv66-39cw)
- certificate checking: while the certificate check of firewall connections, external ticket systems or the email server is switched off (kept on upgrades from versions before 9.7.1), admins see a warning at the top of every page and the database upgrade prints a SECURITY WARNING listing the unchecked switches; "suppress certificate warnings" is off for new installations; documentation/certificates.md describes how to add the CA of an external system to the host trust stores (GHSA-xg2m-2m7v-v6hm)
- workflow and notification emails: placeholder values (app and interface names, requester, reason, user name, ...) and the user-provided content are HTML-encoded in HTML bodies, and line breaks never reach the subject header; the workflow action endpoint takes the user name from the caller's token, drops caller-provided reason and requester, accepts link targets only below the configured UI host name and caps the length of the caller-provided values; recertification check emails with HTML body encode owner and rule names as well (GHSA-3w6m-jf7x-mw7m)
- reporting: the HTML export (download, PDF, HTML report emails) of owner recertification, ticket and statistics reports HTML-encodes owner ids and names, ticket, task and implementation task titles, requester, state names, add-info values and header, approver groups and device names (GHSA-74j3-qvhf-5p4m)
- importer: firewall API session tokens and credentials no longer reach error texts, alerts, data issues or the importer log: Check Point errors omit the request headers (X-chkp-sid), FortiManager errors and debug output redact the session and password, FortiOS transport errors no longer echo the URL with the access token, and session ids are only logged as a short fingerprint; all Check Point API sessions of an import (objects, rules, MDS and global domain) are logged out also after an error, and the normalization no longer opens an unused API session (GHSA-vmp8-pwg3-h2qv)
- importer (Cisco ASA): the SSH host key of the device is checked against /usr/local/fworch/etc/ssh_known_hosts on the importer host (created empty by the installer, never overwritten) unless "check certificates of firewall connections" is switched off; an unknown or changed key, or a missing known hosts file, fails the import at once, before any credential is sent, and without retries. **Breaking for installations with that check switched on: add the verified host keys of all ASA devices before upgrading** (see documentation/certificates.md) (GHSA-m77f-vf77-96ww)
  - breaking: this breaks ASA imports on installations that have "check certificates of firewall connections" switched on. Fresh installs have it on by default. Those imports fail after the upgrade until the verified host keys are added. The upgrade lists the affected ASA managements, and until their next successful import admins see them in a warning at the top of every page together with the instructions.
- middleware REST API: every list endpoint is paged with one central page size (#5561)
  - new setting "Max objects per REST API response page" (`maxRestResponseObjectLimit`, Settings - Defaults,
    default 10000, at least 100, at most 100000) is the maximum and default `limit` of all list endpoints. It replaces the fixed
    limits (`getIpDataForOwners` 10000, Flow catalog object lists 1000, group lists 250, `getImplTaskTargets` 1000)
    and is read at request time
  - new paging (`limit`, `offset`, deterministic order, response header `X-Has-More`, 400 for a limit outside 1 to
    the maximum or a negative offset) for `Rule/GetRulesByFilter` and `workflow/getAuditProofCriticalChanges`
    (`options.limit`/`options.offset`), `owners/get`, `User/Get` and `Group/Get`, `Members`, `Memberships`,
    `Resolve` (root keys) and `GET User`, `GET Tenant`, `GET Group`, `GET Compliance/designatedZoneMatrix/zones`
    (query parameters). `GetRulesByFilter` returns the number of rules of the page in `result.count`
  - breaking change for API clients that do not page: these endpoints return at most `maxRestResponseObjectLimit`
    objects per request; clients getting fewer objects see no difference. Flow catalog group lists now return up
    to 10000 groups per page instead of 250. LDAP member, membership and user lists and the user, tenant and
    group lists are now ordered (by dn resp. id)
  - `Rule/GetRulesByFilter`, `owners/get`, `getAuditProofCriticalChanges`, `designatedZoneMatrix/zones` and the
    user, tenant and LDAP lists (`GET User`, `User/Get`, `GET Tenant`, `GET Group`, `Group/Get`, `Members`,
    `Memberships`, `Resolve`) now use the rate limit policy for expensive requests (at most 2 concurrent requests per
    user)
  - the UI reads every page of the user, tenant and LDAP group lists, so it shows complete lists as before; a list
    that still has further pages after 1000 pages is reported as an error instead of being shown incomplete

## 9.8.3 - 26.10.2026
- modelling: new setting "Network Areas excluded from Common Services" - network areas listed there are not offered for selection in common services and cannot be added to them; existing common services containing such an area can only be saved after removing it (#5406)
- modelling: fix destination area check using the "in Source" flag of common network areas instead of "in Destination"
- request workflow: the device specific settings autoPlanImplementation and autoPlanImplementationForRules (renamed from planImplementation and planImplementationOverrideForRules) decide which implementation tasks are created automatically, independently of the planning phase
  - rule tasks (access, rule_modify, rule_delete) need both settings, all other task types autoPlanImplementation; the default of autoPlanImplementationForRules is false
  - devices entered in the request take precedence over the path analysis algorithm; if the action finds no target, one implementation task without gateway is created
  - breaking: implementation tasks are only created by the state action "create implementation tasks", no longer when a ticket leaves the approval phase; the action follows the auto plan settings. installation and upgrade provide the action unless one of this type already exists, but do not attach it: an administrator has to attach it to the state in which tickets enter the implementation (e.g. "approved", without approval phase the state ending the request phase), otherwise no implementation tasks are created automatically. With scope ticket it runs once all request tasks have passed the approval, with scope request task at every approved request task
  - the device specific settings page warns if rules are planned automatically without path analysis algorithm or manually without active planning phase
  - interface requests from modelling still get their implementation task when they are created, independently of the action and the auto plan settings
- Workflow Customizing: the option "auto-create implementation tasks" is split up: the new setting reqDeviceInput (never, enter device in request, one task for all devices) and the new path analysis algorithms "For each device" and "First device (if available)"; consider bundling and display bundled tasks as one are grouped as bundling options
- path analysis REST endpoint resolvePathDevices: the device selections "for each device" and "first device (if available)" are no path analysis, so they can neither be requested nor serve as configured default (400 like none)
- the upgrade translates reqAutoCreateImplTasks into reqDeviceInput and the path analysis algorithm and removes the old config key; with an active planning phase of access tasks reqDeviceInput becomes "never", as the device field was hidden there before (if the planning phase is switched off later, set "Devices in request" in Workflow Customizing); the auto plan settings are not derived from the planning phases, an administrator sets them (default: auto plan Yes, for rules No)
  - "after path analysis" ran the routing based path analysis independently of the configured algorithm; now the configured algorithm applies, which is "None" unless changed, so no gateway is found. Select "Network Zone Tree", or attach a path analysis action writing the found devices to the device list before "create implementation tasks" (devices in the request take precedence)
  - "for each device" and "only for one device" replace the configured path analysis algorithm; a previously configured "Network Zone Tree" is then no longer the default of resolvePathDevices, so callers have to pass the algorithm
  - if the auto plan settings cannot be read, the defaults apply (auto plan Yes, for rules No)
- dependencies: update NuGet packages (AngleSharp to 1.8.6, bunit to 2.13.3, MailKit to 4.18.2, Microsoft.AspNetCore.Authentication.JwtBearer to 10.0.14, Microsoft.AspNetCore.Components to 10.0.14, Microsoft.AspNetCore.Mvc.Testing to 10.0.14, Microsoft.AspNetCore.OpenApi to 10.0.14, Microsoft.OpenApi to 2.13.0, Microsoft.Playwright to 1.64.1, MimeKit to 4.18.2, PuppeteerSharp to 25.15.0, Quartz to 4.6.2, RestSharp to 114.1.0, RestSharp.Serializers.NewtonsoftJson to 114.1.0, Scalar.AspNetCore to 2.18.3)
- dependencies: remove explicit System.Security.Cryptography.Pkcs pin from FWO.Mail; MimeKit 4.18.2 now references the patched 10.0.13 (GHSA-2fmv-rv2c-59x7, GHSA-846f-f764-76mx)

## 9.8.2 - 24.10.2026
- middleware REST API: `getAddressObjects`, `getDesignatedZoneMatrixZones` and `resolveZonesForObjects`
  now return each inclusive address range as the two-entry `ipRange` instead of separate `ipStart`
  and `ipEnd` fields; `getAddressObjects` returns an empty range for non-IP objects such as FQDNs
- workflow API: `createTicket` now creates object-create request tasks for submitted new network objects, services and time objects
- workflow UI: network and service group modification tasks provide management-aware selectors for existing groups,
  member add/remove editing, and read-only display of the requested changes
- workflow configuration transfer: export selected phases with a custom file name; import as a new configuration or merge into an existing one
- workflow configuration packages include referenced state names and `automatic_only` semantics; missing states are created, equivalent existing states are reused, and conflicting state IDs are rejected before import changes are made
- stored secrets (import credentials, LDAP and email passwords) are now encrypted with authentication (AES-256-CBC with HMAC-SHA256, encrypt-then-MAC) in the new format `fwo-v2:...` (#5476). Before, a wrong main key was only detected by an invalid padding, so about 1 in 250 decryptions with a wrong key (e.g. after a restore with another main key) returned a garbage secret that was then sent to LDAP, mail or ticket servers instead of failing with "Could not decrypt secret"
  - the UI, middleware, importer and database read both formats; the installer (install and upgrade) re-encrypts all secrets stored in the old format, the UI re-encrypts a secret in the old format when it is saved
  - the importer no longer uses the stored ciphertext as password when a secret in the new format cannot be decrypted, the import fails instead
  - versions before 9.8.2 cannot read the new format, so a downgrade requires re-entering the secrets
- fix owner recertification failing with "Object reference not set to an instance of an object" when an owner's app roles contain app servers without a name (#5572)
  - ip addresses added to an owner in the owner settings and the demo owner data are now stored with a name built from the app server naming convention; the upgrade names existing app servers without a name the same way
  - report links to app roles, groups and network areas whose names share a prefix now point to the right object

## 9.8.1 - 20.10.2026
- enforces immediate revocation: when an admin reduces a user's permissions, that user's open UI sessions now end at once instead of when the access token expires
- autodiscovery: alerts and alert log lines no longer contain the import credential secret of the super management; the upgrade removes it from existing alerts. Rotate the credentials of super managements used with autodiscovery, and purge old middleware logs where possible
- new REST endpoint `POST /api/pathAnalysis/resolvePathDevices` (roles admin, auditor): returns the firewall devices on the paths between every source and every destination, deduplicated and unordered, together with the algorithm and zone matrix actually used. This makes the network zone tree path analysis callable
  - sources and destinations: 1 to 100 entries each, given as inclusive range (`ipStart`, `ipEnd`) or CIDR network (`ipNetwork`), IPv4 and IPv6; networks with host bits and IPv4 written as IPv6 are rejected
  - options: `algorithm` (currently `networkZoneTree`), `matrixId` (only together with `networkZoneTree`) and a filter on device id and name; omitted options fall back to the configured algorithm and designated zone matrix
  - 400 reports every invalid key at once, including a configured default that cannot be used (algorithm none, no designated matrix); 404 a requested matrix that does not exist or holds no configured zones; 500 an unusable designated matrix
- the network zone tree analyzer rejects a zone matrix holding no configured zones instead of reporting no device since the auto calculated zones alone describe no path
- new shared request building block for IP address blocks (`IpRangeOrNetworkRequest`) with the address rules of flow compliance, for reuse by further endpoints
- UI report scheduling: help text and input tooltip for recipient email addresses now list all supported separators: comma ( , ), semicolon ( ; ) and vertical bar ( | )
- Refresh-token rotation now behaves predictably under concurrent requests, and an unreachable API during authentication is reported as a retryable 503. Before, it came back as a 400 with the raw transport error.
- dependencies: update NuGet packages (AngleSharp to 1.8.5, bunit to 2.12.5, PuppeteerSharp to 25.14.0, Quartz to 4.6.0)

## 9.8.0 - 20.10.2026
- main release of features from 9.7.2ff including bugfixing and security fixes

## 9.7.7 - 19.10.2026
- middleware REST API: unify address inputs for `getAddressObjectId`, `getFlowComplianceState`,
  `resolveZonesForObjects` and `createTicket.addressObjects`. Each address now uses exactly one of
  `ipHost`, `ipNetwork` or the two-entry `ipRange`; values follow the shared FWO IP parser and CIDRs
  are normalized to inclusive bounds. Breaking change: the legacy request fields `ipStart` and
  `ipEnd` were removed, so clients must migrate start/end pairs to one of the new representations.
  Response payloads and persisted workflow start/end bounds are unchanged
- First step towards replacing BlazorTable with FancyTable: the FancyTable based rules report from #5198 is added as a separate preview on a new Monitoring page that only shows up in Debug builds. The productive RulesReport.razor is unchanged.

## 9.7.6 - 18.10.26
- various sanitizing fixes for XSS (cross site scripting) in reporting, welcome message, and modelling

## 9.7.5 - 16.10.2026
- request workflow: the task types create object and modify object support time objects with name, start and end time
  - new element field `time` with columns start_time, end_time, time_obj_id (reqelement, implelement) and flow_timeobj_id (reqelement)
  - modify object searches the imported time objects of the management by name; the requester role may read them
  - a created time object is stored in the Flow DB like other single objects
  - implementation tasks of time objects follow the device specific setting timeObjectCreation; a time object task for a management set to ignore is rejected when it is saved
- request workflow: new setting "create objects separately (planned)" under Workflow Customizing, currently without effect

## 9.7.4 - 14.10.2026
- rename the hierarchical provisioning settings to device specific settings, as they are also used e.g. for importing: UI page (now settings/devicespecificsettings), help page, code and the tables provisioning_config_* (now device_specific_config_*)
- extend the device specific settings for Guardicore: object creation, common service separation, external ticket system, importer host, app-zone and network-area switches, dynamic IP labels, connection IDs, rule implementation and planning overrides
- migrate setting key names and option values; privately back up old overrides before enforcing the revised scope restrictions (see developer documentation on device specific settings)
- the migration keeps implementation planning on levels below a former "None" level and reroutes former Tufin SecureChange levels to the configured SecureChange system
- replace management.importer_hostname with the device specific setting importerHostName (Global, device type, manager; empty means every importer imports); the upgrade moves the most common host to Global and differing hosts to manager overrides, backs up and drops the column; the importer role may read only this setting

## 9.7.3 - 14.10.2026
- replace cloud client fields with selectable additional credentials; migrate existing values into encrypted credential secrets (#3766)
- the Cisco ASA importer decrypts the selected additional credential for enable mode
- modelling: auditors and admins can open the add and edit dialog of app roles again to try it out (closes #4968)
  - saving stays restricted to owning modellers: the save button is disabled and saving is rejected as well
  - deleting app roles stays restricted to owning modellers
- modelling: cancelled changes in the edit dialog of an app role no longer show up in the library until the page is reloaded
- modelling: if saving an app role fails, the dialog stays open with the changes not yet written, so saving can be retried;
  the library shows what has already been written
- request workflow: implicit approvals created when a task bypasses the approval phase are marked as system-generated and receive a configurable approval comment; the comment can be changed under Workflow Customizing
- request workflow: optionally display request tasks sharing a flow bundle ID as one task when their states match; differing states remain separate
- request workflow: ticket requester, priority, deadline, reason, and comments can be shown or hidden independently under Workflow Customizing; comments are hidden by default
- REST-created workflow tickets store requestor and request-contact metadata once at ticket level instead of duplicating it in every request task; the UI displays the external requestor as `name (id)` when available
- pin System.Security.Cryptography.Pkcs to 10.0.13 (GHSA-2fmv-rv2c-59x7, GHSA-846f-f764-76mx)

## 9.7.2 - 12.10.2026
- security (GHSA-695m-f6mv-9g72): a dn no longer identifies a subject across LDAP connections
  - every dn belongs to exactly one active LDAP connection, the one whose search or write paths contain it (the most
    specific path wins). Roles, groups, owner responsibles, workflow visibility groups and workflow assignments
    naming a dn therefore only apply to the user of that connection. User entries and groups that a directory reports
    outside its own paths are ignored
  - active LDAP connections must not share a search or write path (nested paths are allowed, the more specific
    one wins); saving such a connection is refused. The upgrade and the middleware start log a warning for existing
    connections sharing a path, whose users below that path can no longer log in until the paths are distinct
  - an LDAP connection lists up to 10 servers of its directory (ldap_server becomes an array, the REST parameter
    Address becomes the list Addresses), tried in order with failover. Replicas that were configured as separate
    connections have to be combined into one connection
  - the workflow compares requester and handler by local user id and resolves the groups of a caller in the
    directory of its local user
  - user administration acts on the directory of the local user only: change, password change and reset, and delete
    reject the id of another LDAP connection instead of acting on every directory holding the dn; adding a user
    requires the target connection when several are writable, and a group search covers one connection
  - local users are bound to the immutable object id of their directory entry (objectGUID, entryUUID, nsUniqueId,
    ipaUniqueID or GUID) at their next login with password, and follow a renamed entry (also a case-only change of
    its dn). If the dn of a bound local user later names another entry, login and token refresh are refused (A0008)
    and its sessions are ended until an admin deletes the local user. The upgrade ends the sessions of local users that are not bound yet, so every user
    has to log in with password once after the upgrade
- update NuGet packages: Quartz 4.4.0, PuppeteerSharp 25.13.1, Scalar.AspNetCore 2.17.14, AngleSharp 1.8.4,
  NUnit3TestAdapter 6.3.1; regenerate SBOM
- implementation tasks of object tasks are created per target management
  (group create/modify/delete, object create/modify). The target management follows the provisioning settings
  address/service object creation (super- or sub-management); request.impltask gets the new column mgm_id
- new workflow action "create implementation tasks" creates the missing implementation tasks of a ticket, also
  with an active planning phase; existing implementation tasks are kept
- the path analysis algorithm moved to the workflow customizing settings; "after path analysis" without an algorithm
  shows a hint, saving stays possible
- fix: implementation tasks of rule_delete tasks take the gateway of the rule element instead of the first element,
  so rule deletions from the modelling no longer get an implementation task without gateway
- the target managements of object tasks are resolved in the middleware (new endpoint
  POST /api/workflow/getImplTaskTargets for admin, the workflow roles and the modeller, limited to the managements
  visible to the caller), so the ui finds every sub-management without read access to the provisioning settings;
  the targets are resolved once per creation run; targets not visible to the caller are returned without name, so
  their implementation tasks get no management suffix in the title
- the implementation task table and the details of group and object implementation tasks show the target management
  ("not visible" for managements hidden from the user)
- getImplTaskTargets carries the expensive rate-limit policy and a request body size limit, pages its result with
  options.limit (default and maximum 1000) / options.offset and the X-Has-More header, orders the targets by name
  and id with the targets without name last, and limits the name filter to 256 characters; the ui reads every page

## 9.7.1 - 09.10.2026
- installer: show a summary of elapsed task time per role at the end of the playbook, longest first;
  repeated executions of the same role are combined, including handlers
- security (GHSA-f5f6-w5vg-mxp9): make TLS certificate checking of outbound connections to external systems
  configurable with one switch per connection type, validated against the host trust store:
  - firewall connections (importCheckCertificates): now also covers autodiscovery and Check Point change
    requests, which accepted any certificate so far; the importer uses the OS CA bundle instead of certifi
  - email servers (new emailCheckCertificates) and external ticket systems (new
    extTicketSystemsCheckCertificates), which accepted any certificate so far; certificate revocation is not
    checked online (no CRL / OCSP requests), as for all other connections
  - fresh installations check all connection types by default. Upgrades keep the value of importCheckCertificates
    and switch the new email and ticket system checks off where such a connection is configured. Two connections
    can behave differently after an upgrade:
    - autodiscovery and Check Point change requests follow importCheckCertificates: with checking switched on,
      they are now checked as well, against the trust store of the middleware and UI hosts
    - the importer names the OS CA bundle explicitly for the Check Point, FortiManager and FortiOS API calls, so
      REQUESTS_CA_BUNDLE no longer applies to them (OPNsense imports and config downloads still use it if set);
      add a private CA to the trust store of the importer host instead
  - unchecked connections are reported once per endpoint in the log
  - the Tufin RLM app data customizing script reads checkCertificates from its config file
  - remove obsolete certificate options: the log-only ssl_verification/suppress_cert_warnings arguments of
    the importer's import_management, and the undeployed, non-functional API helper scripts in
    roles/api/files/scripts (with their "--ssl" option, which switched checking off by default) together
    with the fwo_api.py scripting copy they relied on
- security (GHSA-cg7h-hr7j-pr7w): bound the importer's direct import of config files from a URL or local file
  - redirects are no longer followed; a redirect is rejected with its target in the import error
  - downloads are streamed with a size limit of 256 MiB (decompressed, also checked against Content-Length),
    5 minutes per read and 30 minutes in total, checked while the data arrives
  - local files must be regular files (no devices or pipes) and are read up to the size limit only
  - autodiscovery skips domains and ADOMs whose name is in URI form, so a remote manager cannot make the
    importer read from a URL or local file
- security (GHSA-3v53-q5h9-pvfh): no demo data by default
  - add_demo_data now defaults to the value of testkeys: a standard installation creates no sample users,
    owners or devices with publicly known passwords; installations with testkeys=yes get them automatically
  - demo data can still be requested explicitly with -e add_demo_data=yes, which logs a security warning
  - upgrades leave existing demo data in place, including the users user1_demo and user2_demo with their
    publicly known passwords. Remove it with the "Remove Sample Data" buttons in the settings (users, groups,
    tenants, managements, credentials, owners). The users page and the daily check only know users that logged
    in at least once: click "Synchronize to LDAP" on the users page first and reload the page, so that the demo
    users of the internal LDAP are listed and removed as well; the daily check raises an alert as long as known
    sample data exists
  - testkeys is defined for all hosts in inventory/group_vars/all.yml (it was only set for the middleware), so
    all hosts of a distributed installation agree on creating the demo data
  - the GitHub test installations request demo data explicitly, as the JWT integration test logs in with a user
    of the sample LDAP data
  - remove the unused fixed importer_password from the middleware inventory
- security (GHSA-3cwm-h5cm-r3f8, rated low, accepted risk): harden the SonarCloud workflows, which keep building
  pull requests of trusted fork owners with the Sonar token in the pull_request_target context
  - remove all caching from both SonarCloud workflows, so that a cache entry written by pull request code
    cannot run in later runs
  - pin all actions of both SonarCloud workflows to commit SHAs
  - pull_request_target runs use the workflow file of the default branch (main), so the hardening takes effect
    for pull requests once it has reached main
  - document the accepted residual risk and its conditions (project-scoped token with Browse and Execute
    Analysis only, no other secrets, no caches) in documentation/developer-docs/github/sonarcloud-workflow.md
  - a policy test enforces the conditions that can be checked from the repository; it reads the workflows with a
    YAML parser, so comments, quoting, anchors, flow collections, dynamic secret indexes or a checkout with
    gh pr checkout cannot hide a violation
- security (GHSA-qqm3-cf7w-65wr): the middleware endpoint starting the external requests of a ticket no longer
  accepts foreign ticket ids
  - modellers may only start the external requests of tickets whose request tasks all belong to owners they
    may edit; other or unknown tickets are answered with 404, admins keep access to all tickets
  - completed tickets and tickets whose external requests are still being processed are refused (409)
  - a new unique index allows at most one active external request (one without finish date) per ticket, so
    concurrent calls cannot start the request chain twice; requests closed manually by an admin now get a
    finish date as well, and upgrades set the missing finish dates of already closed requests
- security (GHSA-fhcc-7hg5-jj89): the compliance report api (POST /api/Compliance/Report) is limited to the
  caller's scope
  - only admin and auditor may call it, as in the UI; reporter, reporter-viewall and recertifier now get 403
  - the report runs with the caller's own permissions and covers the requested managementIds; a management
    that is not visible to the caller or not relevant for the compliance check is answered with 400
  - the report shows the stored results of the last compliance check instead of running a new check
  - failures are answered with an error status (401, 429 or 503 with Retry-After, 500) instead of an empty
    report, which means no violations
- security: LDAP login
  - a login looks up exactly one directory entry with an exact, escaped filter on the login attribute
    (sAMAccountName for Active Directory, uid for OpenLDAP; for the default type the sAMAccountName of an entry
    that has one, otherwise its uid) and checks the
    password only for that entry. Breaking change: users who logged in with their cn, userPrincipalName or mail
    address, or with another than the first value of a multi-valued uid, have to use their account name now.
    Logins with the userPrincipalName or the mail address are not supported on purpose: these names are not
    guaranteed to be unique, and a login matching several entries could select another account than intended
  - login names containing LDAP filter characters (*, \\, (, ) or NUL) are rejected without directory access
  - logins are limited per client address (30 attempts per minute) and per user name and client (10 failures per
    minute); the UI and middleware hosts are exempt from the per-client limit. At most 16 directories per login,
    32 waiting logins and 4 parallel user searches and password checks are allowed, and all directory work of a
    login has to finish within 10 seconds. Refused logins are answered with 429 (A0006) or 503 (A0007) and
    Retry-After; the limits can be set in fworch.json (login_* keys, see documentation/auth/README.md). A
    login_* value of the wrong type is ignored with a warning instead of stopping the middleware, and the
    installer also accepts login_trusted_client_hosts as a JSON list given as a string
  - when a login runs out of time or is cancelled, its LDAP connections are closed, and every directory operation
    of a login waits at most 10 seconds for an answer, so a directory that does not answer cannot keep the LDAP
    slots occupied for longer than 10 seconds after cancellation
  - login attempts of a user that are still running count as possible failures, so concurrent guesses cannot
    exceed the failure limit; the group and role lookups of logins share the 4 parallel LDAP operations
- security (GHSA-v8hx-cx2q-j75v): the tenant visibility of rule sources and destinations (rule_from /
  rule_to) no longer depends on unrelated devices
  - the full rulebase check used the device of an arbitrary rule instead of the device of the checked rule,
    because the row parameter had the same name as its table; a tenant could therefore see the ip filtered
    sources and destinations of a rule as soon as any other device or management was fully visible to it,
    and lose sight of those of a fully visible device
  - the row parameters are renamed (p_rule_from / p_rule_to) and all columns are qualified
  - the full visibility of a rule no longer uses the obsolete rule.dev_id, which the importer does not write
    (so far, unshared device and management mappings of a tenant had no effect on rules). A rule is fully
    visible if the tenant has an unshared mapping to its management or to one of the gateways it is enforced
    on (rule_enforced_on_gateway); for a rule that applies to all gateways, or a nat rule, to a gateway linking
    its rulebase. An access rule installed on targets that are no gateways of the management (e.g. a gateway
    group) is not fully visible. Only gateway links valid for the rule version count: a rule or rulebase moved
    to another gateway is no longer fully visible through the old one, while historic rule versions stay
    visible through the gateways they were enforced on. Gateway links only count within the rule's management
    or a child of its global management; foreign gateway entries left by the v9 migration cannot grant visibility.
    A gateway entry also only counts while the gateway links the rule's rulebase: the v9 migration gave rules
    installed on "Policy Targets" entries for the gateways of all rulebases, also of the same management.
    This applies to rules, rule sources and destinations
    and to the tenant simulation, which now lists the rules of the rulebases linked to a gateway
  - upgrades date the rulebase links and gateway entries created by the v9 migration back to the lifetime of the
    migrated rule versions, so rule versions removed before the upgrade to v9 stay visible to the tenants of
    the gateway recorded on each v8 rule; each gateway/rulebase link is restored only as far back as those rules
    prove it existed. Other gateways, including those added before the migration but after an old rule version
    was removed, do not gain that version's history; links added later and data imported by v9 are not changed
  - a new index on rule_enforced_on_gateway (rule_id) keeps these checks fast
  - plain network objects (no group) used directly in a rule are matched against the tenant networks by their
    own address; so far only group members were matched, as the importer writes objgrp_flat rows for groups
    only, so such rules were not visible to the tenant. This also applies to the tenant simulation of objects
    and rule changes; the simulation of objects determines the visible objects set based (about 15 times
    faster than with a check per rule source and destination)
  - a database integration test checks the visibility in a rolled back transaction, including unrelated
    visible devices and managements (with rule.dev_id set as in older data), negated sources and destinations,
    rules enforced on one or several gateways, rules for all gateways, nat rules, rules installed on unknown
    targets, moved rules and rulebases, historic rule versions, full management visibility and the admin tenant;
    a second one runs the 9.7.1 upgrade twice and checks the certificate switches and the migrated gateway links
- security (GHSA-p8qh-59qx-rjj4): the Cisco ASA importer no longer imports access-list entries it does not fully
  understand with a broader meaning
  - so far an address it did not understand (e.g. "interface inside", a source port, any6) became "any", unknown
    port operators (lt, gt, neq) and icmp types became any port or any icmp, unknown trailing tokens were ignored,
    and entries that failed to parse were skipped with a warning (dropping e.g. a deny entry)
  - every token of an extended access-list entry must now be understood; otherwise the import fails with the
    config line number, token position and the unsupported construct, and the last imported config stays
    unchanged. This includes port numbers and names (0 to 65535, known names, ranges in ascending order)
  - newly supported: any6, IPv6 hosts and prefixes, name aliases in subnet addresses, lt / gt ports, icmp types,
    log options, "line N" and time-range (imported as rule time with a time object named like the time-range;
    its absolute and periodic times are not imported)
  - service object groups keep all members: every second of several consecutive group-object or "service-object
    object" lines was dropped so far
  - the services of the imported rules keep the restrictions of the entry: a protocol group with a port gets that
    port for each of its protocols (so far any port), a port group of a tcp or udp entry only contributes its
    services of that protocol (as a group named "<group> (tcp)" if it has others), icmp6 types and sctp ports
    are kept, and numeric protocols get their protocol number (so far 0). A port or service that cannot be
    represented fails the import instead of being imported as any
  - still not supported (import fails): interface, user and security-group addresses, source ports, neq and
    icmp codes
  - rule uids of entries that were already parsed correctly do not change. Entries whose meaning changed (icmp
    with a type, lt / gt ports, any6 and IPv6 addresses, subnets given by a name alias, entries with a
    time-range) get new uids, so they show up as removed and added on the first import after the upgrade
- security (GHSA-4qpx-88jv-297x): the per-ticket locks of the middleware workflow action endpoint no longer pile up
  - a lock exists only while a request holds or waits for its ticket and is removed afterwards, so requests with
    many different ticket ids no longer grow the middleware memory; waiting stops when the client aborts
  - at most 1000 tickets, 32 requests per ticket and 8 tickets per user are locked or waited for at the same
    time; further requests get a retry message and are not processed. Ticket ids of 0 or less are rejected
- security (GHSA-m87v-j229-2g65): bound the work single middleware REST requests can cause
  - every user may send 600 requests per minute (with bursts of up to one minute's budget); getFlowComplianceState,
    getIpDataForOwners and the Flow catalog lists additionally run at most 2 requests per user at the same time
    and accept request bodies up to 1 MiB. Rejected requests get 429 with Retry-After. Service accounts,
    anonymous tokens and unauthenticated requests are not limited here; the limits can be set in fworch.json
    (rate_limit_* keys, see documentation/auth/README.md)
  - breaking change for API clients that do not page: getIpDataForOwners returns at most 10000 applications per
    request, getAddressObjects, getServiceObjects and getTimeObjects at most 1000 objects and getAddressGroups
    and getServiceGroups at most 250 groups (new root keys limit and offset for the Flow catalog lists). The
    response header X-Has-More tells whether further entries follow
  - getFlowComplianceState loads all requested policies with one query and accepts at most 100 entries each in
    source, destination, service and policies
- security (GHSA-frxw-mwhq-xgjq): failed initial workflow actions of a new ticket are no longer reported as success
  - the ticket stays saved, but the failure is recorded in its change history and raised as an alert
  - the createTicket api returns the new field actionsStatus (completed or failed)
  - a ticket that was saved but could not be read back is reported as saved with failed initial actions (which are
    not executed then) instead of as not saved, so that api clients do not create it a second time
- security (GHSA-2xpm-58hq-qwvm): getServiceObjectId no longer picks one of several matching portless services
  - if more than one service object matches (e.g. several icmp services), the lookup answers with 409 and the
    candidates instead of an id; services with ports and the canonical ANY service are unique
- security (GHSA-8hf3-3hp5-gj32): verify installer downloads against pinned values
  - the Hasura container image is pinned by digest and the installer checks that the running server has the
    configured version; the Hasura cli, dotnet-install.sh (pinned to a commit of dotnet/install-scripts) and the
    Microsoft repository .deb are checked against a checksum, the Microsoft repository .rpm and the EPEL release
    package against signing keys with pinned fingerprints, before they are executed or installed; Chrome for Testing
    is still fetched without a pinned value
  - remote servers are connected with StrictHostKeyChecking=accept-new instead of no: a changed host key aborts
    the installation (see documentation/installer/install-advanced.md)
  - all actions of the GitHub workflows are pinned to commit SHAs; policy tests reject unpinned actions, container
    images without digest, downloaded scripts and .deb packages without checksum, downloaded .rpm packages without
    signature check and disabled host key checking in the inventory or ansible.cfg
  - Chrome for Testing keeps following the current stable release (accepted risk, documented)
- security (GHSA-9j26-vffp-8f83): fix the release build of the UI, which the installer uses
  - an unexpected error while checking the report filter is now logged in every build configuration; the
    filter input is shown without error marker, details appear in the UI in debug builds only
  - a new job of the test install workflow builds all projects in Release configuration
- security (GHSA-jhj7-f9vj-r9v8): auditors could read the Authorization header string of external ticket systems
  in the ticket system configuration and in every external request created with it (external request monitoring)
  - external ticket systems now reference a credential (username and encrypted password, no key pair) instead of
    keeping the header string; the middleware builds the basic authentication header right before each call to
    the ticket system (also for the requester lookup) from the credential the ticket system currently references,
    so a changed password or a newly selected credential applies to open requests as well; the credential stored
    with a request is used if its ticket system was removed or no longer has the URL and type the request is sent to
    (e.g. reused id, moved to another server), so a configured credential does not go to another endpoint. A header
    that cannot be built when sending counts as a failed attempt of the request
  - the table import_credential (and its sequence) is renamed to credential, as credentials are no longer used for
    imports only; the GraphQL root fields change accordingly (credential, insert_credential, ...), the management
    relationships and columns keep their names. The UI calls them credentials, the C# class ImportCredential is
    renamed to Credential
  - credentials still used by an external ticket system cannot be deleted, neither in the settings nor by removing
    the sample data
  - upgrades move a basic authentication header string of the form "Basic base64(username:password)" into a new
    credential named "<ticket system> (external ticket system <id>)", and existing requests of such a ticket system
    reference it instead of their header string if they are sent to the URL and type the ticket system has now;
    other header strings (e.g. tokens) are removed from the ticket systems, select a credential for them; the header
    strings of all other existing requests are kept, encrypted with the main key. The external request monitoring
    shows such a header as "****".
    Rotate the passwords of the ticket system accounts, as they may already have been read
- api: upgrade hasura graphql API to 2.50.3
- importer: long-running imports no longer fail when the access token expires - the importer now refreshes it via refresh token (proactively and on demand) and resumes, including mid-way through a chunked API call

## 9.7.0 - 07.10.2026
- resolve reverse DNS asynchronously with shutdown cancellation; reuse stored names and empty
  results across imports and allow disabling new lookups in Settings - Logging. A lookup without
  definitive answer (DNS server unreachable, server failure, refused) is repeated by the next import;
  once no DNS server can be reached, an import skips its remaining lookups instead of waiting for
  each of them to time out.
- store aggregation period and import time on each log row. The table heading uses only the
  displayed rows; mixed or unknown periods are shown per row. Existing rows retain unknown
  timing until reimported. Counts and timing are updated together, including additive imports.

- enrich imported log data with the external application IDs and network areas containing each
  source and destination address, plus reverse-DNS names. The connection log table displays the
  six new values and leaves unavailable metadata empty. The values are calculated once per import
  batch from the owner networks and area address ranges and stored per address in
  logging.ip_metadata, so an address logged by several owners is enriched once and carries the
  applications of every owner it belongs to. An address the log entries no longer refer to loses
  its metadata with the next import run, so the enrichment does not outlive the configured log
  data retention.
- rename the area IP data conversion script convertNwObjDataFromGit.py to
  convert_area_ip_data_from_git.py. The upgrade removes the old file and moves a configured subnet
  data import source pointing at the delivered script to the new name.
- add generate_area_ip_data.py, which generates sample area IP data covering the app servers of an
  app-data file; generate_app_and_log_data.py now also writes this area IP data file.
- the log table heading names the period the log counts were aggregated over and the import time,
  localized, e.g. "Logs (aggregated over 1 Week(s) until 10/5/2026)", the import ending the period.
  Settings - Logging can enable displaying the time of the import in the heading (default: off). The period is the new
  setting Settings - Logging - default log time range (default: 7 days, used for CSV imports), which a
  log data import file can override in the new optional top-level field log_time_range_in_seconds.
  The middleware warns about entries logged outside the supplied period. New setting to hide the log time column (default: on) (issue #5391).

## 9.6.2 - 02.10.2026
- installer: Red Hat Enterprise Linux 8 is no longer supported. Fresh installations and
  upgrades now stop before changing the host if its OS release is unsupported. Supported
  platforms are Debian 12+, Ubuntu 22.04+ (LTS only), Red Hat Enterprise Linux 9+ and Rocky 9+;
  Debian testing/unstable are also accepted. Move existing RHEL 8 installations to a supported
  platform before upgrading. `allow_unsupported_os=true` bypasses the guard with a warning
  for development and testing only; it does not make an installation supported
- SBOM: stable releases include CycloneDX source SBOMs. The installer can optionally generate
  combined source and installed-host SBOMs with `generate_sbom=true`; generation is disabled
  by default
- add workflow task types object_create and object_modify for a single network object (host, network,
  address range) or service that stands alone without a group. Only the request side is covered: the
  tasks can be created, edited, approved and passed through the workflow; implementation tasks show the
  object read-only. External ticket systems reject both task types, the Check Point integration follows in a
  later version
- the workflow action "create flow" stores the object of an object_create task as flow object in state
  requested (or binds it to the flow object of the same values) and links the request element to it, as it
  does for group members; object_modify is not mapped to the flow database yet
- object_modify references an existing imported object, which is selected through a server side search
  limited to the visible managements. The old values are stored in the task as unchanged element, the
  new values as modify element, as rule_modify does for the rule content
- the requester role may read active network objects and services of its visible managements (only the
  columns needed for the search, at most 50 rows per query)
- the upgrade copies the group_create state matrices of every workflow configuration for both new task
  types; both task types stay unavailable until an admin adds them to the available task types

## 9.6.1 - 05.10.2026
- add a management rulebases view to the rules report: select start rulebases per management instead of
  gateways (including rulebases without a gateway link); each selected rulebase is reported with the
  rulebases linked from it for the gateways using it
- make the default rules report view (gateway rules or management rulebases) configurable globally
  and personally; personal settings take precedence and saved report templates retain their view
- seed the global default as gateway-based for fresh installations and upgrades, preserving an
  existing configured value during upgrades
- add index on rulebase_link.to_rulebase_id to speed up the management rulebases view
- dependencies: update NuGet packages (AngleSharp to 1.8.3, coverlet.collector to 10.1.0, MailKit to 4.18.1, Moq to 4.21.0, PuppeteerSharp to 25.12.0, Quartz to 4.3.0, Scalar.AspNetCore to 2.17.13)
- request workflow UI: split request-task metadata and element editing into dedicated components while keeping the task type synchronized across the editors
- request workflow UI: fix task-type initialization when creating a task after viewing an existing task, and keep the selected gateway option stable when "All" is selected
- request workflow UI: correct owner-field layout and improve request-task, implementation-task, ticket and access-element test coverage through dedicated test fixtures
- clarify the localized Object Catalog and Service Catalog labels
- autodiscovery (FortiManager): an ADOM whose UID changed on the FortiManager is now recognized as existing
  (matched by ADOM name within the same super manager) instead of being proposed for deletion and
  re-creation; VDOMs missing in FWO are offered for addition. The name fallback is skipped if another
  ADOM already matches the management by UID

## 9.6.0 - 30.09.2026
- middleware: upgrade of the job scheduler Quartz.NET from 3.21 to 4.1 (Quartz.Extensions.Hosting and
  Quartz.Serialization.Json are no longer separate packages), together with updated NuGet packages for
  MailKit/MimeKit, PuppeteerSharp, Scalar, IdentityModel and the test tooling; SBOM regenerated
- middleware: stopping the middleware now signals cancellation to running scheduled jobs instead of waiting
  for them to finish. Each job stops at its next checkpoint and leaves no half-done result behind: a
  cancelled report is neither archived nor sent, an interrupted app data import closes its import control as
  unsuccessful and does not deactivate the apps it has not reached, and an interrupted device auto discovery
  does not report the managements it has not reached as deleted
- middleware: jobs get up to 2 minutes to unwind on shutdown; the systemd unit fworch-middleware now allows
  180 seconds (TimeoutStopSec) before killing the process
## 9.5.10 - 29.09.2026
- add database storage for hierarchical provisioning configuration nodes and sparse per-node setting overrides
- add DTOs for hierarchical provisioning configuration
- add UI page Settings - Provisioning settings (settings/fwconfigprovisioning) to view (auditor) and edit (admin)
  the provisioning settings per level Global > Device type > Management > Gateway, including a help page
- provisioning settings are inherited along the current device hierarchy; a management or gateway moved to another
  device type or management inherits from its new parent levels, and its stored node is moved there on the next save;
  the settings manager resolves values only along a ProvisioningScopePath built from the current management and
  gateway objects, never along the stored parent links (guarded by a unit test)
- restrict Hasura permissions on provisioning_config_node: node identity (id, node_type, object_key) is no longer
  writable and the global node can no longer be deleted; the database enforces node types and a single global root
- the provisioning settings page loads all stored nodes with one query and resolves a level with one query for all
  its parent levels, instead of one query per node or level
- the placeholder value Undefined of the provisioning setting enums is rejected when storing and reading an override
- auditors see the provisioning settings with all editors disabled
- the provisioning settings editor is locked while a save is running, and retained Fortinet-only values are shown as
  dormant overrides with an action to clear them after a management or gateway is moved to another device type
- Interface-request notifications are suppressed for inactive requested owners, incomplete legacy
  requests and unresolved requesting owners; suppression records include the reason and resolved
  subject placeholders
- Daily reminder checks evaluate whether a notification is due before recording a suppression, so
  non-due reminders do not create audit noise or advance the notification definition's last-sent
  state
- add upgrade seed for request task sort configuration
- new network zone tree path analysis: for every combination of a source and a destination ip range
  it determines the firewalls between them from the paths to the root network and to the internet
  that the zone matrix stores per subnet, cutting both paths at their lowest common ancestor.
  Traffic from or to the internet zone is answered with the internet path of the other side, and a
  range that falls into the auto calculated catch-all zone yields no path. The algorithm lives in
  the new library FWO.NetworkTopology and works on data alone, without database access. It can be
  selected as "Network Zone Tree" under the path analysis algorithm setting, but no function calls
  it yet - the REST endpoint that exposes it follows in a later version
- the configuration key `complianceDesignatedZoneMatrix` is renamed to `designatedZoneMatrix`,
  because the designated zone matrix is used beyond compliance. The upgrade renames the existing
  entry, so an installation keeps the matrix it had configured
- the path analysis based on routing tables moved into the class `RoutingBasedPathAnalyzer` without
  any change in behaviour, so that both procedures sit behind one interface
- network_zone.device_ip_range_root and network_zone.device_ip_range_internet can now be read per
  matrix through the api, including the name of the device on the path
- matrix import now rejects paths to root that do not describe one tree. A gateway may name only
  one successor towards the root across all subnets of a matrix, and the successors must not form
  a cycle. The error names the gateway and both successors, so the gateway can be located in the import file. Paths to the internet stay unchecked, as several routes there are intended. A matrix
  whose root paths contradicted each other was imported before and made the path analysis report
  routes that do not exist

## 9.5.9 - 28.09.2026
- security fix (SEC-11): a local user was identified by its dn alone, although a dn is unique only
  inside the directory that holds it. The same dn in two connected LDAPs therefore resolved to one
  local user: the login of the second directory's user took over the row of the first one,
  overwrote its tenant and directory, and received a token for that local subject. A token refresh,
  a scheduled report and the report and normalized config endpoints could likewise rebuild a user in
  the wrong directory. A local user is now identified by its LDAP connection and dn (new unique key
  uiuser_ldap_connection_id_uuid_key replacing uiuser_uuid_key); a user that is already known
  locally is only authenticated in its own directory and must resolve to the same local user again;
  the UI loads the session user and the self-service permissions of uiuser match the local user id
  of the token instead of the dn; and the password change flag is set by local user id.
  Admin-delegated token requests can select the target's LDAP connection with
  options.targetLdapId; without it, a target found in multiple directories is rejected instead of
  silently choosing the first account.
  The upgrade binds local users that belong to no LDAP connection to their directory where it is
  unambiguous and lists the remaining ones as a warning: such a user gets a new local user at the
  next login unless uiuser.ldap_connection_id is set by hand before
- security fix (SEC-15): the fw-admin role could change tenants, managements and credentials of all
  tenants: its Hasura permissions had no tenant restriction, and the tenant update endpoint of the
  middleware (which writes with the middleware's own role) accepted it as well. The role was not
  assigned by default and is removed from every layer: LDAP, JWT default role, middleware
  endpoints, Hasura permissions, UI and help texts. The upgrade deletes cn=fw-admin from the
  internal LDAP and lists its former members in the installer output; they need another role or
  group where they still need access
- security fix (SEC-15): deleting credentials a management still used deleted that management with
  all of its imported data (import credential) or silently unbound them (export credential). Both
  foreign keys refuse such a deletion now, and the credential settings name the managements that
  have to get other credentials first, also when removing sample data. A management can still be
  pointed to another host while keeping its credentials; this is left to the admin role, see
  documentation/auth/rbac.md
- security fix (SEC-19): every role reachable from a UI session could list all local users of all
  tenants together with their dn, tenant, LDAP connection, last login, password flags and password
  history. Roles other than admin and auditor now see their own user, the users of their tenant, or
  all users when they belong to tenant0, and of these only id, user name, first and last name, email,
  dn and language; they see only their own LDAP connection. Their own login time, password change
  time and password change flag are read through the new self-only computed fields own_last_login,
  own_last_password_change and own_password_must_be_changed (new query getOwnUser used by UI login,
  user settings and report generation). The auditor no longer reads the password history. The JWT
  always carries x-hasura-tenant-id (0 when no tenant could be resolved). In installations with
  several tenants, a user of one tenant no longer sees the name of a workflow handler, requester or
  comment author, or the owner of a report, who belongs to another tenant

## 9.5.8 - 28.09.2026
- REST workflow request creation accepts a `preWorkflowTicketReference` and stores it on the created
  ticket so integrations can retain the reference to the preceding workflow ticket
- Harden the versioning workflow: a product version is now sealed by its `vX.Y.Z-dev` or `vX.Y.Z` tag, and the new "Version gate" GitHub action blocks pull requests that would merge onto a sealed version or open a new version before the previous one was sealed
- The new "Version tag guard" GitHub action reports version tags created on a commit carrying a different `product_version` and merges that landed on an already sealed version
- The "Version gate" also checks the database upgrade scripts a pull request touches: a script named above `product_version` is never selected by the upgrade play, and one named for a version the base branch has already passed is skipped by every installation that has taken that version, so both are refused. Upgrade scripts must carry a plain `major.minor.patch` name without zero-padded components, scripts of older versions must not be modified, and no script at or below the current version may be deleted

## 9.5.7 - 28.09.2026
- security fix (SEC-01): the auditor role could update the columns of its own uiuser row that define
  who the account is - uuid, uiuser_username, tenant_id, ldap_connection_id and the password flags.
  A login and a token refresh derive the roles of a user by resolving uiuser.uuid against LDAP, so
  rewriting that column let an auditor have its authorization rebuilt as a different, more
  privileged subject. Self-service updates of uiuser are now limited to uiuser_language for every
  role except the middleware, and each of those permissions constrains the row after the update as
  well as before it, so an update cannot move a row to another subject
- security fix (SEC-04): the LDAP connection test is a POST instead of a GET carrying a body, so
  the credentials entered for a test are no longer part of a request that proxies and http clients
  handle inconsistently and may cache or log
- security fix (SEC-06): the workflow action endpoint could be asked to execute the side effects of
  a state change more than once. The state of a ticket or task is persisted before its actions are
  requested, so the endpoint could only check that the object already stands in the requested state,
  which stays true after the transition happened and therefore let the same request be replayed to
  send mails, raise external requests or create flows again. The new table
  request.state_change_execution records which state the actions of an object were last executed
  for; the middleware claims it in a single statement, and a repeated request now executes nothing
  and shows the warning E8018 instead. Known limitation: workflow monitoring in the modes that
  suppress state actions sets a state without recording it, so the next legitimate return to that
  state is refused the same way and shows E8018 - mail, external request and flow creation for it
  then have to be triggered again by hand
- security fix (SEC-09): the flow catalog tables were readable without restriction by every workflow
  role, and a request element could be pointed at any flow entry by id. A requester could therefore
  enumerate flow objects an administrator had hidden or retired, attach them to a task, and reference
  the canonical any-IP-protocol service, which is an internal representation the platform writes for
  itself. The same eligibility predicate is now enforced at all three layers: the Hasura select
  permissions of the workflow roles on flow.nwobject, flow.svcobject and flow.timeobject return only
  entries that are offered in the request module, not retired and in a live state, and exclude
  negative protocol ids; the Hasura insert and update permissions on request.reqelement refuse a flow
  object, flow group or protocol id that does not meet it; and the flow creation refuses an element
  whose stored flow id names an entry that has since been hidden or retired instead of following it.
  The request module reports a refused element instead of failing the save with a permission error.
  Negative protocol ids stay reserved for the middleware, which continues to attach the canonical any
  service when it turns a protocol-agnostic request into a flow
- security fix (SEC-10): report and notification html is assembled from stored values - object, service,
  device, management and owner names and section headers - and several of those were written into the
  generated document without being encoded for the place they land in. The headless browser that renders
  an export to pdf loaded subresources, so markup smuggled into such a value made the server itself issue
  outbound requests. The renderer now runs with scripting off and aborts every request except the document
  it starts from, and exported documents carry a content security
  policy that denies everything but their own inline styling. The link a report builds around an object
  encodes each part for its own context and refuses a target that does not stay on the document, the table
  of contents no longer turns encoded markup from the body back into live markup, and the headings and
  the object, service and user tables of a rules report encode every imported field they show - name, uid,
  comment and group members. Report output changes in two visible ways: object anchor names are now quoted,
  and exported documents carry the extra policy element

## 9.5.6 - 24.09.2026
- variance analysis: the rule_owner prefilter is no longer blocked by every pending import. A rule import
  without policy changes cannot have changed a marker and is ignored, and where somebody is waiting for the
  result the analysis waits briefly for the mapping run instead of falling back to the much slower marker
  query. The wait is capped by the new setting varianceNameFieldWaitTime (0 disables it) and never happens
  in the background job
- variance analysis: a running full reinitialize of the rule_owner mapping is now detected, so the analysis
  no longer reads a half-rebuilt mapping and silently reports implemented connections as not implemented
- variance analysis: an empty prefilter result is accepted once the mapping exists at all, instead of
  running the full marker query for every owner that has nothing on a management
- variance analysis: every fall back to the marker query is written to the log with its reason and shown
  to the user once per analysis, so the remaining cases can be found without debug logging

## 9.5.5 - 23.09.2026
- workflow phase visibility can be configured per phase as `AnyTask` (the backward-compatible default) or `TicketState` (based on the ticket state).
- REST endpoint workflow/getAuditProofCriticalChanges now also returns a taskDiff for a ticket with audit proof critical changes: for each request task whose content differs from what was originally requested, the original and the current snapshot (a deleted task has no current snapshot; start, stop, additional info and the order of owners and elements do not count as a difference), and the manual audit proof critical implementation task changes with change time, user, change text and the snapshots before and after. The request filter applies to the implementation task changes; the request task comparison describes the ticket as a whole and is not filtered.
- new REST endpoint workflow/getTicket returns a workflow ticket with all its details in JSON: ticket header data, the request tasks with their elements, approvals, implementation tasks, owners and comments, and the ticket comments. It is available to admins and auditors. Besides the workflow state ids and names, the ticket carries the same status that flow/getRequestStatus reports. The optional options.filter restricts the returned request tasks by any of their scalar fields; the ticket itself is always returned when it exists, so a filter that excludes every task yields an empty task list, while a ticketId that names no ticket is answered with 404. All validation errors of a request are reported together.

## 9.5.4 - 23.09.2026
- rework modelling notifications and move interface-request notifications to centralized notification entries
- interface-request notifications now support separate request and reminder bodies plus optional CC to the requester
- UI: the log data shown with a modelling connection now fills the browser window. The table takes as many rows per page as the window allows instead of a fixed 25 and follows a window resize, so a maximised window no longer shows a quarter-filled table with a pager below it. A new page size reaches the table only while the first page is shown, so it never moves the user to a different part of the log.
- UI: auditors can now open the modelling forms of every application - connections, provided interfaces and common services - and read the log data shown in them. Saving, deleting and requesting firewall changes remain with the responsible owners holding the modeller role.

## 9.5.3 - 17.09.2026
- rule owner mapping: an owner import no longer collides with the unique index on rule_owner and no longer
  blocks the incremental processing; a failed run is no longer reported as a successful one
- rule owner mapping: a failing import no longer holds up the imports behind it and raises an alert
- rule owner mapping: an import that fails twice in a row is repaired by a full reinitialize. Where the run
  history the repair relies on cannot be decoded or cannot be written, the repeat is never established and
  the blocked repair is reported as its own alert, naming the config entry and saying whether it has to be
  reset or whether the middleware is missing write access. A run history that could only not be fetched is
  left as the transient case it usually is: the repair is one run late rather than gone
- rule owner mapping: a full reinitialize that matches no rule removes the obsolete mappings and alerts,
  instead of leaving the previous state in place. Without any rule base the stored mappings are kept
- rule owner mapping: a mapping setting saved while its rebuild failed is remembered for up to a week, so
  the next rebuild no longer reports its intended effect as a deviation
- rule owner mapping: a run history entry that cannot be read is no longer written over, and the monitoring
  page says so instead of showing it as an empty history. An entry that cannot be written raises an alert,
  because it stays perfectly readable while the recording has stopped - the page would keep showing the last
  run that was written as if it were the current state
- rule owner mapping: a problem that is still present is reported again and replaces its own earlier alert,
  so the open alert carries the time of the latest occurrence rather than the first one
- rule owner mapping: new page monitoring/rule_owner_mapping shows the last full reinitialize runs, the
  affected rules and what caused a difference
- rule owner mapping: new setting for the log level of mapping issues
- rule owner mapping: new AlertCode RuleOwnerMapping (52) for every alert of this area

## 9.5.2 - 21.09.2026
- centralize modelling and workflow change history in the public schema. The modelling change history table moves from modelling.change_history to public.change_history, so the GraphQL root field is renamed from modelling_change_history to change_history. Scripts and external integrations querying the old field name have to be adapted. Existing entries are migrated, the modelling history views are unaffected and continue to show modelling changes only.
- changes to workflow tickets are recorded in the same table after ticket creation, with the workflow phase and the previous and new values. Content changes made in the user interface by a user other than the requester are marked as audit proof critical. The recording is available to auditors via the API and is not shown in the user interface.
- change_history entries carry a module column naming the subsystem that wrote them, currently modelling or workflow. It selects which enum the object_type column uses and limits the modelling roles to modelling entries. Existing entries are migrated as modelling.
- change history entries written through the REST workflow endpoints name the authenticated caller instead of the middleware server, and carry that caller's user id in changer_id. changer_id therefore stays empty only for changes made by automation - background jobs and unauthenticated internal callers - so an audit can tell an automated change from a human one and resolve the human one to a user record even after a directory rename.
- new REST endpoint workflow/getAuditProofCriticalChanges returns the audit proof critical changes of a workflow ticket: the change history entries of that ticket which are marked as audit proof critical, meaning a content change made in a user session by someone other than the requester. It is available to admins and auditors and reports change time, change user name, change user id and the recorded change text, newest first. The change user id is the trustworthy attribution, as the change user name is free text supplied by the writer of the change; it stays empty for changes made by automation. Change times carry the wall clock of the installation and no offset, because the underlying column is timezone naive. A ticketId that names no workflow ticket is answered with 404 and the error message "Workflow ticket with 'ticketId' <id> does not exist." instead of an empty changes list, so a mistyped or already deleted ticket id cannot be read as a ticket without audit proof critical changes; an existing ticket without such changes, or one whose changes the supplied filter excludes, still answers 200 with an empty list.
- matrix import now stores the network zone tree paths it already validated: for every subnet of a zone, the firewalls on its path to root and to the internet are written to network_zone.device_ip_range_root and network_zone.device_ip_range_internet, in the order the import file lists them. An import replaces all paths of the matrix it imports. A subnet listed twice within one zone is now rejected instead of imported.

## 9.5.1 - 12.09.2026
- installer: the one-shot `internalca_reset_certificates` upgrade switch rotates the internal
  CA and every FWO-managed client and server identity, including the self-signed identities
  from versions before 9.5.0, while preserving customer-managed certificate/key pairs. The
  subject of every retired CA is recorded, so a host that misses the rotation still has its
  FWO-issued identity recognised as such on its next upgrade instead of being taken for a
  customer certificate, and the installer refuses the switch when it is left in
  /etc/fworch/fwo-install-settings.yml rather than passed for the single run that rotates.
  The reset stops before replacing the old CA key when neither the CA nor its client leaf
  can provide the retired issuer name, and `internalca_issue_ldap_certificate=false` keeps
  FWO from issuing or replacing an externally managed OpenLDAP identity, while the trust,
  address and chain checks FWO clients depend on still apply to it. Client identities
  exported to a browser or issued to a person from the old CA are copies and are not
  rotated by the run - re-export or re-issue them, see documentation/certificates.md
- installer: `internalca_issue_apache_certificate=false` now also keeps the FWO Apache vhosts
  on the certificate and key the installed vhost already names, instead of pointing them at
  an identity the installer has just been told not to create
- UI fix: the start page shows its quick start section again and the English "What's new"
  panel ends in English - a merge had dropped both getting_started texts and appended the
  German menu list to the English whats_new_facts entry
- move compliance.ip_range to new schema network_zone.ip_range and compliance.network_zone to network_zone.zone
- add central setting for path analysis algorithm
- move many compliance settings regarding matrix and internet to their own setting page in new section network topology
- prepare network zone tree algorithm in database
- general flow settings define via name patterns which flow network groups are zones; REST endpoint flow/getAddressGroups returns zone groups as a separate list when called with option.separateZoneGroups=true
- extend the flow compliance REST endpoints to accept IPv4 and IPv6 ranges as well as CIDR networks
- report rules containing objects that cannot be assigned to a compliance network zone as `NOT ASSESSABLE` instead of compliant; real violations of the same rule remain decisive and visible
- new import matrix format with path_to_root and path_to_internet, while old format is still supported
- validation checks for matrix import

## 9.5.0 - 09.09.2026
- introducing
  - an internal CA and certificate checks for all internal communication
  - client certificates for graphql API access to prevent unauthorized access
  - validated Apache intermediate certificate-chain references for administrator-managed certificates
  - the Settings Defaults page displays the public internal CA certificate and allows copying or downloading it
  - a per-installation internal CA name, so that a browser or trust store can hold the anchors of
    several FWO installations at once; existing installations keep the name their CA was created with,
    and a browser still holding an anchor of the same name from another installation has to have it
    deleted before the new one is imported
- application roles may now only be changed by an owner holding the modeller role
- the ldap connection passwords are no longer readable via the API, not even for auditors
- **the middleware now verifies LDAP server certificates instead of accepting any of them.**
  This applies to every LDAP connection using TLS, internal and external alike. A connection
  whose certificate is issued by FWO's internal CA, or by a CA the middleware host already
  trusts, keeps working untouched. A connection whose certificate is self-signed, issued by a
  private CA that is not in the host trust store, or does not carry the address the connection
  is configured with, was silently accepted before and is now rejected - which means those
  users can no longer log in. Add the issuing CA to the middleware host's trust store, or have
  the certificate reissued for the address FWO connects to. The middleware names the server and
  the reason in its log (category LdapTls). The installer refuses the upgrade up front if a
  retained administrator-managed OpenLDAP certificate does not cover the configured address,
  if its issuing root CA is not configured as `internalca_peer_ca_certificate`, or if the
  certificate cannot be built to one of the configured anchors at all - a leaf whose issuing
  intermediate the certificate file does not carry, for instance
- installer: all endpoint names (api, middleware, ui) are derived from inventory/hosts.yml,
  so an installation that must be addressed under a specific DNS name - a name an
  administrator-managed certificate was issued for, above all - is configured in one place
- installer: new host-wide settings file /etc/fworch/fwo-install-settings.yml,
  read by every installer run from any clone on the host, whichever way ansible was started,
  and outside the git repository, so
  local settings survive git pull and every administrator upgrades with the same endpoints;
  fwo_endpoint_hostname there names all endpoints of a single-host installation at once,
  and a commented fwo-install-settings.template.yml is installed beside it for reference
- the middleware no longer waits for an unreachable API forever before starting its web server;
  it now names the endpoint and what to check in the log and exits, instead of reporting itself
  as running while its reverse proxy answers 503
- installer: an internal CA certificate is now reissued as soon as it stops covering a name
  the installation addresses its endpoint under, not only when it approaches expiry, so
  renaming an endpoint or setting fwo_endpoint_hostname on an existing installation no longer
  leaves every FWO client failing on a TLS host name mismatch
- versioning: **breaking change** upgrades from versions older than 8.0 are not supported any more.
  Every upgrade step below 8.0 has been removed - the database migrations, the version numbered
  upgrade tasks of the other roles and the LDAP tree ldif templates alike - and the installer now
  stops an upgrade from an older version before it changes anything, naming the two-step path
  (upgrade with a v8.9.6 checkout first, then with this one) instead of skipping the missing
  schema changes silently

## 9.4.7 - 07.09.2026
- enforce host-address masks for flow network-object range endpoints
- require both endpoints of a flow network-object range to be of the same address family
- store the range endpoints of flow network objects created from a request in CIDR notation
- widen a requested network endpoint to the first and the last host address of that network
- name the refused addresses in the message of a failed flow creation
- normalize existing flow network-object endpoints carrying a network mask during the upgrade
- warn during the upgrade about flow network objects sharing a range, they have to be merged manually
- stop the upgrade and name the affected flow network objects when their endpoints mix address families

## 9.4.5 - 01.09.2026
- FortiManager: keep service groups (and RPC and split multi-protocol services) normalized with ip_proto_id=null instead of protocol 0/HOPOPT; upgrade corrects previously imported data to match
- add an optional compliance-diff filter for rules with existing violations
- Insert missing src/dst/svc references to flow.access entries created by workflow module
- Flow sync now recalculates the hashes stored in the flow database when they no longer match the current hash logic, instead of skipping the affected management. Entries whose hash was generated randomly keep their hash, groups and accesses are recalculated from their members, and only changed hashes are written. Creating a flow from a request while such a recalculation runs can fail or reuse a wrong entry, because flow entries are identified by their hash; repeat the action in that case. Hashes are only recalculated when the hash logic itself changes.
- Flow time objects created by the request module before 9.4.5 stored their start and end time shifted by the UTC offset of the middleware server. The hash recalculation takes the stored times as they are, so these time objects keep the shifted period and get a new hash, which also changes the hash of every flow access using them. They are not repaired automatically: check time restrictions of flows created before 9.4.5 and request them again if the period is wrong.

## 9.4.4 - 27.08.2026
- Import protocol-agnostic `ANY` services with new ip_proto_id=-1 across supported importers and automatically create and map the corresponding flow service objects.
- Keep the canonical ANY flow service object implemented and protect it from removal.
- Return `null` service port bounds for protocol-only flow catalog objects instead of 0
- Rule and connection reports filtered by destination port or protocol now also match the canonical ANY service, so these filters can return more rows than before the upgrade.
- Cisco ASA: keep the legacy `ANY` UID for the imported "any ip protocol" service object while showing it as `any-ip` in reports; existing compliance criteria or queries pinned to the old `any-ip` UID need to be updated to use `ANY` instead.
- OPNsense: a `tcp/udp` rule with no destination port now creates and references two separate service objects (`Any/tcp` and `Any/udp`) instead of one combined object.

## 9.4.3 - 26.08.2026
- normalize and import fqdn and dynamic ip network objects with ip=null instead of 0.0.0.0/0
- IP-based tenant filtering excludes rules whose source or destination contains only addressless network objects
- add 'add auto calculated internet zone' button to compliance matrix ui

## 9.4.2 - 25.08.2026
- add setting and guard for full rollback: the deletion of all import data of a management is now gated behind the new "allowFullRollback" setting, which defaults to disabled so existing installations keep the safe behaviour after upgrade.

## 9.4.1 - 17.08.2026
- add nat import for checkpoint and forti firewall managements
- fix checkpoint import policy install detection
- fix nat rules report

## 9.4.0 - 13.08.2026
- add logging schema for imported traffic log entries with their owner and count
- make replacement of existing log entries for applications contained in an import file configurable
- increase of unit-tests
- Fixed variance-analysis comparison for imported identity network objects such as Check Point updatable objects, access roles and domain objects. When IP based rule recognition is active, configured placeholder areas for special configurations are reconciled with these imported objects by object type and name instead of placeholder IP fields.

## 9.3.4 - 11.08.2026
- fix a bug in reporting ui where users with role modeller and reporter could not fetch rsb data for app rule reports

## 9.3.3 - 10.08.2026
- fix a bug in provisioning where network objects were always created with mask 255.255.255.255

## 9.3.2 - 06.08.2026
- fix upgrade failure when migrating workflow state matrices with non-JSON configuration values

## 9.3.1 - 03.08.2026
- make rule change-ID custom field names configurable in compliance settings
- ! breaking change: old hard-coded default value "Datum-Regelpruefung" is dropped and replaced, so existing installations using this feature be impacted!
- changed workflow email CSV/JSON output and firewall request popup to separate current, added and removed group members
- various memory leakage fixes in UI

## 9.3 - 31.07.2026
- new import module for OPNsense firewalls

## 9.2.5 - 29.07.2026
- update flow time object hashing to be timezone invariant
- ! resets the flow timeobject and access tables

## 9.2.4 - 28.07.2026
- fix startup behaviour of fworch services on redhat/rocky
- close some test gaps in middleware server
- fix legacy sonar findings
- fix config change in modelling
- feat new REST API endpoint: ResolveZonesForObjects
- feat new REST API endpoint: time object ID lookup

## 9.2.3 - 17.07.2026
- speed up standard rules reports by scoping flat rule paging to selected rulebases
- add database index for standard rules report paging
- increase of unit-tests
- split + enhance Wf Action Settings
- fix: recognize multiple updatable objects by @tpurschke in #4980
- fix missing enforcement of rule
- feat new REST API endpoint: create request/ticket
- feat new REST API endpoint: getIpDataForOwners - get application ip addresses
- feat new REST API endpoint: flow return nwobj type
- Fix/installer pip config redhat

## 9.2.2 - 15.07.2026
- add generic firewall import
- enable azure2022ff for normalized config import

## 9.2.1 - 12.07.2026
- migrate firewall tables to firewall schema

## 9.2.0 - 10.07.2026 MAIN
This release makes FWO compatible with the following operating systems:
- Ubuntu 22.04 and 24.04
- Debian 11 & 12
- Red Hat 9 (new - tested with v9.8)
- Rocky 9 (new - tested with v9.8)
- Ubuntu 26.04 (new)
- Debian 13 (new)

Not supported any longer are:
- Ubuntu <  22.04
- Debian <  11

## 9.1.17 - 08.07.2026
- credentials field in management for writing on Firewalls
- migrate old Tufin template to list entry
- Support for writing firewall configurations via templates
- A template provider (Tufin or custom templates) must be configured before use
- FW config change external workflow is only active after explicit assignment per management and change category in the settings

## 9.1.16 - 06.07.2026
- move workflow state matrices to own database tables

## 9.1.15 - 06.07.2026
- make offered protocols configurable

## 9.1.14 - 01.07.2026
- remove deprecated, unused rule.rule_num column (rule ordering is handled by rule_num_numeric)
- remove deprecated, unused direct rule zone columns (rule_from_zone, rule_to_zone); rule zones remain available through the rule_from_zone and rule_to_zone link tables

## 9.1.13 - 29.06.2026 MAIN
- fix: handle gateway without rule when generating reports

## 9.1.12 - 26.06.2026 MAIN
- fix missing recertifier permission for owner recertification in hasura metadata

## 9.1.11 - 24.06.2026 MAIN
- fix: rule_owner_mapping - standardize constraint name

## 9.1.10 - 22.06.2026
- change internal logic to handle src/dst zones as security-relevant
- backfill existing rule source and destination zone text fields from rule zone links

## 9.1.9 - 18.06.2026
- request workflow: add locked tickets and request tasks for automatically created change requests
- further integration flow into workflow

## 9.1.8 - 16.06.2026
- flow db: access flows now include time objects and allow/deny flag in their functional definition
- flow sync: add hash consistency check
- this update resets the flow db!

## 9.1.7 - 08.06.2026
security patch

This PR hardens FWO installation and security-sensitive workflows. It restricts app data import file/script paths, reduces installer secret exposure, tightens Hasura config permissions, improves LDAP/install test idempotency, removes the obsolete webhook role, and fixes related installer/test reliability issues. It also includes targeted documentation and version updates.

- Import file/script handling now restricts app data sources to allowed .json and .py files under the customizing directory, rejecting unsafe paths and logging file hashes.
- Installer secret handling now uses no_log, avoids passing Hasura secrets on command lines, and prints secret file locations instead of secret values.
- LDAP installation now uses password files, tolerates existing entries, seeds missing test LDAP parents, and avoids premature middleware restarts.
- Hasura permissions now prevent scoped users from modifying global config rows while giving middleware-server dedicated global config access.
- Installer and integration tests now wait for required services, tolerate missing optional customizing scripts, and improve cleanup/reliability behavior.
- The obsolete webhook role and its docs, service files, templates, syslog, logrotate, and playbook wiring were removed.
- The app data import UI now selects allowed import stems instead of accepting arbitrary free-form paths.
- Product documentation and revision history were updated for this security-hardening release.
- The password-change REST endpoint now has an explicit [Authorize] requirement so anonymous callers are rejected before password-change logic runs.
- Importer and customizing-script HTTP calls now use connect/read timeouts so a stalled firewall or API endpoint can no longer hang an importer worker indefinitely.
- FortiOS (REST) VIP/destination-NAT objects are now normalized to their external IP, so policies referencing VIP objects resolve instead of failing the import or losing coverage.
- Tenant settings role handling now mirrors the backend per operation: the page stays viewable for admin/auditor/fw-admin, adding/deleting tenants and saving device visibility are admin-only (matching the REST and Hasura permissions), and editing existing tenants is allowed for admin/fw-admin.
- Remaining hardcoded strings on the scheduler monitoring page were moved into the localization texts.
- The shared confirm dialogs now raise DisplayChanged(false) after a successful action, so the parent's bound visibility state no longer remains stale.

## 9.1.6 - 08.06.2026
- remove obsolete database last_seen fields

## 9.1.5 - 05.06.2026
- remove old jwt token lifetime config values
- asynchronous initial JWT bootstrap in the UI
- subscription-aware reconnect logic after JWT refresh
- a separate GraphQL subscription client path
- improved cancellation and JWT-expiry handling
- a small cleanup of exception logging for subscription errors

## 9.1.4 - 03.06.2026
- remove legacy ownerLdapGroupNames owner mapping fallback

## 9.1.3 - 27.05.2026
- add optional workflow flow merging for Flow DB creation

## 9.1.2 - 26.05.2026 MAIN
- database: fix flow foreign key duplication on fresh install plus upgrade path

## 9.1.1 - 21.05.2026
- Workflow: add configurable execution order for actions assigned to states.

## 9.1.0 - 20.05.2026
- JWT refresh token
- introduce flow schema

## 9.0.24 - 27.04.2026
- introduce new modelling integration mode WorkflowNotifications

## 9.0.23 - 27.04.2026
- enhance notifications by bcc
- add display-only workflow label report column option
- add default template for workflow tickets approved last week
Removed deprecated configuration keys:
- updateRuleOwnerMappingActive
- updateRuleOwnerMappingStartAt
These settings are no longer used due to the full automation of UpdateRuleOwner.

## 9.0.22 - 26.04.2026 MAIN
- fixes missing source or destination in rule expiry notification report
- fixes time zone issues with checkpoint time objects
- fixes python tests failing on python 3.10
- fixes owner import from custom file

## 9.0.21 - 21.04.2026 MAIN
- fix ldap users with special chars not being processed correctly in role handling
- fix empty mail being sent for orphaned rule report
- update dependencies (notably closing mailkit and pytest vuln)
- fix time zone issues in importer

## 9.0.20 - 11.04.2026
- extend notification handling

## 9.0.19 - 09.04.2026
- add owner additional_info jsonb field including owner edit UI support

## 9.0.18 - 03.04.2026
- add new column automatic_only to workflow states

## 9.0.16 - 31.03.2026
- remove not needed stm_owner_mapping_source
- add Full re-initialize of RuleOwner mapping for IP-based rules
- add matched_objects field in rule_owner table for track matched objects - IpBased

## 9.0.16 - 26.03.2026 MAIN
- bug fixing
- moving from docker to podman

## 9.0.15 - 19.03.2026
- rename OwnerSourceCustomFieldKey to CustomFieldOwnerKey in config

## 9.0.14 - 17.03.2026
- prepare owner decommission notification

## 9.0.13 - 12.03.2026
- mark lifecycle states as active

## 9.0.12 - 12.03.2026
- new config values for rule expiry notification

## 9.0.11 - 04.03.2026
- new config value for requesting only own objects

## 9.0.10 - 28.02.2026
- new config value for User synchronization in owner data import

## 9.0.9 - 25.02.2026
- remove stale v8 code

## 9.0.8 - 25.02.2026
- new config value for removed App Server handling

## 9.0.7 - 25.02.2026
- add import of time objects
- create changelog_owner table

## 9.0.6 - 20.02.2026
- add import of time objects

## 9.0.5 - 18.02.2026
- update rule_owner table for REST api
- update import_control to allow flexible tracking of different import types
- create rule_owner mapping for custom_field via button and service/job
- update import_control to allow flexible tracking of different import types

## 9.0.4 - 13.02.2026 MAIN
- maintenance release with explicit 9.0.4 upgrade step

## 9.0.3 - 12.02.2026
- introduce interface permissions

## 9.0.2 - 10.02.2026
- importer: call api chunked where needed

**Breaking changes**
- Due to introduction of venv for all imports, the following steps have to be taken to manually import a config:

```shell
  sudo -u fworch -i
  cd importer
  source importer-venv/bin/activate
  python3 ./import_mgm.py -m xy -fs -d1
```
  As we now need support for pip, in installations behind url filter, make sure that all sub-domains of "pythonhosted.org" are also allowed.

- Limiting database listener to localhost for security reasons

## 9.0.1 - 07.02.2026 MAIN
- generalized owner responsibles with configurable responsible types
- add allow_write_access to responsible types to control modelling and recertification

## 9.0 - 24.01.2026 MAIN
A complete 80K lines rework of FWO, including
- database changes to deduplicate rules (rule to gateway mapping now 1:n by introducing rulebase and rulebase_link tables)
- migrating import module from mixed python/pgsql to pure python

## 8.9.6 - 05.01.2026 MAIN
- new parameters for notifications

## 8.9.5 - 10.12.2025 MAIN
- bugfix release: modelling - change planning showed duplicate NA elements for rule delete requests

## 8.9.4 - 09.12.2025 MAIN
- bugfix release: common service connection not editable
- new custom scripts for iiq and cmdb import

## 8.9.3 - 05.11.2025 MAIN
- hotfix missing permissions for app data import in certain constellations

## 8.9.2 - 17.10.2025 MAIN
- add ownerLifeCycleState
- add manageable ownerLifeCycleState menu
- fix two modelling ui glitches

## 8.9.1 - 02.10.2025 MAIN
- owner-recertification

## 8.8.10 - 07.09.2025
- new report type owner-recertification

## 8.8.9 - 27.08.2025
- prepare tables + settings for owner recert + first throw recert popup
- notification service
- decommissioning of interfaces
- iconification of modelling and related modules
- fix overwrite of objects with interface

## 8.8.8 - 23.08.2025 MAIN
- add read-only db user fwo_ro
- hadening changes
  - apache config (information leakage)
  - listeners (hasura, postgres)
  - log santisation

## 8.8.8 - 21.08.2025
- add read-only db user fwo_ro
- also reducing db listener to localhost and other hardening changes

## 8.8.6 - 22.07.2025 MAIN
hotfix release
- CP importer new
  - stm_track: "extended log" and "detailed log"
  - fixing services-other ip proto import
- improved quality control with stricter automated checks
- various fixes in modelling module

## 8.8.6 - 08.07.2025
- hotfix CP importer new stm_track: "extended log" and "detailed log"

## 8.8.5 - 17.06.2025
- new enum values for Request Element Field Types
- hotfix change recognition: separate rule changes and "all changes" to make object version handling work properly

## 8.8.4 - 02.06.2025
- hotfix for Check Point importer suppor for DLP actions (ask, inform)

## 8.8.3 - 15.05.2025
- deactivation of connections

## 8.8.2 - 07.05.2025
- displayed state via variance analysis

## 8.8 - 17.04.2025 MAIN
* fix stm_action by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2844
* add missing rulebase_link constraints by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2845
* fix rule_metadata creation by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2865
* remove dev_id fk constraint from rule_metadata by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2909
* fix missing rule_metadata.rulebase_id by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2911
* fix warnings and rule normalize bug by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2912
* fix missing upgrade scripts from pre 9 by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2938
* Cactus develop fix importer main level bug by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3009
* Endpoint for getting rules by @abarz722 in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3027
* ExtRequest - increase logging by @abarz722 in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3029
* Nuget Updates by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3038
* Nuget Updates by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3042
* fix(ui): ip filtering in app report by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3040
* Preventing use of NA objects in connections by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3043
* fix(ui rsb): ui crash likely caused by duplicates in query result by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3046
* LDAP Nuget Update changes by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3056
* Defer AZ creation until second button click by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/2856
* Removing minor py-re deprecation warnings  by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3053
* feat(ui): rsb enhancements by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3073
* User UI glitch by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3089
* Modelling new AR drop down strange initial value by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3091
* Verify modelled services for empty groups by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3087
* adding app servers fails without name by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3088
* Modelling - no NA should be usable for selected interfaces by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3086
* new customized app data import script by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3101
* adding csv appdata import stats by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3103
* reformatting app server ip struct by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3105
* css cache changes by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3108
* show more clearly if everything is (horizontally) displayed by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3096
* Fixed connection object duplication by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3118
* Modelling csv import improvements by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3113
* IP check improvements by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3133
* Nuget Updates by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3136
* Some report generation improvements by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3117
* Config change subscribe add "autoReplaceAppServer"  #3138 by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3148
* Nuget Updates by @SolidProgramming in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3143
* External ticket timout fix by @NilsPur in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3151
* feat(ui): ip filter line observes negation in rules by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3164
* allow for flexible ldap group name templating, fix #3114 by @tpurschke in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3165
* Variance Report First Throw by @abarz722 in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3080
* feat(ui rsb): show ip/port of flat members by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3172
* fix(ui report): ip filter on negated rule to/from by @Y4nnikH in https://github.com/CactuseSecurity/firewall-orchestrator/pull/3173

## 8.7.2 - 20.03.2025
- new config values
- external request: attempt counter

## 8.7.1 - 07.03.2025 MAIN
- fix modelling select existing interfac
- fix modelling settings ldap selection
- fix workflow ticket close spinner

## 8.7.1 - 05.03.2025
- ldap writepath for groups

## 8.7 - 03.03.2025 MAIN
- General UI
  - pop-up unification and clean-up
  - removing unnecessary scroll-bars
- PDF generation: replacing engine wkhtml with puppeteer
- Modelling
  - Edit application role (AR): make objects sortable by IP or name
  - adding change requests to history
  - adding option to name all application servers by reverse DNS and fall-back to prefix + ip
- API: upgrade Hasura to 2.45.2
- Workflow: some performance improvements

## 8.6.3 - 20.02.2025
- dns lookup for app server names

## 8.6.2 - 03.01.2025 MAIN
Hotfix for network modelling:
- fix: when visiting the library for the second time, app servers were missing due to uninitialized area data.

## 8.6.1 - 17.12.2024 MAIN
Fixes network modelling
- lock external requests to avoid multiple external tickets
- fix missing comments
- wait cycles for access request after group changes
- save publish flag at interface creation
- disregard dummyAppRole for status determination
- inherit extra configs from interface
- sanitize extra configs
- sort tasks for connection Id and show already adapted name of new members
- small monitoring adaptations
- some cleanup + removal of compiler warnings
- fix ldap group creation regression
- restrict owner_network uniqness constraint to same import source
- UI interface search pop-up transformed into filterable table

Upgrade Hasura API to v2.45.1

## 8.6.1 - 12.12.2024
- external request: introduce locks

## 8.6 - 11.12.2024 MAIN
Features
- Modelling
  - Create Application Zones
  - Add monitoring for external requests for admins
  - Add re-initialization for external requests
  - consolidation modelling external requests
  - adding optional access requst on behalf of UI user
  - adding live update of external task/ticket status
  - app server name handling rework (NONAME --> <prefix>_<IP address>)
  - owner groups can now also be external LDAP groups
- Reporting
  - refining connection report (adding Common service, app role, network area details)
Fixes
- Importer
  - adding missing colors in Check Point importer
  - new VOIP service object and Internet object
- UI
  - SECURITY: updating System.Text.Encodings.Web v4.5.0 --> v8.0.0

## 8.5.4 - 04.12.2024
- external request: introduce wait cycles

## 8.5.3 - 27.11.2024
- owner import - make ldap selectable (internal/external)
- small fixes regarding missing config data for two schedulers (daily, app data import)

## 8.5.2 - 27.11.2024
- some check point importer fixes
  - 4 new colors
  - added Internet object
  - added voip one more object

## 8.5.1 - 18.11.2024
- reporting - fixing PDF generation on various platforms
- modelling - fixing AR editing: strict prevention of all area mixing

## 8.5 - 13.11.24 MAIN
Network Modelling feature update
- modelling can be requested as firewall change via external ticketing tool
- includes all approle handling
- simple form of rule change request (always request all connections as rules)
- api hasura upgrade to 2.44.0
Fixes
- various small UI fixes
- importer (CP: handle None objects)

## 8.4.3 - 05.11.2024
- extra parameters in modelling connection

## 8.4.1 - 30.10.24 MAIN
Network Modelling feature update
- import of app server IP addresses via CSV upload
- import of multiple sources for area IP data
- new option email notification: fall-back to main owner if group is empty
Fixes
- corrections in displaying UI messages
- converting owner network ip data to standard format "range"
- importer
  - check point - fix import of all VSX instances
  - fortinet - add hit counts and install on information

## 8.4.2 - 17.10.2024
- external request

## 8.4.1 - 15.10.24
- Add missing FK connection.proposed_app_id #2591

## 8.4 - 30.09.24 MAIN
Stability release
- various small bug fixes
  - installer (redundant code deleting test user)
  - importer (switching from full details to standard, re-adding VSX gateway support, voip domain handling in cp parser)
  - reporting (app-rule report containing multiple objects)
  - middleware (config subscriptions)
  - reporting (temporarily highlight linked to object in rsb)
  - modelling (sync connections - not always part of overview table after creation)
  - RBA (role picking when user has multiple roles)
  - UI various: adding missing pager control
  - UI various: spinner clean-up
- features/upgrades
  - Added login page welcome message and settings
  - Added last hit information in app-rule report
  - API - upgrading to 2.43.0
  - various security upgrades dotnet (restsharp, jwt, ...)

## 8.3.2 - 09.09.2024
- Added welcome message and settings

## 8.3.1 - 14.08.24 MAIN
Hotfix:
- in CheckPoint importer: fix missing group members

## 8.3.1 - 08.07.2024
- workflow: external state handling
- fix config value
- remove uniqueness of owner names

## 8.3 - 25.06.2024 MAIN
Maintenance release
- fix misleading login error message when authorisation is missing
- fix email credential decryption
- start of Tufin SecureChange integration
- remove cascading delete for used interfaces
- owner-filtering for new report type
- new setting for email recipients
- owner-import custom script improvements#

## 8.2.4 - 19.06.2024
- owner-filtering for new report type
- new setting for email recipients

## 8.2.3 - 26.05.2024
- remove cascading delete for used interfaces
- new properties field in connections

## 8.2.2 - 14.05.2024
- fix email credential decryption
- start of Tufin SecureChange integration

## 8.2.1 - 03.05.2024
- fix misleading login error message when authorisation is missing

## 8.2 - 30.04.2024 MAIN
- new workflow for modelling: interface request
  - adding all imported modelling users to local db (uiuser) - to enable email notification
- new features for modelling
  - display NAs in Report LSB and Export
  - count and display members of areas in selection list
- upgrade to dotnet 8.0 (middleware and UI server)
- encrypt emailPassword in config
- fixes:
  - demo managements (change import from deactivated to activated - does not affect test managements)

## 8.1.2 - 22.04.2024
- encrypt emailPassword in config
- fix demo managements (change import from deactivated to activated - does not affect test managements)
- upgrade to dotnet 8.0
- adding all imported modelling users to uiuser

## 8.1.1 - 15.04.2024
- interface request workflow first version

## 8.1 - 10.04.2024 MAIN
- UI: iconifying modelling UI buttons (can now use icons instead of text buttons - configurable per user)
- Importer: first version of VMware NSX import module
- API: adding customizing script for bulk configs via API
- Database security: all credentials in the database are now encrypted - breaking change (for developer debugging only): add the following local file when using -e testkeys=true:
  /etc/fworch/secrets/main_key with content "not4production..not4production.."
- Importer fix: remove log locking from importer due to stalling importer stops

## 8.0.3 - 08.04.2024
- add maintenance page during upgrade
- sample customizing py script with sample data, closes  Installer customizable config (settings) #2275
- remove log locking from importer due to stalling importer stops
- credentials encryption, closes encrypt passwords and keys #1508
  - breaking change for developer debugging: add the following local file when using -e testkeys=true:
    /etc/fworch/secrets/main_key with content "not4production..not4production.."
- add custom (user-defined) fields to import
  - cp only so far, other fw types missing
  - user-defined fields are not part of reports yet

## 8.0.2 - 11.03.2024
- first version of NSX import module

## 8.0.1 - 20.02.2024
- iconify modelling
- add missing config values

## 8.0 - 19.02.2024 MAIN
- Introducing new Network Modelling module
  - allows your organisation to define the target state of all network connection on a per-application basis (or other distributed ownerships)
- Backend
  - Introducing Scheduled import change notification including inline or attached change report (replacing simple import notification from import module)
  - upgrade hasura graphql API to 2.37.0
- UI
  - New look and feel: Moving to vanilla bootstrap css v5.3.2 (allowing for future up to date css usage)
  - ip based tenant filtering: introducing unfiltered_managements and devices and adding extended tenant to device mapping settings
- Installer (breaking change!)
  - introducing venv for newer ansible versions and thereby removing annoying ansible version handling in installer (see https://github.com/CactuseSecurity/firewall-orchestrator/blob/main/documentation/installer/basic-installation.md for details)
- bugfixes for
  - import log locking
  - integration tests with credentials when installing without demo data
  - pdf creation on debian testing plattform (trixie)
