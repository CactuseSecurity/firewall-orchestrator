-- Test that changing the gateway or management of an implementation task discards its rule position in the same
-- statement (idempotent/fworch-rule-positioning.sql), and that other updates keep it. The test task inserts the
-- idempotent file at both run-idempotent markers, to check that it can be run again; the transaction is rolled back.
\set ON_ERROR_STOP 1
BEGIN;
-- the probe needs no gateways and managements, only distinct ids
ALTER TABLE request.impltask DROP CONSTRAINT IF EXISTS request_impltask_device_foreign_key;
ALTER TABLE request.impltask DROP CONSTRAINT IF EXISTS request_impltask_management_foreign_key;

-- @run-idempotent-rule-positioning
-- @run-idempotent-rule-positioning

CREATE TEMP TABLE rule_positioning_target_probe (name varchar PRIMARY KEY, impltask_id bigint) ON COMMIT DROP;

CREATE FUNCTION pg_temp.insert_positioned_task(i_name varchar, i_status varchar, i_position jsonb) RETURNS VOID AS $$
BEGIN
    WITH inserted AS (
        INSERT INTO request.impltask (state_id, task_type, implementation_action, device_id, mgm_id, rule_position,
            rule_positioning_status, rule_positioning_failure, rule_positioning_attempts, rule_positioning_time)
        VALUES (0, 'rule-positioning-target-probe', 'create', 1, 1, i_position, i_status,
            CASE WHEN i_status = 'failed' THEN 'UnsupportedTask' END, 3, now())
        RETURNING id
    )
    INSERT INTO rule_positioning_target_probe SELECT i_name, id FROM inserted;
END;
$$ LANGUAGE plpgsql;

CREATE FUNCTION pg_temp.assert_positioning(i_name varchar, i_position jsonb, i_status varchar, i_attempts int, i_time_set boolean)
    RETURNS VOID AS $$
DECLARE
    r_task RECORD;
BEGIN
    SELECT t.* INTO r_task FROM request.impltask t JOIN rule_positioning_target_probe p ON p.impltask_id = t.id WHERE p.name = i_name;
    IF r_task.rule_position IS DISTINCT FROM i_position
        OR r_task.rule_positioning_status IS DISTINCT FROM i_status
        OR r_task.rule_positioning_attempts IS DISTINCT FROM i_attempts
        OR (r_task.rule_positioning_time IS NOT NULL) IS DISTINCT FROM i_time_set
        OR (i_status = 'pending' AND r_task.rule_positioning_failure IS NOT NULL) THEN
        RAISE EXCEPTION 'rule positioning target change: task "%" has position %, status %, failure %, attempts %, time %',
            i_name, r_task.rule_position, r_task.rule_positioning_status, r_task.rule_positioning_failure,
            r_task.rule_positioning_attempts, r_task.rule_positioning_time;
    END IF;
END;
$$ LANGUAGE plpgsql;

SELECT pg_temp.insert_positioned_task('gateway', 'stored', '{"type":"probe.position.v1"}'::jsonb);
SELECT pg_temp.insert_positioned_task('management', 'stored', '{"type":"probe.position.v1"}'::jsonb);
SELECT pg_temp.insert_positioned_task('failed', 'failed', NULL);
SELECT pg_temp.insert_positioned_task('same target', 'stored', '{"type":"probe.position.v1"}'::jsonb);
SELECT pg_temp.insert_positioned_task('other column', 'stored', '{"type":"probe.position.v1"}'::jsonb);
SELECT pg_temp.insert_positioned_task('never positioned', NULL, NULL);

-- changed target: the position of the previous gateway is gone and the task waits for its first attempt
UPDATE request.impltask SET device_id = 2 WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'gateway');
UPDATE request.impltask SET mgm_id = 2 WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'management');
UPDATE request.impltask SET device_id = 2 WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'failed');
SELECT pg_temp.assert_positioning('gateway', NULL, 'pending', 0, false);
SELECT pg_temp.assert_positioning('management', NULL, 'pending', 0, false);
SELECT pg_temp.assert_positioning('failed', NULL, 'pending', 0, false);

-- unchanged target: a planner's update writes the gateway again with the same value, the position stays
UPDATE request.impltask SET device_id = 1, mgm_id = 1, title = 'probe'
    WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'same target');
UPDATE request.impltask SET title = 'probe' WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'other column');
SELECT pg_temp.assert_positioning('same target', '{"type":"probe.position.v1"}'::jsonb, 'stored', 3, true);
SELECT pg_temp.assert_positioning('other column', '{"type":"probe.position.v1"}'::jsonb, 'stored', 3, true);

-- never positioned: nothing to discard, the task does not start waiting for a position
UPDATE request.impltask SET device_id = 2 WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'never positioned');
SELECT pg_temp.assert_positioning('never positioned', NULL, NULL, 3, true);

-- the middleware stores the new position after the change, which the trigger does not touch
UPDATE request.impltask SET rule_position = '{"type":"probe.position.v2"}'::jsonb, rule_positioning_status = 'stored',
    rule_positioning_attempts = 1, rule_positioning_time = now()
    WHERE id = (SELECT impltask_id FROM rule_positioning_target_probe WHERE name = 'gateway');
SELECT pg_temp.assert_positioning('gateway', '{"type":"probe.position.v2"}'::jsonb, 'stored', 1, true);

ROLLBACK;
\echo 'rule positioning target change checks passed'
