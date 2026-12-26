using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public byte? OathReinforcementLevelR1790(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        using (SqliteCommand exists = db.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_oath_reinforce'";
            if (exists.ExecuteScalar() is null) return null;
        }
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT r.level FROM character_oath_reinforce r
            JOIN character c ON c.character_id=r.character_id
            WHERE r.character_id=$character AND c.account_id=$account
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        object? value = command.ExecuteScalar();
        if (value is null) return null;
        long level = Convert.ToInt64(value);
        if (level is < 0 or > 9) throw new InvalidDataException("Invalid oath reinforcement level");
        return (byte)level;
    }
}
