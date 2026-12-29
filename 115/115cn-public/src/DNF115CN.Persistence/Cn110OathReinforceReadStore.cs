using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public byte[]? ReadOathReinforceState(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        using (SqliteCommand exists = db.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_oath_reinforce'";
            if (exists.ExecuteScalar() is null)
            {
                return null;
            }
        }
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT r.level, r.choices FROM character_oath_reinforce r
            JOIN character c ON c.character_id=r.character_id
            WHERE r.character_id=$character AND c.account_id=$account
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
        {
            return null;
        }
        long level;
        object rawLevel = reader.GetValue(0);
        if (rawLevel is long l)
        {
            level = l;
        }
        else if (rawLevel is int i)
        {
            level = i;
        }
        else
        {
            return null;
        }
        if (level is < 0 or > 9)
        {
            return null;
        }
        if (reader.GetValue(1) is not byte[] choices || choices.Length != 9)
        {
            return null;
        }
        byte[] state = new byte[11];
        state[0] = (byte)level;
        state[1] = 0;
        choices.CopyTo(state.AsSpan(2));
        return state;
    }
}
