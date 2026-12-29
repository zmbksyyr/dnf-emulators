using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCharacterOptionStore(SqliteConnectionFactory factory)
{
	public CharacterOptionRecord[] Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT o.option_group,o.option_key,o.option_value FROM character_client_option o JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c ORDER BY o.option_group,o.option_key";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<CharacterOptionRecord> list = new List<CharacterOptionRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new CharacterOptionRecord((byte)sqliteDataReader.GetInt32(0), (ushort)sqliteDataReader.GetInt32(1), (ushort)sqliteDataReader.GetInt32(2))));
		}
		return list.ToArray();
	}

	public bool Save(long account, long character, byte group, IReadOnlyList<ClientSettingRecord> rows)
	{
		bool flag = group == 0;
		if (!flag)
		{
			int count = rows.Count;
			bool flag2 = ((count > 256 || count == 0) ? true : false);
			flag = flag2;
		}
		if (flag || rows.Any((ClientSettingRecord r) =>
		{
			int key = r.Key;
			bool flag3 = ((key < 0 || key > 65535) ? true : false);
			bool flag4 = flag3;
			if (!flag4)
			{
				int value = r.Value;
				bool flag5 = ((value < 0 || value > 65535) ? true : false);
				flag4 = flag5;
			}
			return flag4;
		}) || rows.Select((ClientSettingRecord r) => r.Key).Distinct().Count() != rows.Count)
		{
			return false;
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$c", character);
			if (sqliteCommand.ExecuteScalar() == null)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "INSERT INTO character_client_option(character_id,option_group,option_key,option_value) VALUES($c,$g,$k,$v) ON CONFLICT(character_id,option_group,option_key) DO UPDATE SET option_value=excluded.option_value";
				sqliteCommand.Parameters.AddWithValue("$g", group);
				sqliteCommand.Parameters.AddWithValue("$k", 0);
				sqliteCommand.Parameters.AddWithValue("$v", 0);
				foreach (ClientSettingRecord row in rows)
				{
					sqliteCommand.Parameters["$k"].Value = row.Key;
					sqliteCommand.Parameters["$v"].Value = row.Value;
					sqliteCommand.ExecuteNonQuery();
				}
				sqliteTransaction.Commit();
				flag = true;
			}
		}
		return flag;
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_client_option(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    option_group INTEGER NOT NULL CHECK(option_group BETWEEN 1 AND 255),\r\n    option_key INTEGER NOT NULL CHECK(option_key BETWEEN 0 AND 65535),\r\n    option_value INTEGER NOT NULL CHECK(option_value BETWEEN 0 AND 65535),\r\n    PRIMARY KEY(character_id,option_group,option_key));";
		sqliteCommand.ExecuteNonQuery();
	}
}
