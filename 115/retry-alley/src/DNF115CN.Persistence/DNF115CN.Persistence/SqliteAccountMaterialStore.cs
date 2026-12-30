using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteAccountMaterialStore(SqliteConnectionFactory factory)
{
	public static IReadOnlyList<uint> ItemIds { get; } = Array.AsReadOnly(new uint[17]
	{
		3033u, 3034u, 3035u, 3036u, 3037u, 3262u, 10100115u, 10100116u, 10099773u, 10099774u,
		10099775u, 10158124u, 10361512u, 10361513u, 10361514u, 10361515u, 10361516u
	});

	public static bool Contains(uint item)
	{
		return ItemIds.Contains(item);
	}

	public IReadOnlyDictionary<uint, uint> List(long account)
	{
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			Normalize(sqliteConnection, sqliteTransaction, account);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "SELECT item_id,count FROM account_material WHERE account_id=$account";
			sqliteCommand.Parameters.AddWithValue("$account", account);
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					dictionary.Add((uint)sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1));
				}
			}
			sqliteTransaction.Commit();
			return dictionary;
		}
	}

	// Predict the existing migration's ledger totals without moving or deleting any rows.
	internal IReadOnlyDictionary<uint, uint> Preview(long account)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: true);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.CommandText = "SELECT item_id,count FROM account_material WHERE account_id=$account";
		var counts = new Dictionary<uint, uint>();
		using (var reader = cmd.ExecuteReader())
		{
			while (reader.Read()) counts.Add(checked((uint)reader.GetInt64(0)), checked((uint)reader.GetInt64(1)));
		}
		cmd.CommandText = "SELECT i.item_id,i.state,s.item_id FROM character_item i JOIN character c USING(character_id) "
			+ "LEFT JOIN account_material_source s ON s.character_id=i.character_id AND s.grant_key=i.grant_key "
			+ "WHERE c.account_id=$account AND i.space IN(0,36) AND i.item_id IN(" + string.Join(',', ItemIds) + ")";
		using var staged = cmd.ExecuteReader();
		while (staged.Read())
		{
			uint item = checked((uint)staged.GetInt64(0));
			var state = (byte[])staged[1];
			if (state.Length != 212) throw new InvalidDataException("Invalid legacy shared material state");
			if (!staged.IsDBNull(2))
			{
				if (staged.GetInt64(2) != item) throw new InvalidDataException("Shared material grant identity conflict");
				continue;
			}
			uint count = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
			if (count > int.MaxValue) throw new InvalidDataException("Invalid shared material grant");
			uint total = checked(counts.GetValueOrDefault(item) + count);
			if (total > int.MaxValue) throw new InvalidDataException("Shared material total exceeds storage range");
			counts[item] = total;
		}
		return counts;
	}

	internal static void Normalize(SqliteConnection connection, SqliteTransaction transaction, long account)
	{
		SqliteAccountCommonItemStore.NormalizeAll(connection, transaction, account);
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT i.instance_id,i.character_id,i.grant_key,i.item_id,i.state FROM character_item i JOIN character c USING(character_id) WHERE c.account_id=$account AND i.space IN(0,36) AND i.item_id IN(" + string.Join(',', ItemIds) + ")";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		List<(long, long, string, uint, uint)> list = new List<(long, long, string, uint, uint)>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				byte[] array = (byte[])sqliteDataReader[4];
				if (array.Length != 212)
				{
					throw new InvalidDataException("Invalid legacy shared material state");
				}
				list.Add((sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1), sqliteDataReader.GetString(2), checked((uint)sqliteDataReader.GetInt64(3)), BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6))));
			}
		}
		foreach (var item in list)
		{
			using SqliteCommand sqliteCommand2 = connection.CreateCommand();
			sqliteCommand2.Transaction = transaction;
			sqliteCommand2.CommandText = "INSERT OR IGNORE INTO account_material_source VALUES($character,$key,$item)";
			sqliteCommand2.Parameters.AddWithValue("$character", item.Item2);
			sqliteCommand2.Parameters.AddWithValue("$key", item.Item3);
			sqliteCommand2.Parameters.AddWithValue("$item", item.Item4);
			if (sqliteCommand2.ExecuteNonQuery() == 1)
			{
				Add(connection, transaction, account, item.Item4, item.Item5);
			}
			else
			{
				sqliteCommand2.CommandText = "SELECT item_id FROM account_material_source WHERE character_id=$character AND grant_key=$key";
				if (Convert.ToUInt32(sqliteCommand2.ExecuteScalar()) != item.Item4)
				{
					throw new InvalidDataException("Shared material grant identity conflict");
				}
			}
			using SqliteCommand sqliteCommand3 = connection.CreateCommand();
			sqliteCommand3.Transaction = transaction;
			sqliteCommand3.CommandText = "DELETE FROM character_item WHERE instance_id=$instance";
			sqliteCommand3.Parameters.AddWithValue("$instance", item.Item1);
			sqliteCommand3.ExecuteNonQuery();
		}
	}

	internal static void Add(SqliteConnection connection, SqliteTransaction transaction, long account, uint item, uint count)
	{
		if (!Contains(item) || count > int.MaxValue)
		{
			throw new InvalidDataException("Invalid shared material grant");
		}
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "INSERT INTO account_material VALUES($account,$item,$count) ON CONFLICT(account_id,item_id) DO UPDATE SET count=count+$count";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$item", item);
		sqliteCommand.Parameters.AddWithValue("$count", count);
		sqliteCommand.ExecuteNonQuery();
	}
}
