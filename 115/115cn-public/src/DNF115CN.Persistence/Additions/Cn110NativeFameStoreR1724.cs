using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public long? SeasonExperienceR1724(long account)
    {
        using SqliteConnection db = factory.Open();
        using (SqliteCommand exists = db.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='account_season_level'";
            if (exists.ExecuteScalar() is null) return null;
        }
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT experience FROM account_season_level WHERE account_id=$account ORDER BY season DESC LIMIT 1";
        command.Parameters.AddWithValue("$account", account);
        object? value = command.ExecuteScalar();
        return value is long experience ? experience : null;
    }

    public byte[]? EmblemResonanceSymbolsR1724(long account, long character)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand exists = db.CreateCommand();
        exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_emblem_resonance'";
        if (exists.ExecuteScalar() is null) return null;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT r.symbols FROM character_emblem_resonance r
            JOIN character c ON c.character_id=r.character_id
            WHERE r.character_id=$character AND c.account_id=$account
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        return command.ExecuteScalar() as byte[];
    }
}
