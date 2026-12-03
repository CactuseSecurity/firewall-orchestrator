-- Installer bookkeeping of applied upgrade scripts and installer runs (#5838).
-- The installer already creates both tables from sql/creation/fworch-create-tables-installer.sql before it selects the
-- upgrade scripts, so that it can record scripts older than this one; this script keeps the upgrade path complete.
-- Keep in sync with fworch-create-tables-installer.sql.

CREATE TABLE IF NOT EXISTS public.db_upgrade_history (
    script_version Varchar PRIMARY KEY,
    applied_at Timestamptz NOT NULL DEFAULT now(),
    product_version Varchar NOT NULL,
    source Varchar NOT NULL
        CONSTRAINT db_upgrade_history_source_valid CHECK (source IN ('executed', 'fresh_install', 'baseline', 'skipped')),
    script_hash Varchar
);
ALTER TABLE public.db_upgrade_history
    ADD COLUMN IF NOT EXISTS script_hash Varchar,
    DROP CONSTRAINT IF EXISTS db_upgrade_history_source_valid,
    ADD CONSTRAINT db_upgrade_history_source_valid CHECK (source IN ('executed', 'fresh_install', 'baseline', 'skipped'));

CREATE TABLE IF NOT EXISTS public.installation_history (
    id SERIAL PRIMARY KEY,
    installed_at Timestamptz NOT NULL DEFAULT now(),
    product_version Varchar NOT NULL,
    installation_mode Varchar NOT NULL
        CONSTRAINT installation_history_mode_valid CHECK (installation_mode IN ('new', 'upgrade', 'tracking_start'))
);
