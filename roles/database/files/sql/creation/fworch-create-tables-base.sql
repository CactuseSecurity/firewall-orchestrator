-- the abs_hange_id is needed as it is incremented across 4 different tables
Create sequence  "public"."abs_change_id_seq"
Increment 1
Minvalue 1
Maxvalue 9223372036854775807
Cache 1;

-- the device_type table is only needed for the API
-- it allows for the pre-auth functions to work with hasura
Create table "device_type"
(
    "id"      int,
    "name"    VARCHAR
);

-- fundamental firewall data -------------------------------------

Create table "device" -- contains an entry for each firewall gateway
(
	"dev_id" SERIAL,
	"mgm_id" Integer NOT NULL,
	"dev_name" Varchar,
	"dev_uid" Varchar,
	"local_rulebase_name" Varchar,
	"local_rulebase_uid" Varchar,
	"global_rulebase_name" Varchar,
	"global_rulebase_uid" Varchar,
	"package_name" Varchar,
	"package_uid" Varchar,
	"dev_typ_id" Integer NOT NULL,
	"dev_active" Boolean NOT NULL Default true,
	"dev_comment" Text,
	"dev_create" timestamptz NOT NULL Default now(),
	"dev_update" timestamptz NOT NULL Default now(),
	"do_not_import" Boolean NOT NULL Default FALSE,
	"clearing_import_ran" Boolean NOT NULL Default FALSE,
	"force_initial_import" Boolean NOT NULL Default FALSE,
	"hide_in_gui" Boolean NOT NULL Default false,
	"cluster_dev_id" Integer, -- the cluster this gateway is a member of; NULL for clusters and stand-alone gateways
 primary key ("dev_id")
);

Create table "management" -- contains an entry for each firewall management system
(
	"mgm_id" SERIAL,
	"dev_typ_id" Integer NOT NULL,
	"mgm_name" Varchar NOT NULL,
	"mgm_comment" Text,
 	"cloud_tenant_id" VARCHAR,
	"cloud_subscription_id" VARCHAR,	
	"mgm_create" timestamptz NOT NULL Default now(),
	"mgm_update" timestamptz NOT NULL Default now(),
	"import_credential_id" Integer NOT NULL,
	"export_credential_id" Integer,
	"ssh_hostname" Varchar NOT NULL,
	"ssh_port" Integer NOT NULL Default 22,
	"last_import_md5_complete_config" Varchar Default 0,
	"last_import_attempt" timestamptz,
	"last_import_attempt_successful" Boolean NOT NULL Default false,
	"do_not_import" Boolean NOT NULL Default FALSE,
	"clearing_import_ran" Boolean NOT NULL Default false,
	"force_initial_import" Boolean NOT NULL Default FALSE,
	"config_path" Varchar,
	"domain_uid" Varchar,
	"hide_in_gui" Boolean NOT NULL Default false,
	"debug_level" Integer,
	"multi_device_manager_id" integer,		-- if this manager belongs to another multi_device_manager, then this id points to it
	"is_super_manager" BOOLEAN DEFAULT FALSE,
	"ext_mgm_data" Varchar,
	"mgm_uid" Varchar NOT NULL DEFAULT '',
	"rulebase_name" Varchar NOT NULL DEFAULT '',
	"rulebase_uid" Varchar NOT NULL DEFAULT '',
 primary key ("mgm_id")
);


create table credential
(
    id SERIAL PRIMARY KEY,
    credential_name varchar NOT NULL,
    is_key_pair BOOLEAN default FALSE,
    username varchar NOT NULL,
    secret text NOT NULL,
	public_key Text,
	additional_credential_id integer
);


CREATE TABLE IF NOT EXISTS ai_external_mcp_server
(
    id UUID PRIMARY KEY,
    revision UUID NOT NULL,
    name VARCHAR(100) NOT NULL,
    endpoint VARCHAR(2048) NOT NULL,
    enabled BOOLEAN NOT NULL DEFAULT FALSE,
    auth_mode VARCHAR(20) NOT NULL DEFAULT 'none' CHECK (auth_mode IN ('none', 'oauth_discovery', 'oauth_manual')),
    credential_id INTEGER REFERENCES credential (id) ON DELETE SET NULL,
    oauth_issuer VARCHAR(2048),
    token_endpoint VARCHAR(2048),
    oauth_scope VARCHAR(512),
    oauth_resource VARCHAR(2048),
    oauth_use_basic BOOLEAN NOT NULL DEFAULT FALSE
);


-- uiuser - change metadata -------------------------------------

