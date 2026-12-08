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

-- Illumio integration (issue #5927): device types of the Illumio Core PCE importer; the gateway type is the dummy
-- gateway the importer registers to group the policies enforced on the workloads
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (35,'Illumio Management','REST','Illumio','',false,true,false) ON CONFLICT DO NOTHING;
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (36,'Illumio Gateway','REST','Illumio','',false,false,false) ON CONFLICT DO NOTHING;
-- Ticket-local request snapshots are refreshed by their own state action. It is provided once, but not attached to a
-- state: an administrator decides where it runs, before implementation tasks are created when both actions are used.
INSERT INTO request.action (name, action_type, scope, task_type, phase, event, button_text, external_parameters)
SELECT 'Refresh request snapshots', 'RefreshRequestSnapshots', 'Ticket', '', '', 'OnSet', '', ''
WHERE NOT EXISTS (SELECT 1 FROM request.action WHERE action_type = 'RefreshRequestSnapshots');
