#nullable enable
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>
/// Login projection cleanup that leaves event 662 pending until the boost-up
/// capsule snapshot and acknowledgement have actually been delivered.
/// </summary>
public sealed partial class SqliteActivityEventStore
{
    public void CompleteLoginProjectionR149(long account, long character)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id<>662
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.ExecuteNonQuery();
    }

    public void CompleteEventProjectionR149(long account, long character, int eventId)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.ExecuteNonQuery();
    }
}
