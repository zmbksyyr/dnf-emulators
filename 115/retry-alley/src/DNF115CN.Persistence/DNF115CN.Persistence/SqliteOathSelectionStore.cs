using System;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteOathSelectionStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_oath_selection(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    choice INTEGER NOT NULL CHECK(choice BETWEEN 1 AND 4294967295),\r\n    PRIMARY KEY(character_id,item_id));";
		sqliteCommand.ExecuteNonQuery();
	}

	public uint Read(long account, long character, uint item)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.choice FROM character_oath_selection s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND s.item_id=$i";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$i", item);
		return (sqliteCommand.ExecuteScalar() is long num) ? checked((uint)num) : 0u;
	}

	public InventoryUseResult? Select(long account, long character, InventoryItemRecord expected, uint choice, string key, byte[] identity, byte[] response)
	{
		if (expected.Address != new ItemAddress(3, 49) || expected.State.Length != 212 || choice == 0 || string.IsNullOrWhiteSpace(key) || key.Length > 128 || identity.Length != 16 || response.Length != 16)
		{
			throw new ArgumentException("Invalid oath selection transaction");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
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
		sqliteCommand.Parameters.AddWithValue("$i", expected.Item);
		sqliteCommand.Parameters.AddWithValue("$instance", expected.Instance);
		sqliteCommand.Parameters.AddWithValue("$state", expected.State);
		sqliteCommand.CommandText = "SELECT 1 FROM character_item i JOIN character c USING(character_id)\r\nWHERE i.character_id=$c AND c.account_id=$a AND c.level>=115 AND i.instance_id=$instance\r\n    AND i.item_id=$i AND i.space=3 AND i.slot=49 AND i.state=$state";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$choice", choice);
		sqliteCommand.CommandText = "INSERT INTO character_oath_selection VALUES($c,$i,$choice) ON CONFLICT(character_id,item_id) DO UPDATE SET choice=excluded.choice";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use VALUES($c,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}
}
