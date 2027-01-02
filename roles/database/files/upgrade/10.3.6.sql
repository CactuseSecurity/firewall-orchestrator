-- the routing based path analysis analyzes at most this many pairs of a source and a destination address per request task
INSERT INTO config (config_key, config_value, config_user) VALUES ('reqPathAnalysisMaxPaths', '1000', 0) ON CONFLICT DO NOTHING;
