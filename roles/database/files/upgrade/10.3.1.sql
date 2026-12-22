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

-- ticket prefix shown before the ticket ids, display only (#5884)
INSERT INTO config (config_key, config_value, config_user) VALUES ('reqTicketPrefix', 'FWOT', 0) ON CONFLICT DO NOTHING;

-- indices for looking up the objects mapped to a flow object (flow naming, flow catalogs, #5902)
CREATE INDEX IF NOT EXISTS idx_object_flow_nwobj_id ON firewall.nw_object (flow_nwobj_id);
CREATE INDEX IF NOT EXISTS idx_object_flow_nwgrp_id ON firewall.nw_object (flow_nwgrp_id);
CREATE INDEX IF NOT EXISTS idx_service_flow_svcobj_id ON firewall.nw_service (flow_svcobj_id);
CREATE INDEX IF NOT EXISTS idx_service_flow_svcgrp_id ON firewall.nw_service (flow_svcgrp_id);
CREATE INDEX IF NOT EXISTS idx_time_object_flow_timeobj_id ON firewall.time_object (flow_timeobj_id);

-- #5744: time objects of modelling connections, firewall names (id strings) of service groups
-- and the switches for separate service requests and time objects in the network modelling

-- validity of connections, as calendar dates: valid from the start of start_date (or at once) to the end of end_date
CREATE TABLE IF NOT EXISTS modelling.time_object
(
	id SERIAL PRIMARY KEY,
	name Varchar NOT NULL,
	start_date Date,
	end_date Date NOT NULL,
	app_id int,
	creator Varchar,
	creation_date timestamptz default now(),
	removed boolean NOT NULL default false,
	removal_date timestamptz,
	CONSTRAINT modelling_time_object_name_unique UNIQUE (name),
	CONSTRAINT modelling_time_object_period CHECK (start_date IS NULL OR start_date <= end_date)
);
-- deleting a time object only marks it removed: removed connections keep referring to it, and its name stays taken;
-- added separately for databases that got the table before these columns
ALTER TABLE modelling.time_object ADD COLUMN IF NOT EXISTS removed boolean NOT NULL default false;
ALTER TABLE modelling.time_object ADD COLUMN IF NOT EXISTS removal_date timestamptz;

ALTER TABLE modelling.connection ADD COLUMN IF NOT EXISTS time_object_id int;
ALTER TABLE modelling.service_group ADD COLUMN IF NOT EXISTS id_string Varchar;

ALTER TABLE modelling.connection DROP CONSTRAINT IF EXISTS modelling_connection_time_object_foreign_key;
ALTER TABLE modelling.connection ADD CONSTRAINT modelling_connection_time_object_foreign_key
	FOREIGN KEY (time_object_id) REFERENCES modelling.time_object(id) ON UPDATE RESTRICT ON DELETE RESTRICT;
ALTER TABLE modelling.time_object DROP CONSTRAINT IF EXISTS modelling_time_object_owner_foreign_key;
ALTER TABLE modelling.time_object ADD CONSTRAINT modelling_time_object_owner_foreign_key
	FOREIGN KEY (app_id) REFERENCES owner(id) ON UPDATE RESTRICT ON DELETE SET NULL;

-- the library of an app: the time objects it created or took over, also while none of its connections uses them
CREATE TABLE IF NOT EXISTS modelling.selected_time_objects
(
	app_id int,
	time_object_id int,
	primary key (app_id, time_object_id)
);
ALTER TABLE modelling.selected_time_objects DROP CONSTRAINT IF EXISTS modelling_selected_time_objects_owner_foreign_key;
ALTER TABLE modelling.selected_time_objects ADD CONSTRAINT modelling_selected_time_objects_owner_foreign_key
	FOREIGN KEY (app_id) REFERENCES owner(id) ON UPDATE RESTRICT ON DELETE CASCADE;
ALTER TABLE modelling.selected_time_objects DROP CONSTRAINT IF EXISTS modelling_selected_time_objects_time_object_foreign_key;
ALTER TABLE modelling.selected_time_objects ADD CONSTRAINT modelling_selected_time_objects_time_object_foreign_key
	FOREIGN KEY (time_object_id) REFERENCES modelling.time_object(id) ON UPDATE RESTRICT ON DELETE CASCADE;
-- the library of an app holds the time objects it created, so time objects of a development state of this version are
-- put into the list of the app that created them
INSERT INTO modelling.selected_time_objects (app_id, time_object_id)
	SELECT app_id, id FROM modelling.time_object WHERE app_id IS NOT NULL
	ON CONFLICT DO NOTHING;

CREATE INDEX IF NOT EXISTS idx_modelling_connection_time_object_id ON modelling.connection (time_object_id) WHERE time_object_id IS NOT NULL;

-- Existing service groups get an id string of the default pattern "SG" and their id as free part, padded to the free
-- part length of the naming convention; the id keeps them unique. Modellers can change it in the service group dialog.
-- Service groups were never written to firewalls automatically before; groups implemented by hand under their modelled
-- name have to be renamed on the firewall to their id string (see revision history).
UPDATE modelling.service_group
SET id_string = 'SG' || CASE
		WHEN length(id::text) >= naming.free_part_length THEN id::text
		ELSE lpad(id::text, naming.free_part_length, '0')
	END
FROM (
	SELECT GREATEST(COALESCE((
		SELECT NULLIF(config_value::json->>'freePartLength', '')::int
		FROM config
		WHERE config_key = 'modNamingConvention' AND config_user = 0 AND config_value LIKE '{%'
	), 0), 1) AS free_part_length
) AS naming
WHERE id_string IS NULL OR id_string = '';

-- off after an upgrade, so that existing installations keep requesting services by their modelled names until they
-- switch it on; new installations get it switched on (fworch-fill-config.sql)
INSERT INTO config (config_key, config_value, config_user) VALUES ('modRequestServicesAsObjects', 'false', 0) ON CONFLICT DO NOTHING;
INSERT INTO config (config_key, config_value, config_user) VALUES ('modTimeObjects', 'false', 0) ON CONFLICT DO NOTHING;

-- Report templates and archived reports keep JSON copies of owners and recertifications. 10.3.0 made
-- next_recert_date and decomm_date calendar dates, but the copies still hold date-time readings, which
-- the readers refuse (#6098). Keep the calendar day of the reading, as 10.3.0 did for the columns.
-- report_json holds the export as a JSON string; a JSON value in its place is rewritten as well.
-- The time part only takes the characters of a date-time reading: owner copies also hold additional_info,
-- whose keys and values are free text. Free text there under one of these keys stays as it is; only a value
-- that is a date-time reading itself is cut to its day as well. An escaped quote in such free text would
-- otherwise end the match inside the string and break the JSON.
-- An archived export can hold more than 256 M characters. A regular expression needs four bytes per
-- character and fails on such a text (invalid memory alloc request size). So each text is split at the
-- two keys without a regular expression, and the expression only sees the start of each part, where the
-- reading follows its key. A text without the keys is only searched, and a row is only written if one of
-- its readings was rewritten.
DO $$
DECLARE
    owner_date_keys CONSTANT text[] := ARRAY['"next_recert_date"', '"decomm_date"'];
    legacy_reading CONSTANT text := '^(\s*):(\s*)"(\d{4}-\d{2}-\d{2})T[0-9:.+Z-]*"';
    calendar_day CONSTANT text := '\1:\2"\3"';
    -- characters after a key that the reading must end in; a reading with its blanks is far shorter
    reading_window CONSTANT integer := 100;
    stored record;
    archived json;
    content text;
    wrapped boolean;
    owner_date_key text;
    parts text[];
    part_head text;
    key_rewritten boolean;
    row_rewritten boolean;
BEGIN
    -- only the ids are fetched in advance, every text is read and released one at a time
    FOR stored IN
        SELECT 'template' AS source, report_template_id::bigint AS id FROM report_template
        UNION ALL
        SELECT 'report', report_id FROM report
    LOOP
        IF stored.source = 'template' THEN
            SELECT report_parameters::text, false INTO content, wrapped
            FROM report_template WHERE report_template_id = stored.id;
        ELSE
            -- one statement per step, so that a large archive is not held several times at once
            SELECT report_json INTO archived FROM report WHERE report_id = stored.id;
            wrapped := json_typeof(archived) = 'string';
            content := CASE WHEN wrapped THEN archived #>> '{}' ELSE archived::text END;
            archived := NULL;
        END IF;
        CONTINUE WHEN content IS NULL;

        row_rewritten := false;
        FOREACH owner_date_key IN ARRAY owner_date_keys LOOP
            CONTINUE WHEN strpos(content, owner_date_key) = 0;
            -- the first part is the text before the first key, every further part starts right after a key
            parts := string_to_array(content, owner_date_key);
            key_rewritten := false;
            FOR part_number IN 2 .. cardinality(parts) LOOP
                part_head := left(parts[part_number], reading_window);
                CONTINUE WHEN part_head !~ legacy_reading;
                parts[part_number] := regexp_replace(part_head, legacy_reading, calendar_day)
                    || substr(parts[part_number], reading_window + 1);
                key_rewritten := true;
            END LOOP;
            IF key_rewritten THEN
                content := array_to_string(parts, owner_date_key);
                row_rewritten := true;
            END IF;
            parts := NULL;
        END LOOP;
        CONTINUE WHEN NOT row_rewritten;

        IF stored.source = 'template' THEN
            UPDATE report_template SET report_parameters = content::json WHERE report_template_id = stored.id;
        ELSIF wrapped THEN
            UPDATE report SET report_json = to_json(content) WHERE report_id = stored.id;
        ELSE
            UPDATE report SET report_json = content::json WHERE report_id = stored.id;
        END IF;
    END LOOP;
END $$;

-- gateway clusters (#5884): a gateway may be a member of a cluster, which is then the target offered in workflows
ALTER TABLE device ADD COLUMN IF NOT EXISTS cluster_dev_id Integer;
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'public.device'::regclass AND conname = 'device_cluster_dev_id_device_dev_id_fkey'
    ) THEN
        ALTER TABLE device ADD CONSTRAINT device_cluster_dev_id_device_dev_id_fkey
            FOREIGN KEY (cluster_dev_id) REFERENCES device (dev_id) ON UPDATE RESTRICT ON DELETE SET NULL;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'public.device'::regclass AND conname = 'device_cluster_not_self'
    ) THEN
        ALTER TABLE device ADD CONSTRAINT device_cluster_not_self CHECK (cluster_dev_id IS NULL OR cluster_dev_id <> dev_id);
    END IF;
END $$;
CREATE INDEX IF NOT EXISTS idx_device_cluster_dev_id ON device (cluster_dev_id);
