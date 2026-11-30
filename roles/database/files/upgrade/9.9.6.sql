-- device specific settings: named versions (snapshots) of the settings, each a portable export package
CREATE TABLE IF NOT EXISTS device_specific_config_snapshot
(
    id BIGSERIAL PRIMARY KEY,
    name VARCHAR NOT NULL,
    description VARCHAR,
    fwo_version VARCHAR NOT NULL DEFAULT '',
    created TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
    content JSONB NOT NULL,
    CONSTRAINT device_specific_config_snapshot_name_key UNIQUE (name)
);

-- Ticket-local request snapshots are refreshed by their own state action. It is provided once, but not attached to a
-- state: an administrator decides where it runs, before implementation tasks are created when both actions are used.
INSERT INTO request.action (name, action_type, scope, task_type, phase, event, button_text, external_parameters)
SELECT 'Refresh request snapshots', 'RefreshRequestSnapshots', 'Ticket', '', '', 'OnSet', '', ''
WHERE NOT EXISTS (SELECT 1 FROM request.action WHERE action_type = 'RefreshRequestSnapshots');
