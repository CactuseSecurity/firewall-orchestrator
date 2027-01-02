-- icon of a workflow state: 'Automatic' derives it from the external states and the state matrix; any other
-- value is the icon chosen in the state definitions
ALTER TABLE request.state ADD COLUMN IF NOT EXISTS icon_type VARCHAR NOT NULL DEFAULT 'Automatic';

-- the routing based path analysis analyzes at most this many pairs of a source and a destination address per request task
INSERT INTO config (config_key, config_value, config_user) VALUES ('reqPathAnalysisMaxPaths', '1000', 0) ON CONFLICT DO NOTHING;
