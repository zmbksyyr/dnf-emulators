using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteActivityEventStore
{
    // Exact, monotonic stage confirmation used by multi-packet activity flows.
    // Returning the affected row count lets callers preserve no-outbox replay
    // behavior without ever widening the owner/event/edition/claim boundary.
    public int AdvanceProjectionR820(long account, long character, int eventId, string edition,
        string claimKey, int stage, long now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimKey);
        if (stage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
UPDATE cn110_activity_projection_outbox_r119
SET stage=MAX(stage,$stage),updated_at=$now
WHERE account_id=$account AND character_id=$character AND event_id=$event
  AND edition=$edition AND claim_key=$key
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        command.Parameters.AddWithValue("$stage", stage);
        command.Parameters.AddWithValue("$now", now);
        return command.ExecuteNonQuery();
    }
}
