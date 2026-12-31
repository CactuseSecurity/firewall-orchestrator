-- The installer validates these IANA names before passing them as connection settings.
-- One transaction, one rewrite per table. An unknown dependent object aborts the upgrade.
DO $migration$
DECLARE
    installation_zone text := COALESCE(NULLIF(current_setting('fwo.installation_zone', true), ''), current_setting('TimeZone'));
    database_zone text := COALESCE(NULLIF(current_setting('fwo.database_zone', true), ''), installation_zone);
    importer_zone text := COALESCE(NULLIF(current_setting('fwo.importer_zone', true), ''), installation_zone);
    obj record;
    statement text;
    k_lock_timeout CONSTANT text := '5s';
    k_lock_retry_pause CONSTANT double precision := 2;
    k_max_lock_attempts CONSTANT integer := 30;
    lock_attempt integer := 0;
    previous_lock_timeout text := current_setting('lock_timeout');
    lock_holders text;
BEGIN
    IF EXISTS (SELECT 1 FROM unnest(ARRAY[installation_zone, database_zone, importer_zone]) z
               WHERE NOT EXISTS (SELECT FROM pg_timezone_names WHERE name = z)) THEN
        RAISE EXCEPTION 'Invalid installation or historical time zone';
    END IF;
    INSERT INTO public.config (config_key, config_value, config_user)
        VALUES ('installationTimeZone', installation_zone, 0), ('userTimeZone', '', 0), ('dateTimeFormat', 'iso', 0)
        ON CONFLICT DO NOTHING;
    INSERT INTO public.config_user_key (config_key) VALUES ('userTimeZone'), ('dateTimeFormat') ON CONFLICT DO NOTHING;

    -- The report schedule seed is a wall-clock rule interpreted in installationTimeZone.
    CREATE TEMP TABLE fwo_time_columns ON COMMIT DROP AS
    SELECT attrelid::regclass AS target, attname AS col, mapping.source
    FROM (VALUES
        ('public.device', 'dev_create', 'database'),
        ('public.device', 'dev_update', 'database'),
        ('public.management', 'mgm_create', 'database'),
        ('public.management', 'mgm_update', 'database'),
        ('public.management', 'last_import_attempt', 'importer'),
        -- Middleware and UI supplied their local clock. Rows using the database default have no writer marker.
        ('public.tenant', 'tenant_create', 'installation'),
        ('public.tenant_network', 'tenant_net_create', 'database'),
        ('public.import_control', 'start_time', 'database'),
        ('public.import_control', 'stop_time', 'mixed'),
        ('public.log_data_issue', 'issue_timestamp', 'database'),
        ('public.alert', 'alert_timestamp', 'database'),
        ('public.alert', 'ack_timestamp', 'installation'),
        ('public.notification', 'last_sent', 'installation'),
        ('public.change_history', 'change_time', 'database'),
        ('public.import_changelog', 'change_time', 'importer'),
        ('public.changelog_object', 'docu_time', 'installation'),
        ('public.changelog_object', 'change_time', 'importer'),
        ('public.changelog_service', 'docu_time', 'installation'),
        ('public.changelog_service', 'change_time', 'importer'),
        ('public.changelog_user', 'docu_time', 'installation'),
        ('public.changelog_user', 'change_time', 'importer'),
        ('public.changelog_rule', 'docu_time', 'installation'),
        ('public.changelog_rule', 'change_time', 'importer'),
        ('compliance.policy', 'created_date', 'database'),
        ('firewall.rule_metadata', 'rule_first_hit', 'UTC'),
        ('firewall.rule_metadata', 'rule_last_hit', 'UTC'),
        ('modelling.nwgroup', 'creation_date', 'database'),
        ('modelling.connection', 'creation_date', 'database'),
        ('modelling.connection', 'removal_date', 'installation'),
        ('modelling.service_group', 'creation_date', 'database'),
        ('public.owner', 'last_recert_check', 'installation'),
        ('public.owner', 'last_recertified', 'installation'),
        ('public.owner', 'next_recert_date', 'date'),
        ('public.owner', 'decomm_date', 'date'),
        ('public.recertification', 'recert_date', 'installation'),
        ('public.recertification', 'next_recert_date', 'date'),
        ('public.owner_recertification', 'recert_date', 'installation'),
        ('public.owner_recertification', 'next_recert_date', 'date'),
        ('public.ext_request', 'create_date', 'database'),
        ('public.ext_request', 'finish_date', 'installation'),
        ('public.report_template', 'report_template_create', 'installation'),
        ('public.report', 'report_start_time', 'installation'),
        ('public.report', 'report_end_time', 'installation'),
        ('request.reqtask', 'start', 'installation'),
        ('request.reqtask', 'stop', 'installation'),
        ('request.reqtask', 'last_recert_date', 'installation'),
        ('request.reqtask', 'target_begin_date', 'installation'),
        ('request.reqtask', 'target_end_date', 'installation'),
        ('request.approval', 'date_opened', 'database'),
        ('request.approval', 'approval_date', 'installation'),
        ('request.approval', 'approval_deadline', 'date'),
        ('request.ticket', 'date_created', 'database'),
        ('request.ticket', 'date_completed', 'installation'),
        ('request.ticket', 'ticket_deadline', 'date'),
        ('request.comment', 'creation_date', 'installation'),
        ('request.impltask', 'start', 'installation'),
        ('request.impltask', 'stop', 'installation'),
        ('request.impltask', 'target_begin_date', 'installation'),
        ('request.impltask', 'target_end_date', 'installation')
    ) AS mapping(target, col, source)
    JOIN pg_attribute ON attrelid = to_regclass(mapping.target) AND attname = mapping.col
    WHERE atttypid = 'timestamp'::regtype AND NOT attisdropped;
    IF NOT EXISTS (SELECT FROM fwo_time_columns) THEN
        DROP TABLE fwo_time_columns;
        RETURN;
    END IF;

    -- Capture the installed FWO view definitions, indexes, owners and grants in dependency order.
    -- No CASCADE: unrelated customer objects must survive, or the transaction must roll back.
    CREATE TEMP TABLE fwo_time_views ON COMMIT DROP AS
    SELECT seq, c.oid::regclass::text AS target, pg_get_viewdef(c.oid) AS definition,
        CASE relkind WHEN 'm' THEN 'MATERIALIZED VIEW' ELSE 'VIEW' END AS kind,
        pg_get_userbyid(relowner) AS owner_name,
        ARRAY(SELECT pg_get_indexdef(indexrelid) FROM pg_index WHERE indrelid = c.oid) AS indexes,
        ARRAY(SELECT format('GRANT %s ON %s TO %s%s', privilege_type, c.oid::regclass,
                   CASE WHEN grantee = 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(grantee)) END,
                   CASE WHEN is_grantable THEN ' WITH GRANT OPTION' ELSE '' END)
              FROM aclexplode(relacl) WHERE grantee <> relowner) AS grants
    FROM unnest(ARRAY['view_obj_changes','view_rule_changes','view_svc_changes','view_user_changes',
         'view_changes','view_reportable_changes','v_rule_with_rule_owner','v_excluded_src_ips',
         'v_excluded_dst_ips','v_rule_with_src_owner','v_rule_with_dst_owner','v_rule_with_ip_owner',
         'view_rule_with_owner']) WITH ORDINALITY AS names(name, seq)
    JOIN pg_class c ON c.oid = to_regclass('public.' || names.name) AND relkind IN ('v','m');
    -- The upgrade runs while the old API, middleware and UI still read these relations. A reader holding one of them
    -- while it waits for one the rewrite already holds deadlocks with it. So drop the views and lock all tables first,
    -- all or nothing, before the first rewrite, and try again after a pause while they stay in use.
    LOOP
        BEGIN
            PERFORM set_config('lock_timeout', k_lock_timeout, true);
            FOR obj IN SELECT * FROM fwo_time_views ORDER BY seq DESC LOOP
                EXECUTE format('DROP %s %s', obj.kind, obj.target);
            END LOOP;
            EXECUTE (SELECT format('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE',
                                   string_agg(DISTINCT target::text, ', ' ORDER BY target::text))
                     FROM fwo_time_columns);
            EXIT;
        EXCEPTION WHEN lock_not_available OR deadlock_detected THEN
            lock_attempt := lock_attempt + 1;
            IF lock_attempt >= k_max_lock_attempts THEN
                -- Rollback has released this attempt's locks. Sessions that waited for the migration
                -- may already have acquired locks of their own.
                SELECT string_agg(DISTINCT format('pid %s (%s, user %s, application %s, client %s, %s)',
                           activity.pid, activity.backend_type, COALESCE(activity.usename, '-'),
                           COALESCE(NULLIF(activity.application_name, ''), '-'),
                           COALESCE(host(activity.client_addr), 'local'), COALESCE(activity.state, '-')), '; ')
                INTO lock_holders
                FROM pg_locks held
                JOIN pg_stat_activity activity ON activity.pid = held.pid
                WHERE held.granted AND held.pid <> pg_backend_pid()
                  AND held.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                  AND held.relation IN (SELECT target::oid FROM fwo_time_columns
                                        UNION SELECT target::regclass::oid FROM fwo_time_views);
                RAISE EXCEPTION 'The tables of the time zone migration stay in use, % attempts to lock them failed',
                    lock_attempt
                    USING DETAIL = COALESCE('Sessions holding locks after the last attempt (may include sessions '
                                            'that waited for the migration): ' || lock_holders,
                                            'No sessions holding locks were found after the last attempt.'),
                          HINT = 'Retry the upgrade. If contention persists, identify the blocking transactions '
                                 'before pausing any clients.';
            END IF;
            PERFORM pg_sleep(k_lock_retry_pause);
        END;
    END LOOP;
    PERFORM set_config('lock_timeout', previous_lock_timeout, true);

    FOR obj IN
        SELECT target, string_agg(
            CASE source
            WHEN 'date' THEN format('ALTER COLUMN %I TYPE date USING %I::date', col, col)
            WHEN 'mixed' THEN format(
                'ALTER COLUMN %I TYPE timestamptz USING %I AT TIME ZONE (CASE
                    WHEN import_type_id IN (2,3,4) THEN ''UTC''
                    WHEN import_type_id IN (1,5) THEN %L ELSE %L END)', col, col, importer_zone, installation_zone)
            ELSE format('ALTER COLUMN %I TYPE timestamptz USING %I AT TIME ZONE %L', col, col,
                CASE source WHEN 'UTC' THEN 'UTC' WHEN 'database' THEN database_zone
                     WHEN 'importer' THEN importer_zone ELSE installation_zone END)
            END, ', ' ORDER BY col) AS changes
        FROM fwo_time_columns GROUP BY target ORDER BY target
    LOOP
        EXECUTE format('ALTER TABLE %s %s', obj.target, obj.changes);
    END LOOP;

    FOR obj IN SELECT * FROM fwo_time_views ORDER BY seq LOOP
        EXECUTE format('CREATE %s %s AS %s', obj.kind, obj.target, obj.definition);
        FOREACH statement IN ARRAY obj.indexes LOOP EXECUTE statement; END LOOP;
        EXECUTE format('ALTER %s %s OWNER TO %I', obj.kind, obj.target, obj.owner_name);
        FOREACH statement IN ARRAY obj.grants LOOP EXECUTE statement; END LOOP;
    END LOOP;
    DROP TABLE fwo_time_views, fwo_time_columns;
END;
$migration$;

-- External MCP servers for the AI chat (FWO.Data.Ai.ExternalMcpServerSettings). A new table only, so CREATE TABLE IF
-- NOT EXISTS makes this re-runnable; it matches the fresh install (fworch-create-tables-base.sql). The harness reads
-- the enabled servers through the view v_ai_external_mcp_server (fworch-ai.sql).
CREATE TABLE IF NOT EXISTS ai_external_mcp_server
(
    id UUID PRIMARY KEY,
    revision UUID NOT NULL,
    name VARCHAR(100) NOT NULL,
    endpoint VARCHAR(2048) NOT NULL,
    enabled BOOLEAN NOT NULL DEFAULT FALSE,
    auth_mode VARCHAR(20) NOT NULL DEFAULT 'none' CHECK (auth_mode IN ('none', 'oauth_discovery', 'oauth_manual')),
    credential_id INTEGER REFERENCES credential (id) ON DELETE SET NULL,
    oauth_issuer VARCHAR(2048),
    token_endpoint VARCHAR(2048),
    oauth_scope VARCHAR(512),
    oauth_resource VARCHAR(2048),
    oauth_use_basic BOOLEAN NOT NULL DEFAULT FALSE
);
