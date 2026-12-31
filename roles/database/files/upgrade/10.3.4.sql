-- forbidden service criteria: protocol names in port/protocol entries become protocol numbers (443/TCP -> 443/6, */GRE -> */47),
-- the form the criterion editor stores. Only entries the compliance check accepts are converted; invalid entries
-- (e.g. 22/SSH, 22/ICMP, 0/TCP) stay unchanged, so the check keeps reporting them as not assessable.
DO $$
DECLARE
    v_criterion RECORD;
    v_entry TEXT;
    v_entries TEXT[];
    v_separator INT;
    v_port_part TEXT;
    v_protocol_part TEXT;
    v_ports TEXT[];
    v_protocol_id INT;
    v_changed BOOLEAN;
BEGIN
    FOR v_criterion IN
        SELECT id, content FROM compliance.criterion
        WHERE criterion_type = 'ForbiddenService' AND removed IS NULL AND content LIKE '%/%'
    LOOP
        v_entries := ARRAY[]::TEXT[];
        v_changed := FALSE;
        FOREACH v_entry IN ARRAY string_to_array(v_criterion.content, ',')
        LOOP
            v_entry := btrim(v_entry);
            CONTINUE WHEN v_entry = '';
            v_separator := position('/' IN v_entry);
            v_protocol_id := NULL;
            IF v_separator > 1 THEN
                v_port_part := btrim(substr(v_entry, 1, v_separator - 1));
                v_protocol_part := btrim(substr(v_entry, v_separator + 1));
                v_ports := regexp_match(v_port_part, '^([0-9]{1,5})\s*(?:-\s*([0-9]{1,5}))?$');
                IF v_protocol_part <> '' AND v_protocol_part !~ '^[0-9]+$' AND (v_port_part = '*' OR v_ports IS NOT NULL) THEN
                    -- a name stands for a protocol only if exactly one protocol number from 0 to 255 carries it
                    SELECT min(ip_proto_id) INTO v_protocol_id
                    FROM stm_ip_proto
                    WHERE ip_proto_id BETWEEN 0 AND 255 AND lower(btrim(ip_proto_name)) = lower(v_protocol_part)
                    HAVING count(*) = 1;
                END IF;
                IF v_protocol_id IS NOT NULL AND v_port_part = '*' THEN
                    v_entry := '*/' || v_protocol_id;
                    v_changed := TRUE;
                ELSIF v_protocol_id IN (6, 17, 132)
                    AND v_ports[1]::INT BETWEEN 1 AND 65535
                    AND COALESCE(v_ports[2], v_ports[1])::INT BETWEEN v_ports[1]::INT AND 65535 THEN
                    -- only TCP, UDP and SCTP take a port; a port for any other protocol stays invalid
                    v_entry := v_ports[1]::INT || COALESCE('-' || v_ports[2]::INT, '') || '/' || v_protocol_id;
                    v_changed := TRUE;
                END IF;
            END IF;
            v_entries := array_append(v_entries, v_entry);
        END LOOP;
        IF v_changed THEN
            UPDATE compliance.criterion SET content = array_to_string(v_entries, ',') WHERE id = v_criterion.id;
        END IF;
    END LOOP;
END $$;

-- deleted criteria were left linked to their policies and still checked: links to removed criteria are removed as well
UPDATE compliance.policy_criterion pc
SET removed = c.removed
FROM compliance.criterion c
WHERE pc.criterion_id = c.id AND c.removed IS NOT NULL AND pc.removed IS NULL;

-- a criterion is linked to a policy at most once at a time: of several active links the oldest is kept
UPDATE compliance.policy_criterion pc
SET removed = now()
FROM (
    SELECT ctid AS link_row, row_number() OVER (PARTITION BY policy_id, criterion_id ORDER BY created) AS link_number
    FROM compliance.policy_criterion
    WHERE removed IS NULL
) links
WHERE pc.ctid = links.link_row AND links.link_number > 1;

CREATE UNIQUE INDEX IF NOT EXISTS uidx_policy_criterion_active ON compliance.policy_criterion (policy_id, criterion_id) WHERE removed IS NULL;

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
