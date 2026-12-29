using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteEmblemUpgradeStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_emblem_upgrade(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grade INTEGER NOT NULL CHECK(grade>0),\r\n    points INTEGER NOT NULL CHECK(points BETWEEN 0 AND 100),\r\n    PRIMARY KEY(character_id,grade));";
		sqliteCommand.ExecuteNonQuery();
	}

	public IReadOnlyDictionary<int, int> Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT grade,points FROM character_emblem_upgrade s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		Dictionary<int, int> dictionary = new Dictionary<int, int>();
		while (sqliteDataReader.Read())
		{
			dictionary.Add(sqliteDataReader.GetInt32(0), sqliteDataReader.GetInt32(1));
		}
		return dictionary;
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long character, EmblemUpgradeProgressChange change)
	{
		bool flag = change.Grade <= 0;
		if (!flag)
		{
			int expected = change.Expected;
			bool flag2 = ((expected < 0 || expected > 100) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int expected = change.Next;
			bool flag2 = ((expected < 0 || expected > 100) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new ArgumentException("Invalid emblem progress");
		}
		using (SqliteCommand sqliteCommand = db.CreateCommand())
		{
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.Parameters.AddWithValue("$g", change.Grade);
			sqliteCommand.Parameters.AddWithValue("$before", change.Expected);
			sqliteCommand.Parameters.AddWithValue("$next", change.Next);
			sqliteCommand.CommandText = "SELECT COALESCE((SELECT points FROM character_emblem_upgrade WHERE character_id=$c AND grade=$g),0)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != change.Expected)
			{
				flag3 = false;
			}
			else
			{
				sqliteCommand.CommandText = "INSERT INTO character_emblem_upgrade(character_id,grade,points) VALUES($c,$g,$next) ON CONFLICT(character_id,grade) DO UPDATE SET points=$next";
				sqliteCommand.ExecuteNonQuery();
				flag3 = true;
			}
		}
		return flag3;
	}
}
