-- Test the rewrite of date-time readings in JSON copies of owner dates and the repeatability of upgrade/10.3.1.sql (#6098).
-- Rows without such readings must not be written at all. Archives above the regular expression limit of PostgreSQL
-- (more than 256 M characters) are too large for this test; the upgrade never applies an expression to a whole text.
-- The test task inserts the upgrade file at both run-upgrade markers; the transaction is rolled back.
\set ON_ERROR_STOP 1
BEGIN;

CREATE TEMP TABLE legacy_fixture (name text PRIMARY KEY, template_id integer, report_id bigint) ON COMMIT DROP;

-- Templates: copies of the owner in all three places of the modelling filter, with and without blanks,
-- offsets and fractions. Instants such as last_recertified and report_time stay date-times. Free text in
-- additional_info under the same keys stays as it is, also with an escaped quote; only a value that is a
-- date-time reading itself would be cut to its day.
WITH template AS (
    INSERT INTO report_template (report_template_name, report_filter, report_parameters) VALUES
        ('fwo-test-6098-legacy', '', '{"report_type":24,"time_filter":{"report_time":"2026-07-10T10:00:00"},"modelling_filter":{"selectedOwners":[{"id":1,"name":"App 1","last_recertified":"2026-01-13T17:00:37.794074","next_recert_date":"2027-01-13T17:00:37.794074","decomm_date":null,"additional_info":{"decomm_date":"2026-06-30T00:00 \"planned\"","next_recert_date":"2026-06-30T00:00 planned"}}],"selectedOwner":{"id":1,"next_recert_date":"2027-01-13T17:00:37.794074","decomm_date":"2026-12-31T00:00:00"},"selectedTemplateOwner":{"id":2,"next_recert_date" : "2027-02-01T00:00:00+01:00","decomm_date":"2027-03-01T23:30:00Z"}}}'),
        ('fwo-test-6098-current', '', '{"modelling_filter":{"selectedOwners":[{"id":1,"next_recert_date":"2027-01-13","decomm_date":null}]}}'),
        ('fwo-test-6098-empty', '', NULL)
    RETURNING report_template_id, report_template_name
)
INSERT INTO legacy_fixture (name, template_id) SELECT report_template_name, report_template_id FROM template;

-- Archived reports: the export as a JSON string (owner and rule recertification copies, escaped text and
-- free text in additional_info kept), a longer export whose text before and after the readings reaches far
-- beyond the part the upgrade inspects after each key (multibyte text at the window border), a JSON value
-- in its place, and a string without owner dates (ticket deadlines are not read back).
WITH report_owner AS (
    INSERT INTO uiuser (uiuser_username, uuid) VALUES ('fwo-test-6098', 'uid=fwo-test-6098') RETURNING uiuser_id
), archived AS (
    INSERT INTO report (report_name, report_owner_id, report_json)
    SELECT fixture.name, report_owner.uiuser_id, fixture.content
    FROM report_owner, (VALUES
        ('fwo-test-6098-string', to_json(E'[\n  {\n    "Owner": {\n      "id": 1,\n      "name": "Caf\\u00E9 \\"1\\"",\n      "last_recertified": "2026-01-13T17:00:37.794074",\n      "next_recert_date": "2027-01-13T17:00:37.794074",\n      "decomm_date": null,\n      "additional_info": {"decomm_date": "2026-06-30T00:00 \\"planned\\""}\n    },\n    "UnmodelledRules": [{"rules": [{"rule_metadatum": {"recertification": [{"next_recert_date": "2027-05-05T00:00:00"}]}}]}]\n  }\n]'::text)),
        ('fwo-test-6098-long', to_json('[{"Rules":"' || repeat('a', 5000) || '"},{"Owner":{"next_recert_date":"2027-01-13T17:00:37","decomm_date":"2027-06-30T00:00:00"},"Rules":"' || repeat('é', 5000) || '"}]')),
        ('fwo-test-6098-value', '[{"Owner":{"id":1,"next_recert_date":"2027-01-13T17:00:37","decomm_date":"2027-06-30T00:00:00","additional_info":{"next_recert_date":"2027-01-13T17:00 \"planned\""}}}]'::json),
        ('fwo-test-6098-untouched', to_json('[{"Tickets":[{"ticket_deadline":"2026-07-14T23:59:00"}]}]'::text))
    ) AS fixture(name, content)
    RETURNING report_id, report_name
)
INSERT INTO legacy_fixture (name, report_id) SELECT report_name, report_id FROM archived;

-- the row version (ctid) changes with every UPDATE, also within this transaction
CREATE TEMP TABLE before_upgrade ON COMMIT DROP AS
SELECT name, report_parameters::text AS content, report_template.ctid AS row_version
FROM legacy_fixture JOIN report_template ON report_template_id = template_id
UNION ALL
SELECT name, report_json::text, report.ctid FROM legacy_fixture JOIN report USING (report_id);

-- @run-upgrade-10.3.1

CREATE TEMP TABLE after_first_upgrade ON COMMIT DROP AS
SELECT name, report_parameters::text AS content FROM legacy_fixture JOIN report_template ON report_template_id = template_id
UNION ALL
SELECT name, report_json::text FROM legacy_fixture JOIN report USING (report_id);

-- @run-upgrade-10.3.1

DO $test$
DECLARE
    actual text;
BEGIN
    SELECT report_parameters::text INTO actual FROM report_template WHERE report_template_name = 'fwo-test-6098-legacy';
    IF actual <> '{"report_type":24,"time_filter":{"report_time":"2026-07-10T10:00:00"},"modelling_filter":{"selectedOwners":[{"id":1,"name":"App 1","last_recertified":"2026-01-13T17:00:37.794074","next_recert_date":"2027-01-13","decomm_date":null,"additional_info":{"decomm_date":"2026-06-30T00:00 \"planned\"","next_recert_date":"2026-06-30T00:00 planned"}}],"selectedOwner":{"id":1,"next_recert_date":"2027-01-13","decomm_date":"2026-12-31"},"selectedTemplateOwner":{"id":2,"next_recert_date" : "2027-02-01","decomm_date":"2027-03-01"}}}' THEN
        RAISE EXCEPTION 'upgrade 10.3.1: unexpected template after the rewrite: %', actual;
    END IF;
    IF (SELECT report_parameters::text FROM report_template WHERE report_template_name = 'fwo-test-6098-current')
            <> '{"modelling_filter":{"selectedOwners":[{"id":1,"next_recert_date":"2027-01-13","decomm_date":null}]}}'
        OR (SELECT report_parameters FROM report_template WHERE report_template_name = 'fwo-test-6098-empty') IS NOT NULL THEN
        RAISE EXCEPTION 'upgrade 10.3.1: a template without date-time readings was changed';
    END IF;

    SELECT report_json #>> '{}' INTO actual FROM report JOIN legacy_fixture USING (report_id)
    WHERE name = 'fwo-test-6098-string' AND json_typeof(report_json) = 'string';
    IF actual IS DISTINCT FROM E'[\n  {\n    "Owner": {\n      "id": 1,\n      "name": "Caf\\u00E9 \\"1\\"",\n      "last_recertified": "2026-01-13T17:00:37.794074",\n      "next_recert_date": "2027-01-13",\n      "decomm_date": null,\n      "additional_info": {"decomm_date": "2026-06-30T00:00 \\"planned\\""}\n    },\n    "UnmodelledRules": [{"rules": [{"rule_metadatum": {"recertification": [{"next_recert_date": "2027-05-05"}]}}]}]\n  }\n]' THEN
        RAISE EXCEPTION 'upgrade 10.3.1: unexpected archived JSON string after the rewrite: %', actual;
    END IF;
    SELECT report_json #>> '{}' INTO actual FROM report JOIN legacy_fixture USING (report_id)
    WHERE name = 'fwo-test-6098-long' AND json_typeof(report_json) = 'string';
    IF actual IS DISTINCT FROM ('[{"Rules":"' || repeat('a', 5000) || '"},{"Owner":{"next_recert_date":"2027-01-13","decomm_date":"2027-06-30"},"Rules":"' || repeat('é', 5000) || '"}]') THEN
        RAISE EXCEPTION 'upgrade 10.3.1: unexpected long archived JSON string after the rewrite';
    END IF;
    IF (SELECT report_json::text FROM report JOIN legacy_fixture USING (report_id) WHERE name = 'fwo-test-6098-value')
            <> '[{"Owner":{"id":1,"next_recert_date":"2027-01-13","decomm_date":"2027-06-30","additional_info":{"next_recert_date":"2027-01-13T17:00 \"planned\""}}}]' THEN
        RAISE EXCEPTION 'upgrade 10.3.1: unexpected archived JSON value after the rewrite';
    END IF;
    IF (SELECT report_json::text FROM report JOIN legacy_fixture USING (report_id) WHERE name = 'fwo-test-6098-untouched')
            <> (SELECT before_upgrade.content FROM before_upgrade WHERE name = 'fwo-test-6098-untouched') THEN
        RAISE EXCEPTION 'upgrade 10.3.1: an archived report without owner dates was changed';
    END IF;
    IF EXISTS (
        SELECT 1
        FROM before_upgrade
        JOIN legacy_fixture USING (name)
        LEFT JOIN report_template ON report_template_id = legacy_fixture.template_id
        LEFT JOIN report ON report.report_id = legacy_fixture.report_id
        WHERE name IN ('fwo-test-6098-current', 'fwo-test-6098-empty', 'fwo-test-6098-untouched')
            AND before_upgrade.row_version IS DISTINCT FROM coalesce(report_template.ctid, report.ctid)
    ) THEN
        RAISE EXCEPTION 'upgrade 10.3.1: a row without date-time readings was written';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM after_first_upgrade
        WHERE after_first_upgrade.content IS DISTINCT FROM (
            SELECT report_parameters::text FROM legacy_fixture JOIN report_template ON report_template_id = template_id
            WHERE legacy_fixture.name = after_first_upgrade.name
            UNION ALL
            SELECT report_json::text FROM legacy_fixture JOIN report USING (report_id)
            WHERE legacy_fixture.name = after_first_upgrade.name)
    ) THEN
        RAISE EXCEPTION 'upgrade 10.3.1: the second run changed the rewritten JSON';
    END IF;
END;
$test$;
ROLLBACK;
