
-- workflow -------------------------------------------------------

-- create schema
create schema request;

CREATE TYPE rule_field_enum AS ENUM ('source', 'destination', 'service', 'rule', 'modelled_source', 'modelled_destination', 'time');
CREATE TYPE action_enum AS ENUM ('create', 'delete', 'modify', 'unchanged', 'addAfterCreation');

-- create tables
create table request.reqtask 
(
    id BIGSERIAL PRIMARY KEY,
    title VARCHAR,
    ticket_id bigint,
    task_number int,
    state_id int NOT NULL,
    task_type VARCHAR NOT NULL,
    request_action action_enum NOT NULL,
    rule_action int,
    rule_tracking int,
    start timestamptz,
    stop timestamptz,
    svc_grp_id int,
    nw_obj_grp_id int,
	user_grp_id int,
    free_text text,
    reason text,
	last_recert_date timestamptz,
	current_handler int,
	recent_handler int,
	assigned_group varchar,
	target_begin_date timestamptz,
	target_end_date timestamptz,
	devices varchar,
	additional_info varchar,
	mgm_id int,
	flow_access_id bigint,
	locked boolean NOT NULL DEFAULT FALSE
);

create table request.reqelement 
(
    id BIGSERIAL PRIMARY KEY,
    request_action action_enum NOT NULL default 'create',
    task_id bigint,
    ip cidr,
	ip_end cidr,
    port int,
	port_end int,
    ip_proto_id int,
    network_object_id bigint,
    service_id bigint,
    field rule_field_enum NOT NULL,
    user_id bigint,
    original_nat_id bigint,
	device_id int,
	rule_uid varchar,
	group_name varchar,
	name varchar,
	flow_nwobj_id bigint,
	flow_nwgrp_id bigint,
	flow_svcobj_id bigint,
	flow_svcgrp_id bigint,
	start_time Timestamp with time zone,
	end_time Timestamp with time zone,
	time_obj_id bigint,
	flow_timeobj_id bigint,
	object_task_id bigint
);

create table request.approval 
(
    id BIGSERIAL PRIMARY KEY,
    task_id bigint,
    date_opened timestamptz NOT NULL default CURRENT_TIMESTAMP,
    approver_group Varchar,
    approval_date timestamptz,
    approver Varchar,
	current_handler int,
	recent_handler int,
	assigned_group varchar,
    tenant_id int,
	initial_approval boolean not null default true,
	approval_deadline date,
	state_id int NOT NULL
);

create table request.ticket 
(
    id BIGSERIAL PRIMARY KEY,
    title VARCHAR NOT NULL,
    date_created timestamptz NOT NULL default CURRENT_TIMESTAMP,
    date_completed timestamptz,
    state_id int NOT NULL,
    requester_id int,
    requester_dn Varchar,
    requester_group Varchar,
	current_handler int,
	recent_handler int,
	assigned_group varchar,
    tenant_id int,
    reason text,
	external_ticket_id varchar,
	external_ticket_source int,
	pre_workflow_ticket_reference varchar,
	ticket_deadline date,
	ticket_priority int,
	locked boolean NOT NULL DEFAULT FALSE,
	additional_info varchar
);

create table request.comment 
(
    id BIGSERIAL PRIMARY KEY,
    ref_id bigint,
	scope varchar,
	creation_date timestamptz,
	creator_id int,
	comment_text varchar
);

create table request.ticket_comment
(
    ticket_id bigint,
    comment_id bigint
);

create table request.reqtask_comment
(
    task_id bigint,
    comment_id bigint
);

create table request.approval_comment
(
    approval_id bigint,
    comment_id bigint
);

create table request.impltask_comment
(
    task_id bigint,
    comment_id bigint
);

create table request.state
(
    id Integer NOT NULL UNIQUE PRIMARY KEY,
    name Varchar NOT NULL,
    automatic_only boolean NOT NULL DEFAULT FALSE,
    icon_type Varchar NOT NULL DEFAULT 'Automatic'
);

create table request.ext_state
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL,
	state_id Integer
);

create table request.action
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL,
	action_type Varchar NOT NULL,
	scope Varchar,
	task_type Varchar,
	phase Varchar,
	event Varchar,
	button_text Varchar,
	external_parameters Varchar
);

create table request.state_action
(
    state_id int,
    action_id int,
    sort_order int default 0
);

create table request.workflow_configuration
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL UNIQUE,
    description text,
    is_active boolean NOT NULL DEFAULT FALSE
);

create table request.state_matrix_phase
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL UNIQUE,
    phase Varchar NOT NULL,
    active boolean NOT NULL DEFAULT FALSE,
    lowest_input_state int NOT NULL,
    lowest_start_state int NOT NULL,
    lowest_end_state int NOT NULL,
    phase_visibility_mode varchar NOT NULL DEFAULT 'AnyTask',
    promotion_mode varchar NOT NULL DEFAULT 'Both'
);

