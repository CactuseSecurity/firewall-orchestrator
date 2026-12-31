-- Rule enforced: the rule position of an implementation task belongs to the gateway it was calculated for. When the
-- gateway or the management of the task changes, the stored position must not stay usable for provisioning, also when
-- the following recalculation fails. So it is discarded in the same statement as the change, and the task is marked
-- pending without a start time, which lets the middleware retry job calculate it if the recalculation of the
-- workflow does not.
-- Why Hasura cannot enforce it: the planner changes the gateway with a plain update of request.impltask but may not
-- write the positioning columns, which only the middleware calculates. A column preset applies to every update of a
-- role, not only to one that changes the gateway, and would discard a valid position with any other change of the
-- task; a permission check rejects an update instead of changing it; resolving at read time would keep a stale
-- position stored and need the calculated gateway in a new column, compared by every reader; and moving the
-- planner's update into the middleware would leave the update by the admin role and by other writers unguarded.
CREATE OR REPLACE FUNCTION request.discard_rule_position_of_changed_target() RETURNS TRIGGER AS $$
BEGIN
    IF (NEW.device_id IS DISTINCT FROM OLD.device_id OR NEW.mgm_id IS DISTINCT FROM OLD.mgm_id)
        AND (OLD.rule_position IS NOT NULL OR OLD.rule_positioning_status IS NOT NULL) THEN
        NEW.rule_position := NULL;
        NEW.rule_positioning_status := 'pending';
        NEW.rule_positioning_failure := NULL;
        NEW.rule_positioning_attempts := 0;
        NEW.rule_positioning_time := NULL;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS impltask_discard_rule_position_of_changed_target ON request.impltask;
CREATE TRIGGER impltask_discard_rule_position_of_changed_target
    BEFORE UPDATE OF device_id, mgm_id ON request.impltask
    FOR EACH ROW EXECUTE FUNCTION request.discard_rule_position_of_changed_target();
