-- >>> [115US-NEW:affix-value-pity] per-slot value reroll pity counter
-- One row per character + equipment instance + affix slot. The counter is the
-- number of consecutive value rerolls that missed the top tier; it must be
-- written in the same character transaction as the 181B equipment record, so a
-- restart can never reset the pity. item_uid is opaque to the database layer.
CREATE TABLE IF NOT EXISTS equipment_affix_meta (
    character_id BIGINT  NOT NULL,
    item_uid     TEXT    NOT NULL,
    slot_index   INTEGER NOT NULL CHECK (slot_index >= 0 AND slot_index < 4),
    value_pity   INTEGER NOT NULL DEFAULT 0 CHECK (value_pity >= 0),
    updated_at   TEXT    NOT NULL,
    PRIMARY KEY (character_id, item_uid, slot_index)
);
-- <<< [115US-NEW:affix-value-pity]