Create table "uiuser"
(
	"uiuser_id" SERIAL NOT NULL,
	"uiuser_username" Varchar,
	"uuid" Varchar NOT NULL,
	"uiuser_first_name" Varchar,
	"uiuser_last_name" Varchar,
	"uiuser_start_date" Date Default now(),
	"uiuser_end_date" Date,
	"uiuser_email" Varchar,
	"tenant_id" Integer,
	"uiuser_language" Varchar,
	"uiuser_password_must_be_changed" Boolean NOT NULL Default TRUE,
	"uiuser_last_login" Timestamp with time zone,
	"uiuser_last_password_change" Timestamp with time zone,
	"uiuser_pwd_history" Text,
	"ldap_connection_id" BIGINT,
	"directory_object_id" Varchar,
 primary key ("uiuser_id")
);

-- text tables ----------------------------------------

Create table "language"
(
	"name" Varchar NOT NULL UNIQUE,
	"culture_info" Varchar NOT NULL,
	primary key ("name")
);

Create table "txt"
(
	"id" Varchar NOT NULL,
	"language" Varchar NOT NULL,
	"txt" Varchar NOT NULL,
 primary key ("id", "language")
);

Create table "customtxt"
(
	"id" Varchar NOT NULL,
	"language" Varchar NOT NULL,
	"txt" Varchar NOT NULL,
 	primary key ("id", "language")
);

Create table "error"
(
	"error_id" Varchar NOT NULL UNIQUE,
	"error_lvl" Integer NOT NULL,
	"error_txt_ger" Text NOT NULL,
	"error_txt_eng" Text NOT NULL,
 primary key ("error_id")
);

Create table "path_analysis_algorithm"
(
	"id" BIGSERIAL PRIMARY KEY,
	"name" varchar NOT NULL UNIQUE
);

-- tenant -------------------------------------
Create table "tenant"
(
	"tenant_id" SERIAL,
	"tenant_name" Varchar NOT NULL UNIQUE,
	"tenant_projekt" Varchar,
	"tenant_comment" Text,
	"tenant_report" Boolean Default true,
	"tenant_can_view_all_devices" Boolean NOT NULL Default false,
	"tenant_is_superadmin" Boolean NOT NULL default false,	
	"tenant_create" timestamptz NOT NULL Default now(),
 primary key ("tenant_id")
);

Create table tenant_to_management
(
	tenant_id Integer NOT NULL,
	management_id Integer NOT NULL,
  	shared BOOLEAN NOT NULL DEFAULT TRUE,
  	primary key ("tenant_id", "management_id")
);

Create table "tenant_to_device"
(
	"tenant_id" Integer NOT NULL,
	"device_id" Integer NOT NULL,
	shared Boolean NOT NULL DEFAULT TRUE,
 primary key ("tenant_id", "device_id")
);

Create table "tenant_network"
(
	"tenant_net_id" BIGSERIAL,
	"tenant_id" Integer NOT NULL,
	"tenant_net_name" Varchar,
	"tenant_net_comment" Text,
	"tenant_net_ip" Cidr NOT NULL,
	"tenant_net_ip_end" Cidr NOT NULL,
	"tenant_net_create" timestamptz NOT NULL Default now(),
 primary key ("tenant_net_id")
);

-- basic static data -------------------------------------

Create table "import_control"
(
	"control_id" BIGSERIAL,
	"start_time" timestamptz NOT NULL Default now(),
	"stop_time" timestamptz,
	"import_type_id" INTEGER NOT NULL,
	"is_initial_import" Boolean NOT NULL Default FALSE,
	"mgm_id" Integer,
	"successful_import" Boolean NOT NULL Default FALSE,
	"policy_changes_found" Boolean NOT NULL Default FALSE, -- old_field: rule_changes_found
	"changes_found" Boolean NOT NULL Default FALSE, -- old_field: any_changes_found 
	"import_errors" Varchar,
	"notification_done" Boolean NOT NULL Default FALSE,
	"rule_owner_mapping_done" Boolean NOT NULL Default FALSE,
	"security_relevant_changes_counter" INTEGER NOT NULL Default 0,
	"flow_sync_done" Boolean NOT NULL Default FALSE,
 primary key ("control_id")
);

-- pending rule hit import runs: written by the middleware scheduler, removed by the importer handling the run
Create table "rule_hit_import_request"
(
	"mgm_id" Integer NOT NULL,
	"requested_at" Timestamp with time zone NOT NULL Default now(),
 primary key ("mgm_id")
);

-- temporary table for storing the fw-relevant config during import
CREATE table "import_config" (
    "import_id" bigint NOT NULL,
    "mgm_id" integer NOT NULL,
    "config" jsonb NOT NULL,
	"start_import_flag" Boolean NOT NULL Default FALSE,
	"debug_mode" Boolean Default FALSE
);

-- todo: move this to git instead
-- permanent table for storing the full config as an archive
CREATE TABLE "import_full_config" (
    "import_id" bigint NOT NULL,
    "mgm_id" integer NOT NULL,
    "config" jsonb NOT NULL,
    PRIMARY KEY ("import_id")
);

