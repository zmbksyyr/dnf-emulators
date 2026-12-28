-- >>> [115US-NEW:activity-core] v2 activity-side storage (P1)
-- Activity-side storage for the v2 loot loop (P1). Additive only: older
-- binaries ignore these tables, and the crystal_* columns are written only
-- when CRYSTAL_FORM=currency (the default stackable path reuses 3033..3036).
ALTER TABLE account_currency ADD COLUMN crystal_base BIGINT NOT NULL DEFAULT 0 CHECK(crystal_base>=0);
ALTER TABLE account_currency ADD COLUMN crystal_normal BIGINT NOT NULL DEFAULT 0 CHECK(crystal_normal>=0);
ALTER TABLE account_currency ADD COLUMN crystal_rare BIGINT NOT NULL DEFAULT 0 CHECK(crystal_rare>=0);
ALTER TABLE account_currency ADD COLUMN crystal_abyss BIGINT NOT NULL DEFAULT 0 CHECK(crystal_abyss>=0);

CREATE TABLE IF NOT EXISTS account_shop_limits (
 account_id  BIGINT  NOT NULL,
 shop_id     INTEGER NOT NULL,
 template    INTEGER NOT NULL,
 period_type INTEGER NOT NULL CHECK(period_type IN (1,2)),
 period_key  TEXT    NOT NULL,
 bought      INTEGER NOT NULL DEFAULT 0 CHECK(bought>=0),
 updated_at  TEXT    NOT NULL,
 PRIMARY KEY (account_id, shop_id, template, period_type, period_key)
);

CREATE TABLE IF NOT EXISTS character_vp_reset (
 character_id BIGINT  NOT NULL,
 period_key   TEXT    NOT NULL,
 used         INTEGER NOT NULL DEFAULT 0 CHECK(used>=0),
 updated_at   TEXT    NOT NULL,
 PRIMARY KEY (character_id, period_key)
);

CREATE TABLE IF NOT EXISTS activity_gift_claims (
 account_id BIGINT NOT NULL,
 gift_id    TEXT   NOT NULL,
 claimed_at TEXT   NOT NULL,
 PRIMARY KEY (account_id, gift_id)
);

CREATE TABLE IF NOT EXISTS shop_grant_ledger (
 character_id BIGINT  NOT NULL,
 template     INTEGER NOT NULL,
 remaining    INTEGER NOT NULL DEFAULT 0 CHECK(remaining>=0),
 updated_at   TEXT    NOT NULL,
 PRIMARY KEY (character_id, template)
);

CREATE TABLE IF NOT EXISTS character_dungeon_unlocks (
 character_id INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
 difficulty   INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 3),
 source_quest INTEGER NOT NULL DEFAULT 0,
 unlocked_at  INTEGER NOT NULL,
 PRIMARY KEY (character_id, difficulty)
);
-- <<< [115US-NEW:activity-core]
