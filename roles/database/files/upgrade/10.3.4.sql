-- issue #4447: indices for the foreign keys to import_control that had none. Deleting an import record checks
-- every referencing table for each deleted record; without an index each check scans the whole table, which made
-- the rollback of an import and above all the full rollback of a management slow (about 60 ms per record).
-- Columns that hold the creating import get a full index; removed columns and the nullable import_id of
-- log_data_issue are mostly empty and get a partial index, which the foreign key checks use as well.
CREATE INDEX IF NOT EXISTS idx_rule_nw_object_resolved_created ON firewall.rule_nw_object_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_object_resolved_removed ON firewall.rule_nw_object_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_nw_service_resolved_created ON firewall.rule_nw_service_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_service_resolved_removed ON firewall.rule_nw_service_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_nw_user_resolved_created ON firewall.rule_nw_user_resolved (created);
CREATE INDEX IF NOT EXISTS idx_rule_nw_user_resolved_removed ON firewall.rule_nw_user_resolved (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_owner_created ON rule_owner (created);
CREATE INDEX IF NOT EXISTS idx_rule_owner_removed ON rule_owner (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_enforced_on_gateway_created ON firewall.rule_enforced_on_gateway (created);
CREATE INDEX IF NOT EXISTS idx_rule_enforced_on_gateway_removed ON firewall.rule_enforced_on_gateway (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_metadata_rule_created ON firewall.rule_metadata (rule_created);
CREATE INDEX IF NOT EXISTS idx_rule_metadata_removed ON firewall.rule_metadata (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rulebase_link_created ON firewall.rulebase_link (created);
CREATE INDEX IF NOT EXISTS idx_rulebase_link_removed ON firewall.rulebase_link (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_rule_time_created ON firewall.rule_time (created);
CREATE INDEX IF NOT EXISTS idx_rule_time_removed ON firewall.rule_time (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_time_object_created ON firewall.time_object (created);
CREATE INDEX IF NOT EXISTS idx_time_object_removed ON firewall.time_object (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_nw_user_user_create ON firewall.nw_user (user_create);
CREATE INDEX IF NOT EXISTS idx_changelog_owner_control_id ON changelog_owner (control_id);
CREATE INDEX IF NOT EXISTS idx_import_changelog_control_id ON import_changelog (control_id);
CREATE INDEX IF NOT EXISTS idx_import_config_import_id ON import_config (import_id);
CREATE INDEX IF NOT EXISTS idx_log_data_issue_import_id ON log_data_issue (import_id) WHERE import_id IS NOT NULL;
