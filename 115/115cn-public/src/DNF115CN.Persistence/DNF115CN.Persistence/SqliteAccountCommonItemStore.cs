using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteAccountCommonItemStore(SqliteConnectionFactory factory, byte inventorySpace = 45)
{
	public const byte Space = 45;

	public const byte AccountInventorySpace = 44;

	public const short LastSlot = 49;

	public static bool IsAccountSpace(byte space)
	{
		if ((uint)(space - 44) <= 1u)
		{
			return true;
		}
		return false;
	}

	public static short MaximumSlot(byte space)
	{
		return space switch
		{
			44 => (short)63,
			45 => (short)49,
			_ => throw new ArgumentOutOfRangeException("space"),
		};
	}

	private static string Table(byte space)
	{
		return space switch
		{
			44 => "account_inventory_item",
			45 => "account_common_item",
			_ => throw new ArgumentOutOfRangeException("space"),
		};
	}

	internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction, byte space = 45)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE account_common_item(\r\n    instance_id INTEGER PRIMARY KEY,\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 2147483647),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 49),\r\n    state BLOB NOT NULL CHECK(length(state)=212),\r\n    sockets BLOB NOT NULL CHECK(length(sockets)=0),\r\n    auxiliary BLOB NOT NULL CHECK(length(auxiliary)=0),\r\n    fusion BLOB NOT NULL CHECK(length(fusion)=0),\r\n    UNIQUE(account_id,slot));";
		if (space != 45)
		{
			sqliteCommand.CommandText = sqliteCommand.CommandText.Replace("account_common_item", Table(space)).Replace("BETWEEN 0 AND 49", $"BETWEEN 0 AND {MaximumSlot(space)}");
		}
		sqliteCommand.ExecuteNonQuery();
	}

	public IReadOnlyList<InventoryItemRecord> List(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
		if (HasStaging(sqliteConnection, sqliteTransaction, account, inventorySpace))
		{
			Normalize(sqliteConnection, sqliteTransaction, account, null, inventorySpace);
		}
		List<InventoryItemRecord> result = Read(sqliteConnection, sqliteTransaction, account, inventorySpace);
		sqliteTransaction.Commit();
		return result;
	}

	private static bool HasStaging(SqliteConnection connection, SqliteTransaction transaction, long account, byte space)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item i JOIN character c USING(character_id) WHERE c.account_id=$account AND i.space=$space)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$space", space);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0)) != 0;
	}

	public bool UpdateStates(long account, long character, IReadOnlyList<InventoryStateUpdate> updates)
	{
		return UpdateStates(factory, account, character, updates, new byte[1] { inventorySpace });
	}

	internal static bool UpdateStates(SqliteConnectionFactory factory, long account, long character, IReadOnlyList<InventoryStateUpdate> updates, byte[] spaces)
	{
		if (updates.Count > spaces.Sum((byte s) => MaximumSlot(s) + 1) || updates.Any((InventoryStateUpdate u) => u.Instance <= 0 || u.Expected.Length != 212 || u.Replacement.Length != 212 || !((ReadOnlySpan<byte>)u.Expected.AsSpan(0, 10)).SequenceEqual((ReadOnlySpan<byte>)u.Replacement.AsSpan(0, 10))))
		{
			throw new ArgumentException("Common state repair cannot alter identity, slot or quantity");
		}
		SqliteConnection db = factory.Open();
		try
		{
			SqliteTransaction tx = db.BeginTransaction(deferred: false);
			try
			{
				using SqliteCommand sqliteCommand = db.CreateCommand();
				sqliteCommand.Transaction = tx;
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
				sqliteCommand.Parameters.AddWithValue("$character", character);
				sqliteCommand.Parameters.AddWithValue("$account", account);
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
				{
					return false;
				}
				Dictionary<byte, List<InventoryItemRecord>> dictionary = spaces.ToDictionary((byte space) => space, (byte space) => Read(db, tx, account, space));
				HashSet<(byte, long)> hashSet = new HashSet<(byte, long)>();
				foreach (InventoryStateUpdate update in updates)
				{
					byte? b = null;
					foreach (byte b2 in spaces)
					{
						if (dictionary[b2].FirstOrDefault((InventoryItemRecord i) => i.Instance == update.Instance && ((ReadOnlySpan<byte>)i.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)update.Expected)) != null && hashSet.Add((b2, update.Instance)))
						{
							b = b2;
							break;
						}
					}
					if (!b.HasValue)
					{
						return false;
					}
					using SqliteCommand sqliteCommand2 = db.CreateCommand();
					sqliteCommand2.Transaction = tx;
					sqliteCommand2.CommandText = "UPDATE " + Table(b.Value) + " SET state=$after WHERE account_id=$account AND instance_id=$instance AND state=$before";
					sqliteCommand2.Parameters.AddWithValue("$account", account);
					sqliteCommand2.Parameters.AddWithValue("$instance", update.Instance);
					sqliteCommand2.Parameters.AddWithValue("$before", update.Expected);
					sqliteCommand2.Parameters.AddWithValue("$after", update.Replacement);
					if (sqliteCommand2.ExecuteNonQuery() != 1)
					{
						return false;
					}
				}
				tx.Commit();
				return true;
			}
			finally
			{
				if (tx != null)
				{
					((IDisposable)tx).Dispose();
				}
			}
		}
		finally
		{
			if (db != null)
			{
				((IDisposable)db).Dispose();
			}
		}
	}

	private static List<InventoryItemRecord> Read(SqliteConnection db, SqliteTransaction tx, long account, byte space)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT instance_id,item_id,slot,state,sockets,auxiliary,fusion FROM " + Table(space) + " WHERE account_id=$account ORDER BY slot";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new InventoryItemRecord(sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), new ItemAddress(space, (short)sqliteDataReader.GetInt32(2)), (byte[])sqliteDataReader[3], (byte[])sqliteDataReader[4], (byte[])sqliteDataReader[5])
			{
				Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader[6])
			}));
		}
		return list;
	}

	internal static void Normalize(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations = null, byte space = 45)
	{
		if (!TryNormalize(db, tx, account, destinations, space))
			throw new InvalidDataException("Account common staging changed during normalization");
	}

	private static bool TryNormalize(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations, byte space)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$space", space);
		sqliteCommand.CommandText = "SELECT i.instance_id,i.item_id,i.slot,i.state,i.sockets,i.auxiliary,i.fusion,i.character_id,i.grant_key\r\nFROM character_item i JOIN character c USING(character_id) WHERE c.account_id=$account AND i.space=$space";
		List<(InventoryItemRecord, long, string)> list = new List<(InventoryItemRecord, long, string)>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add((checked(new InventoryItemRecord(sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), new ItemAddress(space, (short)sqliteDataReader.GetInt32(2)), (byte[])sqliteDataReader[3], (byte[])sqliteDataReader[4], (byte[])sqliteDataReader[5])
				{
					Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader[6])
				}), sqliteDataReader.GetInt64(7), sqliteDataReader.GetString(8)));
			}
		}
		foreach (var item in list)
		{
			if (!Transfer(db, tx, account, item.Item2, item.Item3, item.Item1, destinations, space))
			{
				return false;
			}
		}
		if (destinations != null && destinations.Count > 0)
		{
			Dictionary<long, InventoryItemRecord> dictionary = Read(db, tx, account, space).ToDictionary((InventoryItemRecord i) => i.Instance);
			long[] array = destinations.Keys.ToArray();
			foreach (long key in array)
			{
				destinations[key] = dictionary[destinations[key].Instance];
			}
		}
		return true;
	}

	internal static void NormalizeAll(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations = null)
	{
		if (!TryNormalizeAll(db, tx, account, destinations))
			throw new InvalidDataException("Account common staging changed during normalization");
	}

	// A failed transfer may already have removed its staging row. Always roll
	// back the enclosing transaction on false, including earlier deliveries.
	internal static bool TryNormalizeAll(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations = null)
	{
		byte[] array = new byte[2] { 44, 45 };
		foreach (byte space in array)
		{
			Dictionary<long, InventoryItemRecord> dictionary = ((destinations == null) ? null : new Dictionary<long, InventoryItemRecord>());
			if (!TryNormalize(db, tx, account, dictionary, space)) return false;
			if (dictionary == null)
			{
				continue;
			}
			foreach (KeyValuePair<long, InventoryItemRecord> item in dictionary)
			{
				destinations[item.Key] = item.Value;
			}
		}
		return true;
	}

	public bool Import(long account, long character, IReadOnlyList<InventoryItemRecord> sources)
	{
		if (sources.Select((InventoryItemRecord s) => s.Instance).Distinct().Count() != sources.Count || sources.Any((InventoryItemRecord s) => s.Address.Space != 0))
		{
			throw new ArgumentException("Invalid account common import");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		foreach (InventoryItemRecord source in sources)
		{
			sqliteCommand.Parameters.AddWithValue("$instance", source.Instance);
			sqliteCommand.CommandText = "SELECT grant_key FROM character_item WHERE character_id=$character AND instance_id=$instance";
			if (!(sqliteCommand.ExecuteScalar() is string key))
			{
				return false;
			}
			if (!Transfer(sqliteConnection, sqliteTransaction, account, character, key, source, null, inventorySpace))
			{
				return false;
			}
			sqliteCommand.Parameters.RemoveAt("$instance");
		}
		sqliteTransaction.Commit();
		return true;
	}

	private static bool Transfer(SqliteConnection db, SqliteTransaction tx, long account, long character, string key, InventoryItemRecord source, IDictionary<long, InventoryItemRecord>? destinations = null, byte space = 45)
	{
		int num;
		if (source.State.Length == 212 && source.Sockets.Length == 0 && source.Auxiliary.Length == 0 && source.AvatarSuffix == 0)
		{
			byte[] fusion = source.Fusion;
			if (fusion == null || fusion.Length <= 0)
			{
				num = ((BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item) ? 1 : 0);
				goto IL_0091;
			}
		}
		num = 1;
		goto IL_0091;
		IL_0091:
		bool flag = (byte)num != 0;
		if (!flag)
		{
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
			bool flag2 = ((num2 > int.MaxValue || num2 == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid account common full stack");
		}
		using (SqliteCommand sqliteCommand = db.CreateCommand())
		{
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$key", key);
			sqliteCommand.Parameters.AddWithValue("$instance", source.Instance);
			sqliteCommand.Parameters.AddWithValue("$item", source.Item);
			sqliteCommand.Parameters.AddWithValue("$space", source.Address.Space);
			sqliteCommand.Parameters.AddWithValue("$slot", source.Address.Slot);
			sqliteCommand.Parameters.AddWithValue("$state", source.State);
			sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance AND item_id=$item\r\nAND space=$space AND slot=$slot AND state=$state AND length(sockets)=0 AND length(auxiliary)=0 AND length(fusion)=0 AND avatar_suffix=0";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "SELECT item_id FROM storage_grant_origin WHERE account_id=$account AND character_id=$character AND grant_key=$key";
				if (sqliteCommand.ExecuteScalar() is long num3)
				{
					if (num3 != source.Item)
					{
						throw new InvalidDataException("Account common grant identity conflict");
					}
					flag = true;
				}
				else
				{
					List<InventoryItemRecord> source2 = Read(db, tx, account, space);
					uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
					InventoryItemRecord inventoryItemRecord = source2.FirstOrDefault(i => i.Item == source.Item &&
						InventoryStackCompatibility.SameMetadata(i.State, source.State) &&
						(long)BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)) + count <= int.MaxValue);
					if ((object)inventoryItemRecord != null)
					{
						byte[] array = inventoryItemRecord.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), checked(BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6)) + count));
						if (!Replace(db, tx, account, inventoryItemRecord, array))
						{
							throw new InvalidDataException("Account common merge conflict");
						}
						if (destinations != null)
						{
							destinations[source.Instance] = inventoryItemRecord with
							{
								State = array
							};
						}
						goto IL_040e;
					}
					HashSet<short> hashSet = source2.Select((InventoryItemRecord i) => i.Address.Slot).ToHashSet();
					int num4;
					for (num4 = 0; num4 <= MaximumSlot(space) && hashSet.Contains((short)num4); num4++)
					{
					}
					if (num4 <= MaximumSlot(space))
					{
						byte[] array2 = source.State.ToArray();
						BinaryPrimitives.WriteInt16LittleEndian(array2, (short)num4);
						sqliteCommand.Parameters["$slot"].Value = num4;
						sqliteCommand.Parameters["$state"].Value = array2;
						sqliteCommand.CommandText = "INSERT INTO " + Table(space) + " VALUES($instance,$account,$item,$slot,$state,X'',X'',X'')";
						sqliteCommand.ExecuteNonQuery();
						if (destinations != null)
						{
							destinations[source.Instance] = source with
							{
								Address = new ItemAddress(space, (short)num4),
								State = array2
							};
						}
						goto IL_040e;
					}
					flag = false;
				}
			}
			goto end_IL_00e3;
			IL_040e:
			sqliteCommand.CommandText = "INSERT INTO storage_grant_origin(account_id,character_id,grant_key,item_id) VALUES($account,$character,$key,$item)";
			sqliteCommand.ExecuteNonQuery();
			flag = true;
			end_IL_00e3:;
		}
		return flag;
	}

	// Keep the exact slot reserved by the reward planner. A concurrent grant must roll back
	// the disjoint operation, since the client receipt already contains this slot and quantity.
	internal static bool PlacePlannedGrant(SqliteConnection db, SqliteTransaction tx, long account, long character, long instance, byte space)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$instance", instance);
		cmd.Parameters.AddWithValue("$space", space);
		const string source = " FROM character_item WHERE character_id=$character AND instance_id=$instance AND space=$space";
		cmd.CommandText = $"INSERT INTO {Table(space)} (instance_id,account_id,item_id,slot,state,sockets,auxiliary,fusion) " +
			"SELECT instance_id,$account,item_id,slot,state,sockets,auxiliary,fusion" + source +
			" AND avatar_suffix=0 ON CONFLICT(account_id,slot) DO NOTHING";
		if (cmd.ExecuteNonQuery() != 1) return false;
		cmd.CommandText = "INSERT INTO storage_grant_origin SELECT $account,$character,grant_key,item_id" + source;
		if (cmd.ExecuteNonQuery() != 1) return false;
		cmd.CommandText = "DELETE" + source;
		return cmd.ExecuteNonQuery() == 1;
	}

	internal static bool Replace(SqliteConnection db, SqliteTransaction tx, long account, InventoryItemRecord before, byte[]? after)
	{
		int num;
		if (IsAccountSpace(before.Address.Space) && before.State.Length == 212 && before.Sockets.Length == 0 && before.Auxiliary.Length == 0)
		{
			byte[] fusion = before.Fusion;
			num = ((fusion != null && fusion.Length > 0) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		if (!flag)
		{
			bool flag2 = after != null;
			if (flag2)
			{
				bool flag3 = after.Length != 212 || !((ReadOnlySpan<byte>)before.State.AsSpan(0, 6)).SequenceEqual((ReadOnlySpan<byte>)after.AsSpan(0, 6)) || !((ReadOnlySpan<byte>)before.State.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)after.AsSpan(10));
				if (!flag3)
				{
					uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(6));
					bool flag4 = ((num2 > int.MaxValue || num2 == 0) ? true : false);
					flag3 = flag4;
				}
				flag2 = flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid account common replacement");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$instance", before.Instance);
		sqliteCommand.Parameters.AddWithValue("$item", before.Item);
		sqliteCommand.Parameters.AddWithValue("$slot", before.Address.Slot);
		sqliteCommand.Parameters.AddWithValue("$before", before.State);
		if (after != null)
		{
			sqliteCommand.Parameters.AddWithValue("$after", after);
		}
		sqliteCommand.CommandText = ((after == null) ? ("DELETE FROM " + Table(before.Address.Space)) : ("UPDATE " + Table(before.Address.Space) + " SET state=$after")) + " WHERE account_id=$account AND instance_id=$instance AND item_id=$item AND slot=$slot AND state=$before AND length(sockets)=0 AND length(auxiliary)=0 AND length(fusion)=0";
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
