-- ensure the firewall schema is resolvable for the unqualified references below, even on a
-- connection opened before the ALTER DATABASE ... SET search_path took effect (issue #4793).
SET search_path TO "$user", public, firewall;

Create index IF NOT EXISTS idx_changelog_object01 on changelog_object (change_type_id);
Create index IF NOT EXISTS idx_changelog_object02 on changelog_object (mgm_id);
Create index IF NOT EXISTS idx_changelog_rule01 on changelog_rule (change_type_id);
Create index IF NOT EXISTS idx_changelog_rule02 on changelog_rule (mgm_id);
Create index IF NOT EXISTS idx_changelog_rule03 on changelog_rule (dev_id);
Create index IF NOT EXISTS idx_changelog_service01 on changelog_service (change_type_id);
Create index IF NOT EXISTS idx_changelog_service02 on changelog_service (mgm_id);
Create index IF NOT EXISTS idx_changelog_user01 on changelog_user (change_type_id);
Create index IF NOT EXISTS idx_changelog_user02 on changelog_user (mgm_id);
Create index IF NOT EXISTS idx_import_control01 on import_control (control_id);
Create index IF NOT EXISTS idx_object01 on firewall.nw_object (mgm_id);
Create index IF NOT EXISTS idx_object02 on firewall.nw_object (obj_name,mgm_id,zone_id,active);
Create index IF NOT EXISTS idx_object03 on firewall.nw_object (obj_uid,mgm_id,zone_id,active);
Create index IF NOT EXISTS idx_object04 on firewall.nw_object (obj_ip);
Create index IF NOT EXISTS idx_objgrp_flat01 on objgrp_flat (objgrp_flat_id);
Create index IF NOT EXISTS idx_objgrp_flat02 on objgrp_flat (objgrp_flat_member_id);
Create index IF NOT EXISTS idx_rule01 on rule (rule_uid,mgm_id,dev_id,active,nat_rule,xlate_rule);
Create index IF NOT EXISTS idx_rule02 on rule (mgm_id,rule_id,rule_uid,dev_id);
Create index IF NOT EXISTS idx_rule03 on rule (dev_id);
Create index IF NOT EXISTS idx_rule04 on rule (action_id);
CREATE INDEX IF NOT EXISTS idx_device_specific_config_node_parent ON device_specific_config_node (parent_id);
CREATE UNIQUE INDEX IF NOT EXISTS idx_device_specific_config_node_single_global ON device_specific_config_node (node_type) WHERE node_type = 'global';
CREATE INDEX IF NOT EXISTS idx_device_specific_config_value_key ON device_specific_config_value (config_key);
Create index IF NOT EXISTS idx_rule_standard_report_page on rule (mgm_id,rulebase_id,rule_num_numeric,rule_id) WHERE access_rule = TRUE;
-- rule positioning reads all rules of a rulebase in their order, not only the access rules
Create index IF NOT EXISTS idx_rule_rulebase_order on rule (rulebase_id,rule_num_numeric,rule_id);
Create index IF NOT EXISTS idx_rulebase_link_to_rulebase_id on rulebase_link (to_rulebase_id);
-- rule_fully_visible_to_tenant looks up the gateways of a rule for every rule, rule_from and rule_to row a tenant reads
Create index IF NOT EXISTS idx_rule_enforced_on_gateway_rule_id on rule_enforced_on_gateway (rule_id);
Create index IF NOT EXISTS idx_rule_from01 on rule_from (rule_id);
Create index IF NOT EXISTS idx_rule_service01 on rule_service (rule_id);
Create index IF NOT EXISTS idx_rule_service02 on rule_service (svc_id);
Create index IF NOT EXISTS idx_rule_to01 on rule_to (rule_id);
Create index IF NOT EXISTS idx_service01 on firewall.nw_service (mgm_id);
Create index IF NOT EXISTS idx_service02 on firewall.nw_service (svc_color_id);
Create index IF NOT EXISTS idx_svcgrp_flat01 on svcgrp_flat (svcgrp_flat_id);
Create index IF NOT EXISTS idx_svcgrp_flat02 on svcgrp_flat (svcgrp_flat_member_id);
Create index IF NOT EXISTS idx_usr01 on firewall.nw_user (mgm_id);
Create index IF NOT EXISTS idx_usergrp_flat01 on usergrp_flat (usergrp_flat_id);
Create index IF NOT EXISTS idx_usergrp_flat02 on usergrp_flat (usergrp_flat_member_id);
Create index IF NOT EXISTS idx_zone01 on zone (zone_name,mgm_id);
Create index IF NOT EXISTS idx_zone02 on zone (mgm_id); -- needed as mgm_id is not first column on above composite index

-- make sure a maximum of one stop_time=null entry exists per mgm_id (only one running import per mgm):
CREATE UNIQUE INDEX uidx_import_control_only_one_null_stop_time_per_mgm_when_null ON import_control (mgm_id) WHERE stop_time IS NULL;

CREATE UNIQUE index if not exists only_one_default_owner on owner(is_default) where is_default = true;
CREATE UNIQUE index if not exists owner_responsible_owner_dn_type_unique on owner_responsible(owner_id, dn, responsible_type);
CREATE index if not exists owner_responsible_dn_idx on owner_responsible(dn);
CREATE UNIQUE index if not exists owner_responsible_type_name_unique on owner_responsible_type(name);
CREATE UNIQUE INDEX IF NOT EXISTS request_workflow_configuration_single_active ON request.workflow_configuration (is_active) WHERE is_active;
-- a static external state (names of enum ExtStates) is translated by the middleware into exactly one internal state;
-- manual external states may name several internal states
CREATE UNIQUE INDEX IF NOT EXISTS uidx_ext_state_static_name ON request.ext_state (name) WHERE name IN ('Done', 'Rejected', 'ExtReqInitialized', 'ExtReqFailed', 'ExtReqRequested', 'ExtReqInProgress', 'ExtReqRejected',
    'ExtReqDone', 'ExtReqAckRejected', 'ExtReqAcknowledged', 'ExtReqDiscarded');
-- at most one active (not yet finished) external request per ticket, so concurrent calls cannot start the request chain
-- of a ticket twice; the middleware sets finish_date when closing a request, before it creates the next one
CREATE UNIQUE INDEX IF NOT EXISTS uidx_ext_request_one_active_per_ticket ON ext_request (ticket_id) WHERE finish_date IS NULL;
CREATE INDEX IF NOT EXISTS idx_ext_request_impltask_id ON ext_request (impltask_id);

-- request schema: PostgreSQL does not index the referencing side of a foreign key, but Hasura filters the child
-- table on that column for every array relationship (ticket -> reqtasks -> elements/impltasks/approvals/comments).
-- Without these indices every nested array of a ticket query scans the whole child table once per parent row.
CREATE INDEX IF NOT EXISTS idx_request_reqtask_ticket_id ON request.reqtask (ticket_id);
CREATE INDEX IF NOT EXISTS idx_request_reqelement_task_id ON request.reqelement (task_id);
CREATE INDEX IF NOT EXISTS idx_request_impltask_reqtask_id ON request.impltask (reqtask_id);
CREATE INDEX IF NOT EXISTS idx_request_implelement_impltask_id ON request.implelement (implementation_task_id);
CREATE INDEX IF NOT EXISTS idx_request_approval_task_id ON request.approval (task_id);
CREATE INDEX IF NOT EXISTS idx_request_ticket_comment_ticket_id ON request.ticket_comment (ticket_id);
CREATE INDEX IF NOT EXISTS idx_request_ticket_comment_comment_id ON request.ticket_comment (comment_id);
CREATE INDEX IF NOT EXISTS idx_request_reqtask_comment_task_id ON request.reqtask_comment (task_id);
CREATE INDEX IF NOT EXISTS idx_request_reqtask_comment_comment_id ON request.reqtask_comment (comment_id);
CREATE INDEX IF NOT EXISTS idx_request_approval_comment_approval_id ON request.approval_comment (approval_id);
CREATE INDEX IF NOT EXISTS idx_request_approval_comment_comment_id ON request.approval_comment (comment_id);
CREATE INDEX IF NOT EXISTS idx_request_impltask_comment_task_id ON request.impltask_comment (task_id);
CREATE INDEX IF NOT EXISTS idx_request_impltask_comment_comment_id ON request.impltask_comment (comment_id);
CREATE INDEX IF NOT EXISTS idx_reqtask_owner_reqtask_id ON reqtask_owner (reqtask_id);
CREATE INDEX IF NOT EXISTS idx_reqtask_owner_owner_id ON reqtask_owner (owner_id);
CREATE INDEX IF NOT EXISTS idx_owner_ticket_ticket_id ON owner_ticket (ticket_id);
CREATE INDEX IF NOT EXISTS idx_owner_ticket_owner_id ON owner_ticket (owner_id);
-- state filters of ticket lists (getFullTicketsByTicketState etc.)
CREATE INDEX IF NOT EXISTS idx_request_ticket_state_id ON request.ticket (state_id);

-- modelling schema: connection lookups by app, interface usage and ticket, and the requested interfaces list.
-- The PKs of the junction tables lead with the other column, so the connection -> *_connections relationships,
-- which filter on connection_id, cannot use them.
CREATE INDEX IF NOT EXISTS idx_modelling_connection_used_interface_id ON modelling.connection (used_interface_id) WHERE used_interface_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_modelling_connection_app_id ON modelling.connection (app_id);
CREATE INDEX IF NOT EXISTS idx_modelling_connection_proposed_app_id ON modelling.connection (proposed_app_id) WHERE proposed_app_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_modelling_connection_ticket_id ON modelling.connection (ticket_id) WHERE ticket_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_modelling_connection_requested_interface ON modelling.connection (removed) WHERE is_interface AND is_requested;
CREATE INDEX IF NOT EXISTS idx_modelling_nwobject_connection_connection_id ON modelling.nwobject_connection (connection_id);
CREATE INDEX IF NOT EXISTS idx_modelling_nwgroup_connection_connection_id ON modelling.nwgroup_connection (connection_id);
CREATE INDEX IF NOT EXISTS idx_modelling_service_connection_connection_id ON modelling.service_connection (connection_id);
CREATE INDEX IF NOT EXISTS idx_modelling_service_group_connection_connection_id ON modelling.service_group_connection (connection_id);
CREATE INDEX IF NOT EXISTS idx_modelling_connection_time_object_id ON modelling.connection (time_object_id) WHERE time_object_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_modelling_selected_connections_connection_id ON modelling.selected_connections (connection_id);

Create index "IX_Relationship68" on "changelog_object" ("control_id");
Create index "IX_Relationship76" on "changelog_service" ("control_id");
Create index "IX_Relationship77" on "changelog_user" ("control_id");
Create index "IX_Relationship78" on "changelog_rule" ("control_id");

-- tbd
Create unique index "kundennetze_akey" on "tenant_network" using btree ("tenant_net_id","tenant_id");
Create unique index "rule_from_unique_index" on "rule_from" using btree ("rule_id","obj_id","user_id");
Create index "import_control_start_time_idx" on "import_control" using btree ("start_time");
Create index IF NOT EXISTS "idx_rule_hit_dev_id" on firewall."rule_hit" ("dev_id");


Create index "IX_relationship23" on "rule" ("action_id");
Create index "IX_relationship9" on firewall."nw_object" ("obj_typ_id");
Create index "IX_relationship24" on "rule" ("track_id");
Create index "IX_Relationship33" on firewall."nw_service" ("ip_proto_id");
Create index "IX_Relationship36" on firewall."nw_service" ("svc_typ_id");
Create index "IX_Relationship37" on firewall."nw_object" ("zone_id");
Create index "IX_Relationship95" on "rule_from" ("user_id");
Create index "IX_relationship26" on "rule_from" ("obj_id");
Create index "IX_relationship28" on "rule_to" ("obj_id");

Create index "IX_Relationship65" on "changelog_object" ("old_obj_id");
Create index "IX_Relationship66" on "changelog_object" ("new_obj_id");
Create index "IX_Relationship72" on "changelog_rule" ("new_rule_id");
Create index "IX_Relationship73" on "changelog_rule" ("old_rule_id");
Create index "IX_Relationship74" on "changelog_service" ("new_svc_id");
Create index "IX_Relationship75" on "changelog_service" ("old_svc_id");
Create index "IX_Relationship79" on "changelog_user" ("new_user_id");
Create index "IX_Relationship80" on "changelog_user" ("old_user_id");


Create index "IX_Relationship120" on firewall."nw_object_group" ("import_created");
Create index "IX_Relationship122" on firewall."nw_service_group" ("import_created");
Create index "IX_Relationship50" on firewall."nw_user_group" ("usergrp_id");
Create index "IX_Relationship51" on firewall."nw_user_group" ("usergrp_member_id");
Create index "IX_Relationship153" on firewall."nw_user_group" ("import_created");


Create index "IX_relationship20" on firewall."nw_service_group" ("svcgrp_member_id");
Create index "IX_relationship14" on firewall."nw_object_group" ("objgrp_member_id");

Create index "IX_Relationship107" on "objgrp_flat" ("import_created");
Create index "IX_Relationship124" on "svcgrp_flat" ("import_created");
Create index "IX_Relationship151" on "usergrp_flat" ("import_created");

Create index "IX_Relationship166" on "rule" ("rule_create");
CREATE INDEX IF NOT EXISTS idx_rule_removed ON "rule" ("removed");
Create index "IX_Relationship168" on "rule_from" ("rf_create");
Create index "IX_Relationship170" on "rule_to" ("rt_create");
Create index "IX_Relationship172" on "rule_service" ("rs_create");
Create index "IX_Relationship174" on firewall."nw_object" ("obj_create");
Create index "IX_Relationship176" on firewall."nw_service" ("svc_create");
Create index "IX_Relationship178" on "zone" ("zone_create");

-- indices for the foreign keys to import_control (#4447). Deleting an import record checks
-- every referencing table for each deleted record; without an index each check scans the whole table, which made
-- the rollback of an import and above all the full rollback of a management slow (about 60 ms per record).
-- Columns that hold the creating import get a full index; removed columns and the nullable import_id of
-- log_data_issue are mostly empty and get a partial index, which the foreign key checks use as well.
CREATE INDEX IF NOT EXISTS idx_rule_nw_object_resolved_created ON firewall.rule_nw_object_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_object_resolved_removed ON firewall.rule_nw_object_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_nw_service_resolved_created ON firewall.rule_nw_service_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_service_resolved_removed ON firewall.rule_nw_service_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_nw_user_resolved_created ON firewall.rule_nw_user_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_user_resolved_removed ON firewall.rule_nw_user_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_owner_created ON rule_owner (created);
CREATE INDEX IF NOT EXISTS idx_rule_owner_removed ON rule_owner (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_enforced_on_gateway_created ON firewall.rule_enforced_on_gateway (created);
CREATE INDEX IF NOT EXISTS idx_rule_enforced_on_gateway_removed ON firewall.rule_enforced_on_gateway (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_metadata_rule_created ON firewall.rule_metadata (rule_created);
CREATE INDEX IF NOT EXISTS idx_rule_metadata_removed ON firewall.rule_metadata (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rulebase_link_created ON firewall.rulebase_link (created);
CREATE INDEX IF NOT EXISTS idx_rulebase_link_removed ON firewall.rulebase_link (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_time_created ON firewall.rule_time (created);
CREATE INDEX IF NOT EXISTS idx_rule_time_removed ON firewall.rule_time (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_time_object_created ON firewall.time_object (created);
CREATE INDEX IF NOT EXISTS idx_time_object_removed ON firewall.time_object (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_nw_user_user_create ON firewall.nw_user (user_create);
CREATE INDEX IF NOT EXISTS idx_changelog_owner_control_id ON changelog_owner (control_id);
CREATE INDEX IF NOT EXISTS idx_import_changelog_control_id ON import_changelog (control_id);
CREATE INDEX IF NOT EXISTS idx_import_config_import_id ON import_config (import_id);
CREATE INDEX IF NOT EXISTS idx_log_data_issue_import_id ON log_data_issue (import_id) WHERE import_id IS NOT NULL;

create unique index if not exists only_one_default_owner on owner(is_default) 
where is_default = true;

-- compliance
Create index IF NOT EXISTS idx_fkey_network_zone_from on compliance.network_zone_communication USING HASH (from_network_zone_id);
Create index IF NOT EXISTS idx_fkey_network_zone_to on compliance.network_zone_communication USING HASH (to_network_zone_id);
-- a criterion is linked to a policy at most once at a time
CREATE UNIQUE INDEX IF NOT EXISTS uidx_policy_criterion_active ON compliance.policy_criterion (policy_id, criterion_id) WHERE removed IS NULL;

-- network_zone
Create index IF NOT EXISTS idx_fkey_network_zone_id on network_zone.ip_range USING HASH (network_zone_id);
CREATE INDEX IF NOT EXISTS idx_fkey_device_ip_range_root_dev_id
ON network_zone.device_ip_range_root (dev_id);
CREATE INDEX IF NOT EXISTS idx_fkey_device_ip_range_internet_dev_id
ON network_zone.device_ip_range_internet (dev_id);
CREATE UNIQUE INDEX IF NOT EXISTS idx_unique_order_to_root_per_ip_range
ON network_zone.device_ip_range_root (ip_range_id, order_to_root);
CREATE UNIQUE INDEX IF NOT EXISTS idx_unique_order_to_internet_per_ip_range
ON network_zone.device_ip_range_internet (ip_range_id, order_to_internet);

-- rule_owner
CREATE UNIQUE INDEX IF NOT EXISTS idx_rule_owner_removed_is_null_unique ON rule_owner (rule_id, owner_id) WHERE removed IS NULL;

-- flow
Create index idx_flow_access_hash on flow.access (access_hash);
Create index idx_flow_access_active on flow.access (access_hash) WHERE state IN ('requested', 'implemented');
Create index idx_flow_access_source_nwobj on flow.access_source (nwobj_id);
Create index idx_flow_access_destination_nwobj on flow.access_destination (nwobj_id);
Create index idx_flow_access_service_svcobj on flow.access_service (svcobj_id);
Create index idx_flow_access_timeobject on flow.access_timeobject (timeobj_id);

Create index idx_flow_access_source_grp_nwgrp on flow.access_source_grp (nwgrp_id);
Create index idx_flow_access_destination_grp_nwgrp on flow.access_destination_grp (nwgrp_id);
Create index idx_flow_access_service_grp_svcgrp on flow.access_service_grp (svcgrp_id);

Create index idx_flow_nwgroup_member_nwobj on flow.nwgroup_member (nwobj_id);

Create index idx_flow_svcgroup_member_svcobj on flow.svcgroup_member (svcobj_id);

Create index idx_flow_sync_skip_cause_mgm on flow.sync_skip_cause (mgm_id);
Create index idx_flow_sync_skip_cause_obj on flow.sync_skip_cause (obj_id);
Create index idx_flow_sync_skip_cause_svc on flow.sync_skip_cause (svc_id);
Create index idx_flow_sync_skip_cause_time_obj on flow.sync_skip_cause (time_obj_id);
Create index idx_flow_sync_skip_cause_rule_rule on flow.sync_skip_cause_rule (rule_id);

Create unique index if not exists service_flow_svcobj_id_active_only_one_per_mgm on firewall.nw_service (mgm_id, flow_svcobj_id) where flow_active = true;
Create unique index if not exists service_flow_svcgrp_id_active_only_one_per_mgm on firewall.nw_service (mgm_id, flow_svcgrp_id) where flow_active = true;
Create unique index if not exists time_object_flow_timeobj_id_active_only_one_per_mgm on firewall.time_object (mgm_id, flow_timeobj_id) where flow_active = true;
Create unique index if not exists object_flow_nwobj_id_active_only_one_per_mgm on firewall.nw_object (mgm_id, flow_nwobj_id) where flow_active = true;
Create unique index if not exists object_flow_nwgrp_id_active_only_one_per_mgm on firewall.nw_object (mgm_id, flow_nwgrp_id) where flow_active = true;
-- Looking up the objects mapped to a flow object (flow naming, flow catalogs) starts from the flow object id;
-- the unique indices above lead with mgm_id and only cover leading objects.
Create index if not exists idx_object_flow_nwobj_id on firewall.nw_object (flow_nwobj_id);
Create index if not exists idx_object_flow_nwgrp_id on firewall.nw_object (flow_nwgrp_id);
Create index if not exists idx_service_flow_svcobj_id on firewall.nw_service (flow_svcobj_id);
Create index if not exists idx_service_flow_svcgrp_id on firewall.nw_service (flow_svcgrp_id);
Create index if not exists idx_time_object_flow_timeobj_id on firewall.time_object (flow_timeobj_id);

-- Central change history. The table is insert heavy and read rarely, so the index set is kept
-- minimal and the two per-object indices are partial: a workflow row has no app_id and a
-- modelling row has no ticket_id, so each row maintains only the indices that apply to it.
-- id is part of the sort key because change_time is not unique and paging by it alone is unstable.
CREATE INDEX IF NOT EXISTS idx_change_history_module_time ON change_history (module, change_time DESC, id DESC);
CREATE INDEX IF NOT EXISTS idx_change_history_app_time ON change_history (app_id, change_time DESC) WHERE app_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_change_history_ticket_time ON change_history (ticket_id, change_time DESC) WHERE ticket_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_change_history_audit_proof ON change_history (change_time DESC) WHERE audit_proof_critical;

--- logging ---
-- support the orphan check of logging.ip_metadata, which asks for every metadata row whether any
-- log entry still uses that address as source or destination. The unique constraint of log_entry
-- leads with owner_id and cannot answer it.
CREATE INDEX IF NOT EXISTS idx_log_entry_source ON logging.log_entry (source);
CREATE INDEX IF NOT EXISTS idx_log_entry_destination ON logging.log_entry (destination);

-- labelling
CREATE INDEX IF NOT EXISTS idx_labelling_label_value_owner ON labelling.label_value (owner_id) WHERE owner_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_label_change_event_import_control ON labelling.label_change_event (import_control_id) WHERE import_control_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_label_change_event_request ON labelling.label_change_event (request_id) WHERE request_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_label_change_event_connection ON labelling.label_change_event (connection_id) WHERE connection_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_label_change_event_actor ON labelling.label_change_event (actor_id) WHERE actor_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_rule_source_label_active_unique ON labelling.rule_source_label (rule_id, label_id, and_group) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_rule_source_label_label_id ON labelling.rule_source_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_source_label_created_event ON labelling.rule_source_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_source_label_removed_event ON labelling.rule_source_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_rule_destination_label_active_unique ON labelling.rule_destination_label (rule_id, label_id, and_group) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_rule_destination_label_label_id ON labelling.rule_destination_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_destination_label_created_event ON labelling.rule_destination_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_destination_label_removed_event ON labelling.rule_destination_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_rule_label_active_unique ON labelling.rule_label (rule_id, label_id, label_source) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_rule_label_label_id ON labelling.rule_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_label_created_event ON labelling.rule_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_rule_label_removed_event ON labelling.rule_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_connection_source_label_active_unique ON labelling.connection_source_label (connection_id, label_id, and_group) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_connection_source_label_label_id ON labelling.connection_source_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_source_label_created_event ON labelling.connection_source_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_source_label_removed_event ON labelling.connection_source_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_connection_destination_label_active_unique ON labelling.connection_destination_label (connection_id, label_id, and_group) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_connection_destination_label_label_id ON labelling.connection_destination_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_destination_label_created_event ON labelling.connection_destination_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_destination_label_removed_event ON labelling.connection_destination_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_connection_label_active_unique ON labelling.connection_label (connection_id, label_id) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_connection_label_label_id ON labelling.connection_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_label_created_event ON labelling.connection_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_connection_label_removed_event ON labelling.connection_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_labelling_access_flow_label_label_id ON labelling.access_flow_label (label_id);

CREATE UNIQUE INDEX IF NOT EXISTS idx_labelling_owner_network_label_active_unique ON labelling.owner_network_label (owner_network_id, label_id) WHERE removed_event_id IS NULL;
CREATE INDEX IF NOT EXISTS idx_labelling_owner_network_label_label_id ON labelling.owner_network_label (label_id);
CREATE INDEX IF NOT EXISTS idx_labelling_owner_network_label_created_event ON labelling.owner_network_label (created_event_id);
CREATE INDEX IF NOT EXISTS idx_labelling_owner_network_label_removed_event ON labelling.owner_network_label (removed_event_id) WHERE removed_event_id IS NOT NULL;

-- members of a gateway cluster (#5884)
Create index IF NOT EXISTS idx_device_cluster_dev_id on device (cluster_dev_id);
