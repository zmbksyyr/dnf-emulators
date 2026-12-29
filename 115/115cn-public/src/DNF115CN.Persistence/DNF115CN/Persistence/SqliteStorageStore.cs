using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteStorageStore(SqliteConnectionFactory factory, ushort initialCapacity = 24)
{
	public StorageSnapshot Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
		StorageSnapshot result = Read(sqliteConnection, sqliteTransaction, account, character);
		sqliteTransaction.Commit();
		return result;
	}

	private StorageSnapshot Read(SqliteConnection db, SqliteTransaction tx, long account, long character)
	{
		checked
		{
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
			if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
			{
				throw new InvalidDataException("Character does not belong to this account");
			}
			ushort num = initialCapacity;
			ushort num2 = initialCapacity;
			ushort num3 = 0;
			uint num4 = 0u;
			sqliteCommand.CommandText = "SELECT space,capacity FROM character_storage_capacity WHERE character_id=$character";
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					if (sqliteDataReader.GetInt32(0) == 2)
					{
						num = (ushort)sqliteDataReader.GetInt32(1);
					}
					else
					{
						num2 = (ushort)sqliteDataReader.GetInt32(1);
					}
				}
			}
			sqliteCommand.CommandText = "SELECT capacity,gold FROM account_storage WHERE account_id=$account";
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader2.Read())
				{
					num3 = (ushort)sqliteDataReader2.GetInt32(0);
					num4 = (uint)sqliteDataReader2.GetInt64(1);
				}
			}
			sqliteCommand.CommandText = "SELECT gold FROM character_wallet WHERE character_id=$character";
			uint num5 = (uint)Convert.ToInt64(sqliteCommand.ExecuteScalar() ?? ((object)0L));
			sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character\r\nUNION ALL SELECT instance_id,item_id,12,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM account_storage_item WHERE account_id=$account\r\nORDER BY space,slot";
			List<InventoryItemRecord> list = new List<InventoryItemRecord>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					list.Add(new InventoryItemRecord(sqliteDataReader3.GetInt64(0), (uint)sqliteDataReader3.GetInt64(1), new ItemAddress((byte)sqliteDataReader3.GetInt32(2), (short)sqliteDataReader3.GetInt32(3)), (byte[])sqliteDataReader3[4], (byte[])sqliteDataReader3[5], (byte[])sqliteDataReader3[6])
					{
						Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader3[7]),
						AvatarSuffix = (uint)sqliteDataReader3.GetInt64(8)
					});
				}
			}
			sqliteCommand.CommandText = "SELECT base_instance,look_instance FROM character_item_appearance\r\nWHERE base_instance IN(SELECT instance_id FROM character_item WHERE character_id=$character)";
			SortedSet<long> sortedSet = new SortedSet<long>();
			using (SqliteDataReader sqliteDataReader4 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader4.Read())
				{
					sortedSet.Add(sqliteDataReader4.GetInt64(0));
					sortedSet.Add(sqliteDataReader4.GetInt64(1));
				}
			}
			sqliteCommand.CommandText = "SELECT item_id,count FROM account_material WHERE account_id=$account ORDER BY item_id";
			SortedDictionary<uint, uint> sortedDictionary = new SortedDictionary<uint, uint>();
			using (SqliteDataReader sqliteDataReader5 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader5.Read())
				{
					sortedDictionary.Add((uint)sqliteDataReader5.GetInt64(0), (uint)sqliteDataReader5.GetInt64(1));
				}
			}
			string revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				account = account,
				character = character,
				first = num,
				second = num2,
				shared = num3,
				gold = num4,
				wallet = num5,
				items = list,
				linked = sortedSet,
				materials = sortedDictionary
			})));
			return new StorageSnapshot(account, character, num, num2, num3, num4, num5, list, sortedSet.ToArray(), revision, sortedDictionary);
		}
	}

	public StorageReceipt Apply(long account, long character, string key, byte[] identity, string? expectedRevision, Func<StorageSnapshot, StoragePlan> plan)
	{
		bool flag = string.IsNullOrWhiteSpace(key) || key.Length > 160;
		if (!flag)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid storage operation identity");
		}
		byte[] array = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { account, character, identity, expectedRevision }));
		SqliteCommand q;
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			q = sqliteConnection.CreateCommand();
			try
			{
				q.Transaction = sqliteTransaction;
				q.Parameters.AddWithValue("$account", account);
				q.Parameters.AddWithValue("$character", character);
				q.Parameters.AddWithValue("$key", key);
				StorageSnapshot storageSnapshot = Read(sqliteConnection, sqliteTransaction, account, character);
				q.CommandText = "SELECT fingerprint,response FROM storage_operation WHERE account_id=$account AND operation_key=$key";
				using (SqliteDataReader sqliteDataReader = q.ExecuteReader())
				{
					if (sqliteDataReader.Read())
					{
						if (!((ReadOnlySpan<byte>)((byte[])sqliteDataReader[0]).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
						{
							throw new InvalidDataException("Storage operation key reused with another request");
						}
						return new StorageReceipt(Replayed: true, (byte[])sqliteDataReader[1], storageSnapshot);
					}
				}
				if (expectedRevision != null && expectedRevision != storageSnapshot.Revision)
				{
					throw new InvalidDataException("Storage changed; refresh before retrying");
				}
				StoragePlan change = plan(storageSnapshot);
				if (change.Response.Length > 65536 || change.Changes.Select((StorageItemChange x) => x.Instance).Distinct().Count() != change.Changes.Count || change.Added.Any((InventoryItemRecord x) => x.Instance != 0))
				{
					throw new InvalidDataException("Invalid storage plan");
				}
				Dictionary<long, InventoryItemRecord> dictionary = storageSnapshot.Items.ToDictionary((InventoryItemRecord x) => x.Instance);
				foreach (StorageItemChange change2 in change.Changes)
				{
					if (dictionary.ContainsKey(change2.Instance))
					{
						InventoryItemRecord after = change2.After;
						if ((object)after == null || (after.Instance == change2.Instance && after.Item == dictionary[change2.Instance].Item))
						{
							continue;
						}
					}
					throw new InvalidDataException("Storage plan changed an unowned item");
				}
				InventoryItemRecord[] array2 = storageSnapshot.Items.Where((InventoryItemRecord x) => !change.Changes.Any((StorageItemChange c) => c.Instance == x.Instance)).Concat(from x in change.Changes
					where (object)x.After != null
					select x.After).Concat(change.Added)
					.ToArray();
				if (array2.Select((InventoryItemRecord x) => x.Address).Distinct().Count() != array2.Length || array2.Any((InventoryItemRecord x) =>
				{
					bool flag4 = x.Address.Space == byte.MaxValue || x.Address.Slot < 0;
					if (!flag4)
					{
						uint item = x.Item;
						bool flag5 = ((item == 0 || item == uint.MaxValue) ? true : false);
						flag4 = flag5;
					}
					bool flag6 = flag4;
					if (!flag6)
					{
						int num5 = x.State.Length;
						bool flag5 = ((num5 > 65536 || num5 == 0) ? true : false);
						flag6 = flag5;
					}
					return flag6 || x.Sockets.Length > 65536 || x.Auxiliary.Length > 65536;
				}))
				{
					throw new InvalidDataException("Invalid storage destination or instance");
				}
				ushort first = change.FirstCapacity ?? storageSnapshot.FirstCapacity;
				ushort second = change.SecondCapacity ?? storageSnapshot.SecondCapacity;
				ushort shared = change.AccountCapacity ?? storageSnapshot.AccountCapacity;
				if (first == 0 || second == 0 || array2.Any((InventoryItemRecord x) => x.Address.Space switch
				{
					2 => x.Address.Slot >= first, 
					49 => x.Address.Slot >= second, 
					12 => x.Address.Slot >= shared, 
					_ => false, 
				}) || (shared == 0 && (change.AccountGold ?? storageSnapshot.AccountGold) != 0))
				{
					throw new InvalidDataException("Storage capacity would lose assets");
				}
				q.Parameters.AddWithValue("$instance", 0L);
				q.Parameters.AddWithValue("$slot", 0);
				q.Parameters.AddWithValue("$space", 0);
				q.Parameters.AddWithValue("$item", 0L);
				q.Parameters.AddWithValue("$state", Array.Empty<byte>());
				q.Parameters.AddWithValue("$sockets", Array.Empty<byte>());
				q.Parameters.AddWithValue("$aux", Array.Empty<byte>());
				q.Parameters.AddWithValue("$grant", "");
				q.Parameters.AddWithValue("$fusion", Array.Empty<byte>());
				q.Parameters.AddWithValue("$avatarSuffix", 0L);
				int num2 = 0;
				foreach (StorageItemChange change3 in change.Changes)
				{
					InventoryItemRecord inventoryItemRecord = dictionary[change3.Instance];
					q.Parameters["$instance"].Value = inventoryItemRecord.Instance;
					bool flag3 = (object)change3.After != null && inventoryItemRecord.Address.Space == 12 != (change3.After.Address.Space == 12);
					if ((flag3 || (object)change3.After == null) && storageSnapshot.LinkedInstances.Contains(inventoryItemRecord.Instance))
					{
						throw new InvalidDataException("Detach appearance before transferring this instance");
					}
					if (inventoryItemRecord.Address.Space == 12)
					{
						q.CommandText = "DELETE FROM account_storage_item WHERE account_id=$account AND instance_id=$instance";
						q.ExecuteNonQuery();
					}
					else if (((object)change3.After == null) | flag3)
					{
						q.CommandText = "INSERT OR IGNORE INTO storage_grant_origin SELECT $account,character_id,grant_key,item_id FROM character_item WHERE instance_id=$instance AND character_id=$character";
						q.ExecuteNonQuery();
						q.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
						q.ExecuteNonQuery();
					}
					else
					{
						q.Parameters["$slot"].Value = num2++;
						q.CommandText = "UPDATE character_item SET space=255,slot=$slot WHERE character_id=$character AND instance_id=$instance";
						q.ExecuteNonQuery();
					}
				}
				foreach (StorageItemChange item2 in change.Changes.Where((StorageItemChange x) => (object)x.After != null))
				{
					InventoryItemRecord after2 = item2.After;
					Values(after2);
					if (after2.Address.Space == 12)
					{
						InsertShared();
					}
					else if (dictionary[item2.Instance].Address.Space == 12)
					{
						q.CommandText = "INSERT INTO character_item(instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($instance,$character,$grant,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix)";
						q.ExecuteNonQuery();
					}
					else
					{
						q.CommandText = "UPDATE character_item SET space=$space,slot=$slot,state=$state,sockets=$sockets,auxiliary=$aux,fusion=$fusion,avatar_suffix=$avatarSuffix WHERE character_id=$character AND instance_id=$instance";
						q.ExecuteNonQuery();
					}
				}
				int num3 = 0;
				foreach (InventoryItemRecord item3 in change.Added)
				{
					Values(item3);
					q.Parameters["$grant"].Value = $"storage-add:{account}:{key}:{num3++}";
					if (item3.Address.Space == 12)
					{
						q.Parameters["$space"].Value = 255;
						q.Parameters["$slot"].Value = 0;
					}
					q.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($character,$grant,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix); SELECT last_insert_rowid()";
					long num4 = Convert.ToInt64(q.ExecuteScalar());
					if (item3.Address.Space == 12)
					{
						q.Parameters["$instance"].Value = num4;
						q.CommandText = "DELETE FROM character_item WHERE instance_id=$instance";
						q.ExecuteNonQuery();
						q.Parameters["$slot"].Value = item3.Address.Slot;
						InsertShared();
					}
				}
				foreach (KeyValuePair<uint, uint> item4 in change.MaterialCosts ?? new Dictionary<uint, uint>())
				{
					if (item4.Value == 0 || !SqliteAccountMaterialStore.Contains(item4.Key) || storageSnapshot.Materials.GetValueOrDefault(item4.Key) < item4.Value)
					{
						throw new InvalidDataException("Insufficient account material");
					}
					q.Parameters["$item"].Value = (long)item4.Key;
					q.Parameters["$slot"].Value = (long)item4.Value;
					q.CommandText = "UPDATE account_material SET count=count-$slot WHERE account_id=$account AND item_id=$item AND count>=$slot";
					if (q.ExecuteNonQuery() != 1)
					{
						throw new InvalidDataException("Account material changed");
					}
				}
				q.Parameters.AddWithValue("$first", first);
				q.Parameters.AddWithValue("$second", second);
				q.Parameters.AddWithValue("$capacity", shared);
				q.Parameters.AddWithValue("$gold", (long)(change.AccountGold ?? storageSnapshot.AccountGold));
				q.Parameters.AddWithValue("$wallet", (long)(change.CharacterGold ?? storageSnapshot.CharacterGold));
				q.CommandText = "INSERT INTO character_storage_capacity(character_id,space,capacity) VALUES($character,2,$first) ON CONFLICT(character_id,space) DO UPDATE SET capacity=$first;\r\nINSERT INTO character_storage_capacity(character_id,space,capacity) VALUES($character,49,$second) ON CONFLICT(character_id,space) DO UPDATE SET capacity=$second;\r\nINSERT INTO account_storage(account_id,capacity,gold) VALUES($account,$capacity,$gold) ON CONFLICT(account_id) DO UPDATE SET capacity=$capacity,gold=$gold;\r\nINSERT INTO character_wallet(character_id,gold) VALUES($character,$wallet) ON CONFLICT(character_id) DO UPDATE SET gold=$wallet;";
				q.ExecuteNonQuery();
				StorageSnapshot storageSnapshot2 = Read(sqliteConnection, sqliteTransaction, account, character);
				q.Parameters.AddWithValue("$fingerprint", array);
				q.Parameters.AddWithValue("$response", change.Response);
				q.Parameters.AddWithValue("$before", storageSnapshot.Revision);
				q.Parameters.AddWithValue("$after", storageSnapshot2.Revision);
				q.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				q.CommandText = "INSERT INTO storage_operation(account_id,operation_key,character_id,fingerprint,response,before_revision,after_revision,created_at) VALUES($account,$key,$character,$fingerprint,$response,$before,$after,$now)";
				q.ExecuteNonQuery();
				sqliteTransaction.Commit();
				return new StorageReceipt(Replayed: false, change.Response.ToArray(), storageSnapshot2);
			}
			finally
			{
				if (q != null)
				{
					((IDisposable)q).Dispose();
				}
			}
		}
		void InsertShared()
		{
			q.CommandText = "INSERT INTO account_storage_item(instance_id,account_id,item_id,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($instance,$account,$item,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix)";
			q.ExecuteNonQuery();
		}
		void Values(InventoryItemRecord item)
		{
			q.Parameters["$instance"].Value = item.Instance;
			q.Parameters["$item"].Value = (long)item.Item;
			q.Parameters["$space"].Value = item.Address.Space;
			q.Parameters["$slot"].Value = item.Address.Slot;
			byte[] state = item.State;
            if (state.Length == 212 && System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(state) != item.Address.Slot)
            {
                state = state.ToArray();
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(state, item.Address.Slot);
            }
            q.Parameters["$state"].Value = state;
			q.Parameters["$sockets"].Value = item.Sockets;
			q.Parameters["$aux"].Value = item.Auxiliary;
			q.Parameters["$grant"].Value = $"storage:{item.Instance}";
			q.Parameters["$fusion"].Value = item.Fusion ?? Array.Empty<byte>();
			q.Parameters["$avatarSuffix"].Value = (long)item.AvatarSuffix;
		}
	}
}
