-- 正式存档基线。由仓储统一管理事务、账号初始化与版本检查。
PRAGMA application_id = 0x53394135;

CREATE TABLE accounts(
    id INTEGER PRIMARY KEY
);

CREATE TABLE characters(
    id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 65535),
    account INTEGER NOT NULL REFERENCES accounts(id),
    slot INTEGER NOT NULL,
    state TEXT NOT NULL,
    revision INTEGER NOT NULL DEFAULT 0,
    imported INTEGER NOT NULL DEFAULT 0,
    UNIQUE(account, slot)
);

CREATE TABLE account_options(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    options BLOB NOT NULL CHECK(length(options)=510)
);

CREATE TABLE character_options(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    options BLOB NOT NULL CHECK(length(options)=1024)
);

CREATE TABLE account_quick_chat(
    account_id INTEGER NOT NULL REFERENCES accounts(id),
    slot INTEGER NOT NULL CHECK(slot IN (0,1)),
    content BLOB NOT NULL CHECK(length(content)=300),
    PRIMARY KEY(account_id,slot)
);

CREATE TABLE character_quick_chat(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    slot INTEGER NOT NULL CHECK(slot IN (0,1)),
    content BLOB NOT NULL CHECK(length(content)=300),
    PRIMARY KEY(character_id,slot)
);

CREATE TABLE character_progress(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    milestone_id INTEGER NOT NULL CHECK(milestone_id > 0),
    completed INTEGER NOT NULL CHECK(completed >= 0),
    claimed INTEGER NOT NULL CHECK(claimed IN (0,1)),
    accepted INTEGER NOT NULL DEFAULT 0 CHECK(accepted IN (0,1)),
    PRIMARY KEY(character_id, milestone_id)
);

CREATE TABLE character_assets(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold >= 0),
    next_item_id INTEGER NOT NULL DEFAULT 1 CHECK(next_item_id > 0),
    warehouse_capacity INTEGER NOT NULL DEFAULT 8
    CHECK(warehouse_capacity BETWEEN 8 AND 264 AND (warehouse_capacity - 8) % 16 = 0),
    item_cooldowns TEXT NOT NULL DEFAULT '{}',
    revival_coins INTEGER NOT NULL DEFAULT 0
    CHECK(revival_coins BETWEEN 0 AND 4294967295)
);

CREATE TABLE character_items(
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

CREATE TABLE account_warehouse(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
    capacity INTEGER NOT NULL DEFAULT 0 CHECK(capacity BETWEEN 0 AND 240),
    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295),
    CHECK(capacity <> 0 OR gold = 0)
);

CREATE TABLE account_warehouse_items(
    account_id INTEGER NOT NULL REFERENCES account_warehouse(account_id),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    id INTEGER NOT NULL CHECK(id > 0),
    template INTEGER NOT NULL CHECK(template > 0),
    quantity INTEGER NOT NULL CHECK(quantity > 0),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 239),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    sort_locked INTEGER NOT NULL DEFAULT 0 CHECK(sort_locked IN (0,1)),
    trade_lock_until INTEGER CHECK(trade_lock_until >= 0),
    PRIMARY KEY(account_id, origin_character, id),
    UNIQUE(account_id, slot)
);

CREATE TABLE account_material_items(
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

CREATE TABLE vendor_purchases(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    template INTEGER NOT NULL CHECK(template>0),
    used INTEGER NOT NULL CHECK(used>0),
    PRIMARY KEY(character_id,template)
);

CREATE TABLE scoped_vendor_purchases(
    scope INTEGER NOT NULL CHECK(scope IN (0,1)),
    owner INTEGER NOT NULL CHECK(owner>0),
    template INTEGER NOT NULL CHECK(template>0),
    period_type INTEGER NOT NULL CHECK(period_type IN (0,1,2)),
    period INTEGER NOT NULL,
    used INTEGER NOT NULL CHECK(used>0),
    PRIMARY KEY(scope,owner,template,period_type)
);

CREATE TABLE solo_runs(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0),
    state TEXT NOT NULL,
    PRIMARY KEY(character_id,dungeon_id)
);

CREATE TABLE solo_drop_receipts(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    run_id BLOB NOT NULL CHECK(length(run_id)=8),
    ground_key INTEGER NOT NULL CHECK(ground_key>0),
    PRIMARY KEY(character_id,run_id,ground_key)
);

CREATE TABLE island_runs(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    state TEXT NOT NULL
);

PRAGMA user_version = 1;
