-- ticket prefix shown before the ticket ids, display only (#5884)
INSERT INTO config (config_key, config_value, config_user) VALUES ('reqTicketPrefix', 'FWOT', 0) ON CONFLICT DO NOTHING;

-- gateway clusters (#5884): a gateway may be a member of a cluster, which is then the target offered in workflows
ALTER TABLE device ADD COLUMN IF NOT EXISTS cluster_dev_id Integer;
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'public.device'::regclass AND conname = 'device_cluster_dev_id_device_dev_id_fkey'
    ) THEN
        ALTER TABLE device ADD CONSTRAINT device_cluster_dev_id_device_dev_id_fkey
            FOREIGN KEY (cluster_dev_id) REFERENCES device (dev_id) ON UPDATE RESTRICT ON DELETE SET NULL;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'public.device'::regclass AND conname = 'device_cluster_not_self'
    ) THEN
        ALTER TABLE device ADD CONSTRAINT device_cluster_not_self CHECK (cluster_dev_id IS NULL OR cluster_dev_id <> dev_id);
    END IF;
END $$;
CREATE INDEX IF NOT EXISTS idx_device_cluster_dev_id ON device (cluster_dev_id);
