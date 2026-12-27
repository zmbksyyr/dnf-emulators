#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record CharacterNameChange(CharacterRecord Before, string Name, byte[] NameBytes,
    long NowSeconds, bool ForcedRepair = false);

// Reconstructed from CN1.1.0 C135 and its character-item-use transaction.
// Local schema revision 74 extends revision 73; it is not the publisher's version number.
public sealed class Cn110CharacterNameStore(SqliteConnectionFactory factory)
{
    public const long CooldownSeconds = 90L * 86400;
    public const long ReservationSeconds = 180L * 86400;

    public bool InCooldown(long account, long character, long now) => CooldownUntil(account, character, now).HasValue;

    public long? CooldownUntil(long account, long character, long now)
    {
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT renamed_at FROM character WHERE account_id=$account AND character_id=$character";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        return command.ExecuteScalar() is long renamed && renamed > now - CooldownSeconds
            ? checked(renamed + CooldownSeconds) : null;
    }

    internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA table_info(character)";
        bool present = false;
        using (var reader = command.ExecuteReader())
            while (reader.Read()) present |= reader.GetString(1) == "renamed_at";
        if (!present)
        {
            command.CommandText = "ALTER TABLE character ADD COLUMN renamed_at INTEGER CHECK(renamed_at IS NULL OR renamed_at>=0)";
            command.ExecuteNonQuery();
        }
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS released_character_name(
                name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                reusable_at INTEGER NOT NULL CHECK(reusable_at>0));
            """;
        command.ExecuteNonQuery();
    }

    // Called inside UseOnce, after receipt replay and before any item consumption.
    internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, CharacterNameChange change)
    {
        if (change.Before.AccountId != account || change.Before.Id != character ||
            change.NameBytes.Length is < 1 or > 12 || string.IsNullOrWhiteSpace(change.Name) ||
            change.Name.Any(char.IsControl) || change.NowSeconds < 0 ||
            (string.Equals(change.Before.Name, change.Name, StringComparison.OrdinalIgnoreCase) &&
                (!change.ForcedRepair || change.Before.NameBytes.AsSpan().SequenceEqual(change.NameBytes))))
            throw new InvalidDataException("Invalid or unchanged character name");

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$old", change.Before.NameBytes);
        command.Parameters.AddWithValue("$name", change.Name);
        command.Parameters.AddWithValue("$bytes", change.NameBytes);
        command.Parameters.AddWithValue("$now", change.NowSeconds);
        command.Parameters.AddWithValue("$after", change.NowSeconds - CooldownSeconds);
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM character WHERE name=$name AND character_id<>$character)
                OR EXISTS(SELECT 1 FROM released_character_name WHERE name=$name AND reusable_at>$now)
            """;
        if (Convert.ToInt64(command.ExecuteScalar()) != 0)
            throw new InvalidDataException("Character name is used or reserved");
        command.CommandText = change.ForcedRepair
            ? "UPDATE character SET name=$name,name_bytes=$bytes WHERE account_id=$account AND character_id=$character AND name_bytes=$old"
            : """
                UPDATE character SET name=$name,name_bytes=$bytes,renamed_at=$now
                WHERE account_id=$account AND character_id=$character AND name_bytes=$old
                    AND (renamed_at IS NULL OR renamed_at<=$after)
                """;
        if (command.ExecuteNonQuery() != 1) return false;
        if (!change.ForcedRepair)
        {
            command.Parameters.AddWithValue("$released", change.Before.Name);
            command.Parameters.AddWithValue("$until", checked(change.NowSeconds + ReservationSeconds));
            command.CommandText = """
                INSERT INTO released_character_name(name,reusable_at) VALUES($released,$until)
                ON CONFLICT(name) DO UPDATE SET reusable_at=MAX(reusable_at,excluded.reusable_at)
                """;
            command.ExecuteNonQuery();
        }
        return true;
    }

    public InventoryUseResult? RepairOnce(long account, long character, string key, byte[] identity,
        CharacterNameChange change, byte[] response)
    {
        if (!change.ForcedRepair || string.IsNullOrWhiteSpace(key) || key.Length > 128 ||
            identity.Length is < 1 or > 65536)
            throw new ArgumentException("Invalid forced-rename transaction");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$key", key);
        byte[] hash = SHA256.HashData(identity);
        command.CommandText = """
            SELECT u.request_hash,u.response FROM character_item_use u JOIN character c USING(character_id)
            WHERE c.account_id=$account AND u.character_id=$character AND u.operation_key=$key
            """;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                if (!hash.AsSpan().SequenceEqual((byte[])reader[0]))
                    throw new InvalidDataException("Rename key already belongs to another request");
                return new InventoryUseResult(true, (byte[])reader[1]);
            }
        }
        if (!Apply(connection, transaction, account, character, change)) return null;
        command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$response", response);
        command.ExecuteNonQuery();
        transaction.Commit();
        return new InventoryUseResult(false, response.ToArray());
    }
}
