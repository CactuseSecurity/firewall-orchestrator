\set ON_ERROR_STOP 1
-- The integration task substitutes the actual migration twice. Use an isolated database.
BEGIN;
SET LOCAL TIME ZONE 'Asia/Tokyo';
SET LOCAL fwo.installation_zone = 'Europe/Berlin';
SET LOCAL fwo.database_zone = 'Europe/London';
SET LOCAL fwo.importer_zone = 'America/New_York';

CREATE SCHEMA firewall;
CREATE SCHEMA request;
CREATE TABLE public.config (config_key text, config_value text, config_user integer, PRIMARY KEY (config_key, config_user));
CREATE TABLE public.config_user_key (config_key text PRIMARY KEY);
CREATE TABLE public.tenant (tenant_create timestamp DEFAULT now());
CREATE TABLE public.import_control (import_type_id integer, start_time timestamp DEFAULT now(), stop_time timestamp);
CREATE TABLE public.changelog_rule (change_time timestamp, docu_time timestamp);
CREATE TABLE firewall.rule_metadata (rule_first_hit timestamp, rule_last_hit timestamp);
CREATE TABLE request.ticket (date_created timestamp, date_completed timestamp, ticket_deadline timestamp);
CREATE TABLE public.report_schedule (report_schedule_start_time timestamp);
-- referenced by the new table ai_external_mcp_server of the same upgrade
CREATE TABLE public.credential (id integer PRIMARY KEY);
CREATE VIEW public.view_rule_changes AS SELECT change_time FROM public.changelog_rule;
CREATE VIEW public.view_changes AS SELECT * FROM public.view_rule_changes;
CREATE MATERIALIZED VIEW public.view_rule_with_owner AS SELECT * FROM public.view_changes;
CREATE INDEX time_fixture_idx ON public.view_rule_with_owner(change_time);
GRANT SELECT ON public.view_changes TO PUBLIC;

-- The five imports all ran from 10:00 to 10:05 UTC. The sixth has an unknown writer.
INSERT INTO public.import_control VALUES
    (1, '2026-07-14 11:00', '2026-07-14 06:05'),
    (2, '2026-07-14 11:00', '2026-07-14 10:05'),
    (3, '2026-07-14 11:00', '2026-07-14 10:05'),
    (4, '2026-07-14 11:00', '2026-07-14 10:05'),
    (5, '2026-07-14 11:00', '2026-07-14 06:05'),
    (99,'2026-07-14 11:00', '2026-07-14 12:05'),
    (1, '2026-07-14 11:00', NULL);
INSERT INTO public.changelog_rule VALUES ('2026-07-14 06:05', '2026-07-14 12:00');
INSERT INTO firewall.rule_metadata VALUES (NULL, '2026-07-14 10:02');
INSERT INTO request.ticket VALUES ('2026-07-14 11:00', '2026-07-14 12:05', '2026-07-14 23:59');
INSERT INTO public.report_schedule VALUES ('2026-07-14 09:00');
INSERT INTO public.tenant VALUES ('2026-07-14 12:00');

-- @run-upgrade-10.3.0

UPDATE config SET config_value = 'Europe/Paris' WHERE config_key = 'installationTimeZone';

-- @run-upgrade-10.3.0

DO $test$
BEGIN
    IF NOT EXISTS (SELECT FROM tenant WHERE tenant_create = timestamptz '2026-07-14 10:00Z'
            AND pg_typeof(tenant_create) = 'timestamptz'::regtype) THEN
        RAISE EXCEPTION 'Tenant creation must use the historical application clock';
    END IF;
    IF (SELECT count(*) FROM import_control WHERE stop_time - start_time = interval '5 minutes'
          AND start_time = timestamptz '2026-07-14 10:00Z') <> 6
        OR (SELECT count(*) FROM import_control WHERE stop_time IS NULL) <> 1 THEN
        RAISE EXCEPTION 'Invalid historical import duration or missing start/stop time';
    END IF;
    IF NOT EXISTS (SELECT FROM firewall.rule_metadata WHERE rule_last_hit = timestamptz '2026-07-14 10:02Z'
            AND rule_first_hit IS NULL AND pg_typeof(rule_last_hit) = 'timestamptz'::regtype)
        OR NOT EXISTS (SELECT FROM changelog_rule WHERE docu_time = timestamptz '2026-07-14 10:00Z')
        OR NOT EXISTS (SELECT FROM view_rule_with_owner WHERE change_time = timestamptz '2026-07-14 10:05Z')
        OR to_regclass('time_fixture_idx') IS NULL OR NOT has_table_privilege('public', 'view_changes', 'SELECT') THEN
        RAISE EXCEPTION 'Invalid metadata, changelog, dependent view, index or grant';
    END IF;
    IF NOT EXISTS (SELECT FROM request.ticket WHERE date_completed - date_created = interval '5 minutes'
            AND ticket_deadline = date '2026-07-14' AND pg_typeof(ticket_deadline) = 'date'::regtype)
        OR NOT EXISTS (SELECT FROM report_schedule WHERE report_schedule_start_time = timestamp '2026-07-14 09:00'
            AND pg_typeof(report_schedule_start_time) = 'timestamp'::regtype)
        OR NOT EXISTS (SELECT FROM config WHERE config_key = 'installationTimeZone' AND config_value = 'Europe/Paris') THEN
        RAISE EXCEPTION 'Unexpected calendar date, schedule or overwritten preference';
    END IF;
    IF to_regclass('public.ai_external_mcp_server') IS NULL THEN
        RAISE EXCEPTION 'Missing table ai_external_mcp_server';
    END IF;
END;
$test$;
ROLLBACK;
