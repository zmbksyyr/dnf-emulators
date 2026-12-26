using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Edition-scoped helpers for login projections which represent several exact
// claim rows at once.  Individual request paths still use the claim-key APIs
// from R440; these helpers never cross an activity edition.
public sealed partial class SqliteActivityEventStore
{
    public void AdvanceEventProjectionR500(long account, long character, int eventId, string edition, int stage, long now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        if (stage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
UPDATE cn110_activity_projection_outbox_r119
SET stage=MAX(stage,$stage),updated_at=$now
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$stage", stage);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    public int CompleteEventProjectionR500(long account, long character, int eventId, string edition, int deliveredStage, long now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        if (deliveredStage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(deliveredStage));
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
            advance.Parameters.AddWithValue("$stage", deliveredStage);
            advance.Parameters.AddWithValue("$now", now);
            advance.ExecuteNonQuery();
        }
        int removed;
        using (SqliteCommand complete = connection.CreateCommand())
        {
            complete.Transaction = transaction;
            complete.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition
  AND stage >= $required
""";
            complete.Parameters.AddWithValue("$account", account);
            complete.Parameters.AddWithValue("$character", character);
            complete.Parameters.AddWithValue("$event", eventId);
            complete.Parameters.AddWithValue("$edition", edition);
            complete.Parameters.AddWithValue("$required", deliveredStage);
            removed = complete.ExecuteNonQuery();
        }
        transaction.Commit();
        return removed;
    }
}
