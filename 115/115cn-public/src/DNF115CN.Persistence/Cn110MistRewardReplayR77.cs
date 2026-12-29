#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    public const string MistRewardReplayDdlR77 = """
        CREATE TABLE IF NOT EXISTS cn110_mist_reward_receipt_r77(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          week INTEGER NOT NULL,
          stage INTEGER NOT NULL CHECK(stage IN (40,60,80)),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,week,stage));
        """;

    private static bool TryReplayMistRewardR77(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int week, int stage, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_mist_reward_receipt_r77
            WHERE account_id=$account AND character_id=$character AND week=$week AND stage=$stage;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$week", week);
        q.Parameters.AddWithValue("$stage", stage);
        if (q.ExecuteScalar() is string found)
        {
            response = found;
            return true;
        }
        response = string.Empty;
        return false;
    }

    private static void SaveMistRewardReceiptR77(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int week, int stage, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_mist_reward_receipt_r77(
              account_id,character_id,week,stage,response,recorded_at)
            VALUES($account,$character,$week,$stage,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$week", week);
        q.Parameters.AddWithValue("$stage", stage);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Mist oath reward receipt was not persisted");
    }
}
