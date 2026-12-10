
-- flow -----------------------------------------------------------

-- create schema
create schema flow;

-- create tables
create table flow.nwobject
(
    nwobj_id BIGSERIAL PRIMARY KEY,
    name varchar,
    ip_start cidr, -- null for e.g. FQDN-based objects
    ip_end cidr,
    nwobj_hash varchar(64) NOT NULL UNIQUE,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    show_in_request_module boolean NOT NULL DEFAULT FALSE,
    -- the host and address family rules for ip_start and ip_end are added in
    -- fworch-create-constraints.sql, as flow_nwobject_ip_start_is_host, flow_nwobject_ip_end_is_host
    -- and flow_nwobject_ip_same_family. The first two call is_single_ip(), which that same file
    -- creates and which does not exist yet at this point in the creation process
    check ((ip_start IS NULL) = (ip_end IS NULL)),
    check (ip_start <= ip_end),
    check (state IN ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.nwgroup
(
    nwgrp_id BIGSERIAL PRIMARY KEY,
    name varchar,
    nwgrp_hash varchar(64) NOT NULL UNIQUE,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    show_in_request_module boolean NOT NULL DEFAULT FALSE,
    check (state IN ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.svcobject
(
    svcobj_id BIGSERIAL PRIMARY KEY,
    name varchar,
    port_start integer, -- null for e.g. icmp-based objects
    port_end integer,
    ip_proto_id integer NOT NULL,
    svcobj_hash varchar(64) NOT NULL UNIQUE,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    show_in_request_module boolean NOT NULL DEFAULT FALSE,
    check ((port_start IS NULL) = (port_end IS NULL)),
    check (port_start <= port_end),
    check (port_start between 0 and 65535),
    check (port_end between 0 and 65535),
    CONSTRAINT flow_svcobject_canonical_any_lifecycle_check CHECK (
        ip_proto_id <> -1
        OR port_start IS NOT NULL
        OR port_end IS NOT NULL
        OR (state = 'implemented' AND removed_date IS NULL)
    ),
    check (state IN ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.svcgroup
(
    svcgrp_id BIGSERIAL PRIMARY KEY,
    name varchar,
    svcgrp_hash varchar(64) NOT NULL UNIQUE,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    show_in_request_module boolean NOT NULL DEFAULT FALSE,
    check (state IN ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.timeobject
(
    timeobj_id BIGSERIAL PRIMARY KEY,
    name varchar,
    start_time Timestamp with time zone,
    end_time Timestamp with time zone,
    timeobj_hash varchar(64) NOT NULL UNIQUE,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    show_in_request_module boolean NOT NULL DEFAULT FALSE,
    check (start_time <= end_time),
    check (state IN ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.access
(
    access_id BIGSERIAL PRIMARY KEY,
    access_hash varchar(64) NOT NULL UNIQUE,
    requester_id integer,
    owner_id integer,
    state varchar(32) NOT NULL DEFAULT 'requested',
    removed_date Timestamp with time zone,
    allows_traffic boolean NOT NULL DEFAULT TRUE,
    check (state in ('requested', 'denied', 'implemented', 'removed'))
);

create table flow.access_source
(
    access_id bigint NOT NULL,
    nwobj_id bigint NOT NULL,
    primary key (access_id, nwobj_id)
);

create table flow.access_source_grp
(
    access_id bigint NOT NULL,
    nwgrp_id bigint NOT NULL,
    primary key (access_id, nwgrp_id)
);

create table flow.access_destination
(
    access_id bigint NOT NULL,
    nwobj_id bigint NOT NULL,
    primary key (access_id, nwobj_id)
);

create table flow.access_destination_grp
(
    access_id bigint NOT NULL,
    nwgrp_id bigint NOT NULL,
    primary key (access_id, nwgrp_id)
);

create table flow.access_service
(
    access_id bigint NOT NULL,
    svcobj_id bigint NOT NULL,
    primary key (access_id, svcobj_id)
);

create table flow.access_service_grp
(
    access_id bigint NOT NULL,
    svcgrp_id bigint NOT NULL,
    primary key (access_id, svcgrp_id)
);

create table flow.access_timeobject
(
    access_id bigint NOT NULL,
    timeobj_id bigint NOT NULL,
    primary key (access_id, timeobj_id)
);

create table flow.nwgroup_member
(
    nwgrp_id bigint NOT NULL,
    nwobj_id bigint NOT NULL,
    primary key (nwgrp_id, nwobj_id)
);

create table flow.svcgroup_member
(
    svcgrp_id bigint NOT NULL,
    svcobj_id bigint NOT NULL,
    primary key (svcgrp_id, svcobj_id)
);

-- result of the last flow sync of a management: the objects that keep its rules out of the flow data,
-- replaced on every sync of the management. mgm_id is the management of the blocked rules; with
-- super-managements the blocking object can belong to another management. Exactly one of obj_id, svc_id
-- and time_obj_id is set (groups are stored in the same tables as objects and services).
create table flow.sync_skip_cause
(
    skip_cause_id BIGSERIAL PRIMARY KEY,
    mgm_id integer NOT NULL,
    obj_id bigint,
    svc_id bigint,
    time_obj_id bigint,
    reason varchar(64) NOT NULL,
    blocked_rule_count integer NOT NULL,
    sole_blocker_rule_count integer NOT NULL,
    sync_time Timestamp with time zone NOT NULL DEFAULT now(),
    check (num_nonnulls(obj_id, svc_id, time_obj_id) = 1),
    check (sole_blocker_rule_count between 0 and blocked_rule_count)
);

-- the rules a skip cause keeps out of the flow data
create table flow.sync_skip_cause_rule
(
    skip_cause_id bigint NOT NULL,
    rule_id bigint NOT NULL,
    primary key (skip_cause_id, rule_id)
);

-- managements whose flow data is to be synchronized again although no import is pending, e.g. after a manual
-- mapping. The middleware waits until no mapping was saved for a while, so that one sync covers a series of mappings.
create table flow.sync_request
(
    mgm_id integer PRIMARY KEY,
    first_requested_at Timestamp with time zone NOT NULL DEFAULT now(),
    last_requested_at Timestamp with time zone NOT NULL DEFAULT now(),
    run_now boolean NOT NULL DEFAULT FALSE
);

-- when the flow data of a management was last synchronized, so that the UI can show whether a requested sync is
-- still running and when it finished
create table flow.sync_status
(
    mgm_id integer PRIMARY KEY,
    last_started_at Timestamp with time zone,
    last_finished_at Timestamp with time zone,
    last_succeeded boolean
);
