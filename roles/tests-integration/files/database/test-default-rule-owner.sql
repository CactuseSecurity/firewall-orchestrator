-- Probe for the default owner of firewall rules (#5807, fworch-rule-recert.sql): any owner can be the default owner. It
-- is responsible for its own rules and for the rules with objects no owner is responsible for, and gets one open
-- recertification per rule under its own id. Other owners only get their own rules.
--
-- Rules (all objects in groups, as view_rule_with_owner reads group members):
--   -1 source and destination in the network of owner A     -2 source in the network of A, destination of nobody
--   -3 source and destination of nobody                     -4 objects of nobody, but mapped to A (rule_owner)
--
-- Runs in a single transaction that is always rolled back, so it leaves no data behind. Any failed expectation
-- raises an exception, which makes psql (ON_ERROR_STOP) exit with a non-zero code.

\set ON_ERROR_STOP 1
\o /dev/null
SET client_min_messages TO WARNING;

BEGIN;

-- compares "rule id: ip match" of the open recertifications the function calculates for an owner
CREATE FUNCTION pg_temp.expect_recerts(p_owner_id integer, p_expected text[]) RETURNS void AS $$
DECLARE
    v_actual text[];
    v_responsible text[];
BEGIN
    SELECT coalesce(array_agg(r.rule_id || ': ' || r.ip_match ORDER BY r.rule_id DESC), '{}') INTO v_actual
        FROM recert_get_one_owner_one_mgm(p_owner_id, -1) r WHERE r.owner_id = p_owner_id;
    IF v_actual IS DISTINCT FROM p_expected THEN
        RAISE EXCEPTION 'open recertifications of owner %: expected %, got %', p_owner_id, p_expected, v_actual;
    END IF;
    IF EXISTS (SELECT 1 FROM recert_get_one_owner_one_mgm(p_owner_id, -1) r WHERE r.owner_id <> p_owner_id) THEN
        RAISE EXCEPTION 'open recertifications of owner % are assigned to another owner', p_owner_id;
    END IF;
    -- the other two functions agree with it
    SELECT coalesce(array_agg(rule_id || '' ORDER BY rule_id DESC), '{}') INTO v_responsible
        FROM firewall.rule WHERE mgm_id = -1 AND recert_owner_responsible_for_rule(p_owner_id, rule_id);
    IF v_responsible IS DISTINCT FROM (SELECT coalesce(array_agg(split_part(e, ':', 1) ORDER BY split_part(e, ':', 1)::bigint DESC), '{}') FROM unnest(p_expected) e) THEN
        RAISE EXCEPTION 'owner % is responsible for the rules %', p_owner_id, v_responsible;
    END IF;
    PERFORM recert_refresh_one_owner_one_mgm(p_owner_id, -1, NULL::timestamp);
    SELECT coalesce(array_agg(rule_id || ': ' || ip_match ORDER BY rule_id DESC), '{}') INTO v_actual
        FROM recertification WHERE owner_id = p_owner_id AND rule_id < 0 AND recert_date IS NULL;
    IF v_actual IS DISTINCT FROM p_expected THEN
        RAISE EXCEPTION 'refreshed recertifications of owner %: expected %, got %', p_owner_id, p_expected, v_actual;
    END IF;
END;
$$ LANGUAGE plpgsql;

-- the foreign keys are switched off for the fixture rows, they only have to satisfy the views and functions
SET LOCAL session_replication_role = replica;
INSERT INTO owner (id, name, recert_interval, app_id_external) VALUES (-1, 'default_owner_probe_A', 100, 'default_owner_probe_A'), (-2, 'default_owner_probe_B', 200, 'default_owner_probe_B');
INSERT INTO owner_network (id, owner_id, name, ip, ip_end) VALUES (-1, -1, 'default_owner_probe', '192.0.2.0/32', '192.0.2.255/32');
INSERT INTO import_control (control_id, mgm_id, start_time, stop_time, successful_import, import_type_id) VALUES (-1, -1, '2026-01-01', '2026-01-01', true, 1);
INSERT INTO firewall.nw_object (obj_id, mgm_id, obj_typ_id, obj_name, obj_ip, obj_ip_end, obj_create) VALUES
    (-1, -1, 1, 'of_a', '192.0.2.5/32', '192.0.2.5/32', -1), (-2, -1, 1, 'of_nobody', '198.51.100.5/32', '198.51.100.5/32', -1),
    (-11, -1, 2, 'group_of_a', NULL, NULL, -1), (-12, -1, 2, 'group_of_nobody', NULL, NULL, -1);
INSERT INTO objgrp_flat (objgrp_flat_id, objgrp_flat_member_id, import_created) VALUES (-11, -11, -1), (-11, -1, -1), (-12, -12, -1), (-12, -2, -1);
INSERT INTO firewall.rule (rule_id, mgm_id, rule_uid, rule_num_numeric, rule_create, active, access_rule, rule_disabled, action_id, track_id,
                           rule_action, rule_track, rule_src, rule_dst, rule_svc, rulebase_id)
    SELECT -n, -1, 'default_owner_probe_' || n, n, -1, true, true, false, 1, 1, 'accept', 'none', 's', 'd', 'v', -1 FROM generate_series(1, 4) n;
INSERT INTO firewall.rule_metadata (rule_metadata_id, rule_uid, mgm_id, rule_created) SELECT -n, 'default_owner_probe_' || n, -1, -1 FROM generate_series(1, 4) n;
INSERT INTO firewall.rule_from (rule_from_id, rule_id, obj_id, rf_create) VALUES (-1, -1, -11, -1), (-2, -2, -11, -1), (-3, -3, -12, -1), (-4, -4, -12, -1);
INSERT INTO firewall.rule_to (rule_to_id, rule_id, obj_id, rt_create) VALUES (-1, -1, -11, -1), (-2, -2, -12, -1), (-3, -3, -12, -1), (-4, -4, -12, -1);
INSERT INTO rule_owner (rule_id, rule_metadata_id, owner_id, created, owner_mapping_source_id) VALUES (-4, -4, -1, -1, 2);
REFRESH MATERIALIZED VIEW view_rule_with_owner;

-- the super-owner as default owner, as seeded
UPDATE owner SET is_default = false WHERE is_default;
UPDATE owner SET is_default = true WHERE id = 0;
SELECT pg_temp.expect_recerts(0, ARRAY['-2: destination:-', '-3: source:-; destination:-']);
SELECT pg_temp.expect_recerts(-1, ARRAY['-1: source:192.0.2.0/24; destination:192.0.2.0/24', '-2: source:192.0.2.0/24', '-4: rule']);
SELECT pg_temp.expect_recerts(-2, ARRAY[]::text[]);

-- an owner with rules of its own keeps them and gets the rules without owner; the super-owner gets nothing any more
UPDATE owner SET is_default = false WHERE is_default;
UPDATE owner SET is_default = true WHERE id = -1;
SELECT pg_temp.expect_recerts(0, ARRAY[]::text[]);
SELECT pg_temp.expect_recerts(-1, ARRAY['-1: source:192.0.2.0/24; destination:192.0.2.0/24', '-2: source:192.0.2.0/24; destination:-',
    '-3: source:-; destination:-', '-4: rule']);
SELECT pg_temp.expect_recerts(-2, ARRAY[]::text[]);

-- an owner without any rule of its own
UPDATE owner SET is_default = false WHERE is_default;
UPDATE owner SET is_default = true WHERE id = -2;
SELECT pg_temp.expect_recerts(-1, ARRAY['-1: source:192.0.2.0/24; destination:192.0.2.0/24', '-2: source:192.0.2.0/24', '-4: rule']);
SELECT pg_temp.expect_recerts(-2, ARRAY['-2: destination:-', '-3: source:-; destination:-']);

-- there is at most one default owner
DO $$
BEGIN
    UPDATE owner SET is_default = true WHERE id = -1;
    RAISE EXCEPTION 'two default owners were accepted';
EXCEPTION WHEN unique_violation THEN
    NULL;
END $$;

ROLLBACK;
