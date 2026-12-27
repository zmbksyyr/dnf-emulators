-- 快捷栏保留六格。消耗品可整组放入，具体叠放上限及纹章单件规则由物品定义校验。
CREATE TABLE character_items_v2(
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
        (container = 10 AND slot < 6)
    )),
    metadata TEXT NOT NULL,
    durability INTEGER CHECK(durability BETWEEN 0 AND 65535),
    sort_locked INTEGER NOT NULL DEFAULT 0 CHECK(sort_locked IN (0,1)),
    trade_lock_until INTEGER CHECK(trade_lock_until >= 0),
    PRIMARY KEY(character_id, origin_character, id),
    UNIQUE(character_id, container, slot)
);

INSERT INTO character_items_v2
SELECT character_id, origin_character, id, template, quantity, container, slot,
       metadata, durability, sort_locked, trade_lock_until
FROM character_items;
DROP TABLE character_items;
ALTER TABLE character_items_v2 RENAME TO character_items;

PRAGMA user_version = 2;
