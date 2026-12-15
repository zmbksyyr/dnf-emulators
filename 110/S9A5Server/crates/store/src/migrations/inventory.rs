pub(super) const MIGRATION: &str = "
CREATE TABLE character_assets(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold >= 0),
    next_item_id INTEGER NOT NULL DEFAULT 1 CHECK(next_item_id > 0)
);
CREATE TABLE character_items(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 16)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
PRAGMA user_version = 3;
";

pub(super) const WAREHOUSE_MIGRATION: &str = "
CREATE TABLE character_items_v5(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 16) OR (container = 2 AND slot < 8)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v5 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v5 RENAME TO character_items;
PRAGMA user_version = 5;
";

pub(super) const AVATAR_MIGRATION: &str = "
CREATE TABLE character_items_v12(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 28) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v12 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v12 RENAME TO character_items;
PRAGMA user_version = 12;
";

pub(super) const PET_MIGRATION: &str = "
CREATE TABLE character_items_v13(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 32) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v13 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v13 RENAME TO character_items;
PRAGMA user_version = 13;
";

pub(super) const TALISMAN_MIGRATION: &str = "
CREATE TABLE character_items_v14(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 35) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v14 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v14 RENAME TO character_items;
PRAGMA user_version = 14;
";

pub(super) const RUNE_MIGRATION: &str = "
CREATE TABLE character_items_v15(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 35) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v15 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v15 RENAME TO character_items;
PRAGMA user_version = 15;
";

pub(super) const JADE_MIGRATION: &str = "
CREATE TABLE character_items_v16(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 35) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v16 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v16 RENAME TO character_items;
PRAGMA user_version = 16;
";

pub(super) const MEDAL_MIGRATION: &str = "
CREATE TABLE character_items_v17(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1))
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v17 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v17 RENAME TO character_items;
PRAGMA user_version = 17;
";

pub(super) const SHORTCUT_MIGRATION: &str = "
CREATE TABLE character_items_v18(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 64) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v18 SELECT character_id,id,template,quantity,container,slot,metadata FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v18 RENAME TO character_items;
PRAGMA user_version = 18;
";

pub(super) const DURABILITY_MIGRATION: &str = "
ALTER TABLE character_items ADD COLUMN durability INTEGER CHECK(durability BETWEEN 0 AND 65535);
PRAGMA user_version = 19;
";

pub(super) const BAG_PAGES_MIGRATION: &str = "
CREATE TABLE character_items_v20(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 176) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 8) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v20 SELECT character_id,id,template,quantity,container,slot,metadata,durability FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v20 RENAME TO character_items;
PRAGMA user_version = 20;
";

pub(super) const WAREHOUSE_CAPACITY_MIGRATION: &str = "
ALTER TABLE character_assets ADD COLUMN warehouse_capacity INTEGER NOT NULL DEFAULT 8
    CHECK(warehouse_capacity BETWEEN 8 AND 264 AND (warehouse_capacity - 8) % 16 = 0);
CREATE TABLE character_items_v21(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 176) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 264) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v21 SELECT character_id,id,template,quantity,container,slot,metadata,durability FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v21 RENAME TO character_items;
PRAGMA user_version = 21;
";

pub(super) const ACCOUNT_ITEMS_MIGRATION: &str = "
CREATE TABLE character_items_v23(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 176) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 264) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, origin_character, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v23
SELECT character_id,character_id,id,template,quantity,container,slot,metadata,durability FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v23 RENAME TO character_items;
CREATE TABLE account_warehouse_items(
    account_id INTEGER NOT NULL REFERENCES account_warehouse(account_id),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 239),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(account_id, origin_character, id),
    UNIQUE(account_id, slot)
);
PRAGMA user_version = 23;
";

pub(super) const QUEST_BAG_MIGRATION: &str = "
CREATE TABLE character_items_v26(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND slot < 232) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 264) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id, origin_character, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v26
SELECT character_id,origin_character,id,template,quantity,container,slot,metadata,durability FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v26 RENAME TO character_items;
PRAGMA user_version = 26;
";

pub(super) const COOLDOWN_MIGRATION: &str = "
ALTER TABLE character_assets ADD COLUMN item_cooldowns TEXT NOT NULL DEFAULT '{}';
PRAGMA user_version = 27;
";

pub(super) const SORT_LOCK_MIGRATION: &str = "
ALTER TABLE character_items ADD COLUMN sort_locked INTEGER NOT NULL DEFAULT 0 CHECK(sort_locked IN (0,1));
ALTER TABLE account_warehouse_items ADD COLUMN sort_locked INTEGER NOT NULL DEFAULT 0 CHECK(sort_locked IN (0,1));
PRAGMA user_version = 29;
";

pub(super) const TRADE_LOCK_MIGRATION: &str = "
ALTER TABLE character_items ADD COLUMN trade_lock_until INTEGER CHECK(trade_lock_until>=0);
ALTER TABLE account_warehouse_items ADD COLUMN trade_lock_until INTEGER CHECK(trade_lock_until>=0);
PRAGMA user_version = 31;
";

pub(super) const SHARED_MATERIAL_MIGRATION: &str = "
CREATE TABLE IF NOT EXISTS account_material_items(
    account_id INTEGER NOT NULL REFERENCES account_warehouse(account_id),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 363 AND 374),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id>0),
    template INTEGER NOT NULL CHECK(template>0),
    quantity INTEGER NOT NULL CHECK(quantity>0),
    metadata TEXT NOT NULL,
    PRIMARY KEY(account_id,slot),
    UNIQUE(account_id,origin_character,id)
);
PRAGMA user_version = 32;
";

pub(super) const EMBLEM_BAG_MIGRATION: &str = "
CREATE TABLE character_items_v34(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    container INTEGER NOT NULL,
    slot INTEGER NOT NULL CHECK(slot >= 0 AND (
        (container = 0 AND (slot < 232 OR slot BETWEEN 288 AND 359)) OR (container = 1 AND slot < 36) OR
        (container = 2 AND slot < 264) OR (container = 3 AND slot < 120) OR
        (container = 4 AND slot < 216) OR (container = 5 AND slot < 80) OR
        (container = 6 AND slot < 240) OR (container = 7 AND slot < 9 AND quantity = 1) OR
        (container = 8 AND slot < 209 AND quantity = 1) OR
        (container = 9 AND slot < 112 AND (slot >= 56 OR quantity = 1)) OR
        (container = 10 AND slot < 6 AND quantity = 1)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    sort_locked INTEGER NOT NULL DEFAULT 0 CHECK(sort_locked IN (0,1)),
    trade_lock_until INTEGER CHECK(trade_lock_until >= 0),
    PRIMARY KEY(character_id, origin_character, id),
    UNIQUE(character_id, container, slot)
);
INSERT INTO character_items_v34
SELECT character_id,origin_character,id,template,quantity,container,slot,metadata,durability,sort_locked,trade_lock_until
FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v34 RENAME TO character_items;
PRAGMA user_version = 34;
";
