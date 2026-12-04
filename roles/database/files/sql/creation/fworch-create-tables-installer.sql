-- Bookkeeping of the installer (#5838), not tracked in Hasura: no API, UI or permission uses these tables.
-- Idempotent: runs on every fresh install and on every upgrade before the upgrade scripts are selected,
-- so that rows can be written for every script, including those older than the one introducing the tables.
-- Keep in sync with the upgrade script that introduced the tables (10.0.1.sql).

-- one row per upgrade script that is covered on this installation
CREATE TABLE IF NOT EXISTS public.db_upgrade_history (
    script_version Varchar PRIMARY KEY,          -- upgrade file name without .sql, e.g. '9.9.5'
    applied_at Timestamptz NOT NULL DEFAULT now(),
    product_version Varchar NOT NULL,            -- version being installed when the row was written
    -- skipped: a missed script the operator decided this installation does not need (only written by hand)
    source Varchar NOT NULL
        CONSTRAINT db_upgrade_history_source_valid CHECK (source IN ('executed', 'fresh_install', 'baseline', 'skipped')),
    -- sha256 of the raw bytes of the script file as recorded; an upgrade runs an older script again whose file changed
    -- NULL: not known (written by hand or before hashes were recorded), the next upgrade takes the hash of the file
    script_hash Varchar
);
-- installations that created the table before it had the column and allowed 'skipped', e.g. test installations of the
-- 10.0.1 development state; one statement, so that the constraint is never missing
ALTER TABLE public.db_upgrade_history
    ADD COLUMN IF NOT EXISTS script_hash Varchar,
    DROP CONSTRAINT IF EXISTS db_upgrade_history_source_valid,
    ADD CONSTRAINT db_upgrade_history_source_valid CHECK (source IN ('executed', 'fresh_install', 'baseline', 'skipped'));

-- one row per installer run (new or upgrade); the first row is the first installed version
CREATE TABLE IF NOT EXISTS public.installation_history (
    id SERIAL PRIMARY KEY,
    installed_at Timestamptz NOT NULL DEFAULT now(),
    product_version Varchar NOT NULL,
    installation_mode Varchar NOT NULL
        CONSTRAINT installation_history_mode_valid CHECK (installation_mode IN ('new', 'upgrade', 'tracking_start'))
);