create table request.workflow_configuration_phase
(
    configuration_id int NOT NULL,
    task_type Varchar NOT NULL,
    phase Varchar NOT NULL,
    phase_matrix_id int NOT NULL,
    PRIMARY KEY (configuration_id, task_type, phase)
);

create table request.workflow_visibility_group
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL UNIQUE,
    description text
);

create table request.workflow_visibility_group_member
(
    visibility_group_id int NOT NULL,
    member_dn Varchar NOT NULL,
    PRIMARY KEY (visibility_group_id, member_dn)
);

create table request.state_matrix_transition_group
(
    id SERIAL PRIMARY KEY,
    name Varchar NOT NULL UNIQUE,
    description text,
    phase Varchar,
    visibility_group_id int,
    exclusive boolean NOT NULL DEFAULT FALSE
);

create table request.state_matrix_phase_transition_group
(
    phase_matrix_id int NOT NULL,
    transition_group_id int NOT NULL,
    sort_order int NOT NULL DEFAULT 0,
    PRIMARY KEY (phase_matrix_id, transition_group_id)
);

create table request.state_matrix_transition
(
    transition_group_id int NOT NULL,
    from_state_id int NOT NULL,
    to_state_id int NOT NULL,
    sort_order int NOT NULL DEFAULT 0,
    PRIMARY KEY (transition_group_id, from_state_id, to_state_id)
);

create table request.state_matrix_derived_state
(
    phase_matrix_id int NOT NULL,
    from_state_id int NOT NULL,
    derived_state_id int NOT NULL,
    PRIMARY KEY (phase_matrix_id, from_state_id),
    CONSTRAINT state_matrix_derived_state_non_identity CHECK (from_state_id <> derived_state_id)
);

create table request.implelement
(
    id BIGSERIAL PRIMARY KEY,
    implementation_action action_enum NOT NULL default 'create',
    implementation_task_id bigint,
    ip cidr,
	ip_end cidr,
    port int,
	port_end int,
    ip_proto_id int,
    network_object_id bigint,
    service_id bigint,
    field rule_field_enum NOT NULL,
    user_id bigint,
    original_nat_id bigint,
	rule_uid varchar,
	group_name varchar,
	name varchar,
	start_time Timestamp with time zone,
	end_time Timestamp with time zone,
	time_obj_id bigint,
	object_task_id bigint
);

create table request.impltask
(
    id BIGSERIAL PRIMARY KEY,
	title VARCHAR,
    reqtask_id bigint,
    task_number int,
    state_id int NOT NULL,
	task_type VARCHAR NOT NULL,
    device_id int,
    implementation_action action_enum NOT NULL,
    rule_action int,
    rule_tracking int,
    start timestamptz,
    stop timestamptz,
    svc_grp_id int,
    nw_obj_grp_id int,
	user_grp_id int,
	free_text text,
	current_handler int,
	recent_handler int,
	assigned_group varchar,
	target_begin_date timestamptz,
	target_end_date timestamptz,
	mgm_id int, -- management the task is implemented on; NULL means the management of the request task
	rule_position jsonb,
	additional_info varchar, -- bookkeeping values as JSON object of strings, e.g. the uids of the rules written to the firewall
	rule_positioning_status varchar, -- pending, stored, failed or timed_out; NULL if no position was ever calculated
	rule_positioning_failure varchar, -- failure category of the last failed calculation
	rule_positioning_attempts int NOT NULL DEFAULT 0,
	rule_positioning_time timestamptz -- start or end of the last calculation attempt
);

-- Records which state the workflow actions of an object were last executed for, so that
-- re-submitting an already executed transition cannot fire its side effects (mail, external
-- request, flow creation) a second time. The object's state is persisted by the caller before the
-- actions are requested, so the request alone cannot say whether it is the first one for that
-- transition; this row is what makes the execution claimable exactly once.
-- The guard compares to_state_id only. from_state_id is kept for the audit trail but is taken from
-- the request body and never established against the state the object actually held, so it must not
-- decide whether a claim is granted - otherwise a replay could re-arm the guard by naming a
-- different origin state.
-- One row per object is enough: a replay repeats the state the object was last moved into, while
-- legitimately entering a state again requires leaving it first, which records the state it was
-- left for here in between. That holds because every execution of state-change actions inside the
-- middleware writes this row, not only the ones requested through the action endpoint - a request
-- task promoted by the external request chain writes it too. A row that lagged behind the object
-- would turn the next legitimate move back into a refusal.
create table request.state_change_execution
(
    object_scope Varchar NOT NULL,
    object_id bigint NOT NULL,
    from_state_id int NOT NULL,
    to_state_id int NOT NULL,
    executed_at Timestamp with time zone NOT NULL DEFAULT now(),
    executed_by Varchar,
    CONSTRAINT state_change_execution_pkey PRIMARY KEY (object_scope, object_id)
);
