#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Account-owned ten-slot adventurer weekly-dungeon display layout.</summary>
public sealed class SqliteWeeklyDungeonLayoutStore(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS account_weekly_dungeon_layout(
 account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
 slots BLOB NOT NULL CHECK(length(slots)=10),
 slots_sha256 TEXT NOT NULL CHECK(length(slots_sha256)=64),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL);
""";

    public byte[] Read(long account, long character)
    {
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
SELECT l.slots FROM account_weekly_dungeon_layout l
WHERE l.account_id=$account AND EXISTS(
 SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)
""";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        if (command.ExecuteScalar() is byte[] slots)
            return slots;
        byte[] empty = new byte[10];
        Array.Fill(empty, byte.MaxValue);
        return empty;
    }

    public int Save(long account, long character, ReadOnlySpan<byte> slots, long now)
    {
        if (account <= 0 || character <= 0 || slots.Length != 10 || now < 0)
            throw new InvalidDataException("C783 invalid owner/layout/timestamp");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C783 selected owner mismatch");
        command.Parameters.Add("$slots", SqliteType.Blob).Value = slots.ToArray();
        command.Parameters.AddWithValue("$hash", Convert.ToHexString(SHA256.HashData(slots)).ToLowerInvariant());
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] The adventurer layout belongs to the account.
        // Concurrent selected characters use last committed layout. Exact replay
        // preserves all stored columns. Changed layouts advance one revision.
        command.CommandText = """
INSERT INTO account_weekly_dungeon_layout(account_id,slots,slots_sha256,revisions,first_seen,last_seen)
VALUES($account,$slots,$hash,1,$now,$now)
ON CONFLICT(account_id) DO UPDATE SET
 slots=excluded.slots,slots_sha256=excluded.slots_sha256,
 revisions=MIN(account_weekly_dungeon_layout.revisions+1,2147483647),
 last_seen=MAX(account_weekly_dungeon_layout.last_seen,excluded.last_seen)
WHERE account_weekly_dungeon_layout.slots<>excluded.slots;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
