-- Test the database function compliance.replace_criterion (idempotent/fworch-api-funcs.sql), which the criterion
-- editor calls to store an edited compliance criterion as a new version: the new version takes over the active
-- policy links of the old one, the old version and its links are marked as removed, and a version that is no longer
-- active (replaced in a second browser tab or deleted meanwhile) is refused without any change. The transaction is
-- rolled back.
\set ON_ERROR_STOP 1
BEGIN;

DO $$
DECLARE
    i_policy_1 int;
    i_policy_2 int;
    i_policy_3 int;
    i_old int;
    i_deleted int;
    i_new int;
    i_count int;
    r_new compliance.criterion;
BEGIN
    INSERT INTO compliance.policy (name, disabled) VALUES ('replace criterion probe 1', false) RETURNING id INTO i_policy_1;
    INSERT INTO compliance.policy (name, disabled) VALUES ('replace criterion probe 2', true) RETURNING id INTO i_policy_2;
    INSERT INTO compliance.policy (name, disabled) VALUES ('replace criterion probe 3', false) RETURNING id INTO i_policy_3;
    INSERT INTO compliance.criterion (name, criterion_type, content, comment)
        VALUES ('replace criterion probe', 'ForbiddenService', '22/6', 'old') RETURNING id INTO i_old;
    INSERT INTO compliance.criterion (name, criterion_type, content, removed)
        VALUES ('replace criterion probe deleted', 'ForbiddenService', '22/6', now()) RETURNING id INTO i_deleted;
    -- active links to an enabled and a disabled policy, and a link removed before
    INSERT INTO compliance.policy_criterion (policy_id, criterion_id) VALUES (i_policy_1, i_old), (i_policy_2, i_old);
    INSERT INTO compliance.policy_criterion (policy_id, criterion_id, removed) VALUES (i_policy_3, i_old, now());

    -- replacing the active version creates the new version and moves the active links to it
    SELECT * INTO r_new FROM compliance.replace_criterion(i_old, 'replace criterion probe', 'ForbiddenService', '23/6', 'new');
    i_new := r_new.id;
    IF i_new IS NULL OR i_new = i_old OR r_new.content IS DISTINCT FROM '23/6' OR r_new.comment IS DISTINCT FROM 'new'
        OR r_new.removed IS NOT NULL THEN
        RAISE EXCEPTION 'replace criterion: unexpected new version %', r_new;
    END IF;

    SELECT count(*) INTO i_count FROM compliance.policy_criterion
        WHERE criterion_id = i_new AND removed IS NULL AND policy_id IN (i_policy_1, i_policy_2);
    IF i_count <> 2 OR EXISTS (SELECT 1 FROM compliance.policy_criterion WHERE criterion_id = i_new AND policy_id = i_policy_3) THEN
        RAISE EXCEPTION 'replace criterion: the new version has % of the 2 active links, or the removed link was taken over', i_count;
    END IF;

    IF EXISTS (SELECT 1 FROM compliance.policy_criterion WHERE criterion_id = i_old AND removed IS NULL)
        OR NOT EXISTS (SELECT 1 FROM compliance.criterion WHERE id = i_old AND removed IS NOT NULL) THEN
        RAISE EXCEPTION 'replace criterion: the old version or one of its links is still active';
    END IF;

    -- a second save of the old version (e.g. from a second browser tab) is refused and changes nothing
    SELECT count(*) INTO i_count FROM compliance.replace_criterion(i_old, 'replace criterion probe', 'ForbiddenService', '24/6', 'stale');
    IF i_count <> 0 THEN
        RAISE EXCEPTION 'replace criterion: a version that was already replaced was replaced again';
    END IF;

    -- a deleted version is refused as well
    SELECT count(*) INTO i_count FROM compliance.replace_criterion(i_deleted, 'replace criterion probe deleted', 'ForbiddenService', '24/6', NULL);
    IF i_count <> 0 THEN
        RAISE EXCEPTION 'replace criterion: a deleted version was replaced';
    END IF;

    SELECT count(*) INTO i_count FROM compliance.criterion
        WHERE name LIKE 'replace criterion probe%' AND removed IS NULL;
    IF i_count <> 1 THEN
        RAISE EXCEPTION 'replace criterion: % active versions after the refused saves, expected 1', i_count;
    END IF;

    SELECT count(*) INTO i_count FROM compliance.policy_criterion WHERE criterion_id = i_new AND removed IS NULL;
    IF i_count <> 2 THEN
        RAISE EXCEPTION 'replace criterion: the refused saves changed the links of the new version';
    END IF;
END $$;

ROLLBACK;
