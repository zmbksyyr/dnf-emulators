using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSpecialDungeonBindings(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE special_dungeon_account_character(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    group_id INTEGER NOT NULL CHECK(group_id>0), period TEXT NOT NULL,\n    character_id INTEGER NOT NULL CHECK(character_id>0),\n    PRIMARY KEY(account_id,group_id,period,character_id));";
		sqliteCommand.ExecuteNonQuery();
	}

	public long[] Read(long account, int group, string period)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT character_id FROM special_dungeon_account_character WHERE account_id=$a AND group_id=$g AND period=$p ORDER BY character_id";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$g", group);
		sqliteCommand.Parameters.AddWithValue("$p", period);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<long> list = new List<long>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt64(0));
		}
		return list.ToArray();
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, SpecialDungeonCharacterBinding binding)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT character_id FROM special_dungeon_account_character WHERE account_id=$a AND group_id=$g AND period=$p";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$g", binding.Group);
		sqliteCommand.Parameters.AddWithValue("$p", binding.Period);
		HashSet<long> hashSet = new HashSet<long>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				hashSet.Add(sqliteDataReader.GetInt64(0));
			}
		}
		if (hashSet.Contains(owner.Character))
		{
			return true;
		}
		if (hashSet.Count >= binding.Maximum)
		{
			return false;
		}
		sqliteCommand.CommandText = "INSERT INTO special_dungeon_account_character(account_id,group_id,period,character_id) VALUES($a,$g,$p,$c)";
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
