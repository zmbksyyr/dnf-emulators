using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110ActivityProjectionBatchR880(
    long Account,
    long Character,
    int Event,
    string Edition,
    IReadOnlyList<string> ClaimKeys);

public sealed partial class SqliteActivityEventStore
{
    /// <summary>
    /// Freezes the exact pending claim keys represented by the next authoritative
    /// snapshot. Claims committed while the frame is in flight are intentionally
    /// excluded and remain pending for the next snapshot.
    /// </summary>
    public Cn110ActivityProjectionBatchR880 CaptureProjectionBatchR880(
        long account, long character, int eventId, string edition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        var keys = new List<string>();
        using SqliteConnection db = factory.Open();
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = """
SELECT claim_key FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character
  AND event_id=$event AND edition=$edition
ORDER BY created_at,claim_key
""";
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$event", eventId);
        q.Parameters.AddWithValue("$edition", edition);
        using SqliteDataReader rows = q.ExecuteReader();
        while (rows.Read())
            keys.Add(rows.GetString(0));
        return new(account, character, eventId, edition, keys);
    }

    public int AdvanceProjectionBatchR880(
        Cn110ActivityProjectionBatchR880 batch,
        int stage,
        bool terminal,
        long now)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (stage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(stage));
        if (batch.ClaimKeys.Count == 0) return 0;

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        int affected = 0;
        foreach (string key in batch.ClaimKeys)
        {
            using SqliteCommand q = db.CreateCommand();
            q.Transaction = tx;
            q.CommandText = terminal ? """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event
  AND edition=$edition AND claim_key=$key AND stage<=$stage
""" : """
UPDATE cn110_activity_projection_outbox_r119
SET stage=MAX(stage,$stage),updated_at=$now
WHERE account_id=$account AND character_id=$character AND event_id=$event
  AND edition=$edition AND claim_key=$key
""";
            q.Parameters.AddWithValue("$account", batch.Account);
            q.Parameters.AddWithValue("$character", batch.Character);
            q.Parameters.AddWithValue("$event", batch.Event);
            q.Parameters.AddWithValue("$edition", batch.Edition);
            q.Parameters.AddWithValue("$key", key);
            q.Parameters.AddWithValue("$stage", stage);
            if (!terminal) q.Parameters.AddWithValue("$now", now);
            affected += q.ExecuteNonQuery();
        }
        tx.Commit();
        return affected;
    }
}
