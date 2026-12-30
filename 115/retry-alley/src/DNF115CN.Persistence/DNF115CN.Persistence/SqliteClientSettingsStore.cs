using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteClientSettingsStore(SqliteConnectionFactory factory)
{
	public const int WarpFavoriteSlots = 10;

	public const int WarpFavoriteSize = 12;

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_warp_favorite(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 9),\n    value BLOB NOT NULL CHECK(length(value)=12),\n    PRIMARY KEY(account_id,slot));";
		sqliteCommand.ExecuteNonQuery();
	}

	public WarpFavoriteRecord[] ReadWarpFavorites(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT slot,value FROM account_warp_favorite WHERE account_id=$a ORDER BY slot";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		List<WarpFavoriteRecord> list = new List<WarpFavoriteRecord>();
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			list.Add(new WarpFavoriteRecord(sqliteDataReader.GetInt32(0), (byte[])sqliteDataReader.GetValue(1)));
		}
		return list.ToArray();
	}

	public bool SaveWarpFavorites(long account, IReadOnlyList<WarpFavoriteRecord> favorites)
	{
		int count = favorites.Count;
		bool flag = ((count > 10 || count == 0) ? true : false);
		if (flag || favorites.Select((WarpFavoriteRecord f) => f.Slot).Distinct().Count() != favorites.Count || favorites.Any(delegate(WarpFavoriteRecord f)
		{
			int slot = f.Slot;
			return ((slot < 0 || slot >= 10) ? true : false) || f.Value.Length != 12;
		}))
		{
			return false;
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "SELECT 1 FROM account WHERE account_id=$a";
			sqliteCommand.Parameters.AddWithValue("$a", account);
			if (sqliteCommand.ExecuteScalar() == null)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "INSERT INTO account_warp_favorite(account_id,slot,value) VALUES($a,$s,$v)\nON CONFLICT(account_id,slot) DO UPDATE SET value=excluded.value";
				foreach (WarpFavoriteRecord favorite in favorites)
				{
					sqliteCommand.Parameters.Clear();
					sqliteCommand.Parameters.AddWithValue("$a", account);
					sqliteCommand.Parameters.AddWithValue("$s", favorite.Slot);
					sqliteCommand.Parameters.AddWithValue("$v", favorite.Value);
					sqliteCommand.ExecuteNonQuery();
				}
				sqliteTransaction.Commit();
				flag = true;
			}
		}
		return flag;
	}

	public ClientSettingRecord[] Read(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT setting_key,setting_value FROM account_client_setting WHERE account_id=$a ORDER BY setting_key";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		List<ClientSettingRecord> list = new List<ClientSettingRecord>();
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			list.Add(new ClientSettingRecord(sqliteDataReader.GetInt32(0), sqliteDataReader.GetInt32(1)));
		}
		return list.ToArray();
	}

	public bool Save(long account, IReadOnlyList<ClientSettingRecord> settings)
	{
		if (settings.Count == 0 || settings.Select((ClientSettingRecord row) => row.Key).Distinct().Count() != settings.Count || settings.Any(delegate(ClientSettingRecord row)
		{
			int key = row.Key;
			bool flag = ((key < 0 || key > 65535) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int value = row.Value;
				bool flag3 = ((value < 0 || value > 65535) ? true : false);
				flag2 = flag3;
			}
			return flag2;
		}))
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT 1 FROM account WHERE account_id=$a";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return false;
		}
		foreach (ClientSettingRecord setting in settings)
		{
			sqliteCommand.Parameters.Clear();
			sqliteCommand.CommandText = "INSERT INTO account_client_setting(account_id,setting_key,setting_value) VALUES($a,$k,$v)\nON CONFLICT(account_id,setting_key) DO UPDATE SET setting_value=excluded.setting_value";
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$k", setting.Key);
			sqliteCommand.Parameters.AddWithValue("$v", setting.Value);
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return true;
	}
}
