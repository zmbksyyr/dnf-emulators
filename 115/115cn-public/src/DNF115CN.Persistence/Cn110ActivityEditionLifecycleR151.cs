using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110FrozenActivityEditionR151(
    long Account, int Event, string Edition, string State, long Revision,
    long UpdatedAt, long FrozenAt, string NextEdition);

public sealed record Cn110FrozenActivityProjectionR151(
    long Account, long Character, int Event, string Edition, string ClaimKey,
    int Stage, long CreatedAt, long UpdatedAt, long FrozenAt, string NextEdition);

// Edition changes are persistence boundaries, not a reason to destroy the old
// committed state.  The active row remains the only row visible to gameplay;
// old state/projection receipts are moved to an inspection/recovery archive in
// the same transaction that installs the next edition.
public sealed partial class SqliteActivityEventStore
{
    internal static void MigrateEditionLifecycleR151(
        SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
CREATE TABLE IF NOT EXISTS cn110_activity_edition_archive_r151(
    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
    event_id INTEGER NOT NULL,
    edition TEXT NOT NULL,
    state TEXT NOT NULL CHECK(json_valid(state)),
    revision INTEGER NOT NULL CHECK(revision >= 1),
    updated_at INTEGER NOT NULL,
    frozen_at INTEGER NOT NULL,
    next_edition TEXT NOT NULL,
    PRIMARY KEY(account_id,event_id,edition)
);
CREATE TABLE IF NOT EXISTS cn110_activity_projection_archive_r151(
    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL,
    event_id INTEGER NOT NULL,
    edition TEXT NOT NULL,
    claim_key TEXT NOT NULL,
    stage INTEGER NOT NULL CHECK(stage BETWEEN 0 AND 32),
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    frozen_at INTEGER NOT NULL,
    next_edition TEXT NOT NULL,
    PRIMARY KEY(account_id,event_id,edition,claim_key)
);
CREATE INDEX IF NOT EXISTS ix_cn110_activity_edition_archive_r151_owner
ON cn110_activity_edition_archive_r151(account_id,event_id,frozen_at);
CREATE INDEX IF NOT EXISTS ix_cn110_activity_projection_archive_r151_owner
ON cn110_activity_projection_archive_r151(account_id,event_id,edition);
""";
        command.ExecuteNonQuery();
    }

    internal static void FreezeEditionBeforeWriteR151(
        SqliteConnection connection, SqliteTransaction transaction,
        long account, int eventId, string nextEdition, long now)
    {
        ActivityEventRecord? current = Find(connection, transaction, account, eventId);
        if (current is null || string.Equals(current.Edition, nextEdition, StringComparison.Ordinal))
            return;

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
INSERT INTO cn110_activity_edition_archive_r151
 (account_id,event_id,edition,state,revision,updated_at,frozen_at,next_edition)
VALUES($account,$event,$edition,$state,$revision,$updated,$now,$next)
ON CONFLICT(account_id,event_id,edition) DO UPDATE SET
 state=CASE WHEN excluded.revision>=revision THEN excluded.state ELSE state END,
 revision=MAX(revision,excluded.revision),
 updated_at=MAX(updated_at,excluded.updated_at),
 frozen_at=excluded.frozen_at,
 next_edition=excluded.next_edition;

INSERT INTO cn110_activity_projection_archive_r151
 (account_id,character_id,event_id,edition,claim_key,stage,created_at,updated_at,frozen_at,next_edition)
SELECT account_id,character_id,event_id,edition,claim_key,stage,created_at,updated_at,$now,$next
FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND event_id=$event AND edition<>$next
ON CONFLICT(account_id,event_id,edition,claim_key) DO UPDATE SET
 character_id=excluded.character_id,
 stage=MAX(stage,excluded.stage),
 created_at=MIN(created_at,excluded.created_at),
 updated_at=MAX(updated_at,excluded.updated_at),
 frozen_at=excluded.frozen_at,
 next_edition=excluded.next_edition;

DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND event_id=$event AND edition<>$next;
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", current.Edition);
        command.Parameters.AddWithValue("$state", current.State);
        command.Parameters.AddWithValue("$revision", current.Revision);
        command.Parameters.AddWithValue("$updated", current.UpdatedAt);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$next", nextEdition);
        command.ExecuteNonQuery();
    }

    // Called immediately before the legacy R120 mismatch prune.  This keeps
    // every committed claim recoverable while preventing an old edition from
    // being projected through the new edition's client state.
    internal static void ArchiveMismatchedProjectionR151(
        SqliteConnection connection, SqliteTransaction transaction,
        long account, int eventId, string activeEdition, long now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
INSERT INTO cn110_activity_projection_archive_r151
 (account_id,character_id,event_id,edition,claim_key,stage,created_at,updated_at,frozen_at,next_edition)
SELECT account_id,character_id,event_id,edition,claim_key,stage,created_at,updated_at,$now,$active
FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND event_id=$event AND edition<>$active
ON CONFLICT(account_id,event_id,edition,claim_key) DO UPDATE SET
 character_id=excluded.character_id,
 stage=MAX(stage,excluded.stage),
 created_at=MIN(created_at,excluded.created_at),
 updated_at=MAX(updated_at,excluded.updated_at),
 frozen_at=excluded.frozen_at,
 next_edition=excluded.next_edition;
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$active", activeEdition);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<Cn110FrozenActivityEditionR151> FrozenEditionsR151(long account, int eventId)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
SELECT edition,state,revision,updated_at,frozen_at,next_edition
FROM cn110_activity_edition_archive_r151
WHERE account_id=$account AND event_id=$event
ORDER BY frozen_at DESC,edition
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$event", eventId);
        using SqliteDataReader reader = command.ExecuteReader();
        List<Cn110FrozenActivityEditionR151> result = [];
        while (reader.Read())
            result.Add(new(account, eventId, reader.GetString(0), reader.GetString(1), reader.GetInt64(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetString(5)));
        return result;
    }

    public IReadOnlyList<Cn110FrozenActivityProjectionR151> FrozenProjectionsR151(
        long account, int eventId, string edition)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
SELECT character_id,claim_key,stage,created_at,updated_at,frozen_at,next_edition
FROM cn110_activity_projection_archive_r151
WHERE account_id=$account AND event_id=$event AND edition=$edition
ORDER BY created_at,claim_key
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$edition", edition);
        using SqliteDataReader reader = command.ExecuteReader();
        List<Cn110FrozenActivityProjectionR151> result = [];
        while (reader.Read())
            result.Add(new(account, reader.GetInt64(0), eventId, edition, reader.GetString(1), reader.GetInt32(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetString(6)));
        return result;
    }
}