CREATE TABLE "latest_config" (
    "mgm_id" integer NOT NULL,
    "import_id" bigint NOT NULL,
    "config" jsonb NOT NULL,
    PRIMARY KEY ("mgm_id")
);

---------------------------------------------------------------------------------------
-- adding interfaces and routing for path analysis
-- drop table if exists gw_route;
-- drop table if exists gw_interface;

create table gw_interface
(
    id SERIAL PRIMARY KEY,
    routing_device INTEGER NOT NULL,
    name VARCHAR NOT NULL,
    ip CIDR,
    state_up BOOLEAN DEFAULT TRUE,
    ip_version INTEGER NOT NULL DEFAULT 4,
    netmask_bits INTEGER NOT NULL
);

create table gw_route
(
    id SERIAL PRIMARY KEY,
    routing_device INT NOT NULL,
    target_gateway CIDR NOT NULL,
    destination CIDR NOT NULL,
    source CIDR,
    interface_id INT,
    interface VARCHAR,
    static BOOLEAN DEFAULT TRUE,
    metric INT,
    distance INT,
    ip_version INTEGER NOT NULL DEFAULT 4
);

-- (change)log tables -------------------------------------

Create table "log_data_issue"
(
	"data_issue_id" BIGSERIAL,
	"import_id" BIGINT,
	"object_name" Varchar,
	"object_uid" Varchar,
	"rule_uid" Varchar,				-- if a rule ref is broken
	"rule_id" BIGINT,				-- if a rule ref is broken
	"object_type" Varchar,
	"suspected_cause" VARCHAR,
	"description" VARCHAR,
	"issue_mgm_id" INTEGER,
	"issue_dev_id" INTEGER,
	"severity" INTEGER NOT NULL DEFAULT 1,
	"source" VARCHAR NOT NULL DEFAULT 'import',
	"issue_timestamp" timestamptz DEFAULT NOW(),
	"user_id" INTEGER DEFAULT 0,
 primary key ("data_issue_id")
);

Create table "alert"
(
	"alert_id" BIGSERIAL,
	"ref_log_id" BIGINT,
	"ref_alert_id" BIGINT,
	"source" VARCHAR NOT NULL,
	"title" VARCHAR,
	"description" VARCHAR,
	"alert_mgm_id" INTEGER,
	"alert_dev_id" INTEGER,
	"alert_timestamp" timestamptz DEFAULT NOW(),
	"user_id" INTEGER DEFAULT 0,
	"ack_by" INTEGER,
	"ack_timestamp" timestamptz,
	"json_data" json,
	"alert_code" INTEGER,
 primary key ("alert_id")
);

create table notification
(
    id SERIAL PRIMARY KEY,
	notification_client Varchar,
	name Varchar,
	user_id int,
	owner_id int,
	channel Varchar,
	recipient_to Varchar,
    email_address_to Varchar,
	recipient_cc Varchar,
	email_address_cc Varchar,
	email_subject Varchar,
	layout Varchar,
	deadline Varchar,
	interval_before_deadline int,
	offset_before_deadline int,
	repeat_interval_after_deadline int,
	initial_offset_after_deadline int,
	repeat_offset_after_deadline int,
	repetitions_after_deadline int,
	last_sent timestamptz,
	email_body Varchar,
	schedule_id Integer,
	bundle_type Varchar,
	bundle_id Varchar,
	recipient_bcc Varchar,
	email_address_bcc Varchar,
	logging Varchar NOT NULL DEFAULT 'send_only',
	active Boolean NOT NULL DEFAULT TRUE,
	email_priority Varchar NOT NULL DEFAULT 'Normal'
		CONSTRAINT notification_email_priority_valid CHECK (email_priority IN ('Normal', 'Low', 'High'))
  );

create table notification_log
(
    id SERIAL PRIMARY KEY,
    "timestamp" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
    notification_id INTEGER NOT NULL,
    notification_type Varchar NOT NULL,
    "to" Varchar NOT NULL DEFAULT '',
    cc Varchar NOT NULL DEFAULT '',
    bcc Varchar NOT NULL DEFAULT '',
    subject Varchar NOT NULL DEFAULT '',
    deadline_type Varchar NOT NULL DEFAULT 'None',
    deadline TIMESTAMP WITH TIME ZONE,
    status Varchar NOT NULL DEFAULT 'Pending',
    error Varchar NOT NULL DEFAULT ''
 );

create index if not exists notification_log_timestamp_id_idx
    on notification_log ("timestamp" desc, id desc);

-- configuration

