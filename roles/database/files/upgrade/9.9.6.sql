-- Ticket-local request snapshots are refreshed by their own state action. It is provided once, but not attached to a
-- state: an administrator decides where it runs, before implementation tasks are created when both actions are used.
INSERT INTO request.action (name, action_type, scope, task_type, phase, event, button_text, external_parameters)
SELECT 'Refresh request snapshots', 'RefreshRequestSnapshots', 'Ticket', '', '', 'OnSet', '', ''
WHERE NOT EXISTS (SELECT 1 FROM request.action WHERE action_type = 'RefreshRequestSnapshots');
