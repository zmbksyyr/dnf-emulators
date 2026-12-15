pub(super) const MIGRATION: &str = "
CREATE TABLE character_progress(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    milestone_id INTEGER NOT NULL CHECK(milestone_id > 0),
    completed INTEGER NOT NULL CHECK(completed >= 0),
    claimed INTEGER NOT NULL CHECK(claimed IN (0,1)),
    PRIMARY KEY(character_id, milestone_id)
);
PRAGMA user_version = 4;
";

pub(super) const ACCEPTANCE_MIGRATION: &str = "
ALTER TABLE character_progress ADD COLUMN accepted INTEGER NOT NULL DEFAULT 0 CHECK(accepted IN (0,1));
PRAGMA user_version = 6;
";
