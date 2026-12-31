
--- Network modelling ---
create schema modelling;

create table modelling.nwgroup
(
 	id BIGSERIAL PRIMARY KEY,
	app_id int,
	id_string Varchar,
	name Varchar,
	comment Varchar,
	group_type int,
	is_deleted boolean default false,
	creator Varchar,
	creation_date timestamptz default now()
);

create table modelling.connection
(
 	id SERIAL PRIMARY KEY,
	app_id int,
	proposed_app_id int,
	name Varchar,
	reason Text,
	is_interface boolean default false,
	used_interface_id int,
	is_requested boolean default false,
	ticket_id bigint,
	common_service boolean default false,
	is_published boolean default false,
	creator Varchar,
	creation_date timestamptz default now(),
	conn_prop Varchar,
	extra_params Varchar,
	requested_on_fw boolean default false,
	removed boolean default false,
	removal_date timestamptz,
	interface_permission Varchar,
	time_object_id int -- (used only if settings flag modTimeObjects is set)
);

create table modelling.permitted_owners
(
	connection_id int,
	app_id int,
	primary key (connection_id, app_id)
);

create table modelling.selected_objects
(
	app_id int,
	nwgroup_id bigint,
	primary key (app_id, nwgroup_id)
);

create table modelling.selected_connections
(
	app_id int,
	connection_id int,
	primary key (app_id, connection_id)
);

create table modelling.nwobject_nwgroup
(
    nwobject_id bigint,
    nwgroup_id bigint,
	primary key (nwobject_id, nwgroup_id)
);

create table modelling.nwgroup_connection
(
    nwgroup_id bigint,
    connection_id int,
	connection_field int, -- enum src=1, dest=2, ...
	primary key (nwgroup_id, connection_id, connection_field)
);

create table modelling.nwobject_connection -- (used only if settings flag is set)
(
    nwobject_id bigint,
    connection_id int,
	connection_field int, -- enum src=1, dest=2, ...
	primary key (nwobject_id, connection_id, connection_field)
);

create table modelling.service
(
 	id SERIAL PRIMARY KEY,
	app_id int,
	name Varchar,
	is_global boolean default false,
	port int,
	port_end int,
	proto_id int
);

create table modelling.service_group
(
	id SERIAL PRIMARY KEY,
	app_id int,
	name Varchar,
	is_global boolean default false,
	comment Varchar,
	creator Varchar,
	creation_date timestamptz default now(),
	id_string Varchar -- name of the group on the firewall, built by the naming convention like the id of an app role
);

-- validity of connections, as calendar dates: valid from the start of start_date (or at once) to the end of end_date
create table modelling.time_object
(
	id SERIAL PRIMARY KEY,
	name Varchar NOT NULL, -- generated name, also used on the firewall
	start_date Date,
	end_date Date NOT NULL,
	app_id int, -- app the time object was created in; time objects are not owned by an app
	creator Varchar,
	creation_date timestamptz default now(),
	removed boolean NOT NULL default false, -- deleted in FWO; the row stays for removed connections and keeps its name taken
	removal_date timestamptz,
	CONSTRAINT modelling_time_object_name_unique UNIQUE (name),
	CONSTRAINT modelling_time_object_period CHECK (start_date IS NULL OR start_date <= end_date)
);

-- the library of an app: the time objects it created or took over, also while none of its connections uses them
create table modelling.selected_time_objects
(
	app_id int,
	time_object_id int,
	primary key (app_id, time_object_id)
);

create table modelling.service_service_group
(
	service_id int,
    service_group_id int,
	primary key (service_id, service_group_id)
);

create table modelling.service_group_connection
(
    service_group_id int,
	connection_id int,
	primary key (service_group_id, connection_id)
);

create table modelling.service_connection -- (used only if settings flag is set)
(
    service_id int,
    connection_id int,
	primary key (service_id, connection_id)
);
