using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110OrdinaryTime(byte Difficulty, long Milliseconds)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE character_dungeon_run_time(
            character_id INTEGER NOT NULL,run_id TEXT NOT NULL,
            difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
            milliseconds INTEGER NOT NULL CHECK(milliseconds BETWEEN 1 AND 2147483647),
            best_milliseconds INTEGER NOT NULL CHECK(best_milliseconds BETWEEN 1 AND milliseconds),
            PRIMARY KEY(character_id,run_id),
            FOREIGN KEY(character_id,run_id) REFERENCES character_dungeon_run(character_id,run_id) ON DELETE CASCADE);
            CREATE TABLE character_dungeon_best_time(
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0),difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
            milliseconds INTEGER NOT NULL CHECK(milliseconds BETWEEN 1 AND 2147483647),
            PRIMARY KEY(character_id,dungeon_id,difficulty));
            """;
        cmd.ExecuteNonQuery();
    }

    internal void Save(SqliteCommand settlement)
    {
        settlement.Parameters.AddWithValue("$difficulty", Difficulty);
        settlement.Parameters.AddWithValue("$ms", Milliseconds);
        settlement.CommandText = """
            INSERT INTO character_dungeon_best_time(character_id,dungeon_id,difficulty,milliseconds)
            VALUES($c,$d,$difficulty,$ms)
            ON CONFLICT(character_id,dungeon_id,difficulty) DO UPDATE SET milliseconds=excluded.milliseconds
            WHERE excluded.milliseconds < character_dungeon_best_time.milliseconds;
            INSERT INTO character_dungeon_run_time(character_id,run_id,difficulty,milliseconds,best_milliseconds)
            SELECT $c,$r,$difficulty,$ms,milliseconds FROM character_dungeon_best_time
            WHERE character_id=$c AND dungeon_id=$d AND difficulty=$difficulty;
            """;
        settlement.ExecuteNonQuery();
    }
}
