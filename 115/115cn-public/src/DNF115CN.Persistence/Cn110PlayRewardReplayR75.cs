#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    public const string PlayRewardReplayDdlR75 = """
        CREATE TABLE IF NOT EXISTS cn110_play_reward_receipt_r75(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          period_kind INTEGER NOT NULL CHECK(period_kind IN (0,1)),
          period INTEGER NOT NULL,
          verb TEXT NOT NULL CHECK(length(verb) BETWEEN 1 AND 16),
          slot INTEGER NOT NULL,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,character_id,period_kind,period,verb,slot));
        """;

    private static bool TryReplayRewardR75(SqliteConnection db, SqliteTransaction tx,
        long account, long character, PlayTaskCommandR28 cmd, int day, int week,
        out (string Text, bool GoldChanged) receipt)
    {
        bool weekly = cmd.Verb == "weekly";
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_play_reward_receipt_r75
            WHERE account_id=$account AND character_id=$character
              AND period_kind=$kind AND period=$period AND verb=$verb AND slot=$slot;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$kind", weekly ? 1 : 0);
        q.Parameters.AddWithValue("$period", weekly ? week : day);
        q.Parameters.AddWithValue("$verb", cmd.Verb);
        q.Parameters.AddWithValue("$slot", cmd.Slot);
        if (q.ExecuteScalar() is string response)
        {
            receipt = (response, false);
            return true;
        }
        receipt = default;
        return false;
    }

    private static void SaveRewardReceiptR75(SqliteConnection db, SqliteTransaction tx,
        long account, long character, PlayTaskCommandR28 cmd, int day, int week,
        string response, long now)
    {
        bool weekly = cmd.Verb == "weekly";
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_play_reward_receipt_r75(
              account_id,character_id,period_kind,period,verb,slot,response,recorded_at)
            VALUES($account,$character,$kind,$period,$verb,$slot,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$kind", weekly ? 1 : 0);
        q.Parameters.AddWithValue("$period", weekly ? week : day);
        q.Parameters.AddWithValue("$verb", cmd.Verb);
        q.Parameters.AddWithValue("$slot", cmd.Slot);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Play reward receipt was not persisted");
    }
}
