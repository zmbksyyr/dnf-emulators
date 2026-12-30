using System;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteCubeContractStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_cube_contract(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    selection INTEGER NOT NULL CHECK(selection BETWEEN 0 AND 255),\r\n    changed_at INTEGER NOT NULL CHECK(changed_at>=0),\r\n    dungeon_run TEXT NOT NULL,\r\n    dungeon_changes INTEGER NOT NULL CHECK(dungeon_changes>=0));";
		sqliteCommand.ExecuteNonQuery();
	}

	public byte Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.selection FROM character_cube_contract s JOIN character c USING(character_id)\r\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		return (sqliteCommand.ExecuteScalar() is long num) ? checked((byte)num) : byte.MaxValue;
	}

	public InventoryUseResult? Select(long account, long character, byte premiumType, byte selection, long now, int cooldown, string dungeonRun, int dungeonLimit, string key, byte[] identity, byte[] response, Action? ensureCurrentSelection = null)
	{
		if (premiumType == 0 || now < 0 || cooldown < 0 || dungeonLimit < 0 || dungeonRun.Length > 256 || string.IsNullOrWhiteSpace(key) || key.Length > 128 || identity.Length != 2 || response.Length != 16)
		{
			throw new ArgumentException("Invalid cube selection transaction");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		ensureCurrentSelection?.Invoke();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE character_id=$c AND account_id=$a";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return null;
		}
		byte[] array = SHA256.HashData(identity);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$type", premiumType);
		sqliteCommand.Parameters.AddWithValue("$seconds", now / 1000);
		sqliteCommand.CommandText = "SELECT 1 FROM account_premium WHERE account_id=$a AND premium_type=$type AND until_seconds>$seconds";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return null;
		}
		byte b = byte.MaxValue;
		long num = 0L;
		string text = "";
		int num2 = 0;
		sqliteCommand.CommandText = "SELECT selection,changed_at,dungeon_run,dungeon_changes FROM character_cube_contract WHERE character_id=$c";
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader2.Read())
			{
				b = checked((byte)sqliteDataReader2.GetInt32(0));
				num = sqliteDataReader2.GetInt64(1);
				text = sqliteDataReader2.GetString(2);
				num2 = sqliteDataReader2.GetInt32(3);
			}
		}
		if (now < num)
		{
			return null;
		}
		if (b != selection)
		{
			if (num != 0L && now - num < cooldown)
			{
				return null;
			}
			num2 = ((dungeonRun == text) ? num2 : 0);
			if (dungeonRun.Length != 0 && num2 >= dungeonLimit)
			{
				return null;
			}
			sqliteCommand.Parameters.AddWithValue("$selection", selection);
			sqliteCommand.Parameters.AddWithValue("$now", now);
			sqliteCommand.Parameters.AddWithValue("$run", dungeonRun);
			sqliteCommand.Parameters.AddWithValue("$changes", (dungeonRun.Length != 0) ? checked(num2 + 1) : 0);
			sqliteCommand.CommandText = "INSERT INTO character_cube_contract VALUES($c,$selection,$now,$run,$changes)\r\nON CONFLICT(character_id) DO UPDATE SET selection=excluded.selection,changed_at=excluded.changed_at,\r\n    dungeon_run=excluded.dungeon_run,dungeon_changes=excluded.dungeon_changes";
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use VALUES($c,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		ensureCurrentSelection?.Invoke();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	internal static bool AllowsConsumption(SqliteConnection db, SqliteTransaction tx, long account, long character, CubeContractConsumption guard)
	{
		if (guard.PremiumType == 0 || guard.Selection == byte.MaxValue || guard.NowSeconds < 0)
		{
			return false;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT 1 FROM character_cube_contract s JOIN character c USING(character_id)\r\nJOIN account_premium p ON p.account_id=c.account_id\r\nWHERE c.character_id=$c AND c.account_id=$a AND s.selection=$selection\r\n    AND p.premium_type=$type AND p.until_seconds>$now";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$selection", guard.Selection);
		sqliteCommand.Parameters.AddWithValue("$type", guard.PremiumType);
		sqliteCommand.Parameters.AddWithValue("$now", guard.NowSeconds);
		return sqliteCommand.ExecuteScalar() != null;
	}
}
