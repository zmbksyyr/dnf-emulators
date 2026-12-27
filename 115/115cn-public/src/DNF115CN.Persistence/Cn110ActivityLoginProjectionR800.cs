using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Login restoration may represent several pending claims with one authoritative
// snapshot. Advance only rows for that exact event edition; terminal snapshots
// remove only rows which reached the required stage in the same transaction.
public sealed partial class SqliteActivityEventStore
{
    public int AdvanceLoginProjectionR800(long account, long character, int eventId, string edition,
        int stage, bool terminal, long now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        if (stage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using (SqliteCommand advance = connection.CreateCommand())
        {
            advance.Transaction = transaction;
            advance.CommandText = """
UPDATE cn110_activity_projection_outbox_r119
SET stage=MAX(stage,$stage),updated_at=$now
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition
""";
            advance.Parameters.AddWithValue("$account", account);
            advance.Parameters.AddWithValue("$character", character);
            advance.Parameters.AddWithValue("$event", eventId);
            advance.Parameters.AddWithValue("$edition", edition);
            advance.Parameters.AddWithValue("$stage", stage);
            advance.Parameters.AddWithValue("$now", now);
            advance.ExecuteNonQuery();
        }
        int completed = 0;
        if (terminal)
        {
            using SqliteCommand finish = connection.CreateCommand();
            finish.Transaction = transaction;
            finish.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition
  AND stage >= $stage
""";
            finish.Parameters.AddWithValue("$account", account);
            finish.Parameters.AddWithValue("$character", character);
            finish.Parameters.AddWithValue("$event", eventId);
            finish.Parameters.AddWithValue("$edition", edition);
            finish.Parameters.AddWithValue("$stage", stage);
            completed = finish.ExecuteNonQuery();
        }
        transaction.Commit();
        return completed;
    }
}
