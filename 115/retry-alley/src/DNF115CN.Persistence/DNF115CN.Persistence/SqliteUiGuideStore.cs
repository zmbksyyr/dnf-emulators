using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteUiGuideStore(SqliteConnectionFactory factory)
{
	public bool Complete(long account, long character, byte guide)
	{
		if (guide > 127)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "INSERT INTO character_ui_guide(character_id,guide_index)\nSELECT character_id,$guide FROM character WHERE character_id=$character AND account_id=$account\nON CONFLICT(character_id,guide_index) DO UPDATE SET guide_index=excluded.guide_index";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$guide", guide);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public byte[] Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT g.guide_index FROM character_ui_guide g JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$character ORDER BY g.guide_index";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<byte> list = new List<byte>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked((byte)sqliteDataReader.GetInt32(0)));
		}
		return list.ToArray();
	}
}
