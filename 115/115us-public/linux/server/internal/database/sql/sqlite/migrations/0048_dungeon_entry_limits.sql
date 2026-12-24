-- >>> [115US-NEW:activity-core] dungeon entry limits (UTC+8 day/week)
-- Server-side entry counters for dungeons that the source cannot limit: the
-- DungeonDefinition has no clear-count field and `[clear count]` is never
-- parsed, so a "[no fatigue] + no ticket" dungeon is infinitely farmable.
-- The limits themselves are policy (configs/dungeon_unlocks.json entry_limits);
-- this table only keeps the per-character counters. Period keys come from
-- crystal.DayKey / crystal.WeekKey, i.e. the same UTC+8 calendar as the
-- crystal ledger. One row per character + dungeon + period kind + period key.
CREATE TABLE IF NOT EXISTS character_dungeon_entries (
    character_id BIGINT  NOT NULL,
    dungeon_id   INTEGER NOT NULL,
    period_type  INTEGER NOT NULL CHECK (period_type IN (1, 2)),
    period_key   TEXT    NOT NULL,
    used         INTEGER NOT NULL DEFAULT 0 CHECK (used >= 0),
    updated_at   TEXT    NOT NULL,
    PRIMARY KEY (character_id, dungeon_id, period_type, period_key)
);
-- <<< [115US-NEW:activity-core]
