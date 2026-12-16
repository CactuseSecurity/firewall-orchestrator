-- absolute session lifetime: a refresh token carries the login time of its session, which every rotation keeps, so
-- that refreshing cannot extend a session beyond sessionMaxLifetime (NULL for tokens issued before: their own creation
-- time is taken instead)
ALTER TABLE refresh_token ADD COLUMN IF NOT EXISTS session_started_at TIMESTAMP WITH TIME ZONE NULL;
INSERT INTO config (config_key, config_value, config_user) VALUES ('sessionMaxLifetime', '1', 0) ON CONFLICT DO NOTHING;
INSERT INTO config (config_key, config_value, config_user) VALUES ('sessionMaxLifetimeUnit', 'Days', 0) ON CONFLICT DO NOTHING;
