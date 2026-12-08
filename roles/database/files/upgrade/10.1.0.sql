-- AI settings (AI provider, model, credential of the API key or of the OAuth 2.0 client, authentication method, token
-- URL, additional HTTP headers to the provider, a JSON array of objects with name and value, timeout of a request to
-- the provider in seconds, reasoning effort of the model (ProviderDefault sends none), agent loop and the switches
-- of the AI functions chat and reason check, both off by default, with the roles allowed
-- to use them, a JSON array of role names, empty for every user), edited on the AI settings page and read by the AI
-- harness with its technical user (role ai-harness), see FWO.Data.Ai.AiSettings. The view v_ai_provider_credential is
-- (re)defined by the idempotent fworch-ai.sql.
INSERT INTO config (config_key, config_value, config_user)
VALUES
    ('aiProvider', 'None', 0),
    ('aiModel', '', 0),
    ('aiEndpoint', '', 0),
    ('aiCredentialId', '0', 0),
    ('aiContextWindowTokens', '0', 0),
    ('aiMaxOutputTokens', '0', 0),
    ('aiRequestTimeoutSeconds', '600', 0),
    ('aiReasoningEffort', 'ProviderDefault', 0),
    ('aiMaxIterationsPerRequest', '10', 0),
    ('aiMaxConsecutiveErrorsPerRequest', '3', 0),
    ('aiCompactionReserveTokens', '0', 0),
    ('aiAuthMethod', 'ApiKey', 0),
    ('aiTokenUrl', '', 0),
    ('aiCustomHeaders', '[]', 0),
    ('aiChat', 'False', 0),
    ('aiReasonCheck', 'False', 0),
    ('aiChatRoles', '[]', 0),
    ('aiReasonCheckRoles', '[]', 0)
ON CONFLICT (config_key, config_user) DO NOTHING;

-- issue #5181: store the objects without flow object, so that Settings > Flow can list them, and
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

-- Ticket-local request snapshots are refreshed by their own state action. It is provided once, but not attached to a
-- state: an administrator decides where it runs, before implementation tasks are created when both actions are used.
INSERT INTO request.action (name, action_type, scope, task_type, phase, event, button_text, external_parameters)
SELECT 'Refresh request snapshots', 'RefreshRequestSnapshots', 'Ticket', '', '', 'OnSet', '', ''
WHERE NOT EXISTS (SELECT 1 FROM request.action WHERE action_type = 'RefreshRequestSnapshots');
