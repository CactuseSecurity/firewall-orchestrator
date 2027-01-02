-- icon of a workflow state: 'Automatic' derives it from the external states and the state matrix; any other
-- value is the icon chosen in the state definitions
ALTER TABLE request.state ADD COLUMN IF NOT EXISTS icon_type VARCHAR NOT NULL DEFAULT 'Automatic';
