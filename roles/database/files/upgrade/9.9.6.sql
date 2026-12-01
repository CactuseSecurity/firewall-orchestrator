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

-- interval in minutes in which the middleware performs the state actions with event "While set"
INSERT INTO config (config_key, config_value, config_user) VALUES ('whileSetActionSleepTime', '10', 0) ON CONFLICT DO NOTHING;

-- issue #5493: move time_object to the firewall schema, following the tables moved in 9.2.1.
--
-- ALTER TABLE ... SET SCHEMA moves indexes, constraints and the owned sequence along with the table.
-- The table keeps its name, so the generated names stay identical to those of a fresh install, and the
-- foreign keys of firewall.rule_time, request.reqelement and request.implelement stay valid because
-- PostgreSQL tracks them by OID. Guarded so the upgrade can be re-run safely.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_tables WHERE schemaname = 'public' AND tablename = 'time_object') THEN
        ALTER TABLE public.time_object SET SCHEMA firewall;
    END IF;
END $$;
