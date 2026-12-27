#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110AdventureTerminalStoreR278(SqliteConnectionFactory factory)
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_adventure_terminal_r278(
          run_id TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          kind TEXT NOT NULL CHECK(kind IN('ordinary','paid')),
          rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),
          dungeon INTEGER NOT NULL CHECK(dungeon>0), difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 255),
          outcome INTEGER NOT NULL CHECK(outcome IN(1,2)), disposition INTEGER NOT NULL CHECK(disposition IN(0,1)),
          room INTEGER NOT NULL CHECK(room>=0), layer INTEGER NOT NULL CHECK(layer>=-1),
          created_at_ms INTEGER NOT NULL CHECK(created_at_ms>0), delivered INTEGER NOT NULL CHECK(delivered IN(0,1)));
        CREATE INDEX IF NOT EXISTS ix_cn110_adventure_terminal_r278_owner
          ON cn110_adventure_terminal_r278(account_id,character_id,delivered,created_at_ms);
        """;

    public sealed record Receipt(
        string RunId, long Account, long Character, string Kind, string RulesHash,
        uint Dungeon, byte Difficulty, int Outcome, int Disposition,
        int Room, int Layer, long CreatedAtMs, bool Delivered);

    public void Save(Receipt value)
    {
        Validate(value);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        Ensure(db, tx);
        using SqliteCommand command = Command(db, tx, """
            INSERT INTO cn110_adventure_terminal_r278(
              run_id,account_id,character_id,kind,rules_hash,dungeon,difficulty,outcome,
              disposition,room,layer,created_at_ms,delivered)
            VALUES($run,$account,$character,$kind,$rules,$dungeon,$difficulty,$outcome,
              $disposition,$room,$layer,$created,$delivered)
            ON CONFLICT(run_id) DO UPDATE SET delivered=MAX(delivered,excluded.delivered)
            WHERE account_id=excluded.account_id AND character_id=excluded.character_id
              AND kind=excluded.kind AND rules_hash=excluded.rules_hash AND dungeon=excluded.dungeon
              AND difficulty=excluded.difficulty AND outcome=excluded.outcome
              AND disposition=excluded.disposition AND room=excluded.room AND layer=excluded.layer
              AND created_at_ms=excluded.created_at_ms
            RETURNING run_id;
            """);
        Bind(command, value);
        if (!string.Equals(command.ExecuteScalar() as string, value.RunId, StringComparison.Ordinal))
            throw new InvalidDataException("R278 adventure terminal receipt diverged");
        tx.Commit();
    }

    public Receipt? Pending(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            SELECT run_id,kind,rules_hash,dungeon,difficulty,outcome,disposition,room,layer,created_at_ms
            FROM cn110_adventure_terminal_r278
            WHERE account_id=$account AND character_id=$character AND delivered=0
            ORDER BY created_at_ms,run_id LIMIT 1;
            """);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader row = command.ExecuteReader();
        if (!row.Read()) return null;
        var result = new Receipt(
            row.GetString(0), account, character, row.GetString(1), row.GetString(2),
            checked((uint)row.GetInt64(3)), checked((byte)row.GetInt32(4)), row.GetInt32(5),
            row.GetInt32(6), row.GetInt32(7), row.GetInt32(8), row.GetInt64(9), false);
        Validate(result);
        return result;
    }

    public bool Acknowledge(long account, long character, string runId)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = Command(db, null, """
            UPDATE cn110_adventure_terminal_r278 SET delivered=1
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
            value.Account <= 0 || value.Character <= 0 || value.Kind is not ("ordinary" or "paid") ||
            value.RulesHash.Length != 64 || value.Dungeon == 0 || value.Outcome is not (1 or 2) ||
            value.Disposition is < 0 or > 1 || value.Room < 0 || value.Layer < -1 || value.CreatedAtMs <= 0)
            throw new ArgumentException("Invalid R278 adventure terminal receipt");
    }

    private static void Bind(SqliteCommand command, Receipt value)
    {
        command.Parameters.AddWithValue("$run", value.RunId);
        command.Parameters.AddWithValue("$account", value.Account);
        command.Parameters.AddWithValue("$character", value.Character);
        command.Parameters.AddWithValue("$kind", value.Kind);
        command.Parameters.AddWithValue("$rules", value.RulesHash);
        command.Parameters.AddWithValue("$dungeon", (long)value.Dungeon);
        command.Parameters.AddWithValue("$difficulty", value.Difficulty);
        command.Parameters.AddWithValue("$outcome", value.Outcome);
        command.Parameters.AddWithValue("$disposition", value.Disposition);
        command.Parameters.AddWithValue("$room", value.Room);
        command.Parameters.AddWithValue("$layer", value.Layer);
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