Create table "ldap_connection"
(
	"ldap_connection_id" BIGSERIAL,
	"ldap_server" Varchar[] NOT NULL,
	"ldap_port" Integer NOT NULL Default 636,
	"ldap_tls" Boolean NOT NULL Default TRUE,
	"ldap_searchpath_for_users" Varchar NOT NULL,
	"ldap_searchpath_for_roles" Varchar,
	"ldap_tenant_level" Integer NOT NULL Default 1,
	"ldap_search_user" Varchar NOT NULL,
	"ldap_search_user_pwd" Varchar NOT NULL,
	"ldap_write_user" Varchar,
	"tenant_id" Integer,
	"ldap_write_user_pwd" Varchar,
	"ldap_searchpath_for_groups" Varchar,
	"ldap_writepath_for_groups" Varchar,
	"ldap_type" Integer NOT NULL Default 0,
	"ldap_pattern_length" Integer NOT NULL Default 0,
	"ldap_name" Varchar,
	"ldap_global_tenant_name" Varchar,
	"active" Boolean NOT NULL Default TRUE,
	primary key ("ldap_connection_id")
);

Create table "config"
(
	"config_key" VARCHAR NOT NULL,
	"config_value" VARCHAR,
	"config_user" Integer,
	primary key ("config_key","config_user")
);

-- Config keys a user may set personally (config_user other than 0). They are the
-- properties marked [UserConfigData] in the partial class ConfigData (ConfigData*.cs); all other keys are global only.
Create table "config_user_key"
(
	"config_key" VARCHAR NOT NULL,
	primary key ("config_key")
);

-- Upgrade snapshots contain restricted device specific settings data. Keep this archive
-- outside Hasura metadata; administrators can inspect it through PostgreSQL.
Create table "device_specific_config_backup"
(
    "version" Varchar PRIMARY KEY,
    "config_values" Jsonb NOT NULL
);

Create table "device_specific_config_node"
(
	"id" BIGSERIAL,
	"node_type" Varchar NOT NULL,
	"object_key" Varchar NOT NULL,
	"parent_id" BIGINT,
	"display_name" Varchar NOT NULL Default '',
	"sort_order" Integer,
	primary key ("id"),
	CONSTRAINT device_specific_config_node_node_type_object_key_key UNIQUE ("node_type", "object_key"),
	CONSTRAINT device_specific_config_node_node_type_check CHECK ("node_type" IN ('global', 'device_type', 'management', 'gateway')),
	CONSTRAINT device_specific_config_node_parent_check CHECK (("node_type" = 'global') = ("parent_id" IS NULL))
);

Create table "device_specific_config_value"
(
	"node_id" BIGINT NOT NULL,
	"config_key" Varchar NOT NULL,
	"config_value" Jsonb NOT NULL,
	primary key ("node_id","config_key")
);

-- named versions of the device specific settings, each a portable export package (applied through the import)
Create table "device_specific_config_snapshot"
(
	"id" BIGSERIAL PRIMARY KEY,
	"name" Varchar NOT NULL,
	"description" Varchar,
	"fwo_version" Varchar NOT NULL Default '',
	"created" Timestamp with time zone NOT NULL Default now(),
	"content" Jsonb NOT NULL,
	CONSTRAINT device_specific_config_snapshot_name_key UNIQUE ("name")
);

-- central, append-only history for modelling and workflow changes
CREATE TABLE change_history
(
    id BIGSERIAL PRIMARY KEY,
    app_id INTEGER,
    ticket_id BIGINT,
    -- Names the subsystem that wrote the row. It is the discriminator for object_type
    -- and the basis of the read permissions of the modelling roles, so it is set by the
    -- API and never derived from imported data.
    module VARCHAR NOT NULL DEFAULT 'modelling',
    change_type INTEGER,
    -- Holds two disjoint enums, selected by module:
    -- FWO.Data.Modelling.ModellingTypes.ModObjectType (1-31) for module = 'modelling',
    -- FWO.Data.ChangeHistoryObjectType (100 and above) for module = 'workflow'.
    object_type INTEGER,
    object_id BIGINT,
    change_text TEXT,
    -- Free text supplied by the client. changer_id is set by the API from the
    -- authenticated session and is the trustworthy identity of the two. It stays null for rows
    -- written outside a user session, because the middleware-server role carries no user id; in
    -- that case changer names the automation, see FWO.Basics.Roles.MiddlewareServer.
    changer VARCHAR,
    changer_id INTEGER,
    change_time timestamptz DEFAULT NOW(),
    -- Provenance within the module, e.g. manual, adjustAppServerNames or an import source
    -- name configured by the customer. Never used to tell modules apart, see module.
    change_source VARCHAR NOT NULL DEFAULT 'manual',
    -- FWO.Data.Workflow.WorkflowPhases, null for modelling changes. Note that request = 0.
    workflow_phase INTEGER,
    old_data JSONB,
    new_data JSONB,
    audit_proof_critical BOOLEAN NOT NULL DEFAULT FALSE,
    CONSTRAINT change_history_module_check CHECK (module IN ('modelling', 'workflow'))
);
