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
