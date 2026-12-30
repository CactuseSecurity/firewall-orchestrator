-- generic (non-firewall) config items and their recertification (#5786)
-- keep in sync with roles/database/files/sql/creation/fworch-create-tables-generic.sql
-- and the generic parts of fworch-create-constraints.sql, fworch-create-foreign-keys.sql,
-- fworch-create-indices.sql and fworch-fill-stm.sql

CREATE SCHEMA IF NOT EXISTS generic;

CREATE TABLE IF NOT EXISTS generic.device_type_key_config
(
	id SERIAL PRIMARY KEY,
	dev_typ_id INTEGER NOT NULL,
	owner_match VARCHAR NOT NULL DEFAULT 'name',
	has_last_used BOOLEAN NOT NULL DEFAULT false,
	reportable_fields VARCHAR[] NOT NULL DEFAULT '{}'
);

CREATE TABLE IF NOT EXISTS generic.config_item
(
	id BIGSERIAL PRIMARY KEY,
	mgm_id INTEGER NOT NULL,
	item_uid VARCHAR NOT NULL,
	item_name VARCHAR,
	item_order INTEGER,
	config_line JSONB NOT NULL,
	owner_id INTEGER,
	last_used TIMESTAMP WITH TIME ZONE,
	first_seen TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
	created BIGINT NOT NULL,
	removed BIGINT,
	owner_by_default BOOLEAN NOT NULL DEFAULT false
);

-- systems that installed the development version 10.5.0 of the generic tables do not have this column yet
ALTER TABLE generic.config_item ADD COLUMN IF NOT EXISTS owner_by_default BOOLEAN NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS generic.recertification
(
	id BIGSERIAL PRIMARY KEY,
	config_item_id BIGINT NOT NULL,
	owner_id INTEGER,
	user_dn VARCHAR NOT NULL,
	recertified BOOLEAN NOT NULL DEFAULT false,
	recert_date TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
	comment VARCHAR,
	owner_recert_id BIGINT
);

CREATE TABLE IF NOT EXISTS generic.owner_recertification
(
	id BIGSERIAL PRIMARY KEY,
	owner_id INTEGER NOT NULL,
	user_dn VARCHAR NOT NULL,
	recertified BOOLEAN NOT NULL DEFAULT false,
	recert_date TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT now(),
	comment VARCHAR,
	report_id BIGINT
);

-- generic device types whose items users of an owner responsible type may recertify
-- a responsible type without rows may not recertify any generic items
CREATE TABLE IF NOT EXISTS generic.responsible_type_dev_type
(
	owner_responsible_type_id INTEGER NOT NULL,
	dev_typ_id INTEGER NOT NULL,
	PRIMARY KEY (owner_responsible_type_id, dev_typ_id)
);

-- constraints and foreign keys, each guarded so the script can run repeatedly
DO $$
DECLARE
	constraintDef RECORD;
BEGIN
	FOR constraintDef IN
		SELECT * FROM (VALUES
			('generic.device_type_key_config'::regclass, 'generic_device_type_key_config_dev_typ_id_unique',
				'ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_dev_typ_id_unique UNIQUE (dev_typ_id)'),
			('generic.device_type_key_config'::regclass, 'generic_device_type_key_config_owner_match_check',
				'ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_owner_match_check CHECK ( owner_match IN (''name'', ''ext_id'') )'),
			('generic.device_type_key_config'::regclass, 'generic_device_type_key_config_dev_typ_id_range_check',
				'ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_dev_typ_id_range_check CHECK ( dev_typ_id > 1000 )'),
			('generic.responsible_type_dev_type'::regclass, 'generic_responsible_type_dev_type_dev_typ_id_range_check',
				'ALTER TABLE generic.responsible_type_dev_type ADD CONSTRAINT generic_responsible_type_dev_type_dev_typ_id_range_check CHECK ( dev_typ_id > 1000 )'),
			('generic.device_type_key_config'::regclass, 'generic_device_type_key_config_stm_dev_typ_foreign_key',
				'ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_stm_dev_typ_foreign_key FOREIGN KEY (dev_typ_id) REFERENCES stm_dev_typ(dev_typ_id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.config_item'::regclass, 'generic_config_item_management_foreign_key',
				'ALTER TABLE generic.config_item ADD CONSTRAINT generic_config_item_management_foreign_key FOREIGN KEY (mgm_id) REFERENCES management(mgm_id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.config_item'::regclass, 'generic_config_item_owner_foreign_key',
				'ALTER TABLE generic.config_item ADD CONSTRAINT generic_config_item_owner_foreign_key FOREIGN KEY (owner_id) REFERENCES owner(id) ON UPDATE RESTRICT ON DELETE SET NULL'),
			('generic.config_item'::regclass, 'generic_config_item_created_import_control_foreign_key',
				'ALTER TABLE generic.config_item ADD CONSTRAINT generic_config_item_created_import_control_foreign_key FOREIGN KEY (created) REFERENCES import_control(control_id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.config_item'::regclass, 'generic_config_item_removed_import_control_foreign_key',
				'ALTER TABLE generic.config_item ADD CONSTRAINT generic_config_item_removed_import_control_foreign_key FOREIGN KEY (removed) REFERENCES import_control(control_id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.recertification'::regclass, 'generic_recertification_config_item_foreign_key',
				'ALTER TABLE generic.recertification ADD CONSTRAINT generic_recertification_config_item_foreign_key FOREIGN KEY (config_item_id) REFERENCES generic.config_item(id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.recertification'::regclass, 'generic_recertification_owner_foreign_key',
				'ALTER TABLE generic.recertification ADD CONSTRAINT generic_recertification_owner_foreign_key FOREIGN KEY (owner_id) REFERENCES owner(id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.recertification'::regclass, 'generic_recertification_owner_recertification_foreign_key',
				'ALTER TABLE generic.recertification ADD CONSTRAINT generic_recertification_owner_recertification_foreign_key FOREIGN KEY (owner_recert_id) REFERENCES generic.owner_recertification(id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.owner_recertification'::regclass, 'generic_owner_recertification_owner_foreign_key',
				'ALTER TABLE generic.owner_recertification ADD CONSTRAINT generic_owner_recertification_owner_foreign_key FOREIGN KEY (owner_id) REFERENCES owner(id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.responsible_type_dev_type'::regclass, 'generic_responsible_type_dev_type_responsible_type_foreign_key',
				'ALTER TABLE generic.responsible_type_dev_type ADD CONSTRAINT generic_responsible_type_dev_type_responsible_type_foreign_key FOREIGN KEY (owner_responsible_type_id) REFERENCES owner_responsible_type(id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.responsible_type_dev_type'::regclass, 'generic_responsible_type_dev_type_stm_dev_typ_foreign_key',
				'ALTER TABLE generic.responsible_type_dev_type ADD CONSTRAINT generic_responsible_type_dev_type_stm_dev_typ_foreign_key FOREIGN KEY (dev_typ_id) REFERENCES stm_dev_typ(dev_typ_id) ON UPDATE RESTRICT ON DELETE CASCADE'),
			('generic.owner_recertification'::regclass, 'generic_owner_recertification_report_foreign_key',
				'ALTER TABLE generic.owner_recertification ADD CONSTRAINT generic_owner_recertification_report_foreign_key FOREIGN KEY (report_id) REFERENCES report(report_id) ON UPDATE RESTRICT ON DELETE CASCADE')
		) AS c(tableId, constraintName, ddl)
	LOOP
		IF NOT EXISTS (
			SELECT 1 FROM pg_constraint
			WHERE conrelid = constraintDef.tableId AND conname = constraintDef.constraintName
		) THEN
			EXECUTE constraintDef.ddl;
		END IF;
	END LOOP;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS uidx_generic_config_item_active_uid ON generic.config_item (mgm_id, item_uid) WHERE removed IS NULL;
CREATE INDEX IF NOT EXISTS idx_generic_config_item_mgm_id_removed ON generic.config_item (mgm_id, removed);
CREATE INDEX IF NOT EXISTS idx_generic_config_item_owner_id ON generic.config_item (owner_id);
CREATE INDEX IF NOT EXISTS idx_generic_config_item_created ON generic.config_item (created);
CREATE INDEX IF NOT EXISTS idx_generic_config_item_removed ON generic.config_item (removed) WHERE removed IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_generic_recertification_owner_id ON generic.recertification (owner_id);
CREATE INDEX IF NOT EXISTS idx_generic_recertification_config_item_id ON generic.recertification (config_item_id);
CREATE INDEX IF NOT EXISTS idx_generic_owner_recertification_owner_id ON generic.owner_recertification (owner_id);
CREATE INDEX IF NOT EXISTS idx_generic_responsible_type_dev_type_dev_typ_id ON generic.responsible_type_dev_type (dev_typ_id);

-- Skyhigh Web Gateway and F5 BIG-IP as first generic device types; generic (non-firewall) device types use ids above 1000,
-- firewall device types stay below 1000
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (1001,'Skyhigh Web Gateway','12ff','Skyhigh Security','',false,true,false) ON CONFLICT DO NOTHING;
insert into stm_dev_typ (dev_typ_id,dev_typ_name,dev_typ_version,dev_typ_manufacturer,dev_typ_predef_svc,dev_typ_is_multi_mgmt,dev_typ_is_mgmt,is_pure_routing_device)
    VALUES (1002,'F5 BIG-IP','15ff','F5','',false,true,false) ON CONFLICT DO NOTHING;

insert into generic.device_type_key_config (dev_typ_id, owner_match, has_last_used, reportable_fields)
    VALUES
        (1001, 'ext_id', false, '{}'),
        (1002, 'ext_id', false, '{kind,protocol,pool,members,irules,policies,snat}')
    ON CONFLICT (dev_typ_id) DO NOTHING;

-- make the generic report types (61 items, 62 recertification, 63 unused items) available
-- without touching any other customized entry of the list
UPDATE config
SET config_value = (
	SELECT jsonb_agg(reportType ORDER BY reportType)::text
	FROM (
		SELECT DISTINCT value::int AS reportType
		FROM jsonb_array_elements_text(config_value::jsonb)
		UNION
		SELECT unnest(ARRAY[61, 62, 63])
	) AS reportTypes
)
WHERE config_key = 'availableReportTypes' AND config_user = 0
	AND config_value IS NOT NULL AND config_value <> ''
	AND jsonb_typeof(config_value::jsonb) = 'array'
	AND NOT (config_value::jsonb @> '[61, 62, 63]'::jsonb);

-- the generic recertification module (7) stays off on existing installations until an admin enables it:
-- a missing or empty module list means "all modules", so it is pinned to the modules existing before
INSERT INTO config (config_key, config_value, config_user) VALUES ('availableModules', '[1,2,3,4,5,6]', 0)
ON CONFLICT (config_key, config_user) DO NOTHING;
UPDATE config SET config_value = '[1,2,3,4,5,6]'
WHERE config_key = 'availableModules' AND config_user = 0 AND coalesce(length(trim(config_value)), 0) = 0;

-- read-only user (fresh installs get these grants through db_schemata)
GRANT USAGE ON SCHEMA generic TO fwo_ro;
GRANT SELECT ON ALL TABLES IN SCHEMA generic TO fwo_ro;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA generic TO fwo_ro;
ALTER DEFAULT PRIVILEGES IN SCHEMA generic GRANT SELECT ON TABLES TO fwo_ro;
ALTER DEFAULT PRIVILEGES IN SCHEMA generic GRANT USAGE, SELECT ON SEQUENCES TO fwo_ro;
