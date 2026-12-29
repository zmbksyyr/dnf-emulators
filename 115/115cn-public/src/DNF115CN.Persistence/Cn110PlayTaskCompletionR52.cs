#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    // A special-content result can be presented more than once after reconnect.
    // Keep the receipt and the task increment in the same transaction.
    public const string CompletionDdl = """
        CREATE TABLE IF NOT EXISTS cn110_play_completion_r52(
          receipt TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          content TEXT NOT NULL,
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0));
        """;

    public bool RecordContentClear(long account, long character, string content, string run)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 48 ||
            string.IsNullOrWhiteSpace(run) || run.Length > 128)
            throw new ArgumentException("Invalid play completion receipt");

        string receipt = $"{content}:{account}:{character}:{run}";
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$receipt", receipt);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$content", content);
        q.Parameters.AddWithValue("$now", clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText = """
            INSERT OR IGNORE INTO cn110_play_completion_r52(receipt,account_id,character_id,content,recorded_at)
            SELECT $receipt,$account,$character,$content,$now
            WHERE EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character);
            """;
        if (q.ExecuteNonQuery() != 1)
            return false;
        Record(db, tx, account, character, PlayGoalR28.Clear);
        tx.Commit();
        return true;
    }
}
