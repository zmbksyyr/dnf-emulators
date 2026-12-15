pub(super) const MIGRATION: &str = "
CREATE TABLE solo_drop_receipts(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    run_id BLOB NOT NULL CHECK(length(run_id)=8),
    ground_key INTEGER NOT NULL CHECK(ground_key>0),
    PRIMARY KEY(character_id,run_id,ground_key)
);
PRAGMA user_version = 7;
";

pub(super) const CHECKPOINT_MIGRATION: &str = "
CREATE TABLE solo_runs(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    state TEXT NOT NULL
);
PRAGMA user_version = 24;
";

pub(super) const ROUTE_MIGRATION: &str = "
CREATE TABLE solo_route_runs(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0),
    state TEXT NOT NULL,
    PRIMARY KEY(character_id,dungeon_id)
);
INSERT INTO solo_route_runs
SELECT character_id, json_extract(state,'$.dungeon'), state FROM solo_runs;
DROP TABLE solo_runs;
ALTER TABLE solo_route_runs RENAME TO solo_runs;
PRAGMA user_version = 25;
";
