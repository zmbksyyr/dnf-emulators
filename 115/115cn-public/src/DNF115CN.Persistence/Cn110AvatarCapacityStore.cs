#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record AvatarExpansionGrant(ushort Expected, ushort Target);

public sealed class Cn110AvatarCapacityStore(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS character_avatar_capacity(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                expansion INTEGER NOT NULL CHECK(expansion BETWEEN 0 AND 32767));
            """;
        command.ExecuteNonQuery();
    }

    public ushort Read(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT a.expansion FROM character_avatar_capacity a JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        return command.ExecuteScalar() is long value ? checked((ushort)value) : (ushort)0;
    }

    // Called inside existing cash-purchase/item-use transactions, after replay lookup.
    internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character, AvatarExpansionGrant grant)
    {
        if (grant.Target <= grant.Expected || grant.Target > 32767) throw new ArgumentException("Invalid avatar expansion grant");
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$avatarAccount AND character_id=$avatarCharacter AND COALESCE((SELECT expansion FROM character_avatar_capacity WHERE character_id=$avatarCharacter),0)=$avatarExpected";
        command.Parameters.AddWithValue("$avatarAccount", account); command.Parameters.AddWithValue("$avatarCharacter", character);
        command.Parameters.AddWithValue("$avatarExpected", grant.Expected); command.Parameters.AddWithValue("$avatarTarget", grant.Target);
        if (command.ExecuteScalar() == null) return false;
        command.CommandText = "INSERT INTO character_avatar_capacity(character_id,expansion) VALUES($avatarCharacter,$avatarTarget) ON CONFLICT(character_id) DO UPDATE SET expansion=excluded.expansion";
        return command.ExecuteNonQuery() == 1;
    }
}
