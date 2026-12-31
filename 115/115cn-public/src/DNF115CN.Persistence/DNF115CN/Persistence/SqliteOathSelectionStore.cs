using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteOathSelectionStore(SqliteConnectionFactory factory)
{
	internal static void EnsurePerformanceSchema(SqliteConnection db)
	{
		using var sql = db.CreateCommand();
		sql.CommandText = """
			CREATE TABLE IF NOT EXISTS character_oath_performance(
				character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
				item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
				performed_at INTEGER NOT NULL CHECK(performed_at>=0),
				PRIMARY KEY(character_id,item_id));
			""";
		sql.ExecuteNonQuery();
	}

	public bool MarkPerformance(long account, long character, uint item)
	{
		using var db = factory.Open();
		using var sql = db.CreateCommand();
		sql.CommandText = """
			INSERT INTO character_oath_performance(character_id,item_id,performed_at)
			SELECT character_id,$item,unixepoch() FROM character WHERE account_id=$a AND character_id=$c
			ON CONFLICT(character_id,item_id) DO NOTHING
			""";
		sql.Parameters.AddWithValue("$a", account);
		sql.Parameters.AddWithValue("$c", character);
		sql.Parameters.AddWithValue("$item", item);
		return sql.ExecuteNonQuery() == 1;
	}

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

	public InventoryUseResult? Select(long account, long character, InventoryItemRecord expected, uint choice, string key, byte[] identity, byte[] response, IReadOnlyList<uint>? groupItems = null, uint requestItem = 0)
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
		sqliteCommand.CommandText = "INSERT INTO character_oath_selection(character_id,item_id,choice) VALUES($c,$i,$choice) ON CONFLICT(character_id,item_id) DO UPDATE SET choice=excluded.choice";
		sqliteCommand.ExecuteNonQuery();
		if (groupItems != null && groupItems.Count > 0)
		{
			bool containsRequest = false;
			List<uint> validGroupItems = new List<uint>(groupItems.Count);
			for (int idx = 0; idx < groupItems.Count; idx++)
			{
				uint member = groupItems[idx];
				if (member >= 1 && member <= 4294967294u)
				{
					validGroupItems.Add(member);
					if (member == requestItem)
					{
						containsRequest = true;
					}
				}
			}
			if (containsRequest && requestItem != expected.Item)
			{
				using SqliteCommand upsertReq = sqliteConnection.CreateCommand();
				upsertReq.Transaction = sqliteTransaction;
				upsertReq.CommandText = "INSERT INTO character_oath_selection(character_id,item_id,choice) VALUES($c,$req,$choice) ON CONFLICT(character_id,item_id) DO UPDATE SET choice=excluded.choice";
				upsertReq.Parameters.AddWithValue("$c", character);
				upsertReq.Parameters.AddWithValue("$req", requestItem);
				upsertReq.Parameters.AddWithValue("$choice", choice);
				upsertReq.ExecuteNonQuery();
			}
			if (validGroupItems.Count > 0)
			{
				using SqliteCommand syncGroup = sqliteConnection.CreateCommand();
				syncGroup.Transaction = sqliteTransaction;
				StringBuilder sql = new StringBuilder("UPDATE character_oath_selection SET choice=$choice WHERE character_id=$c AND item_id IN (");
				syncGroup.Parameters.AddWithValue("$c", character);
				syncGroup.Parameters.AddWithValue("$choice", choice);
				for (int idx = 0; idx < validGroupItems.Count; idx++)
				{
					if (idx > 0)
					{
						sql.Append(',');
					}
					string paramName = "$g" + idx;
					sql.Append(paramName);
					syncGroup.Parameters.AddWithValue(paramName, validGroupItems[idx]);
				}
				sql.Append(')');
				syncGroup.CommandText = sql.ToString();
				syncGroup.ExecuteNonQuery();
			}
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}
}
