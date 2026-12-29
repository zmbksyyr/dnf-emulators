// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
using System;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;
public sealed record CharacterProficiencyRecord(long CharacterId, int Level, long Experience);
/// <summary>Atomic proficiency replacement guarded by the values read before the item use.</summary>
public sealed record CharacterProficiencyChange(int ExpectedLevel, long ExpectedExperience, int Level, long Experience);
public static class SqliteProficiencyStore
{
    // Optional table for the original V83 saves; never recreate or change existing rows.
    public static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS character_proficiency(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                level INTEGER NOT NULL CHECK(level >= 0),
                experience INTEGER NOT NULL CHECK(experience >= 0));
            """;
        command.ExecuteNonQuery();
    }
	public static CharacterProficiencyRecord? Find(SqliteConnectionFactory factory, long account, long character)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT p.character_id,p.level,p.experience FROM character_proficiency p JOIN character c USING(character_id) WHERE p.character_id=$c AND c.account_id=$a";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read() ? new CharacterProficiencyRecord(reader.GetInt64(0), reader.GetInt32(1), reader.GetInt64(2)) : null;
	}
	public static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long character, CharacterProficiencyChange change)
	{
		if (change.Level < 0 || change.Level > 305 || change.Experience < 0 || change.ExpectedLevel < -1 ||
		    change.Level < change.ExpectedLevel || (change.Level == change.ExpectedLevel && change.Experience < change.ExpectedExperience)) return false;
		int existingLevel = 0;
		long existingExperience = 0;
		bool exists = false;
		using (SqliteCommand select = connection.CreateCommand())
		{
			select.Transaction = transaction;
			select.CommandText = "SELECT level,experience FROM character_proficiency WHERE character_id=$c";
			select.Parameters.AddWithValue("$c", character);
			using SqliteDataReader reader = select.ExecuteReader();
			if (reader.Read())
			{
				exists = true;
				existingLevel = reader.GetInt32(0);
				existingExperience = reader.GetInt64(1);
			}
		}
		using SqliteCommand write = connection.CreateCommand();
		write.Transaction = transaction;
		if (change.ExpectedLevel < 0)
		{
			if (exists) return false;
			write.CommandText = "INSERT INTO character_proficiency(character_id,level,experience) VALUES($c,$l,$e)";
		}
		else
		{
			if (!exists || existingLevel != change.ExpectedLevel || existingExperience != change.ExpectedExperience) return false;
			write.CommandText = "UPDATE character_proficiency SET level=$l,experience=$e WHERE character_id=$c AND level=$oldl AND experience=$olde";
			write.Parameters.AddWithValue("$oldl", change.ExpectedLevel);
			write.Parameters.AddWithValue("$olde", change.ExpectedExperience);
		}
		write.Parameters.AddWithValue("$c", character);
		write.Parameters.AddWithValue("$l", change.Level);
		write.Parameters.AddWithValue("$e", change.Experience);
		return write.ExecuteNonQuery() == 1;
	}
}

public sealed partial class SqliteCharacterStore
{
	public CharacterProficiencyRecord? FindProficiency(long account, long character) =>
		SqliteProficiencyStore.Find(factory, account, character);
}

public sealed partial class SqliteInventoryStore
{
	public CharacterProficiencyRecord? FindProficiency(long account, long character) =>
		SqliteProficiencyStore.Find(factory, account, character);
}
