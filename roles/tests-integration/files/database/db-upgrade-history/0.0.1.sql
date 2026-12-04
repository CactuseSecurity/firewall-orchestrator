-- synthetic upgrade script of test-db-upgrade-history.yml: older than every release and never recorded,
-- so a missed script; only creates a marker table that the test removes again
CREATE TABLE IF NOT EXISTS public.fwo_test_db_upgrade_marker (id int);
