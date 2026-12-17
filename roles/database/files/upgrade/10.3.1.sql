-- absolute session lifetime: a refresh token carries the login time of its session, which every rotation keeps, so
-- that refreshing cannot extend a session beyond sessionMaxLifetime (NULL for tokens issued before: their own creation
-- time is taken instead)
ALTER TABLE refresh_token ADD COLUMN IF NOT EXISTS session_started_at TIMESTAMP WITH TIME ZONE NULL;
INSERT INTO config (config_key, config_value, config_user) VALUES ('sessionMaxLifetime', '1', 0) ON CONFLICT DO NOTHING;
INSERT INTO config (config_key, config_value, config_user) VALUES ('sessionMaxLifetimeUnit', 'Days', 0) ON CONFLICT DO NOTHING;
-- rule positioning status of implementation tasks, so timed out calculations can be retried (#6057)
ALTER TABLE request.impltask ADD COLUMN IF NOT EXISTS rule_positioning_status varchar;
ALTER TABLE request.impltask ADD COLUMN IF NOT EXISTS rule_positioning_failure varchar;
ALTER TABLE request.impltask ADD COLUMN IF NOT EXISTS rule_positioning_attempts int NOT NULL DEFAULT 0;
ALTER TABLE request.impltask ADD COLUMN IF NOT EXISTS rule_positioning_time timestamptz;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conrelid = 'request.impltask'::regclass
            AND conname = 'request_impltask_rule_positioning_status_valid'
    ) THEN
        ALTER TABLE request.impltask
            ADD CONSTRAINT request_impltask_rule_positioning_status_valid
            CHECK (rule_positioning_status IS NULL OR rule_positioning_status IN ('pending', 'stored', 'failed', 'timed_out'));
    END IF;
END $$;

-- rule positioning reads all rules of a rulebase in their order, not only the access rules
CREATE INDEX IF NOT EXISTS idx_rule_rulebase_order ON rule (rulebase_id, rule_num_numeric, rule_id);

INSERT INTO config (config_key, config_value, config_user) VALUES ('rulePositioningTimeout', '60', 0) ON CONFLICT DO NOTHING;
