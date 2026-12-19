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
DO $$
DECLARE
    legacy_reading CONSTANT text := '"(next_recert_date|decomm_date)"(\s*):(\s*)"(\d{4}-\d{2}-\d{2})T[0-9:.+Z-]*"';
    calendar_day CONSTANT text := '"\1"\2:\3"\4"';
BEGIN
    UPDATE report_template
    SET report_parameters = regexp_replace(report_parameters::text, legacy_reading, calendar_day, 'g')::json
    WHERE report_parameters::text ~ legacy_reading;

    UPDATE report
    SET report_json = CASE json_typeof(report_json)
            WHEN 'string' THEN to_json(regexp_replace(report_json #>> '{}', legacy_reading, calendar_day, 'g'))
            ELSE regexp_replace(report_json::text, legacy_reading, calendar_day, 'g')::json
        END
    WHERE (report_json #>> '{}') ~ legacy_reading;
END $$;
