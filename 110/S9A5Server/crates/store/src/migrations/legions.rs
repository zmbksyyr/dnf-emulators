pub(super) const MIGRATION: &str = "CREATE TABLE island_runs(character_id INTEGER PRIMARY KEY REFERENCES characters(id),state TEXT NOT NULL);PRAGMA user_version=2;";
