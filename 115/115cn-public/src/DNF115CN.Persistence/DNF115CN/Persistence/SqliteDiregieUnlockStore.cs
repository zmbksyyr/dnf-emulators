using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteDiregieUnlockStore(SqliteConnectionFactory factory)
{
    private const string CreateSql = "CREATE TABLE IF NOT EXISTS character_diregie_unlock(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    revision INTEGER NOT NULL CHECK(revision>0),\r\n    rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),\r\n    quality INTEGER NOT NULL CHECK(quality>=0 AND quality<=4294967295),\r\n    weapon_instance INTEGER NOT NULL DEFAULT 0);";

    internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
    {
        Ensure(connection, transaction);
    }

    private static void Ensure(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = CreateSql;
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA table_info(character_diregie_unlock)";
        bool hasWeaponInstance = false;
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "weapon_instance", StringComparison.OrdinalIgnoreCase))
                {
                    hasWeaponInstance = true;
                    break;
                }
            }
        }
        if (!hasWeaponInstance)
        {
            command.CommandText = "ALTER TABLE character_diregie_unlock ADD COLUMN weapon_instance INTEGER NOT NULL DEFAULT 0";
            command.ExecuteNonQuery();
        }
    }

    public DiregieUnlockState? Read(long account, long character)
    {
        using SqliteConnection connection = factory.Open();
        Ensure(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT s.revision,s.rules_hash,s.quality,s.weapon_instance FROM character_diregie_unlock s JOIN character c USING(character_id) WHERE c.character_id=$c AND c.account_id=$a";
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$a", account);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        long revision = reader.GetInt64(0);
        string rulesHash = reader.GetString(1);
        long quality = reader.GetInt64(2);
        long weaponInstance = reader.GetInt64(3);
        if (revision <= 0 || rulesHash == null || rulesHash.Length != 64 || quality < 0 || quality > uint.MaxValue || weaponInstance < 0)
        {
            throw new InvalidDataException("Saved Diregie quality is invalid");
        }
        return new DiregieUnlockState(revision, rulesHash, (uint)quality, weaponInstance);
    }

    internal static void Validate(DiregieUnlockChange change)
    {
        if (!Valid(change.After))
        {
            throw new ArgumentException("Invalid Diregie unlock change");
        }
        DiregieUnlockState? before = change.Before;
        if (before != null)
        {
            bool weaponChanged = change.After.WeaponInstance != 0L && before.WeaponInstance != change.After.WeaponInstance;
            if (!Valid(before) || (!weaponChanged && before.Quality > change.After.Quality) || change.After.Revision != checked(before.Revision + 1))
            {
                throw new ArgumentException("Invalid Diregie unlock change");
            }
        }
        else if (change.After.Revision != 1)
        {
            throw new ArgumentException("Invalid Diregie unlock change");
        }

        static bool Valid(DiregieUnlockState state)
        {
            return state.Revision > 0 && state.Revision < long.MaxValue
                && state.RulesHash != null && state.RulesHash.Length == 64
                && state.RulesHash.All(static ch => (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))
                && state.Quality <= uint.MaxValue;
        }
    }

    internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long character, DiregieUnlockChange change)
    {
        Ensure(connection, transaction);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$revision", change.After.Revision);
        command.Parameters.AddWithValue("$hash", change.After.RulesHash);
        command.Parameters.AddWithValue("$quality", (long)change.After.Quality);
        command.Parameters.AddWithValue("$weapon", change.After.WeaponInstance);
        DiregieUnlockState? before = change.Before;
        if (before != null)
        {
            command.Parameters.AddWithValue("$beforeRevision", before.Revision);
            command.Parameters.AddWithValue("$beforeHash", before.RulesHash);
            command.Parameters.AddWithValue("$beforeQuality", (long)before.Quality);
            command.Parameters.AddWithValue("$beforeWeapon", before.WeaponInstance);
            command.CommandText = "UPDATE character_diregie_unlock SET revision=$revision,rules_hash=$hash,quality=$quality,weapon_instance=$weapon WHERE character_id=$character AND revision=$beforeRevision AND rules_hash=$beforeHash AND quality=$beforeQuality AND weapon_instance=$beforeWeapon";
            return command.ExecuteNonQuery() == 1;
        }
        command.CommandText = "INSERT OR IGNORE INTO character_diregie_unlock(character_id,revision,rules_hash,quality,weapon_instance) VALUES($character,$revision,$hash,$quality,$weapon)";
        return command.ExecuteNonQuery() == 1;
    }
}
