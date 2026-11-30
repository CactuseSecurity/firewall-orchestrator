-- A static external state (names of enum ExtStates) is translated by the middleware into exactly one internal state.
-- Until now several rows with the same static name were accepted, and the one with the lowest id silently won, e.g. a
-- second mapping of ExtReqDone was ignored. Keep that row (rows without internal state are skipped by the lookup, so a
-- row with internal state comes first) and remove the others, then allow only one row per static name. Manual external
-- states may still name several internal states.
DELETE FROM request.ext_state duplicate
USING (
    SELECT DISTINCT ON (name) name, id AS kept_id
    FROM request.ext_state
    WHERE name IN ('Done', 'Rejected', 'ExtReqInitialized', 'ExtReqFailed', 'ExtReqRequested', 'ExtReqInProgress', 'ExtReqRejected',
    'ExtReqDone', 'ExtReqAckRejected', 'ExtReqAcknowledged', 'ExtReqDiscarded')
    ORDER BY name, state_id IS NULL, id
) kept
WHERE duplicate.name = kept.name AND duplicate.id <> kept.kept_id;

CREATE UNIQUE INDEX IF NOT EXISTS uidx_ext_state_static_name ON request.ext_state (name) WHERE name IN ('Done', 'Rejected', 'ExtReqInitialized', 'ExtReqFailed', 'ExtReqRequested', 'ExtReqInProgress', 'ExtReqRejected',
    'ExtReqDone', 'ExtReqAckRejected', 'ExtReqAcknowledged', 'ExtReqDiscarded');
