#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110WorldBossResultStoreR192(SqliteConnectionFactory factory)
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_world_boss_result_r192(
            run_id TEXT PRIMARY KEY,
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            dungeon INTEGER NOT NULL CHECK(dungeon>0),
            mode INTEGER NOT NULL CHECK(mode BETWEEN 0 AND 255),
            practice INTEGER NOT NULL CHECK(practice IN(0,1)),
            elapsed_ms INTEGER NOT NULL CHECK(elapsed_ms>=0),
            remaining_ms INTEGER NOT NULL CHECK(remaining_ms>=0),
            revives INTEGER NOT NULL CHECK(revives BETWEEN 0 AND 64),
            outcome INTEGER NOT NULL CHECK(outcome BETWEEN 0 AND 3),
            completed_at_ms INTEGER NOT NULL CHECK(completed_at_ms>0));
        CREATE INDEX IF NOT EXISTS ix_cn110_world_boss_result_r192_owner
          ON cn110_world_boss_result_r192(account_id,character_id,completed_at_ms DESC);
        """;

    public sealed record Result(
        string RunId,
        long Account,
        long Character,
        uint Dungeon,
        int Mode,
        bool Practice,
        long ElapsedMs,
        long RemainingMs,
        int Revives,
        int Outcome,
        long CompletedAtMs);

    public Result Save(Result result)
    {
        Validate(result);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        Ensure(db, tx);
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO cn110_world_boss_result_r192(
              run_id,account_id,character_id,dungeon,mode,practice,elapsed_ms,remaining_ms,revives,outcome,completed_at_ms)
            VALUES($run,$account,$character,$dungeon,$mode,$practice,$elapsed,$remaining,$revives,$outcome,$completed)
            ON CONFLICT(run_id) DO UPDATE SET run_id=excluded.run_id
            WHERE account_id=excluded.account_id AND character_id=excluded.character_id
              AND dungeon=excluded.dungeon AND mode=excluded.mode AND practice=excluded.practice
              AND elapsed_ms=excluded.elapsed_ms AND remaining_ms=excluded.remaining_ms
              AND revives=excluded.revives AND outcome=excluded.outcome
              AND completed_at_ms=excluded.completed_at_ms
            RETURNING account_id,character_id,dungeon,mode,practice,elapsed_ms,remaining_ms,revives,outcome,completed_at_ms;
            """;
        Bind(command, result);
        using SqliteDataReader row = command.ExecuteReader();
        if (!row.Read()) throw new InvalidOperationException("World-boss result was not persisted");
        var saved = new Result(
            result.RunId,
            row.GetInt64(0),
            row.GetInt64(1),
            checked((uint)row.GetInt64(2)),
            row.GetInt32(3),
            row.GetInt32(4) != 0,
            row.GetInt64(5),
            row.GetInt64(6),
            row.GetInt32(7),
            row.GetInt32(8),
            row.GetInt64(9));
        if (saved != result) throw new InvalidDataException("World-boss result receipt diverged");
        tx.Commit();
        return saved;
    }

    public Result? Latest(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        Ensure(db, null);
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT run_id,dungeon,mode,practice,elapsed_ms,remaining_ms,revives,outcome,completed_at_ms
            FROM cn110_world_boss_result_r192
            WHERE account_id=$account AND character_id=$character
            ORDER BY completed_at_ms DESC,run_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader row = command.ExecuteReader();
        if (!row.Read()) return null;
        return new(
            row.GetString(0), account, character, checked((uint)row.GetInt64(1)), row.GetInt32(2),
            row.GetInt32(3) != 0, row.GetInt64(4), row.GetInt64(5), row.GetInt32(6), row.GetInt32(7), row.GetInt64(8));
    }

    public string? Describe(long account, long character)
    {
        Result? result = Latest(account, character);
        if (result == null) return null;
        string outcome = result.Outcome switch
        {
            0 => "完成",
            1 => "超时",
            2 => "失败",
            _ => "已结算"
        };
        return $"上次成绩：副本 {result.Dungeon}，模式 {result.Mode}，{outcome}，用时 {TimeSpan.FromMilliseconds(result.ElapsedMs):mm\\:ss}，剩余 {TimeSpan.FromMilliseconds(result.RemainingMs):mm\\:ss}，复活 {result.Revives} 次。";
    }

    private static void Validate(Result result)
    {
        if (!Guid.TryParseExact(result.RunId, "N", out Guid id) || id == Guid.Empty ||
            result.Account <= 0 || result.Character <= 0 || result.Dungeon == 0 ||
            result.Mode is < 0 or > 255 || result.ElapsedMs < 0 || result.RemainingMs < 0 ||
            result.Revives is < 0 or > 64 || result.Outcome is < 0 or > 3 || result.CompletedAtMs <= 0)
            throw new ArgumentException("Invalid world-boss result");
    }

    private static void Bind(SqliteCommand command, Result result)
    {
        command.Parameters.AddWithValue("$run", result.RunId);
        command.Parameters.AddWithValue("$account", result.Account);
        command.Parameters.AddWithValue("$character", result.Character);
        command.Parameters.AddWithValue("$dungeon", result.Dungeon);
        command.Parameters.AddWithValue("$mode", result.Mode);
        command.Parameters.AddWithValue("$practice", result.Practice ? 1 : 0);
        command.Parameters.AddWithValue("$elapsed", result.ElapsedMs);
        command.Parameters.AddWithValue("$remaining", result.RemainingMs);
        command.Parameters.AddWithValue("$revives", result.Revives);
        command.Parameters.AddWithValue("$outcome", result.Outcome);
        command.Parameters.AddWithValue("$completed", result.CompletedAtMs);
    }

    private static void Ensure(SqliteConnection db, SqliteTransaction? tx)
    {
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = Ddl;
        command.ExecuteNonQuery();
    }
}
