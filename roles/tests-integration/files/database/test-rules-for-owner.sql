-- Probe for get_rulebase_for_owner (computed field get_rules_for_owner of rulebase: the rules of a rulebase for an
-- owner, used by the modelling rule report): an active rule is listed if a source or destination object overlaps a
-- network of the owner. An object matches by its own address or, for a group, by a member. As with the importer, only
-- groups have objgrp_flat rows (the group itself and its members): plain objects have none and must be matched by
-- their own address.
-- The negation of an object and of its rule side are combined as in nw_obj_in_tenant_network.
-- A plain "any" object overlaps every owner network, so its rules are listed for every owner: the modelling rule
-- report filters them by its "show any match" option (ReportAppRules), not this function.
--
-- Runs in a single transaction that is always rolled back, so it leaves no data behind. Any failed expectation
-- raises an exception, which makes psql (ON_ERROR_STOP) exit with a non-zero code.

\set ON_ERROR_STOP 1
\o /dev/null
SET client_min_messages TO WARNING;

BEGIN;

CREATE TEMP TABLE probe_id (probe_key text PRIMARY KEY, probe_value bigint NOT NULL) ON COMMIT DROP;

CREATE FUNCTION pg_temp.probe(p_key text) RETURNS bigint AS $$
    SELECT probe_value FROM probe_id WHERE probe_key = p_key
$$ LANGUAGE sql STABLE;

-- compares the sorted rule names that get_rulebase_for_owner lists for the rulebase "rulebase" with the expected ones,
-- and checks that no rule is listed twice
CREATE FUNCTION pg_temp.expect_rules(p_owner_key text, p_expected text[]) RETURNS void AS $$
DECLARE
    v_actual text[];
    v_rows bigint;
    v_distinct_rules bigint;
BEGIN
    SELECT coalesce(array_agg(r.rule_name ORDER BY r.rule_name), '{}'), count(*), count(DISTINCT r.rule_id)
        INTO v_actual, v_rows, v_distinct_rules
        FROM rulebase rb, get_rulebase_for_owner(rb, pg_temp.probe('owner_' || p_owner_key)::integer,
            '{"x-hasura-role": "admin"}'::json) r
        WHERE rb.id = pg_temp.probe('rulebase');
    IF v_actual IS DISTINCT FROM (SELECT coalesce(array_agg(e ORDER BY e), '{}') FROM unnest(p_expected) e) THEN
        RAISE EXCEPTION 'get_rulebase_for_owner: owner % - expected %, got %', p_owner_key, p_expected, v_actual;
    END IF;
    IF v_rows != v_distinct_rules THEN
        RAISE EXCEPTION 'get_rulebase_for_owner: owner % - % rows for % rules', p_owner_key, v_rows, v_distinct_rules;
    END IF;
END;
$$ LANGUAGE plpgsql;

-- checks whether get_rulebase_for_owner lists any rule of the owner for the given Hasura session
CREATE FUNCTION pg_temp.expect_owner_visible(p_owner_key text, p_session json, p_visible boolean) RETURNS void AS $$
DECLARE
    v_rows bigint;
BEGIN
    SELECT count(*) INTO v_rows
        FROM rulebase rb, get_rulebase_for_owner(rb, pg_temp.probe('owner_' || p_owner_key)::integer, p_session) r
        WHERE rb.id = pg_temp.probe('rulebase');
    IF (v_rows > 0) != p_visible THEN
        RAISE EXCEPTION 'get_rulebase_for_owner: owner % for session % - % rows', p_owner_key, p_session, v_rows;
    END IF;
END;
$$ LANGUAGE plpgsql;

DO $$
DECLARE
    i_credential_id integer;
    i_dev_typ_id integer;
    i_import_type_id integer;
    i_action_id integer;
    i_track_id integer;
    i_host_typ_id integer;
    i_network_typ_id integer;
    i_group_typ_id integer;
    i_mgm_id integer;
    i_dev_id integer;
    i_rulebase_id integer;
    i_import_id bigint;
    i_owner_id integer;
    i_rule_id bigint;
    i_obj_id bigint;
    r_owner RECORD;
    r_obj RECORD;
    r_group RECORD;
    r_rule RECORD;
    r_rulebase RECORD;
