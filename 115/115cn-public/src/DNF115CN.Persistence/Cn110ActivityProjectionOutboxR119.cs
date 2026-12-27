using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Durable receipt for a committed activity mutation whose client projection may
// have been interrupted.  No protocol knowledge lives here: handlers advance a
// small delivery stage only after the corresponding existing frame was sent.
public sealed partial class SqliteActivityEventStore
{
    internal static void MigrateProjectionOutboxR119(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
CREATE TABLE IF NOT EXISTS cn110_activity_projection_outbox_r119(
    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL,
    event_id INTEGER NOT NULL,
    edition TEXT NOT NULL,
    claim_key TEXT NOT NULL,
    stage INTEGER NOT NULL DEFAULT 0 CHECK(stage BETWEEN 0 AND 32),
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    PRIMARY KEY(account_id,event_id,edition,claim_key)
);
CREATE INDEX IF NOT EXISTS ix_cn110_activity_projection_outbox_r119_owner
ON cn110_activity_projection_outbox_r119(account_id,character_id,event_id);
""";
        command.ExecuteNonQuery();
    }

    internal static void EnqueueProjectionR119(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, int eventId, string edition, string claimKey, long now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
INSERT INTO cn110_activity_projection_outbox_r119
 (account_id,character_id,event_id,edition,claim_key,stage,created_at,updated_at)
VALUES($account,$character,$event,$edition,$key,0,$now,$now)
ON CONFLICT(account_id,event_id,edition,claim_key) DO NOTHING
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    public void AdvanceProjectionR119(long account, long character, int eventId, string edition, string claimKey, int stage, long now)
    {
        if (stage is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
UPDATE cn110_activity_projection_outbox_r119
SET stage=MAX(stage,$stage),updated_at=$now
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition AND claim_key=$key
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        command.Parameters.AddWithValue("$stage", stage);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    public void CompleteProjectionR119(long account, long character, int eventId, string edition, string claimKey)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND character_id=$character AND event_id=$event AND edition=$edition AND claim_key=$key
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        command.Parameters.AddWithValue("$key", claimKey);
        command.ExecuteNonQuery();
    }

    public void CompleteOwnerProjectionR119(long account, long character)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cn110_activity_projection_outbox_r119 WHERE account_id=$account AND character_id=$character";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.ExecuteNonQuery();
    }
}
