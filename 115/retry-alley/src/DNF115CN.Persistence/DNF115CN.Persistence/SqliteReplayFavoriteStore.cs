#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record ReplayFavoriteRecord(byte Server, byte[] Name, byte[] Context);
public enum ReplayFavoriteStatus { Applied, Unchanged, Capacity, OwnerMismatch }

/// <summary>Local selected-character favorites for pinned C840/C841.</summary>
public sealed class SqliteReplayFavoriteStore(SqliteConnectionFactory factory)
{
    // [SERVER_POLICY] Favorites belong to the selected character. The identity is
    // the server byte and the unmodified second string. First-string context is
    // retained. Names use the native list reader's 255-byte maximum. Limit 100
    // and context limit 4096 are local resource bounds.
    public const int MaxFavorites = 100;
    public const string Schema = """
CREATE TABLE IF NOT EXISTS character_replay_favorite(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 server_id INTEGER NOT NULL CHECK(server_id BETWEEN 0 AND 255),
 name BLOB NOT NULL CHECK(length(name) BETWEEN 1 AND 255),
 context BLOB NOT NULL CHECK(length(context)<=4096),
 created_ms INTEGER NOT NULL CHECK(created_ms>=0),
 updated_ms INTEGER NOT NULL CHECK(updated_ms>=created_ms),
 PRIMARY KEY(character_id,server_id,name));
""";

    public ReplayFavoriteStatus Change(long account, long character, byte operation, byte server,
        byte[] context, byte[] name, long now, Action? ensureCurrentSelection = null)
    {
        if (account <= 0 || character <= 0 || operation > 1 || now < 0
            || context is null || context.Length > 4096 || name is null
            || name.Length is < 1 or > 255 || Array.IndexOf(name, (byte)0) >= 0)
            throw new InvalidDataException("C840 invalid favorite request");
        // Clone before the transaction so callers cannot change the persisted key.
        byte[] nameCopy = (byte[])name.Clone(), contextCopy = (byte[])context.Clone();
        ensureCurrentSelection?.Invoke();
        using var connection = factory.Open();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$server", server);
        command.Parameters.AddWithValue("$name", nameCopy);
        command.Parameters.AddWithValue("$context", contextCopy);
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) return ReplayFavoriteStatus.OwnerMismatch;
        command.CommandText = "SELECT COUNT(*) FROM character_replay_favorite WHERE character_id=$character AND account_id=$account AND server_id=$server AND name=$name";
        bool exists = Convert.ToInt32(command.ExecuteScalar()) != 0;
        ReplayFavoriteStatus result;
        if (operation == 1)
        {
            command.CommandText = "DELETE FROM character_replay_favorite WHERE character_id=$character AND account_id=$account AND server_id=$server AND name=$name";
            command.ExecuteNonQuery();
            result = exists ? ReplayFavoriteStatus.Applied : ReplayFavoriteStatus.Unchanged;
        }
        else
        {
            if (!exists)
            {
                command.CommandText = "SELECT COUNT(*) FROM character_replay_favorite WHERE character_id=$character";
                if (Convert.ToInt32(command.ExecuteScalar()) >= MaxFavorites) return ReplayFavoriteStatus.Capacity;
            }
            command.CommandText = """
INSERT INTO character_replay_favorite(account_id,character_id,server_id,name,context,created_ms,updated_ms)
VALUES($account,$character,$server,$name,$context,$now,$now)
ON CONFLICT(character_id,server_id,name) DO UPDATE SET context=excluded.context,
 updated_ms=MAX(character_replay_favorite.updated_ms,excluded.updated_ms)
WHERE character_replay_favorite.account_id=excluded.account_id;
""";
            command.ExecuteNonQuery();
            result = exists ? ReplayFavoriteStatus.Unchanged : ReplayFavoriteStatus.Applied;
        }
        ensureCurrentSelection?.Invoke();
        tx.Commit();
        return result;
    }

    public ReplayFavoriteRecord[] Read(long account, long character)
    {
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
SELECT f.server_id,f.name,f.context FROM character_replay_favorite f
JOIN character c ON c.character_id=f.character_id AND c.account_id=f.account_id
WHERE f.account_id=$a AND f.character_id=$c ORDER BY f.server_id,f.name;
""";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        using var reader = command.ExecuteReader();
        var rows = new List<ReplayFavoriteRecord>();
        while (reader.Read()) rows.Add(new(checked((byte)reader.GetInt32(0)), (byte[])reader[1], (byte[])reader[2]));
        return rows.ToArray();
    }
}