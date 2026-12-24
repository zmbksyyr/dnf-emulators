-- >>> [115US-NEW:activity-core] P2 crystal ledger (D-39, observation only)
CREATE TABLE IF NOT EXISTS crystal_ledger (
 id          INTEGER PRIMARY KEY AUTOINCREMENT,
 account_id  BIGINT  NOT NULL,
 tier        TEXT    NOT NULL CHECK(tier IN ('t1','t2','t3','t4')),
 template    INTEGER NOT NULL,
 direction   TEXT    NOT NULL CHECK(direction IN ('grant','spend')),
 amount      INTEGER NOT NULL CHECK(amount>0),
 source      TEXT    NOT NULL,
 week_key    TEXT    NOT NULL,
 ref         TEXT    NOT NULL DEFAULT '',
 created_at  TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_crystal_ledger_account_week
 ON crystal_ledger(account_id, week_key);
CREATE INDEX IF NOT EXISTS idx_crystal_ledger_week
 ON crystal_ledger(week_key);
-- <<< [115US-NEW:activity-core]