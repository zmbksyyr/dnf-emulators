using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110CommunityMailRowR900(string Kind, int Stage, string Request);

public sealed record Cn110CommunityMailBatchR900(
    long Account,
    IReadOnlyList<Cn110CommunityMailRowR900> Rows);

public static class Cn110CommunityMailProjectionR900
{
    public static Cn110CommunityMailBatchR900 Capture(
        SqliteConnection db, SqliteTransaction tx, long account)
    {
        var rows = new List<Cn110CommunityMailRowR900>();
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
SELECT reward_kind,reward_stage,request_id
FROM cn110_community_mail_delivery_r120
WHERE account_id=$account AND confirmed_at IS NULL
ORDER BY queued_at,reward_kind,reward_stage
""";
        q.Parameters.AddWithValue("$account", account);
        using SqliteDataReader reader = q.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetString(2)));
        return new(account, rows);
    }

    public static int Confirm(
        SqliteConnection db,
        SqliteTransaction tx,
        Cn110CommunityMailBatchR900 batch,
        long now)
    {
        ArgumentNullException.ThrowIfNull(batch);
        int confirmed = 0;
        foreach (Cn110CommunityMailRowR900 row in batch.Rows)
        {
            using SqliteCommand q = db.CreateCommand();
            q.Transaction = tx;
            q.CommandText = """
UPDATE cn110_community_mail_delivery_r120
SET confirmed_at=coalesce(confirmed_at,$now)
WHERE account_id=$account AND reward_kind=$kind AND reward_stage=$stage
  AND request_id=$request AND EXISTS(
    SELECT 1 FROM gm_mail_request WHERE request_id=$request)
""";
            q.Parameters.AddWithValue("$account", batch.Account);
            q.Parameters.AddWithValue("$kind", row.Kind);
            q.Parameters.AddWithValue("$stage", row.Stage);
            q.Parameters.AddWithValue("$request", row.Request);
            q.Parameters.AddWithValue("$now", now);
            confirmed += q.ExecuteNonQuery();
        }
        return confirmed;
    }
}
