using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSynopsisStore(SqliteConnectionFactory factory)
{
	public bool MarkRead(long account, long character, int synopsis)
	{
		if (synopsis < 0)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "INSERT INTO character_read_synopsis(character_id,synopsis_index)\nSELECT character_id,$synopsis FROM character WHERE character_id=$character AND account_id=$account\nON CONFLICT(character_id,synopsis_index) DO UPDATE SET synopsis_index=excluded.synopsis_index";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$synopsis", synopsis);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public int[] Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.synopsis_index FROM character_read_synopsis s JOIN character c USING(character_id)\nWHERE c.account_id=$account AND c.character_id=$character ORDER BY s.synopsis_index";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<int> list = new List<int>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt32(0));
		}
		return list.ToArray();
	}
}
