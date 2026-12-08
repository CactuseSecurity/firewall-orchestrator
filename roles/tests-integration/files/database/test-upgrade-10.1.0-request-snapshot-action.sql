-- Test the request snapshot refresh action and the repeatability of upgrade/10.1.0.sql.
-- The test task inserts the upgrade file at both run-upgrade markers; the transaction is rolled back.
\set ON_ERROR_STOP 1
BEGIN;

DELETE FROM request.state_action
WHERE action_id IN (SELECT id FROM request.action WHERE action_type = 'RefreshRequestSnapshots');
DELETE FROM request.action WHERE action_type = 'RefreshRequestSnapshots';

-- @run-upgrade-10.1.0

DO $$
BEGIN
    IF (SELECT count(*) FROM request.action WHERE action_type = 'RefreshRequestSnapshots') <> 1 THEN
        RAISE EXCEPTION 'upgrade 10.1.0: expected exactly one RefreshRequestSnapshots action';
    END IF;
    IF NOT EXISTS (
        SELECT 1
        FROM request.action
        WHERE action_type = 'RefreshRequestSnapshots'
            AND scope = 'Ticket'
            AND event = 'OnSet'
    ) THEN
        RAISE EXCEPTION 'upgrade 10.1.0: RefreshRequestSnapshots action has the wrong scope or event';
    END IF;
    IF EXISTS (
        SELECT 1
        FROM request.state_action
        WHERE action_id IN (SELECT id FROM request.action WHERE action_type = 'RefreshRequestSnapshots')
    ) THEN
        RAISE EXCEPTION 'upgrade 10.1.0: RefreshRequestSnapshots action was attached to a state';
    END IF;
END $$;

UPDATE request.action
SET name = 'Administrator refresh action'
WHERE action_type = 'RefreshRequestSnapshots';

-- @run-upgrade-10.1.0

DO $$
BEGIN
    IF (SELECT count(*) FROM request.action WHERE action_type = 'RefreshRequestSnapshots') <> 1 THEN
        RAISE EXCEPTION 'upgrade 10.1.0: rerunning the upgrade changed the action count';
    END IF;
    IF NOT EXISTS (
        SELECT 1
        FROM request.action
        WHERE action_type = 'RefreshRequestSnapshots'
            AND name = 'Administrator refresh action'
            AND scope = 'Ticket'
            AND event = 'OnSet'
    ) THEN
        RAISE EXCEPTION 'upgrade 10.1.0: rerunning the upgrade changed the configured action';
    END IF;
    IF EXISTS (
        SELECT 1
        FROM request.state_action
        WHERE action_id IN (SELECT id FROM request.action WHERE action_type = 'RefreshRequestSnapshots')
    ) THEN
        RAISE EXCEPTION 'upgrade 10.1.0: rerunning the upgrade attached the action to a state';
    END IF;
END $$;

ROLLBACK;
\echo '10.1.0 request snapshot action migration and idempotency checks passed'
