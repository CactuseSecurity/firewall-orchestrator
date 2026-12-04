-- issue #5181: store the objects that keep rules out of the flow data, so that Settings > Flow can list them, and
-- requests to synchronize the flow data again after a manual mapping and the time of the last sync (#5848, #5881).
-- New tables only, so CREATE TABLE IF NOT EXISTS with named constraints is enough to make this re-runnable. The
-- constraint names are the same as those of a fresh install (fworch-create-foreign-keys.sql).
CREATE TABLE IF NOT EXISTS flow.sync_skip_cause
(
    skip_cause_id BIGSERIAL PRIMARY KEY,
    mgm_id integer NOT NULL,
    obj_id bigint,
    svc_id bigint,
    time_obj_id bigint,
    reason varchar(64) NOT NULL,
    blocked_rule_count integer NOT NULL,
    sole_blocker_rule_count integer NOT NULL,
    sync_time Timestamp with time zone NOT NULL DEFAULT now(),
    check (num_nonnulls(obj_id, svc_id, time_obj_id) = 1),
    check (sole_blocker_rule_count between 0 and blocked_rule_count),
    CONSTRAINT flow_sync_skip_cause_management_foreign_key FOREIGN KEY (mgm_id) REFERENCES management(mgm_id) ON UPDATE RESTRICT ON DELETE CASCADE,
    CONSTRAINT flow_sync_skip_cause_object_foreign_key FOREIGN KEY (obj_id) REFERENCES firewall.nw_object(obj_id) ON UPDATE RESTRICT ON DELETE CASCADE,
    CONSTRAINT flow_sync_skip_cause_service_foreign_key FOREIGN KEY (svc_id) REFERENCES firewall.nw_service(svc_id) ON UPDATE RESTRICT ON DELETE CASCADE,
    CONSTRAINT flow_sync_skip_cause_time_object_foreign_key FOREIGN KEY (time_obj_id) REFERENCES firewall.time_object(time_obj_id) ON UPDATE RESTRICT ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS flow.sync_skip_cause_rule
(
    skip_cause_id bigint NOT NULL,
    rule_id bigint NOT NULL,
    primary key (skip_cause_id, rule_id),
    CONSTRAINT flow_sync_skip_cause_rule_skip_cause_foreign_key FOREIGN KEY (skip_cause_id) REFERENCES flow.sync_skip_cause(skip_cause_id) ON UPDATE RESTRICT ON DELETE CASCADE,
    CONSTRAINT flow_sync_skip_cause_rule_rule_foreign_key FOREIGN KEY (rule_id) REFERENCES firewall.rule(rule_id) ON UPDATE RESTRICT ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS flow.sync_request
(
    mgm_id integer PRIMARY KEY,
    first_requested_at Timestamp with time zone NOT NULL DEFAULT now(),
    last_requested_at Timestamp with time zone NOT NULL DEFAULT now(),
    run_now boolean NOT NULL DEFAULT FALSE,
    CONSTRAINT flow_sync_request_management_foreign_key FOREIGN KEY (mgm_id) REFERENCES management(mgm_id) ON UPDATE RESTRICT ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS flow.sync_status
(
    mgm_id integer PRIMARY KEY,
    last_started_at Timestamp with time zone,
    last_finished_at Timestamp with time zone,
    last_succeeded boolean,
    CONSTRAINT flow_sync_status_management_foreign_key FOREIGN KEY (mgm_id) REFERENCES management(mgm_id) ON UPDATE RESTRICT ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS idx_flow_sync_skip_cause_mgm ON flow.sync_skip_cause (mgm_id);
CREATE INDEX IF NOT EXISTS idx_flow_sync_skip_cause_obj ON flow.sync_skip_cause (obj_id);
CREATE INDEX IF NOT EXISTS idx_flow_sync_skip_cause_svc ON flow.sync_skip_cause (svc_id);
CREATE INDEX IF NOT EXISTS idx_flow_sync_skip_cause_time_obj ON flow.sync_skip_cause (time_obj_id);
CREATE INDEX IF NOT EXISTS idx_flow_sync_skip_cause_rule_rule ON flow.sync_skip_cause_rule (rule_id);
