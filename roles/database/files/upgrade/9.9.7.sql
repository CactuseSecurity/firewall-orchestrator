-- A static external state (names of enum ExtStates) is translated by the middleware into exactly one internal state.
-- Until now several rows with the same static name were accepted, and the one with the lowest id silently won, e.g. a
-- second mapping of ExtReqDone was ignored. Keep that row (rows without internal state are skipped by the lookup, so a
-- row with internal state comes first) and remove the others, then allow only one row per static name. Manual external
-- states may still name several internal states.
-- A removed row with an internal state also named that state externally, e.g. in the ticket state of the REST API, so
-- each one is logged with a warning: the admin can assign that internal state to a manual external state instead.
DO $$
DECLARE
    r_removed RECORD;
BEGIN
    FOR r_removed IN
        DELETE FROM request.ext_state duplicate
        USING (
            SELECT DISTINCT ON (name) name, id AS kept_id
            FROM request.ext_state
            WHERE name IN ('Done', 'Rejected', 'ExtReqInitialized', 'ExtReqFailed', 'ExtReqRequested', 'ExtReqInProgress', 'ExtReqRejected',
                'ExtReqDone', 'ExtReqAckRejected', 'ExtReqAcknowledged', 'ExtReqDiscarded')
            ORDER BY name, state_id IS NULL, id
        ) kept
        WHERE duplicate.name = kept.name AND duplicate.id <> kept.kept_id
        RETURNING duplicate.id, duplicate.name, duplicate.state_id, kept.kept_id
    LOOP
        -- a removed row without internal state named nothing
        IF r_removed.state_id IS NOT NULL THEN
            RAISE WARNING 'upgrade 9.9.7: the assignment of external state % to internal state % (id %) was removed, as a static external state can be assigned to at most one internal state; the assignment with id % is kept. If the internal state is to be named externally, assign it to a manual external state (Settings - State Definitions - External states).',
                r_removed.name, r_removed.state_id, r_removed.id, r_removed.kept_id;
        END IF;
    END LOOP;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS uidx_ext_state_static_name ON request.ext_state (name) WHERE name IN ('Done', 'Rejected', 'ExtReqInitialized', 'ExtReqFailed', 'ExtReqRequested', 'ExtReqInProgress', 'ExtReqRejected',
    'ExtReqDone', 'ExtReqAckRejected', 'ExtReqAcknowledged', 'ExtReqDiscarded');

-- issue #5493: move time_object to the firewall schema, following the tables moved in 9.2.1.
--
-- ALTER TABLE ... SET SCHEMA moves indexes, constraints and the owned sequence along with the table.
-- The table keeps its name, so the generated names stay identical to those of a fresh install, and the
-- foreign keys of firewall.rule_time, request.reqelement and request.implelement stay valid because
-- PostgreSQL tracks them by OID. Guarded so the upgrade can be re-run safely.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_tables WHERE schemaname = 'public' AND tablename = 'time_object') THEN
        ALTER TABLE public.time_object SET SCHEMA firewall;
    END IF;
END $$;