BEGIN
    SELECT min(dev_typ_id) INTO i_dev_typ_id FROM stm_dev_typ;
    SELECT import_type_id INTO i_import_type_id FROM stm_import WHERE import_type_name = 'rule';
    SELECT min(action_id) INTO i_action_id FROM stm_action;
    SELECT min(track_id) INTO i_track_id FROM stm_track;
    SELECT obj_typ_id INTO i_host_typ_id FROM stm_obj_typ WHERE obj_typ_name = 'host';
    SELECT obj_typ_id INTO i_network_typ_id FROM stm_obj_typ WHERE obj_typ_name = 'network';
    SELECT obj_typ_id INTO i_group_typ_id FROM stm_obj_typ WHERE obj_typ_name = 'group';

    FOR r_owner IN SELECT * FROM (VALUES
            ('a', '10.210.0.0/32', '10.210.0.255/32'),
            ('b', '10.220.0.0/32', '10.220.0.255/32')
        ) AS o(owner_key, ip, ip_end)
    LOOP
        INSERT INTO owner (name) VALUES ('rules_for_owner_probe_' || r_owner.owner_key) RETURNING id INTO i_owner_id;
        INSERT INTO owner_network (owner_id, ip, ip_end) VALUES (i_owner_id, r_owner.ip::cidr, r_owner.ip_end::cidr);
        INSERT INTO probe_id VALUES ('owner_' || r_owner.owner_key, i_owner_id);
    END LOOP;

    INSERT INTO credential (credential_name, username, secret)
        VALUES ('rules_for_owner_probe', 'probe', 'probe') RETURNING id INTO i_credential_id;
    INSERT INTO management (dev_typ_id, mgm_name, import_credential_id, ssh_hostname)
        VALUES (i_dev_typ_id, 'rules_for_owner_probe', i_credential_id, '127.0.0.1') RETURNING mgm_id INTO i_mgm_id;
    INSERT INTO device (mgm_id, dev_typ_id, dev_name)
        VALUES (i_mgm_id, i_dev_typ_id, 'rules_for_owner_probe') RETURNING dev_id INTO i_dev_id;
    INSERT INTO import_control (mgm_id, import_type_id) VALUES (i_mgm_id, i_import_type_id)
        RETURNING control_id INTO i_import_id;
    FOR r_rulebase IN SELECT * FROM (VALUES ('rulebase'), ('other_rulebase')) AS rb(rulebase_key)
    LOOP
        INSERT INTO rulebase (name, uid, mgm_id)
            VALUES ('rules_for_owner_probe_' || r_rulebase.rulebase_key,
                'rules_for_owner_probe_' || r_rulebase.rulebase_key, i_mgm_id)
            RETURNING id INTO i_rulebase_id;
        INSERT INTO probe_id VALUES (r_rulebase.rulebase_key, i_rulebase_id);
    END LOOP;

    FOR r_obj IN SELECT * FROM (VALUES
            ('owner_host', '10.210.0.1/32', '10.210.0.1/32'),
            ('owner_net', '10.210.0.0/32', '10.210.0.255/32'),
            ('other_owner_host', '10.220.0.1/32', '10.220.0.1/32'),
            ('outside_src', '192.168.10.1/32', '192.168.10.1/32'),
            ('outside_dst', '192.168.20.1/32', '192.168.20.1/32'),
            ('any', '0.0.0.0/32', '255.255.255.255/32')
        ) AS o(obj_key, ip, ip_end)
    LOOP
        INSERT INTO firewall.nw_object (mgm_id, obj_typ_id, obj_create, obj_name, obj_ip, obj_ip_end)
            VALUES (i_mgm_id, CASE WHEN r_obj.ip = r_obj.ip_end THEN i_host_typ_id ELSE i_network_typ_id END,
                i_import_id, r_obj.obj_key, r_obj.ip::cidr, r_obj.ip_end::cidr)
            RETURNING obj_id INTO i_obj_id;
        INSERT INTO probe_id VALUES (r_obj.obj_key, i_obj_id);
    END LOOP;

    -- groups have no address of their own: objgrp_flat holds the group itself and its member
    FOR r_group IN SELECT * FROM (VALUES
            ('owner_group', 'owner_host'),
            ('outside_group', 'outside_src')
        ) AS g(group_key, member_key)
    LOOP
        INSERT INTO firewall.nw_object (mgm_id, obj_typ_id, obj_create, obj_name)
            VALUES (i_mgm_id, i_group_typ_id, i_import_id, r_group.group_key) RETURNING obj_id INTO i_obj_id;
        INSERT INTO objgrp_flat (objgrp_flat_id, objgrp_flat_member_id, import_created)
            VALUES (i_obj_id, i_obj_id, i_import_id), (i_obj_id, pg_temp.probe(r_group.member_key), i_import_id);
        INSERT INTO probe_id VALUES (r_group.group_key, i_obj_id);
    END LOOP;

    -- src_neg / dst_neg: negated object in rule_from / rule_to; rule_src_neg / rule_dst_neg: negated rule side;
    -- is_active false: a rule version that is no longer active
    FOR r_rule IN SELECT * FROM (VALUES
            ('hidden', 'outside_src', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('src_host', 'owner_host', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('dst_host', 'outside_src', false, false, 'owner_host', false, false, false, true, 'rulebase'),
            ('src_network', 'owner_net', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('src_group', 'owner_group', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('dst_group', 'outside_src', false, false, 'owner_group', false, false, false, true, 'rulebase'),
            ('both_sides', 'owner_host', false, false, 'owner_group', false, false, false, true, 'rulebase'),
            ('outside_group', 'outside_group', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('other_owner', 'other_owner_host', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('src_negated_host', 'outside_src', true, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('src_negated_any', 'any', true, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('src_any', 'any', false, false, 'outside_dst', false, false, false, true, 'rulebase'),
            ('dst_any', 'outside_src', false, false, 'any', false, false, false, true, 'rulebase'),
            ('src_side_negated_host', 'outside_src', false, true, 'outside_dst', false, false, false, true, 'rulebase'),
            ('dst_side_negated_any', 'outside_src', false, false, 'any', false, true, false, true, 'rulebase'),
            ('src_negated_twice', 'owner_host', true, true, 'outside_dst', false, false, false, true, 'rulebase'),
            ('section_header', 'owner_host', false, false, 'outside_dst', false, false, true, true, 'rulebase'),
            ('inactive', 'owner_host', false, false, 'outside_dst', false, false, false, false, 'rulebase'),
            ('in_other_rulebase', 'owner_host', false, false, 'outside_dst', false, false, false, true, 'other_rulebase')
        ) AS r(rule_key, src_key, src_neg, rule_src_neg, dst_key, dst_neg, rule_dst_neg, is_section, is_active,
            rulebase_key)
    LOOP
        INSERT INTO rule (mgm_id, dev_id, rulebase_id, rule_create, action_id, track_id, rule_name,
                rule_src, rule_dst, rule_svc, rule_action, rule_track, rule_src_neg, rule_dst_neg, rule_head_text,
                active)
            VALUES (i_mgm_id, i_dev_id, pg_temp.probe(r_rule.rulebase_key), i_import_id, i_action_id, i_track_id,
                r_rule.rule_key, r_rule.src_key, r_rule.dst_key, 'any', 'accept', 'none', r_rule.rule_src_neg,
                r_rule.rule_dst_neg, CASE WHEN r_rule.is_section THEN 'section' END, r_rule.is_active)
            RETURNING rule_id INTO i_rule_id;
        INSERT INTO rule_from (rule_id, obj_id, rf_create, negated)
            VALUES (i_rule_id, pg_temp.probe(r_rule.src_key), i_import_id, r_rule.src_neg);
        INSERT INTO rule_to (rule_id, obj_id, rt_create, negated)
            VALUES (i_rule_id, pg_temp.probe(r_rule.dst_key), i_import_id, r_rule.dst_neg);
    END LOOP;
END $$;

-- owner a: plain hosts and networks by their own address, groups by a member; a plain "any" covers it; a negated
-- object outside the owner network covers it, a negated "any" does not; section headers, inactive rules and rules of
-- other rulebases are never listed
SELECT pg_temp.expect_rules('a', ARRAY['src_host', 'dst_host', 'src_network', 'src_group', 'dst_group', 'both_sides',
    'src_negated_host', 'src_side_negated_host', 'src_negated_twice', 'src_any', 'dst_any']);

-- owner b: only its own network counts, apart from the plain "any" objects that cover every network and the negated
-- objects that cover every network but their own
SELECT pg_temp.expect_rules('b', ARRAY['other_owner', 'src_negated_host', 'src_side_negated_host', 'src_any',
    'dst_any']);

-- a tenant-scoped role gets the rules only of owners it is responsible for
SELECT pg_temp.expect_owner_visible('a', json_build_object('x-hasura-role', 'modeller',
    'x-hasura-editable-owners', '{ ' || pg_temp.probe('owner_a') || ' }'), true);
SELECT pg_temp.expect_owner_visible('a', json_build_object('x-hasura-role', 'recertifier',
    'x-hasura-editable-owners', '{  }', 'x-hasura-recertifiable-owners', '{ ' || pg_temp.probe('owner_a') || ' }'), true);
SELECT pg_temp.expect_owner_visible('a', json_build_object('x-hasura-role', 'modeller',
    'x-hasura-editable-owners', '{ ' || pg_temp.probe('owner_b') || ' }'), false);
SELECT pg_temp.expect_owner_visible('a', json_build_object('x-hasura-role', 'reporter'), false);
SELECT pg_temp.expect_owner_visible('a', json_build_object('x-hasura-role', 'reporter-viewall'), true);

ROLLBACK;
