-- ensure the firewall schema is resolvable for the unqualified references below, even on a
-- connection opened before the ALTER DATABASE ... SET search_path took effect (issue #4793).
SET search_path TO "$user", public, firewall;

CREATE OR REPLACE FUNCTION is_single_ip (ip CIDR)
	RETURNS BOOLEAN
	LANGUAGE 'plpgsql' IMMUTABLE COST 1
	AS
$BODY$
	BEGIN
		RETURN masklen(ip)=32 AND family(ip)=4 OR masklen(ip)=128 AND family(ip)=6;
	END;
$BODY$;

Alter Table "changelog_object" add Constraint "alt_key_changelog_object" UNIQUE ("abs_change_id");
Alter Table "changelog_rule" add Constraint "alt_key_changelog_rule" UNIQUE ("abs_change_id");
Alter Table "changelog_service" add Constraint "alt_key_changelog_service" UNIQUE ("abs_change_id");
Alter Table "changelog_user" add Constraint "alt_key_changelog_user" UNIQUE ("abs_change_id");
Alter Table "import_changelog" add Constraint "Alter_Key14" UNIQUE ("import_changelog_nr","control_id");
Alter Table "import_control" add Constraint "control_id_stop_time_unique" UNIQUE ("stop_time","control_id");
Alter Table firewall."nw_object" add Constraint "obj_altkey" UNIQUE ("mgm_id","zone_id","obj_uid","obj_create");
ALTER TABLE firewall.nw_object ADD CONSTRAINT object_obj_ip_is_host CHECK (is_single_ip(obj_ip));
ALTER TABLE firewall.nw_object ADD CONSTRAINT object_obj_ip_end_is_host CHECK (is_single_ip(obj_ip_end));
-- magic numbers here: 1 = host object, 3 = network object, 4 = range object
ALTER TABLE firewall."nw_object" ADD CONSTRAINT object_obj_ip_not_null CHECK (NOT (obj_ip IS NULL AND obj_typ_id IN (1, 3, 4)));
ALTER TABLE firewall."nw_object" ADD CONSTRAINT object_obj_ip_end_not_null CHECK (NOT (obj_ip_end IS NULL AND obj_typ_id IN (1, 3, 4)));
ALTER TABLE owner ADD CONSTRAINT owner_name_unique_in_tenant UNIQUE ("name","tenant_id");
ALTER TABLE owner_network ADD CONSTRAINT port_in_valid_range CHECK (port > 0 and port <= 65535);
ALTER TABLE device ADD CONSTRAINT device_cluster_not_self CHECK (cluster_dev_id IS NULL OR cluster_dev_id <> dev_id);
ALTER TABLE owner_network ADD CONSTRAINT owner_network_ip_is_host CHECK (is_single_ip(ip));
ALTER TABLE owner_network ADD CONSTRAINT owner_network_ip_end_is_host CHECK (is_single_ip(ip_end));
ALTER TABLE owner_network ADD CONSTRAINT owner_network_ip_unique UNIQUE (owner_id, ip, ip_end, import_source);
ALTER TABLE flow.nwobject ADD CONSTRAINT flow_nwobject_ip_start_is_host CHECK (is_single_ip(ip_start));
ALTER TABLE flow.nwobject ADD CONSTRAINT flow_nwobject_ip_end_is_host CHECK (is_single_ip(ip_end));
-- IPv4 addresses sort before IPv6 ones, so ip_start <= ip_end alone still admits a range which starts
-- in one address family and ends in the other
ALTER TABLE flow.nwobject ADD CONSTRAINT flow_nwobject_ip_same_family CHECK (family(ip_start) = family(ip_end));
ALTER TABLE request.reqelement ADD CONSTRAINT port_in_valid_range CHECK (port > 0 and port <= 65535);
ALTER TABLE request.implelement ADD CONSTRAINT port_in_valid_range CHECK (port > 0 and port <= 65535);
ALTER TABLE request.impltask ADD CONSTRAINT request_impltask_rule_position_object
    CHECK (rule_position IS NULL OR jsonb_typeof(rule_position) = 'object');
ALTER TABLE request.impltask ADD CONSTRAINT request_impltask_rule_positioning_status_valid
    CHECK (rule_positioning_status IS NULL OR rule_positioning_status IN ('pending', 'stored', 'failed', 'timed_out'));
-- Alter Table "rule" add Constraint "rule_altkey" UNIQUE ("dev_id","rule_uid","rule_create",xlate_rule);
Alter Table "rule" ADD Constraint "rule_unique_mgm_id_rule_uid_rule_create_xlate_rule" UNIQUE ("mgm_id", "rule_uid","rule_create","xlate_rule");
Alter table "rulebase" add CONSTRAINT rulebase_uid_mgm_id_removed_key UNIQUE ("mgm_id", "uid", "removed");
Alter table "rulebase_link" add CONSTRAINT unique_rulebase_link
	UNIQUE (
	"gw_id",
	"from_rulebase_id",
	"from_rule_id",
	"to_rulebase_id",
	"created"
	);
Alter Table firewall."nw_service" add Constraint "svc_altkey" UNIQUE ("mgm_id","svc_uid","svc_create");
Alter Table "stm_dev_typ" add Constraint "Alter_Key1" UNIQUE ("dev_typ_name","dev_typ_version");
Alter Table firewall."nw_user" add Constraint "usr_altkey" UNIQUE ("mgm_id","user_name","user_create");
-- the servers of an ldap connection are replicas of one directory, tried in order; at least one is required
Alter Table "ldap_connection" add Constraint "ldap_connection_server_not_empty" CHECK (cardinality("ldap_server") > 0 AND array_position("ldap_server", NULL) IS NULL AND array_position("ldap_server", '') IS NULL);
-- a dn is unique only inside its directory, so a local user is identified by directory and dn (SEC-11)
Alter Table "uiuser" add Constraint "uiuser_ldap_connection_id_uuid_key" UNIQUE ("ldap_connection_id","uuid");
-- a dn can be handed to another person, so the local user is bound to the immutable object id of its directory entry (GHSA-695m-f6mv-9g72)
Alter Table "uiuser" add Constraint "uiuser_ldap_connection_id_directory_object_id_key" UNIQUE ("ldap_connection_id","directory_object_id");

CREATE UNIQUE INDEX if not exists "zone_mgm_id_zone_name_removed_is_null_unique" ON zone (mgm_id, zone_name) WHERE removed IS NULL;

create unique index if not exists only_one_future_recert_per_owner_per_rule on recertification(owner_id,rule_metadata_id,recert_date)
    where recert_date IS NULL;

--- network_zone

CREATE EXTENSION IF NOT EXISTS btree_gist;
ALTER TABLE network_zone.ip_range ADD CONSTRAINT "exclude_overlapping_ip_ranges"
EXCLUDE USING gist (
    network_zone_id WITH =,
    numrange(ip_range_start - '0.0.0.0'::inet, ip_range_end - '0.0.0.0'::inet, '[]') WITH &&
)
WHERE (removed IS NULL);

--- report template

ALTER TABLE report_template
ADD CONSTRAINT unique_report_template_name UNIQUE (report_template_name);

--- report schedule
-- a repeating schedule (every <> 0 = never) needs a positive offset, otherwise the report job cannot advance it
ALTER TABLE report_schedule
ADD CONSTRAINT report_schedule_repeat_positive CHECK (report_schedule_repeat > 0 OR report_schedule_every = 0);

-- import_control
ALTER TABLE import_control
ADD CONSTRAINT import_control_mgm_id_required_for_import_type_1
CHECK (
    import_type_id <> 1
    OR mgm_id IS NOT NULL
);

-- rule_owner
ALTER TABLE rule_owner ADD CONSTRAINT rule_owner_matched_objects_for_ip_based
CHECK ( owner_mapping_source_id  != 1 OR matched_objects IS NOT NULL );

-- generic
ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_dev_typ_id_unique UNIQUE (dev_typ_id);
ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_owner_match_check
CHECK ( owner_match IN ('name', 'ext_id') );
-- generic (non-firewall) device types use ids above 1000, firewall device types stay below
ALTER TABLE generic.device_type_key_config ADD CONSTRAINT generic_device_type_key_config_dev_typ_id_range_check
CHECK ( dev_typ_id > 1000 );
ALTER TABLE generic.responsible_type_dev_type ADD CONSTRAINT generic_responsible_type_dev_type_dev_typ_id_range_check
CHECK ( dev_typ_id > 1000 );
