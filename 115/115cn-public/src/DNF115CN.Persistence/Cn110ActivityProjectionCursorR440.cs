using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteActivityEventStore
{
    public int ProjectionStageR440(long account, long character, int eventId, string edition, string claimKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(edition);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimKey);
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
SELECT stage FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition AND claim_key=$key
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        object? value = command.ExecuteScalar();
        return value == null || value is DBNull ? -1 : Convert.ToInt32(value);
    }

    public bool CompleteProjectionR440(long account, long character, int eventId, string edition, string claimKey, int requiredStage)
    {
        if (requiredStage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(requiredStage));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition AND claim_key=$key
  AND stage >= $required
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        command.Parameters.AddWithValue("$required", requiredStage);
        return command.ExecuteNonQuery() == 1;
    }
}
