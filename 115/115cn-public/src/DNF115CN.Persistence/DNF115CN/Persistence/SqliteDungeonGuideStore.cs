using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteDungeonGuideStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_dungeon_setting(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    setting_key INTEGER NOT NULL CHECK(setting_key BETWEEN 0 AND 174),\n    setting_value INTEGER NOT NULL CHECK(setting_value BETWEEN 0 AND 65535),\n    PRIMARY KEY(character_id,setting_key));";
		sqliteCommand.ExecuteNonQuery();
	}

	public ClientSettingRecord[] Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.setting_key,s.setting_value FROM character_dungeon_setting s JOIN character c USING(character_id)\nWHERE c.account_id=$a AND c.character_id=$c ORDER BY s.setting_key";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<ClientSettingRecord> list = new List<ClientSettingRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(new ClientSettingRecord(sqliteDataReader.GetInt32(0), sqliteDataReader.GetInt32(1)));
		}
		return list.ToArray();
	}

	public bool Save(long account, long character, IReadOnlyList<ClientSettingRecord> entries)
	{
		if (entries.Count > 175 || entries.Any((ClientSettingRecord e) =>
		{
			int key = e.Key;
			bool flag = ((key < 0 || key >= 175) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int value = e.Value;
				bool flag3 = ((value < 0 || value > 65535) ? true : false);
				flag2 = flag3;
			}
			return flag2;
		}) || entries.Select((ClientSettingRecord e) => e.Key).Distinct().Count() != entries.Count)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		if (!Owns(sqliteConnection, sqliteTransaction, account, character))
		{
			return false;
		}
		foreach (ClientSettingRecord entry in entries)
		{
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "INSERT INTO character_dungeon_setting(character_id,setting_key,setting_value) VALUES($c,$k,$v)\nON CONFLICT(character_id,setting_key) DO UPDATE SET setting_value=excluded.setting_value";
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.Parameters.AddWithValue("$k", entry.Key);
			sqliteCommand.Parameters.AddWithValue("$v", entry.Value);
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return true;
	}

	public bool SetOculusImage(long account, long character, bool hidden)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		if (!Owns(sqliteConnection, sqliteTransaction, account, character))
		{
			return false;
		}
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "INSERT INTO character_dungeon_setting(character_id,setting_key,setting_value) VALUES($c,105,$v)\nON CONFLICT(character_id,setting_key) DO UPDATE SET setting_value=(setting_value & 65533) | $v";
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$v", hidden ? 2 : 0);
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return true;
	}

	public byte OculusImage(long account, long character)
	{
		return (byte)(((Read(account, character).SingleOrDefault((ClientSettingRecord e) => e.Key == 105)?.Value ?? 0) >> 1) & 1);
	}

	private static bool Owns(SqliteConnection db, SqliteTransaction tx, long account, long character)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		return sqliteCommand.ExecuteScalar() != null;
	}
}
