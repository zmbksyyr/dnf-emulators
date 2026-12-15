pub(super) const ACCOUNT_WAREHOUSE_MIGRATION: &str = "
CREATE TABLE account_warehouse(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
    capacity INTEGER NOT NULL DEFAULT 0 CHECK(capacity BETWEEN 0 AND 240),
    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295),
    CHECK(capacity <> 0 OR gold = 0)
);
INSERT INTO account_warehouse(account_id) SELECT id FROM accounts;
PRAGMA user_version = 22;
";

pub(super) const REVIVAL_COIN_MIGRATION: &str = "
ALTER TABLE character_assets ADD COLUMN revival_coins INTEGER NOT NULL DEFAULT 0
    CHECK(revival_coins BETWEEN 0 AND 4294967295);
PRAGMA user_version = 35;
";
