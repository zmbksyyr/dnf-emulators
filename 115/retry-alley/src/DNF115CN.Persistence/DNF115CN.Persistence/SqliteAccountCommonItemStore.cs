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
			44 => 63, 
			45 => 49, 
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
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		Normalize(sqliteConnection, sqliteTransaction, account, null, inventorySpace);
		List<InventoryItemRecord> result = Read(sqliteConnection, sqliteTransaction, account, inventorySpace);
		sqliteTransaction.Commit();
		return result;
	}

	// Match Transfer's merge and slot allocation in memory, in the order used by NormalizeProjected.
	internal static IReadOnlyList<InventoryItemRecord> Preview(SqliteConnection db, SqliteTransaction tx, long account, byte space)
	{
		var items = Read(db, tx, account, space);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.Parameters.AddWithValue("$space", space);
		cmd.CommandText = "SELECT i.instance_id,i.item_id,i.state,length(i.sockets),length(i.auxiliary),length(i.fusion),i.avatar_suffix,o.item_id "
			+ "FROM character_item i JOIN character c USING(character_id) "
			+ "LEFT JOIN storage_grant_origin o ON o.account_id=c.account_id AND o.character_id=i.character_id AND o.grant_key=i.grant_key "
			+ "WHERE c.account_id=$account AND i.space=$space ORDER BY i.instance_id";
		using var reader = cmd.ExecuteReader();
		while (reader.Read())
		{
			long instance = reader.GetInt64(0);
			uint item = checked((uint)reader.GetInt64(1));
			var state = (byte[])reader[2];
			if (state.Length != 212 || reader.GetInt64(3) != 0 || reader.GetInt64(4) != 0
				|| reader.GetInt64(5) != 0 || reader.GetInt64(6) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != item)
				throw new InvalidDataException("Invalid account common full stack");
			uint count = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
			if (count == 0 || count > int.MaxValue) throw new InvalidDataException("Invalid account common full stack");
			if (!reader.IsDBNull(7))
			{
				if (reader.GetInt64(7) != item) throw new InvalidDataException("Account common grant identity conflict");
				continue;
			}
			int merge = items.FindIndex(i => CanMerge(i, item, state, count));
			if (merge >= 0)
			{
				var merged = items[merge].State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(merged.AsSpan(6), checked(BinaryPrimitives.ReadUInt32LittleEndian(merged.AsSpan(6)) + count));
				items[merge] = items[merge] with { State = merged };
				continue;
			}
			var occupied = items.Select(i => i.Address.Slot).ToHashSet();
			short slot = 0;
			while (slot <= MaximumSlot(space) && occupied.Contains(slot)) slot++;
			if (slot > MaximumSlot(space)) throw new InvalidDataException("No room for account common staging");
			BinaryPrimitives.WriteInt16LittleEndian(state, slot);
			items.Add(new InventoryItemRecord(instance, item, new ItemAddress(space, slot), state, Array.Empty<byte>(), Array.Empty<byte>()));
			items.Sort((a, b) => a.Address.Slot.CompareTo(b.Address.Slot));
		}
		return items;
	}

	internal static void NormalizeProjected(SqliteConnection db, SqliteTransaction tx, long account)
	{
		NormalizeCore(db, tx, account, null, AccountInventorySpace, projectedOrder: true);
		NormalizeCore(db, tx, account, null, Space, projectedOrder: true);
	}

	private static bool CanMerge(InventoryItemRecord destination, uint item, byte[] state, uint count)
		=> destination.Item == item && destination.State.AsSpan(2, 4).SequenceEqual(state.AsSpan(2, 4))
			&& destination.State.AsSpan(10).SequenceEqual(state.AsSpan(10))
			&& (long)BinaryPrimitives.ReadUInt32LittleEndian(destination.State.AsSpan(6)) + count <= int.MaxValue;

	public bool UpdateStates(long account, long character, IReadOnlyList<InventoryStateUpdate> updates)
	{
		return UpdateStates(factory, account, character, updates, new byte[1] { inventorySpace });
	}

	internal static bool UpdateStates(SqliteConnectionFactory factory, long account, long character, IReadOnlyList<InventoryStateUpdate> updates, byte[] spaces)
	{
		if (updates.Count > spaces.Sum((byte s) => MaximumSlot(s) + 1) || updates.Select((InventoryStateUpdate u) => u.Instance).Distinct().Count() != updates.Count || updates.Any((InventoryStateUpdate u) => u.Instance <= 0 || u.Expected.Length != 212 || u.Replacement.Length != 212 || !((ReadOnlySpan<byte>)u.Expected.AsSpan(0, 10)).SequenceEqual((ReadOnlySpan<byte>)u.Replacement.AsSpan(0, 10))))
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
				Dictionary<long, byte> dictionary = spaces.SelectMany((byte space) => Read(db, tx, account, space)).ToDictionary((InventoryItemRecord i) => i.Instance, (InventoryItemRecord i) => i.Address.Space);
				foreach (InventoryStateUpdate update in updates)
				{
					if (!dictionary.TryGetValue(update.Instance, out var value))
					{
						return false;
					}
					using SqliteCommand sqliteCommand2 = db.CreateCommand();
					sqliteCommand2.Transaction = tx;
					sqliteCommand2.CommandText = "UPDATE " + Table(value) + " SET state=$after WHERE account_id=$account AND instance_id=$instance AND state=$before";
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
		=> NormalizeCore(db, tx, account, destinations, space, projectedOrder: false);

	private static void NormalizeCore(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations, byte space, bool projectedOrder)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$space", space);
		sqliteCommand.CommandText = "SELECT i.instance_id,i.item_id,i.slot,i.state,i.sockets,i.auxiliary,i.fusion,i.character_id,i.grant_key\r\nFROM character_item i JOIN character c USING(character_id) WHERE c.account_id=$account AND i.space=$space" + (projectedOrder ? " ORDER BY i.instance_id" : "");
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
				throw new InvalidDataException("Account common staging changed during normalization");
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
	}

	internal static void NormalizeAll(SqliteConnection db, SqliteTransaction tx, long account, IDictionary<long, InventoryItemRecord>? destinations = null)
	{
		byte[] array = new byte[2] { 44, 45 };
		foreach (byte space in array)
		{
			Dictionary<long, InventoryItemRecord> dictionary = ((destinations == null) ? null : new Dictionary<long, InventoryItemRecord>());
			Normalize(db, tx, account, dictionary, space);
			if (dictionary == null)
			{
				continue;
			}
			foreach (KeyValuePair<long, InventoryItemRecord> item in dictionary)
			{
				destinations[item.Key] = item.Value;
			}
		}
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
					InventoryItemRecord inventoryItemRecord = source2.FirstOrDefault(i => CanMerge(i, source.Item, source.State, count));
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
			sqliteCommand.CommandText = "INSERT INTO storage_grant_origin VALUES($account,$character,$key,$item)";
			sqliteCommand.ExecuteNonQuery();
			flag = true;
			end_IL_00e3:;
		}
		return flag;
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
