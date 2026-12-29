#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteSpecialDungeonStore
{
    private const string SpecialTerminalDdlR262 = """
        CREATE TABLE IF NOT EXISTS cn110_special_terminal_r262(
          run_id TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          content TEXT NOT NULL CHECK(content IN('final-trial','ember-resistance','world-boss-infection')),
          rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),
          dungeon INTEGER NOT NULL CHECK(dungeon>0),
          difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
          practice INTEGER NOT NULL CHECK(practice IN(0,1)),
          outcome INTEGER NOT NULL CHECK(outcome BETWEEN 0 AND 3),
          room INTEGER NOT NULL CHECK(room>=0), layer INTEGER NOT NULL CHECK(layer>=-1),
          stage INTEGER NOT NULL CHECK(stage>=0), revives INTEGER NOT NULL CHECK(revives BETWEEN 0 AND 64),
          deadline_ms INTEGER NOT NULL, frozen_at_ms INTEGER NOT NULL CHECK(frozen_at_ms>0),
          delivered INTEGER NOT NULL CHECK(delivered IN(0,1)));
        CREATE INDEX IF NOT EXISTS ix_cn110_special_terminal_r262_owner
          ON cn110_special_terminal_r262(account_id,character_id,delivered,frozen_at_ms);
        """;

    public sealed record SpecialTerminalR262(
        string RunId, long Account, long Character, string Content, string RulesHash,
        uint Dungeon, byte Difficulty, bool Practice, int Outcome, int Room, int Layer,
        int Stage, int Revives, long DeadlineMs, long FrozenAtMs, bool Delivered);

    public void SaveSpecialTerminalR262(SpecialTerminalR262 value)
    {
        ValidateSpecialTerminalR262(value);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        EnsureSpecialTerminalR262(db, tx);
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO cn110_special_terminal_r262(
              run_id,account_id,character_id,content,rules_hash,dungeon,difficulty,practice,
              outcome,room,layer,stage,revives,deadline_ms,frozen_at_ms,delivered)
            VALUES($run,$account,$character,$content,$rules,$dungeon,$difficulty,$practice,
              $outcome,$room,$layer,$stage,$revives,$deadline,$frozen,$delivered)
            ON CONFLICT(run_id) DO UPDATE SET delivered=MAX(delivered,excluded.delivered)
            WHERE account_id=excluded.account_id AND character_id=excluded.character_id
              AND content=excluded.content AND rules_hash=excluded.rules_hash
              AND dungeon=excluded.dungeon AND difficulty=excluded.difficulty AND practice=excluded.practice
              AND outcome=excluded.outcome AND room=excluded.room AND layer=excluded.layer
              AND stage=excluded.stage AND revives=excluded.revives
              AND deadline_ms=excluded.deadline_ms AND frozen_at_ms=excluded.frozen_at_ms
            RETURNING run_id;
            """;
        BindSpecialTerminalR262(command, value);
        object? saved = command.ExecuteScalar();
        if (!string.Equals(saved as string, value.RunId, StringComparison.Ordinal))
            throw new InvalidDataException("Special terminal receipt diverged");
        tx.Commit();
    }

    public SpecialTerminalR262? PendingSpecialTerminalR262(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        EnsureSpecialTerminalR262(db, null);
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT run_id,content,rules_hash,dungeon,difficulty,practice,outcome,room,layer,
                   stage,revives,deadline_ms,frozen_at_ms
            FROM cn110_special_terminal_r262
            WHERE account_id=$account AND character_id=$character AND delivered=0
            ORDER BY frozen_at_ms,run_id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader row = command.ExecuteReader();
        if (!row.Read()) return null;
        var result = new SpecialTerminalR262(
            row.GetString(0), account, character, row.GetString(1), row.GetString(2),
            checked((uint)row.GetInt64(3)), checked((byte)row.GetInt32(4)), row.GetInt32(5) != 0,
            row.GetInt32(6), row.GetInt32(7), row.GetInt32(8), row.GetInt32(9), row.GetInt32(10),
            row.GetInt64(11), row.GetInt64(12), false);
        ValidateSpecialTerminalR262(result);
        return result;
    }

    public bool AcknowledgeSpecialTerminalR262(long account, long character, string runId)
    {
        using SqliteConnection db = factory.Open();
        EnsureSpecialTerminalR262(db, null);
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            UPDATE cn110_special_terminal_r262 SET delivered=1
            WHERE run_id=$run AND account_id=$account AND character_id=$character AND delivered=0;
            """;
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        return command.ExecuteNonQuery() is 0 or 1;
    }

    private static void ValidateSpecialTerminalR262(SpecialTerminalR262 value)
    {
        if (!Guid.TryParseExact(value.RunId, "N", out Guid id) || id == Guid.Empty ||
            value.Account <= 0 || value.Character <= 0 || value.Dungeon == 0 ||
            value.Content is not ("final-trial" or "ember-resistance" or "world-boss-infection") ||
            value.RulesHash.Length != 64 || value.Outcome is < 0 or > 3 ||
            value.Room < 0 || value.Layer < -1 || value.Stage < 0 || value.Revives is < 0 or > 64 ||
            value.FrozenAtMs <= 0)
            throw new ArgumentException("Invalid R262 special terminal receipt");
    }

    private static void BindSpecialTerminalR262(SqliteCommand command, SpecialTerminalR262 value)
    {
        command.Parameters.AddWithValue("$run", value.RunId);
        command.Parameters.AddWithValue("$account", value.Account);
        command.Parameters.AddWithValue("$character", value.Character);
        command.Parameters.AddWithValue("$content", value.Content);
        command.Parameters.AddWithValue("$rules", value.RulesHash);
        command.Parameters.AddWithValue("$dungeon", value.Dungeon);
        command.Parameters.AddWithValue("$difficulty", value.Difficulty);
        command.Parameters.AddWithValue("$practice", value.Practice ? 1 : 0);
        command.Parameters.AddWithValue("$outcome", value.Outcome);
        command.Parameters.AddWithValue("$room", value.Room);
        command.Parameters.AddWithValue("$layer", value.Layer);
        command.Parameters.AddWithValue("$stage", value.Stage);
        command.Parameters.AddWithValue("$revives", value.Revives);
        command.Parameters.AddWithValue("$deadline", value.DeadlineMs);
        command.Parameters.AddWithValue("$frozen", value.FrozenAtMs);
        command.Parameters.AddWithValue("$delivered", value.Delivered ? 1 : 0);
    }

    private static void EnsureSpecialTerminalR262(SqliteConnection db, SqliteTransaction? tx)
    {
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = SpecialTerminalDdlR262;
        command.ExecuteNonQuery();
    }
}
