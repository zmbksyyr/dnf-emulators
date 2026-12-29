using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteStoryDigestStore(SqliteConnectionFactory factory)
{
	public uint Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.last_level FROM character_story_digest s JOIN character c USING(character_id)\nWHERE c.account_id=$account AND c.character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		return checked((uint)(long)(sqliteCommand.ExecuteScalar() ?? ((object)0L)));
	}

	public uint? Accept(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "INSERT INTO character_story_digest(character_id,last_level,updated_at)\nSELECT character_id,level,$now FROM character WHERE character_id=$character AND account_id=$account\nON CONFLICT(character_id) DO UPDATE SET\n    updated_at=CASE WHEN excluded.last_level>last_level THEN excluded.updated_at ELSE updated_at END,\n    last_level=MAX(last_level,excluded.last_level)\nRETURNING last_level";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		return (sqliteCommand.ExecuteScalar() is long num) ? new uint?(checked((uint)num)) : ((uint?)null);
	}
}
