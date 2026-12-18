-- The Hasura database user may read and write rows and call functions, nothing else: no
-- CREATE on the database or on an application schema, no TRIGGER, TRUNCATE or REFERENCES
-- on any table, and no functions, schemas or triggers of its own outside hdb_catalog. The
-- installer runs its SQL as the superuser postgres, which would run such objects.
-- Run as postgres with -v api_user=<name>; fails on the first violation.
\set ON_ERROR_STOP on
SELECT set_config('fwo_test.api_user', :'api_user', false);

DO $$
DECLARE
    ApiUser CONSTANT text := current_setting('fwo_test.api_user');
    Violations text;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = ApiUser) THEN
        RAISE EXCEPTION 'database user % not found', ApiUser;
    END IF;

    IF has_database_privilege(ApiUser, current_database(), 'CREATE') THEN
        RAISE EXCEPTION '% may create schemas in database %', ApiUser, current_database();
    END IF;

    SELECT string_agg(nspname, ', ') INTO Violations
    FROM pg_namespace
    WHERE nspname NOT LIKE 'pg_%' AND nspname NOT IN ('information_schema', 'hdb_catalog', 'hdb_views')
      AND has_schema_privilege(ApiUser, oid, 'CREATE');
    IF Violations IS NOT NULL THEN
        RAISE EXCEPTION '% may create objects in schemas %', ApiUser, Violations;
    END IF;

    SELECT string_agg(c.oid::regclass::text, ', ') INTO Violations
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND n.nspname NOT LIKE 'pg_%' AND n.nspname NOT IN ('information_schema', 'hdb_catalog', 'hdb_views')
      AND (has_table_privilege(ApiUser, c.oid, 'TRIGGER')
           OR has_table_privilege(ApiUser, c.oid, 'TRUNCATE')
           OR has_table_privilege(ApiUser, c.oid, 'REFERENCES'));
    IF Violations IS NOT NULL THEN
        RAISE EXCEPTION '% has TRIGGER, TRUNCATE or REFERENCES on %', ApiUser, Violations;
    END IF;

    SELECT string_agg(p.oid::regprocedure::text, ', ') INTO Violations
    FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
    WHERE pg_get_userbyid(p.proowner) = ApiUser AND n.nspname NOT IN ('hdb_catalog', 'hdb_views');
    IF Violations IS NOT NULL THEN
        RAISE EXCEPTION '% owns functions outside hdb_catalog: %', ApiUser, Violations;
    END IF;

    SELECT string_agg(t.tgname || ' on ' || t.tgrelid::regclass::text, ', ') INTO Violations
    FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid
    WHERE NOT t.tgisinternal AND pg_get_userbyid(p.proowner) = ApiUser;
    IF Violations IS NOT NULL THEN
        RAISE EXCEPTION 'triggers run functions of %: %', ApiUser, Violations;
    END IF;

    -- what Hasura needs is still there
    -- (a privilege list in has_table_privilege means any of them, so each is checked alone)
    IF NOT (has_table_privilege(ApiUser, 'public.txt', 'SELECT')
            AND has_table_privilege(ApiUser, 'public.txt', 'INSERT')
            AND has_table_privilege(ApiUser, 'public.txt', 'UPDATE')
            AND has_table_privilege(ApiUser, 'public.txt', 'DELETE')
            AND has_schema_privilege(ApiUser, 'hdb_catalog', 'CREATE')) THEN
        RAISE EXCEPTION '% lacks the row rights on public.txt or CREATE in its schema hdb_catalog', ApiUser;
    END IF;
END
$$;
