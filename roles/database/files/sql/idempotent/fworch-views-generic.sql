-- Views of the generic (non-firewall) recertification, tables in roles/database/files/sql/creation/fworch-create-tables-generic.sql.
-- New columns go at the end, as CREATE OR REPLACE VIEW can only append columns to an existing view.

-- The latest recertification decision per item. A decision applies to the item (management and uid) across its
-- versions, so readers need this one row per item instead of the whole append-only history.
-- The management and uid come first, so a filter on them is applied before the rows are reduced to one per item.
CREATE OR REPLACE VIEW generic.latest_recertification AS
    SELECT DISTINCT ON (item.mgm_id, item.item_uid)
        item.mgm_id,
        item.item_uid,
        decision.id,
        decision.config_item_id,
        decision.owner_id,
        decision.user_dn,
        decision.recertified,
        decision.recert_date,
        decision.comment,
        decision.owner_recert_id
    FROM generic.recertification decision
    JOIN generic.config_item item ON item.id = decision.config_item_id
    ORDER BY item.mgm_id, item.item_uid, decision.recert_date DESC, decision.id DESC;

-- The owner responsibles that may recertify generic config items: each with its owner and the generic device types
-- its active, recertifying responsible type allows. The JWT claim x-hasura-generic-recert-responsibles carries the ids
-- of the user's rows, so the device types are scoped per owner and not merged over all owners of the user.
CREATE OR REPLACE VIEW generic.recert_responsible_dev_type AS
    SELECT
        responsible.id AS owner_responsible_id,
        responsible.owner_id,
        responsible.dn,
        mapping.dev_typ_id
    FROM owner_responsible responsible
    JOIN owner_responsible_type responsible_type ON responsible_type.id = responsible.responsible_type
    JOIN generic.responsible_type_dev_type mapping ON mapping.owner_responsible_type_id = responsible_type.id
    WHERE responsible_type.active AND responsible_type.allow_recertification;

-- The owner responsibles that may recertify a config item: responsibles of the item's owner whose responsible type
-- allows the device type of the item's management. The Hasura insert check of generic.recertification needs one of
-- them in the user's claim.
CREATE OR REPLACE VIEW generic.config_item_recert_responsible AS
    SELECT
        item.id AS config_item_id,
        scope.owner_responsible_id
    FROM generic.config_item item
    JOIN management ON management.mgm_id = item.mgm_id
    JOIN generic.recert_responsible_dev_type scope
        ON scope.owner_id = item.owner_id AND scope.dev_typ_id = management.dev_typ_id;
