#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110OrdinaryTerminalStoreR270(SqliteConnectionFactory factory)
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_ordinary_terminal_r270(
          run_id TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          kind TEXT NOT NULL CHECK(kind IN('boost-up','tournament','quest')),
          rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),
          dungeon INTEGER NOT NULL CHECK(dungeon>0), difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
          quest INTEGER NOT NULL, outcome INTEGER NOT NULL CHECK(outcome BETWEEN 0 AND 2),
          room INTEGER NOT NULL CHECK(room>=0), layer INTEGER NOT NULL CHECK(layer>=-1),
          progress INTEGER NOT NULL CHECK(progress>=0), created_at_ms INTEGER NOT NULL CHECK(created_at_ms>0),
          delivered INTEGER NOT NULL CHECK(delivered IN(0,1)));
        CREATE INDEX IF NOT EXISTS ix_cn110_ordinary_terminal_r270_owner
          ON cn110_ordinary_terminal_r270(account_id,character_id,delivered,created_at_ms);
        """;

    public sealed record Receipt(
        string RunId, long Account, long Character, string Kind, string RulesHash,
        uint Dungeon, byte Difficulty, uint Quest, int Outcome, int Room, int Layer,
        int Progress, long CreatedAtMs, bool Delivered);

    public void Save(Receipt value)
    {
        Validate(value);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        Ensure(db, tx);
        using SqliteCommand command = Command(db, tx, """
            INSERT INTO cn110_ordinary_terminal_r270(
              run_id,account_id,character_id,kind,rules_hash,dungeon,difficulty,quest,outcome,
              room,layer,progress,created_at_ms,delivered)
            VALUES($run,$account,$character,$kind,$rules,$dungeon,$difficulty,$quest,$outcome,
              $room,$layer,$progress,$created,$delivered)
            ON CONFLICT(run_id) DO UPDATE SET delivered=MAX(delivered,excluded.delivered)
            WHERE account_id=excluded.account_id AND character_id=excluded.character_id
              AND kind=excluded.kind AND rules_hash=excluded.rules_hash AND dungeon=excluded.dungeon
              AND difficulty=excluded.difficulty AND quest=excluded.quest AND outcome=excluded.outcome
              AND room=excluded.room AND layer=excluded.layer AND progress=excluded.progress
              AND created_at_ms=excluded.created_at_ms
            RETURNING run_id;
            """);
        Bind(command, value);
        if (!string.Equals(command.ExecuteScalar() as string, value.RunId, StringComparison.Ordinal))
            throw new InvalidDataException("R270 ordinary terminal receipt diverged");
        tx.Commit();
    }

    public Receipt? Pending(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            SELECT run_id,kind,rules_hash,dungeon,difficulty,quest,outcome,room,layer,progress,created_at_ms
            FROM cn110_ordinary_terminal_r270
            WHERE account_id=$account AND character_id=$character AND delivered=0
            ORDER BY created_at_ms,run_id LIMIT 1;
            """);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader row = command.ExecuteReader();
        if (!row.Read()) return null;
        var result = new Receipt(
            row.GetString(0), account, character, row.GetString(1), row.GetString(2),
            checked((uint)row.GetInt64(3)), checked((byte)row.GetInt32(4)), checked((uint)row.GetInt64(5)),
            row.GetInt32(6), row.GetInt32(7), row.GetInt32(8), row.GetInt32(9), row.GetInt64(10), false);
        Validate(result);
        return result;
    }

    public bool Acknowledge(long account, long character, string runId)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            UPDATE cn110_ordinary_terminal_r270 SET delivered=1
            WHERE run_id=$run AND account_id=$account AND character_id=$character AND delivered=0;
            """);
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        return command.ExecuteNonQuery() is 0 or 1;
    }

    private static void Validate(Receipt value)
    {
        if (!Guid.TryParseExact(value.RunId, "N", out Guid id) || id == Guid.Empty ||
            value.Account <= 0 || value.Character <= 0 ||
            value.Kind is not ("boost-up" or "tournament" or "quest") ||
            value.RulesHash.Length != 64 || value.Dungeon == 0 ||
            value.Outcome is < 0 or > 2 || value.Room < 0 || value.Layer < -1 ||
            value.Progress < 0 || value.CreatedAtMs <= 0)
            throw new ArgumentException("Invalid R270 ordinary terminal receipt");
    }

    private static void Bind(SqliteCommand command, Receipt value)
    {
        command.Parameters.AddWithValue("$run", value.RunId);
        command.Parameters.AddWithValue("$account", value.Account);
        command.Parameters.AddWithValue("$character", value.Character);
        command.Parameters.AddWithValue("$kind", value.Kind);
        command.Parameters.AddWithValue("$rules", value.RulesHash);
        command.Parameters.AddWithValue("$dungeon", value.Dungeon);
        command.Parameters.AddWithValue("$difficulty", value.Difficulty);
        command.Parameters.AddWithValue("$quest", (long)value.Quest);
        command.Parameters.AddWithValue("$outcome", value.Outcome);
        command.Parameters.AddWithValue("$room", value.Room);
        command.Parameters.AddWithValue("$layer", value.Layer);
        command.Parameters.AddWithValue("$progress", value.Progress);
        command.Parameters.AddWithValue("$created", value.CreatedAtMs);
        command.Parameters.AddWithValue("$delivered", value.Delivered ? 1 : 0);
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql)
    {
        SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private static void Ensure(SqliteConnection db, SqliteTransaction? tx)
    {
        using SqliteCommand command = Command(db, tx, Ddl);
        command.ExecuteNonQuery();
    }
}
