using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore(SqliteConnectionFactory factory)
{
	private const string Columns = "instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix";

	private static long ClampGold(long gold) => Math.Clamp(gold, 0L, (long)uint.MaxValue);

	private static uint ClampGoldToUInt32(long gold) => (uint)Math.Clamp(gold, 0L, (long)uint.MaxValue);

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public AccountVaultGoldBalance? AccountVaultGold(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.capacity,s.gold FROM account_storage s\r\nJOIN character c ON c.account_id=s.account_id\r\nWHERE s.account_id=$account AND c.character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? new AccountVaultGoldBalance(checked((ushort)sqliteDataReader.GetInt32(0)), ClampGoldToUInt32(sqliteDataReader.GetInt64(1))) : null;
	}

	public bool SetGold(long account, long character, long gold)
	{
		bool flag = ((gold < 0 || gold > uint.MaxValue) ? true : false);
		if (flag)
		{
			throw new ArgumentOutOfRangeException("gold");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold)\nON CONFLICT(character_id) DO UPDATE SET gold=$gold";
				sqliteCommand.Parameters.AddWithValue("$gold", gold);
				sqliteCommand.ExecuteNonQuery();
				sqliteTransaction.Commit();
				flag = true;
			}
		}
		return flag;
	}

	public bool ApplyStandaloneAuctionEconomy(IReadOnlyList<SpecialDungeonEconomy> economy)
	{
		if (economy.Count == 0)
		{
			return true;
		}
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);
		foreach (SpecialDungeonEconomy entry in economy)
		{
			long account = entry.Owner.Account;
			long character = entry.Owner.Character;
			if (entry.GoldCost != 0 || entry.GoldReward != 0)
			{
				using SqliteCommand sel = db.CreateCommand();
				sel.Transaction = tx;
				sel.Parameters.AddWithValue("$c", character);
				sel.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$c),0)";
				long actualGold = ClampGold(Convert.ToInt64(sel.ExecuteScalar()));
				if (actualGold != entry.ExpectedGold || actualGold < entry.GoldCost)
				{
					return false;
				}
				long nextGold = Math.Clamp(actualGold - (long)entry.GoldCost + entry.GoldReward, 0L, (long)uint.MaxValue);
				using SqliteCommand upd = db.CreateCommand();
				upd.Transaction = tx;
				upd.Parameters.AddWithValue("$c", character);
				upd.Parameters.AddWithValue("$next", nextGold);
				upd.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($c,$next) ON CONFLICT(character_id) DO UPDATE SET gold=$next";
				upd.ExecuteNonQuery();
			}
			if (entry.Mail is { } mail && !QueueMail(db, tx, account, character, mail.Request, mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt))
			{
				return false;
			}
		}
		tx.Commit();
		return true;
	}

	public bool SetSharedMaterial(long account, uint item, uint count)
	{
		if (!SqliteAccountMaterialStore.Contains(item))
		{
			throw new ArgumentOutOfRangeException("item");
		}
		if (count > int.MaxValue)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM account WHERE account_id=$account)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		sqliteCommand.CommandText = "INSERT INTO account_material(account_id,item_id,count) VALUES($account,$item,$count)\nON CONFLICT(account_id,item_id) DO UPDATE SET count=$count";
		sqliteCommand.Parameters.AddWithValue("$item", item);
		sqliteCommand.Parameters.AddWithValue("$count", count);
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return true;
	}

	public int CancelMailBatch(long account, long character, IReadOnlyList<long> ids)
	{
		int num = ids.Count;
		bool flag = ((num < 1 || num > 100) ? true : false);
		if (flag || ids.Any((long id) => id <= 0) || ids.Distinct().Count() != ids.Count)
		{
			throw new ArgumentException("Invalid mail selection");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
			{
				num = 0;
			}
			else
			{
				sqliteCommand.Parameters.AddWithValue("$id", 0);
				int num2 = 0;
				foreach (long id in ids)
				{
					sqliteCommand.Parameters["$id"].Value = id;
					sqliteCommand.CommandText = "UPDATE character_mail SET status=2 WHERE mail_id=$id AND character_id=$character AND status=0";
					num2 += sqliteCommand.ExecuteNonQuery();
				}
				sqliteTransaction.Commit();
				num = num2;
			}
		}
		return num;
	}

	public IReadOnlyList<long> PendingMail(long account, long character, long now)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT m.mail_id FROM character_mail m JOIN character c USING(character_id)\nWHERE c.account_id=$account AND c.character_id=$character AND m.status=0 AND m.expires_at>$now\nORDER BY m.mail_id LIMIT 100";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<long> list = new List<long>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt64(0));
		}
		return list;
	}

	public IReadOnlyList<ArmoryItemRecord> Armory(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		return ReadArmory(sqliteConnection, null, account, character);
	}

	private static IReadOnlyList<ArmoryItemRecord> ReadArmory(SqliteConnection sqliteConnection,
		SqliteTransaction? tx, long account, long character)
	{
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT a.item_id,a.quantity FROM character_armory_item a JOIN character c ON c.character_id=a.character_id WHERE c.account_id=$account AND c.character_id=$character ORDER BY a.item_id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<ArmoryItemRecord> list = new List<ArmoryItemRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new ArmoryItemRecord((uint)sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1))));
		}
		return list;
	}

	public bool InitializeArmory(long account, long character, IReadOnlyList<ArmoryItemRecord> initial)
	{
		if (initial.Count > 2048 || initial.Any((ArmoryItemRecord i) =>
		{
			uint item = i.Item;
			return ((item > int.MaxValue || item == 0) ? true : false) || i.Quantity > int.MaxValue;
		}) || initial.Select((ArmoryItemRecord i) => i.Item).Distinct().Count() != initial.Count)
		{
			throw new ArgumentException("Invalid initial armory");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		// 选角和每次 N2610 快照都会走这里。已初始化的装备库只读验证归属，
		// 首次初始化仍在写事务内复核角色并靠 INSERT OR IGNORE 串行播种。
		using (SqliteCommand lookup = sqliteConnection.CreateCommand())
		{
			lookup.CommandText = """
				SELECT EXISTS(SELECT 1 FROM character_armory_state s WHERE s.character_id=c.character_id)
				FROM character c WHERE c.account_id=$account AND c.character_id=$character
				""";
			lookup.Parameters.AddWithValue("$account", account);
			lookup.Parameters.AddWithValue("$character", character);
			var initialized = lookup.ExecuteScalar();
			if (initialized == null) return false;
			if (Convert.ToInt32(initialized) == 1) return true;
		}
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
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_armory_state(character_id,initialized) VALUES($character,1)";
		if (sqliteCommand.ExecuteNonQuery() == 1)
		{
			foreach (ArmoryItemRecord item2 in initial)
			{
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.CommandText = "INSERT OR IGNORE INTO character_armory_item(character_id,item_id,quantity) VALUES($character,$item,$quantity)";
				sqliteCommand2.Parameters.AddWithValue("$character", character);
				sqliteCommand2.Parameters.AddWithValue("$item", item2.Item);
				sqliteCommand2.Parameters.AddWithValue("$quantity", item2.Quantity);
				sqliteCommand2.ExecuteNonQuery();
			}
		}
		sqliteTransaction.Commit();
		return true;
	}

	private static bool AddArmory(SqliteConnection connection, SqliteTransaction transaction, long character, IReadOnlyList<ArmoryAddition> additions)
	{
		foreach (ArmoryAddition addition in additions)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$item", addition.Item);
			sqliteCommand.Parameters.AddWithValue("$quantity", addition.Quantity);
			sqliteCommand.Parameters.AddWithValue("$maximum", addition.Maximum);
			sqliteCommand.CommandText = "INSERT INTO character_armory_item(character_id,item_id,quantity) VALUES($character,$item,MIN($quantity,$maximum)) ON CONFLICT(character_id,item_id) DO UPDATE SET quantity=MAX(quantity,MIN($maximum,quantity+$quantity))";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		using SqliteCommand sqliteCommand2 = connection.CreateCommand();
		sqliteCommand2.Transaction = transaction;
		sqliteCommand2.CommandText = "SELECT COUNT(*) FROM character_armory_item WHERE character_id=$character";
		sqliteCommand2.Parameters.AddWithValue("$character", character);
		return Convert.ToInt32(sqliteCommand2.ExecuteScalar()) <= 2048;
	}

	private static bool ChangeArmory(SqliteConnection connection, SqliteTransaction transaction, long character, IReadOnlyList<ArmoryChange> changes)
	{
		foreach (ArmoryChange change in changes)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$item", change.Item);
			sqliteCommand.Parameters.AddWithValue("$expected", change.Expected);
			sqliteCommand.Parameters.AddWithValue("$next", change.Expected + change.Delta);
			sqliteCommand.CommandText = "UPDATE character_armory_item SET quantity=$next WHERE character_id=$character AND item_id=$item AND quantity=$expected";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				if (change.Expected != 0 || change.Required != 0 || change.Delta <= 0)
				{
					return false;
				}
				sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_armory_item(character_id,item_id,quantity) VALUES($character,$item,$next)";
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return false;
				}
			}
		}
		return AddArmory(connection, transaction, character, Array.Empty<ArmoryAddition>());
	}

	public bool PayBoostUpTrainingClaim(long account, long character, BoostUpTrainingState expected, bool completesStep, byte[] response, Func<IReadOnlyList<InventoryItemRecord>, BoostUpTrainingInventoryPlan?> plan, CharacterLocation? completedExit = null)
	{
		SqliteBoostUpTrainingStore.Validate(expected);
		bool flag = expected.Completed || expected.Guide != 1 || expected.FrozenRewards == null;
		if (!flag)
		{
			int num = response.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Training claim is not reserved");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			BoostUpTrainingState boostUpTrainingState = SqliteBoostUpTrainingStore.Read(sqliteConnection, sqliteTransaction, account, character);
			if ((object)boostUpTrainingState == null || !SqliteBoostUpTrainingStore.Same(boostUpTrainingState, expected))
			{
				flag = false;
			}
			else
			{
				using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
				sqliteCommand.Transaction = sqliteTransaction;
				sqliteCommand.Parameters.AddWithValue("$c", character);
				sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c ORDER BY instance_id";
				List<InventoryItemRecord> list = new List<InventoryItemRecord>();
				using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
				{
					while (sqliteDataReader.Read())
					{
						list.Add(Read(sqliteDataReader));
					}
				}
				BoostUpTrainingInventoryPlan boostUpTrainingInventoryPlan = plan(list);
				if ((object)boostUpTrainingInventoryPlan == null)
				{
					flag = false;
				}
				else
				{
					if (boostUpTrainingInventoryPlan.NewItems.Length > 1024 || boostUpTrainingInventoryPlan.NewItems.Any((CashShopDelivery i) => i.State.Length != 212 || i.Item == 0 || i.Address.Slot < 0) || boostUpTrainingInventoryPlan.NewItems.Select((CashShopDelivery i) => i.Address).Distinct().Count() != boostUpTrainingInventoryPlan.NewItems.Length)
					{
						throw new InvalidDataException("Invalid training inventory plan");
					}
					InventoryStackUpdates.Validate(boostUpTrainingInventoryPlan.Updates);
					if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, boostUpTrainingInventoryPlan.Updates))
					{
						flag = false;
					}
					else
					{
						for (int num2 = 0; num2 < boostUpTrainingInventoryPlan.NewItems.Length; num2++)
						{
							CashShopDelivery cashShopDelivery = boostUpTrainingInventoryPlan.NewItems[num2];
							using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
							sqliteCommand2.Transaction = sqliteTransaction;
							sqliteCommand2.Parameters.AddWithValue("$c", character);
							sqliteCommand2.Parameters.AddWithValue("$key", $"training:{expected.Run}:{expected.Step}:{num2}");
							sqliteCommand2.Parameters.AddWithValue("$item", cashShopDelivery.Item);
							sqliteCommand2.Parameters.AddWithValue("$space", cashShopDelivery.Address.Space);
							sqliteCommand2.Parameters.AddWithValue("$slot", cashShopDelivery.Address.Slot);
							sqliteCommand2.Parameters.AddWithValue("$state", cashShopDelivery.State);
							sqliteCommand2.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
							sqliteCommand2.Parameters.AddWithValue("$aux", cashShopDelivery.Auxiliary);
							sqliteCommand2.Parameters.AddWithValue("$fusion", cashShopDelivery.Fusion ?? Array.Empty<byte>());
							sqliteCommand2.Parameters.AddWithValue("$avatarSuffix", (long)cashShopDelivery.AvatarSuffix);
							sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($c,$key,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix)";
							sqliteCommand2.ExecuteNonQuery();
						}
						SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
						BoostUpTrainingState boostUpTrainingState2 = expected with
						{
							Step = (completesStep ? checked((byte)(expected.Step + 1)) : expected.Step),
							Guide = (byte)((!completesStep) ? 2 : 0),
							FrozenRewards = null,
							Revision = checked(expected.Revision + 1)
						};
						if (!SqliteBoostUpTrainingStore.Write(sqliteConnection, sqliteTransaction, account, character, expected, boostUpTrainingState2))
						{
							flag = false;
						}
						else
						{
							if (boostUpTrainingState2.Completed && completedExit.HasValue)
							{
								CharacterLocation valueOrDefault = completedExit.GetValueOrDefault();
								if (valueOrDefault.TownId != 38 || valueOrDefault.AreaId != 1)
								{
									throw new InvalidDataException("Training completion requires the current Seria room");
								}
								using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
								sqliteCommand3.Transaction = sqliteTransaction;
								sqliteCommand3.CommandText = "UPDATE character SET town_id=$town,area_id=$area,town_x=$x,town_y=$y,town_state=$state,odyssey_graduated=CASE WHEN odyssey_created=1 THEN 1 ELSE odyssey_graduated END WHERE account_id=$a AND character_id=$c";
								sqliteCommand3.Parameters.AddWithValue("$town", valueOrDefault.TownId);
								sqliteCommand3.Parameters.AddWithValue("$area", valueOrDefault.AreaId);
								sqliteCommand3.Parameters.AddWithValue("$x", valueOrDefault.X);
								sqliteCommand3.Parameters.AddWithValue("$y", valueOrDefault.Y);
								sqliteCommand3.Parameters.AddWithValue("$state", valueOrDefault.State);
								sqliteCommand3.Parameters.AddWithValue("$a", account);
								sqliteCommand3.Parameters.AddWithValue("$c", character);
								if (sqliteCommand3.ExecuteNonQuery() == 1)
								{
									goto end_IL_0437;
								}
								flag = false;
								goto end_IL_0090;
								end_IL_0437:;
							}
							sqliteCommand.Parameters.AddWithValue("$run", expected.Run);
							sqliteCommand.Parameters.AddWithValue("$step", expected.Step);
							sqliteCommand.Parameters.AddWithValue("$reply", response);
							sqliteCommand.CommandText = "INSERT INTO character_boostup_training_claim(character_id,run_id,step,response) VALUES($c,$run,$step,$reply)";
							sqliteCommand.ExecuteNonQuery();
							sqliteTransaction.Commit();
							flag = true;
						}
					}
				}
				end_IL_0090:;
			}
		}
		return flag;
	}

	private static string CraftPrefix(long instance)
	{
		return $"craft-instance:{instance}:";
	}

	private static long CraftRevision(SqliteConnection db, SqliteTransaction tx, long character, long instance)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item_use WHERE character_id=$character AND operation_key GLOB $prefix";
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$prefix", CraftPrefix(instance) + "*");
		return Convert.ToInt64(sqliteCommand.ExecuteScalar());
	}

    // One snapshot for the slots named by a CN equipment edit. No vault or inventory-wide scan.
    public IReadOnlyDictionary<ItemAddress, (byte[]? State, uint Balance)> ReadEquipmentEditSlots(
        long account, long character, IReadOnlyList<ItemAddress> addresses)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$account", account);
        var rows = new List<string>();
        foreach (var address in addresses.Distinct())
        {
            int i = rows.Count;
            int index = address.Slot - 363;
            uint material = address.Space == 0 && index >= 0 && index < SqliteAccountMaterialStore.ItemIds.Count
                ? SqliteAccountMaterialStore.ItemIds[index] : 0u;
            rows.Add($"($s{i},$n{i},$m{i})");
            command.Parameters.AddWithValue($"$s{i}", address.Space);
            command.Parameters.AddWithValue($"$n{i}", address.Slot);
            command.Parameters.AddWithValue($"$m{i}", material);
        }
        var result = new Dictionary<ItemAddress, (byte[]?, uint)>();
        if (rows.Count == 0) return result;
        command.CommandText = $"""
            WITH wanted(space,slot,material) AS (VALUES {string.Join(",", rows)})
            SELECT w.space,w.slot,i.state,
                   CASE WHEN w.space=0 AND w.slot=0 THEN COALESCE(g.gold,0) ELSE COALESCE(m.count,0) END
            FROM wanted w JOIN character c ON c.character_id=$character AND c.account_id=$account
            LEFT JOIN character_item i ON i.character_id=c.character_id AND i.space=w.space AND i.slot=w.slot
            LEFT JOIN character_wallet g ON g.character_id=c.character_id AND w.space=0 AND w.slot=0
            LEFT JOIN account_material m ON m.account_id=c.account_id AND w.material<>0 AND m.item_id=w.material
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new((byte)reader.GetInt32(0), (short)reader.GetInt32(1)),
                (reader.IsDBNull(2) ? null : (byte[])reader[2], ClampGoldToUInt32(reader.GetInt64(3))));
        if (result.Count != rows.Count) throw new InvalidDataException("Equipment edit has no owned character");
        return result;
    }

    public InventoryCraftState ReadCraftState(long account, long character) =>
        ReadCraftState(account, character, null);

    // A main-bag/worn refresh does not deliver a vault balance or craft-space revisions.
    public InventoryCraftState RefreshItemsAndGold(InventoryCraftState delivered) =>
        ReadCraftState(delivered.Account, delivered.Character, delivered);

    private InventoryCraftState ReadCraftState(long account, long character, InventoryCraftState? delivered)
    {
		SqliteConnection db = factory.Open();
		try
		{
			SqliteTransaction tx = db.BeginTransaction(deferred: delivered != null);
			try
			{
				using SqliteCommand sqliteCommand = db.CreateCommand();
				sqliteCommand.Transaction = tx;
				sqliteCommand.Parameters.AddWithValue("$account", account);
				sqliteCommand.Parameters.AddWithValue("$character", character);
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
				{
					throw new InvalidDataException("Craft state belongs to no owned character");
				}
				sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character ORDER BY space,slot";
				List<InventoryItemRecord> list = new List<InventoryItemRecord>();
				using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
				{
					while (sqliteDataReader.Read())
					{
						list.Add(Read(sqliteDataReader));
					}
				}
				sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
				uint gold = ClampGoldToUInt32(Convert.ToInt64(sqliteCommand.ExecuteScalar()));
				AccountVaultGoldBalance accountVault;
                if (delivered != null)
                {
                    tx.Commit();
                    return delivered with { Items = list, Gold = gold };
                }
				sqliteCommand.CommandText = "SELECT capacity,gold FROM account_storage WHERE account_id=$account";
				accountVault = null;
				using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
				{
					if (sqliteDataReader2.Read())
					{
						accountVault = new AccountVaultGoldBalance(checked((ushort)sqliteDataReader2.GetInt32(0)), ClampGoldToUInt32(sqliteDataReader2.GetInt64(1)));
					}
				}
				Dictionary<long, long> revisions = list.Where((InventoryItemRecord i) =>
				{
					byte space = i.Address.Space;
					return (uint)(space - 47) <= 1u;
				}).ToDictionary((InventoryItemRecord i) => i.Instance, (InventoryItemRecord i) => CraftRevision(db, tx, character, i.Instance));
				tx.Commit();
				return new InventoryCraftState(account, character, gold, list, revisions)
				{
					AccountVault = accountVault
				};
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

	private static bool AdvanceCraftRevisions(SqliteConnection db, SqliteTransaction tx, long character, IReadOnlyList<InventoryCraftRevision> revisions, byte[] requestHash)
	{
		foreach (InventoryCraftRevision revision in revisions)
		{
			if (CraftRevision(db, tx, character, revision.Instance) != revision.Expected)
			{
				return false;
			}
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,X'01')";
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$key", CraftPrefix(revision.Instance) + revision.Expected);
			sqliteCommand.Parameters.AddWithValue("$hash", requestHash);
			sqliteCommand.ExecuteNonQuery();
		}
		return true;
	}

	public ushort Expansion(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT COALESCE(i.expansion,0) FROM character c LEFT JOIN character_inventory_capacity i USING(character_id) WHERE c.character_id=$id AND c.account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		return checked((ushort)Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0)));
	}

	public IReadOnlyDictionary<uint, uint> SharedMaterials(long account)
	{
		return new SqliteAccountMaterialStore(factory).List(account);
	}

	public IReadOnlyList<InventoryItemRecord> AccountCommonItems(long account)
	{
		IReadOnlyList<InventoryItemRecord> readOnlyList = new SqliteAccountCommonItemStore(factory, 44).List(account);
		IReadOnlyList<InventoryItemRecord> readOnlyList2 = new SqliteAccountCommonItemStore(factory, 45).List(account);
		int num = 0;
		InventoryItemRecord[] array = new InventoryItemRecord[readOnlyList.Count + readOnlyList2.Count];
		foreach (InventoryItemRecord item in readOnlyList)
		{
			array[num] = item;
			num++;
		}
		foreach (InventoryItemRecord item2 in readOnlyList2)
		{
			array[num] = item2;
			num++;
		}
		return new _003C_003Ez__ReadOnlyArray<InventoryItemRecord>(array);
	}

	public bool UpdateAccountCommonStates(long account, long character, IReadOnlyList<InventoryStateUpdate> updates)
	{
		return SqliteAccountCommonItemStore.UpdateStates(factory, account, character, updates, new byte[2] { 44, 45 });
	}

	public IReadOnlyList<InventoryItemRecord> ListWithAccountCommonItems(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return Array.Empty<InventoryItemRecord>();
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = AccountCommonItems(account);
		IReadOnlyList<InventoryItemRecord> readOnlyList2 = List(account, character);
		IReadOnlyList<InventoryItemRecord> readOnlyList3 = readOnlyList;
		int num = 0;
		InventoryItemRecord[] array = new InventoryItemRecord[readOnlyList2.Count + readOnlyList3.Count];
		foreach (InventoryItemRecord item in readOnlyList2)
		{
			array[num] = item;
			num++;
		}
		foreach (InventoryItemRecord item2 in readOnlyList3)
		{
			array[num] = item2;
			num++;
		}
		return new _003C_003Ez__ReadOnlyArray<InventoryItemRecord>(array);
	}

	public bool ImportAccountCommonItems(long account, long character, IReadOnlyList<InventoryItemRecord> sources, byte space = 45)
	{
		return new SqliteAccountCommonItemStore(factory, space).Import(account, character, sources);
	}

	public bool UpdateStates(long account, long character, IReadOnlyList<InventoryStateUpdate> updates)
	{
		if (updates.Any((InventoryStateUpdate u) => u.Expected.Length == 0 || u.Expected.Length > 65536 || u.Expected.Length != u.Replacement.Length) || updates.Select((InventoryStateUpdate u) => u.Instance).Distinct().Count() != updates.Count)
		{
			throw new ArgumentException("Invalid inventory state updates");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		foreach (InventoryStateUpdate update in updates)
		{
			sqliteCommand.Parameters.Clear();
			sqliteCommand.CommandText = "UPDATE character_item SET state=$new WHERE character_id=$id AND instance_id=$instance AND state=$old";
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.Parameters.AddWithValue("$instance", update.Instance);
			sqliteCommand.Parameters.AddWithValue("$old", update.Expected);
			sqliteCommand.Parameters.AddWithValue("$new", update.Replacement);
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		sqliteTransaction.Commit();
		return true;
	}

	public long Gold(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT w.gold FROM character_wallet w JOIN character c USING(character_id) WHERE c.character_id=$id AND c.account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		return (sqliteCommand.ExecuteScalar() is long num) ? ClampGold(num) : 0;
	}

	private static InventoryItemRecord Read(SqliteDataReader reader)
	{
		return checked(new InventoryItemRecord(reader.GetInt64(0), (uint)reader.GetInt64(1), new ItemAddress((byte)reader.GetInt32(2), (short)reader.GetInt32(3)), (byte[])reader[4], (byte[])reader[5], (byte[])reader[6])
		{
			Fusion = FusionItemSnapshot.Optional((byte[])reader[7]),
			AvatarSuffix = (uint)reader.GetInt64(8)
		});
	}

	public IReadOnlyDictionary<long, long> AppearanceLinks(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT a.base_instance,a.look_instance FROM character_item_appearance a\r\nJOIN character_item b ON b.instance_id=a.base_instance JOIN character c ON c.character_id=b.character_id\r\nWHERE c.account_id=$account AND c.character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		Dictionary<long, long> dictionary = new Dictionary<long, long>();
		while (sqliteDataReader.Read())
		{
			dictionary.Add(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1));
		}
		return dictionary;
	}

	public bool SetAppearance(long account, long character, long baseInstance, long lookInstance, bool clear, Func<InventoryItemRecord, InventoryItemRecord, bool> validate)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$id AND instance_id IN ($base,$look) AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$base", baseInstance);
		sqliteCommand.Parameters.AddWithValue("$look", lookInstance);
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add(Read(sqliteDataReader));
			}
		}
		InventoryItemRecord inventoryItemRecord = list.SingleOrDefault((InventoryItemRecord i) => i.Instance == baseInstance);
		InventoryItemRecord inventoryItemRecord2 = list.SingleOrDefault((InventoryItemRecord i) => i.Instance == lookInstance);
		if (list.Count != 2 || (object)inventoryItemRecord == null || (object)inventoryItemRecord2 == null || !validate(inventoryItemRecord, inventoryItemRecord2))
		{
			return false;
		}
		if (clear)
		{
			sqliteCommand.CommandText = "DELETE FROM character_item_appearance WHERE base_instance=$base AND look_instance=$look";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		else
		{
			sqliteCommand.CommandText = "SELECT base_instance FROM character_item_appearance WHERE look_instance=$look";
			if (sqliteCommand.ExecuteScalar() is long num && num != baseInstance)
			{
				return false;
			}
			sqliteCommand.CommandText = "INSERT INTO character_item_appearance(base_instance,look_instance) VALUES($base,$look) ON CONFLICT(base_instance) DO UPDATE SET look_instance=$look";
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return true;
	}

	public IReadOnlyList<InventoryItemRecord> List(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$id AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account) ORDER BY space,slot";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(Read(sqliteDataReader));
		}
		return list;
	}

	public bool Grant(long account, long character, string grantKey, uint item, ItemAddress address, byte[] state, byte[] sockets, byte[] auxiliary, uint avatarSuffix = 0u)
	{
		bool flag = string.IsNullOrWhiteSpace(grantKey);
		if (!flag)
		{
			bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || address.Slot < 0;
		if (!flag3)
		{
			int num = state.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || sockets.Length > 65536 || auxiliary.Length > 65536)
		{
			throw new ArgumentException("Invalid inventory grant");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$key", grantKey);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
			{
				flag3 = false;
			}
			else
			{
				sqliteCommand.CommandText = "SELECT item_id FROM character_item WHERE character_id=$id AND grant_key=$key UNION ALL SELECT item_id FROM account_material_source WHERE character_id=$id AND grant_key=$key UNION ALL SELECT item_id FROM storage_grant_origin WHERE character_id=$id AND grant_key=$key AND account_id=$account";
				if (sqliteCommand.ExecuteScalar() is long num2)
				{
					flag3 = num2 == item;
				}
				else
				{
					sqliteCommand.Parameters.AddWithValue("$space", address.Space);
					sqliteCommand.Parameters.AddWithValue("$slot", address.Slot);
					sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$id AND space=$space AND slot=$slot)";
					if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
					{
						flag3 = false;
					}
					else
					{
						sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,avatar_suffix) VALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary,$avatarSuffix)";
						sqliteCommand.Parameters.AddWithValue("$item", item);
						sqliteCommand.Parameters.AddWithValue("$state", state);
						sqliteCommand.Parameters.AddWithValue("$sockets", sockets);
						sqliteCommand.Parameters.AddWithValue("$auxiliary", auxiliary);
						sqliteCommand.Parameters.AddWithValue("$avatarSuffix", (long)avatarSuffix);
						sqliteCommand.ExecuteNonQuery();
						SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
						sqliteTransaction.Commit();
						flag3 = true;
					}
				}
			}
		}
		return flag3;
	}

	public bool GrantOnce(long account, long character, string grantKey, IReadOnlyList<InventoryGrant> grants, byte fallbackSpace, short firstSlot, short lastSlot, bool missingStartingGear = false)
	{
		if (string.IsNullOrWhiteSpace(grantKey) || grants.Count == 0 || firstSlot < 0 || lastSlot < firstSlot || grants.Any((InventoryGrant g) =>
		{
			uint item2 = g.Item;
			bool flag = ((item2 == 0 || item2 == uint.MaxValue) ? true : false);
			bool flag2 = flag || g.PreferredAddress.Slot < 0;
			if (!flag2)
			{
				int num3 = g.State.Length;
				bool flag3 = ((num3 > 65536 || num3 == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2;
		}))
		{
			throw new ArgumentException("Invalid inventory batch grant");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$key", grantKey);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_inventory_grant WHERE character_id=$id AND grant_key=$key)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) == 1)
		{
			return true;
		}
		sqliteCommand.CommandText = "SELECT space,slot FROM character_item WHERE character_id=$id";
		HashSet<ItemAddress> hashSet = new HashSet<ItemAddress>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				hashSet.Add(checked(new ItemAddress((byte)sqliteDataReader.GetInt32(0), (short)sqliteDataReader.GetInt32(1))));
			}
		}
		if (missingStartingGear)
        {
            sqliteCommand.CommandText = "SELECT level,tutorial_completed,EXISTS(SELECT 1 FROM character_inventory_grant WHERE character_id=$id AND grant_key='slayer-starting-equipment-v1') FROM character WHERE account_id=$account AND character_id=$id";
            using var owner = sqliteCommand.ExecuteReader();
            if (!owner.Read() || (owner.GetInt32(0) > 1 && owner.GetInt32(1) != 0 && owner.GetInt32(2) == 0)) return true;
            bool hasLegacy = owner.GetInt32(2) != 0;
            owner.Close();
            var legacy = new HashSet<uint> { 101030782, 400080184, 400180181, 400130181, 400280186, 400230179 };
            sqliteCommand.CommandText = "SELECT item_id FROM character_item WHERE character_id=$id";
            using var rows = sqliteCommand.ExecuteReader();
            var owned = new HashSet<uint>();
            while (rows.Read()) owned.Add(checked((uint)rows.GetInt64(0)));
            grants = grants.Where(g => !hashSet.Contains(g.PreferredAddress) && !owned.Contains(g.Item) &&
                !(hasLegacy && legacy.Contains(g.Item))).ToArray();
        }
        List<ItemAddress> list = new List<ItemAddress>();
        foreach (InventoryGrant grant in grants)
		{
			ItemAddress item = grant.PreferredAddress;
			if (hashSet.Contains(item))
			{
				int num;
				for (num = firstSlot; num <= lastSlot && hashSet.Contains(new ItemAddress(fallbackSpace, (short)num)); num++)
				{
				}
				if (num > lastSlot)
				{
					return false;
				}
				item = new ItemAddress(fallbackSpace, (short)num);
			}
			hashSet.Add(item);
			list.Add(item);
		}
		for (int num2 = 0; num2 < grants.Count; num2++)
		{
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\r\nVALUES($id,$key,$item,$space,$slot,$state,X'',X'')";
			sqliteCommand2.Parameters.AddWithValue("$id", character);
			sqliteCommand2.Parameters.AddWithValue("$key", $"batch:{grantKey}:{num2}");
			sqliteCommand2.Parameters.AddWithValue("$item", grants[num2].Item);
			sqliteCommand2.Parameters.AddWithValue("$space", list[num2].Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", list[num2].Slot);
			sqliteCommand2.Parameters.AddWithValue("$state", grants[num2].State);
			sqliteCommand2.ExecuteNonQuery();
		}
		sqliteCommand.CommandText = "INSERT INTO character_inventory_grant(character_id,grant_key) VALUES($id,$key)";
		sqliteCommand.ExecuteNonQuery();
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		sqliteTransaction.Commit();
		return true;
	}

	public bool Swap(long account, long character, ItemAddress left, uint expectedLeft, ItemAddress right, uint expectedRight, Func<InventoryItemRecord, ItemAddress, bool> canPlace, string? operationKey = null, byte[]? requestIdentity = null, byte[]? response = null, Func<InventoryItemRecord, InventoryItemRecord?, InventoryItemRecord?, ItemAddress, long?>? projectAppearance = null, Func<InventoryItemRecord, ItemAddress, byte[]?>? projectState = null, bool allowLinkedAvatarBagMove = false, Func<IReadOnlyList<InventoryItemRecord>, bool>? validateWorn = null) =>
        SwapCore(account, character, left, expectedLeft, right, expectedRight, canPlace, operationKey, requestIdentity, response, projectAppearance, projectState, allowLinkedAvatarBagMove, null, null, out _, validateWorn);

    public byte[]? UnequipToBag(long account, long character, ItemAddress worn, uint item, ItemAddress bag, short lastBagSlot,
        Func<InventoryItemRecord, ItemAddress, bool> canPlace, string operationKey, byte[] requestIdentity,
        Func<short, byte[]> responseForSlot, Func<InventoryItemRecord, ItemAddress, byte[]?> projectState)
    {
        if (worn.Space != 3 || item == 0 || bag.Space != 0 || bag.Slot < 9 || bag.Slot > lastBagSlot)
            return null;
        return SwapCore(account, character, worn, item, bag, 0, canPlace, operationKey, requestIdentity, responseForSlot(bag.Slot),
            null, projectState, false, lastBagSlot, responseForSlot, out var committed) ? committed : null;
    }

	private bool SwapCore(long account, long character, ItemAddress left, uint expectedLeft, ItemAddress right, uint expectedRight, Func<InventoryItemRecord, ItemAddress, bool> canPlace, string? operationKey, byte[]? requestIdentity, byte[]? response, Func<InventoryItemRecord, InventoryItemRecord?, InventoryItemRecord?, ItemAddress, long?>? projectAppearance, Func<InventoryItemRecord, ItemAddress, byte[]?>? projectState, bool allowLinkedAvatarBagMove, short? lastBagSlot, Func<short, byte[]>? responseForSlot, out byte[]? committedResponse, Func<IReadOnlyList<InventoryItemRecord>, bool>? validateWorn = null)
    {
        committedResponse = null;
		long character2 = character;
		Func<InventoryItemRecord, InventoryItemRecord?, InventoryItemRecord?, ItemAddress, long?> projectAppearance2 = projectAppearance;
		Func<InventoryItemRecord, ItemAddress, bool> canPlace2 = canPlace;
		ArgumentNullException.ThrowIfNull(canPlace2, "canPlace");
		if (operationKey != null)
		{
			if (!string.IsNullOrWhiteSpace(operationKey) && operationKey.Length <= 128 && requestIdentity != null)
			{
				int num = requestIdentity.Length;
				if (num > 0 && num <= 65536 && response != null)
				{
					num = response.Length;
					if (num > 0 && num <= 65536)
					{
						goto IL_0080;
					}
				}
			}
			throw new ArgumentException("Invalid movement identity");
		}
		goto IL_0080;
		IL_0080:
		if (left.Slot < 0 || right.Slot < 0 || left == right || allowLinkedAvatarBagMove && (left.Space != 1 || right.Space != 1))
		{
			return false;
		}
		SqliteConnection connection = factory.Open();
		SqliteTransaction transaction;
		InventoryItemRecord a;
		InventoryItemRecord b;
		try
		{
			transaction = connection.BeginTransaction(deferred: false);
			try
			{
				using SqliteCommand sqliteCommand = connection.CreateCommand();
				sqliteCommand.Transaction = transaction;
				sqliteCommand.Parameters.AddWithValue("$id", character2);
				sqliteCommand.Parameters.AddWithValue("$account", account);
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
				{
					return false;
				}
				if (operationKey != null)
				{
					sqliteCommand.Parameters.AddWithValue("$key", operationKey);
					sqliteCommand.Parameters.AddWithValue("$hash", SHA256.HashData(requestIdentity));
					sqliteCommand.Parameters.AddWithValue("$response", response);
                    sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$id AND operation_key=$key";
                    using var receipt = sqliteCommand.ExecuteReader();
                    if (receipt.Read())
                    {
                        if (!((byte[])receipt[0]).AsSpan().SequenceEqual(SHA256.HashData(requestIdentity)))
                            return false;
                        committedResponse = (byte[])receipt[1];
                        return true;
                    }
                }
                a = Find(left);
                b = Find(right);
                if (lastBagSlot.HasValue && b != null && a?.Item == expectedLeft)
                {
                    // The incoming hint was empty on the client. Choose a still-empty ordinary
                    // equipment slot while holding the same write transaction as the move.
                    sqliteCommand.CommandText = "SELECT slot FROM character_item WHERE character_id=$id AND space=0 AND slot BETWEEN 9 AND $last ORDER BY slot";
                    sqliteCommand.Parameters.AddWithValue("$last", lastBagSlot.Value);
                    int next = 9;
                    using (var slots = sqliteCommand.ExecuteReader())
                    {
                        while (slots.Read() && slots.GetInt32(0) == next)
                            next++;
                    }
                    if (next > lastBagSlot.Value)
                        return false;
                    right = new ItemAddress(0, (short)next);
                    b = null;
                    response = responseForSlot!(right.Slot);
                    sqliteCommand.Parameters["$response"].Value = response;
                }
				if ((a?.Item ?? 0) != expectedLeft || (b?.Item ?? 0) != expectedRight || ((object)a == null && (object)b == null) || ((object)a != null && !canPlace2(a, right)) || ((object)b != null && !canPlace2(b, left)))
				{
					return false;
				}
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item_appearance WHERE look_instance IN ($a,$b))";
				sqliteCommand.Parameters.AddWithValue("$a", a?.Instance ?? (-1));
				sqliteCommand.Parameters.AddWithValue("$b", b?.Instance ?? (-1));
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0 && !allowLinkedAvatarBagMove)
				{
					return false;
				}
				long? num2 = Project(a, b, right);
				long? num3 = Project(b, a, left);
				if (num2.HasValue && num2 == num3)
				{
					return false;
				}
				if (!ValidLook(a, num2, right) || !ValidLook(b, num3, left))
				{
					return false;
				}
				List<(InventoryItemRecord, byte[], short)> list = new List<(InventoryItemRecord, byte[], short)>();
				(InventoryItemRecord, ItemAddress)[] array2 = new (InventoryItemRecord, ItemAddress)[2]
				{
					(a, right),
					(b, left)
				};
				for (int num = 0; num < array2.Length; num++)
				{
					var (inventoryItemRecord, arg) = array2[num];
					if ((object)inventoryItemRecord == null)
					{
						continue;
					}
					byte[] array3 = projectState?.Invoke(inventoryItemRecord, arg);
					if (array3 != null)
					{
						if (array3.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(array3.AsSpan(2)) != inventoryItemRecord.Item)
						{
							throw new InvalidDataException("Movement state projection changed item identity");
						}
						list.Add((inventoryItemRecord, array3, arg.Slot));
					}
				}
				sqliteCommand.CommandText = "DELETE FROM character_item_appearance WHERE base_instance IN ($a,$b)";
				sqliteCommand.ExecuteNonQuery();
				List<EquipmentRelocation> list2 = new List<EquipmentRelocation>();
				if ((object)a != null)
				{
					list2.Add(new EquipmentRelocation(a, right));
				}
				if ((object)b != null)
				{
					list2.Add(new EquipmentRelocation(b, left));
				}
				if (!RelocateEquipment(connection, transaction, character2, list2))
				{
					return false;
				}
				foreach (var (inventoryItemRecord2, value, destinationSlot) in list)
				{
					byte[] afterState = value.ToArray();
					BinaryPrimitives.WriteInt16LittleEndian(afterState.AsSpan(0, 2), destinationSlot);
					byte[] beforeState = inventoryItemRecord2.State.ToArray();
					BinaryPrimitives.WriteInt16LittleEndian(beforeState.AsSpan(0, 2), destinationSlot);
					using SqliteCommand sqliteCommand2 = connection.CreateCommand();
					sqliteCommand2.Transaction = transaction;
					sqliteCommand2.CommandText = "UPDATE character_item SET state=$state WHERE character_id=$character AND instance_id=$instance AND state=$before";
					sqliteCommand2.Parameters.AddWithValue("$state", afterState);
					sqliteCommand2.Parameters.AddWithValue("$character", character2);
					sqliteCommand2.Parameters.AddWithValue("$instance", inventoryItemRecord2.Instance);
					sqliteCommand2.Parameters.AddWithValue("$before", beforeState);
					if (sqliteCommand2.ExecuteNonQuery() != 1)
					{
						return false;
					}
				}
				if (validateWorn != null && (left.Space == 3 || right.Space == 3))
				{
					List<InventoryItemRecord> worn = new List<InventoryItemRecord>();
					using SqliteCommand wornCommand = connection.CreateCommand();
					wornCommand.Transaction = transaction;
					wornCommand.Parameters.AddWithValue("$character", character2);
					wornCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character AND space=3 ORDER BY slot";
					using SqliteDataReader wornReader = wornCommand.ExecuteReader();
					while (wornReader.Read())
					{
						worn.Add(Read(wornReader));
					}
					if (!validateWorn(worn))
					{
						return false;
					}
				}
				(InventoryItemRecord, long?)[] array4 = new (InventoryItemRecord, long?)[2]
				{
					(a, num2),
					(b, num3)
				};
				for (int num = 0; num < array4.Length; num++)
				{
					(InventoryItemRecord, long?) tuple3 = array4[num];
					if ((object)tuple3.Item1 == null)
					{
						continue;
					}
					long? item = tuple3.Item2;
					if (item.HasValue)
					{
						using SqliteCommand sqliteCommand3 = connection.CreateCommand();
						sqliteCommand3.Transaction = transaction;
						sqliteCommand3.CommandText = "INSERT INTO character_item_appearance(base_instance,look_instance) VALUES($base,$look)";
						sqliteCommand3.Parameters.AddWithValue("$base", tuple3.Item1.Instance);
						sqliteCommand3.Parameters.AddWithValue("$look", tuple3.Item2.Value);
						sqliteCommand3.ExecuteNonQuery();
					}
				}
				if (operationKey != null)
				{
					sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($id,$key,$hash,$response)";
					sqliteCommand.ExecuteNonQuery();
				}
				transaction.Commit();
                committedResponse = response;
				return true;
			}
			finally
			{
				if (transaction != null)
				{
					((IDisposable)transaction).Dispose();
				}
			}
		}
		finally
		{
			if (connection != null)
			{
				((IDisposable)connection).Dispose();
			}
		}
		InventoryItemRecord? Find(ItemAddress address)
		{
			using SqliteCommand sqliteCommand4 = connection.CreateCommand();
			sqliteCommand4.Transaction = transaction;
			sqliteCommand4.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$id AND space=$space AND slot=$slot";
			sqliteCommand4.Parameters.AddWithValue("$id", character2);
			sqliteCommand4.Parameters.AddWithValue("$space", address.Space);
			sqliteCommand4.Parameters.AddWithValue("$slot", address.Slot);
			using SqliteDataReader sqliteDataReader = sqliteCommand4.ExecuteReader();
			return sqliteDataReader.Read() ? Read(sqliteDataReader) : null;
		}
		InventoryItemRecord? FindInstance(long instance)
		{
			using SqliteCommand sqliteCommand4 = connection.CreateCommand();
			sqliteCommand4.Transaction = transaction;
			sqliteCommand4.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$id AND instance_id=$instance";
			sqliteCommand4.Parameters.AddWithValue("$id", character2);
			sqliteCommand4.Parameters.AddWithValue("$instance", instance);
			using SqliteDataReader sqliteDataReader = sqliteCommand4.ExecuteReader();
			return sqliteDataReader.Read() ? Read(sqliteDataReader) : null;
		}
		long? Project(InventoryItemRecord? inventoryItemRecord3, InventoryItemRecord? previous, ItemAddress destination)
		{
			if ((object)inventoryItemRecord3 == null || projectAppearance2 == null)
			{
				return null;
			}
			InventoryItemRecord arg2 = null;
			if ((object)previous != null)
			{
				using SqliteCommand sqliteCommand4 = connection.CreateCommand();
				sqliteCommand4.Transaction = transaction;
				sqliteCommand4.CommandText = "SELECT look_instance FROM character_item_appearance WHERE base_instance=$base";
				sqliteCommand4.Parameters.AddWithValue("$base", previous.Instance);
				if (sqliteCommand4.ExecuteScalar() is long instance)
				{
					arg2 = FindInstance(instance);
				}
			}
			return projectAppearance2(inventoryItemRecord3, previous, arg2, destination);
		}
		bool ValidLook(InventoryItemRecord? inventoryItemRecord3, long? look, ItemAddress destination)
		{
			if (!look.HasValue)
			{
				return true;
			}
			if ((object)inventoryItemRecord3 != null && look != inventoryItemRecord3.Instance)
			{
				InventoryItemRecord inventoryItemRecord4 = FindInstance(look.Value);
				if ((object)inventoryItemRecord4 != null && canPlace2(inventoryItemRecord4, destination))
				{
					using SqliteCommand sqliteCommand4 = connection.CreateCommand();
					sqliteCommand4.Transaction = transaction;
					sqliteCommand4.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item_appearance WHERE look_instance=$look AND base_instance NOT IN ($a,$b))";
					sqliteCommand4.Parameters.AddWithValue("$look", look.Value);
					sqliteCommand4.Parameters.AddWithValue("$a", a?.Instance ?? (-1));
					sqliteCommand4.Parameters.AddWithValue("$b", b?.Instance ?? (-1));
					return Convert.ToInt32(sqliteCommand4.ExecuteScalar()) == 0;
				}
			}
			return false;
		}
	}

	public InventoryUseResult? DisjointOnce(long account, long character, string key, byte[] identity, IReadOnlyList<InventoryItemRecord> sources, IReadOnlyList<CashShopDelivery> rewards, IReadOnlyList<InventoryStackUpdate> updates, uint expectedGold, byte[] response, IReadOnlyList<ArmoryAddition>? armory = null, IReadOnlyList<OptionCollectionChange>? collection = null, bool requireUnreferencedSources = false, Func<IReadOnlyList<InventoryItemRecord>, byte[]>? responseForRewards = null, BoostUpTrainingState? trainingMission = null, Cn110ExpertJobChange? expertChange = null, InventoryItemRecord? retainedTool = null, uint goldCost = 0u)
	{
		int length = key.Length;
		bool flag = ((length > 128 || length == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int num = identity.Length;
			bool flag3 = ((num > 65536 || num == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			int num = response.Length;
			bool flag3 = ((num > 65536 || num == 0) ? true : false);
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			int num = sources.Count;
			bool flag3 = ((num > 255 || num == 0) ? true : false);
			flag5 = flag3;
		}
		if (flag5 || goldCost > expectedGold || sources.Any((InventoryItemRecord s) =>
		{
			byte[] fusion = s.Fusion;
			return fusion != null && fusion.Length > 0;
		}) || sources.Select((InventoryItemRecord s) => s.Instance).Distinct().Count() != sources.Count || rewards.Count > 1024 || rewards.Any((CashShopDelivery r) => r.State.Length != 212) || updates.Any((InventoryStackUpdate u) => !SqliteAccountCommonItemStore.IsAccountSpace(u.Before.Address.Space) && sources.Any((InventoryItemRecord s) => s.Instance == u.Before.Instance)))
		{
			throw new ArgumentException("Invalid disjoint transaction");
		}
		if (armory == null)
		{
			armory = Array.Empty<ArmoryAddition>();
		}
		if (collection == null)
		{
			collection = Array.Empty<OptionCollectionChange>();
		}
		ValidateCollection(collection);
		if (armory.Any((ArmoryAddition a) =>
		{
			uint item = a.Item;
			bool flag6 = ((item > int.MaxValue || item == 0) ? true : false);
			return flag6 || a.Quantity == 0 || a.Maximum > int.MaxValue || a.Maximum == 0 || a.Quantity > int.MaxValue;
		}) || armory.Select((ArmoryAddition a) => a.Item).Distinct().Count() != armory.Count)
		{
			throw new ArgumentException("Invalid armory additions");
		}
		InventoryStackUpdates.Validate(updates);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return null;
		}
		byte[] array = SHA256.HashData(identity);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
			}
		}
		sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
		long rawGold = Convert.ToInt64(sqliteCommand.ExecuteScalar());
		if (ClampGoldToUInt32(rawGold) != expectedGold)
		{
			return null;
		}
		if (goldCost != 0)
		{
			using SqliteCommand goldCommand = sqliteConnection.CreateCommand();
			goldCommand.Transaction = sqliteTransaction;
			goldCommand.CommandText = "UPDATE character_wallet SET gold=$after WHERE character_id=$character AND gold=$expected";
			goldCommand.Parameters.AddWithValue("$character", character);
			goldCommand.Parameters.AddWithValue("$expected", rawGold);
			goldCommand.Parameters.AddWithValue("$after", (long)(expectedGold - goldCost));
			if (goldCommand.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
        if (retainedTool != null && (sources.Any(s => s.Instance == retainedTool.Instance) ||
            updates.Any(u => u.Before.Instance == retainedTool.Instance) || rewards.Any(r => r.Address == retainedTool.Address) ||
            !Cn110ExpertExtractionTransactions.RetainedToolMatches(sqliteConnection, sqliteTransaction, character, retainedTool))) return null;
        if (expertChange != null && !Cn110ExpertJobTransactions.Apply(sqliteConnection, sqliteTransaction, account, character, expertChange)) return null;
		foreach (InventoryItemRecord source in sources)
		{
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=X''";
			if (requireUnreferencedSources)
			{
				sqliteCommand2.CommandText += " AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$instance OR look_instance=$instance)";
			}
			sqliteCommand2.Parameters.AddWithValue("$character", character);
			sqliteCommand2.Parameters.AddWithValue("$instance", source.Instance);
			sqliteCommand2.Parameters.AddWithValue("$item", source.Item);
			sqliteCommand2.Parameters.AddWithValue("$space", source.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", source.Address.Slot);
			sqliteCommand2.Parameters.AddWithValue("$state", source.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", source.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$auxiliary", source.Auxiliary);
			if (sqliteCommand2.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
		var bagUpdates = updates.Where(u => !SqliteAccountCommonItemStore.IsAccountSpace(u.Before.Address.Space)).ToArray();
		if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, bagUpdates))
			return null;
		foreach (var update in updates.Where(u => SqliteAccountCommonItemStore.IsAccountSpace(u.Before.Address.Space)))
			if (!SqliteAccountCommonItemStore.Replace(sqliteConnection, sqliteTransaction, account, update.Before, update.After))
				return null;
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		for (int num2 = 0; num2 < rewards.Count; num2++)
		{
			CashShopDelivery cashShopDelivery = rewards[num2];
			using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
			sqliteCommand3.Transaction = sqliteTransaction;
			sqliteCommand3.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot";
			sqliteCommand3.Parameters.AddWithValue("$character", character);
			sqliteCommand3.Parameters.AddWithValue("$space", cashShopDelivery.Address.Space);
			sqliteCommand3.Parameters.AddWithValue("$slot", cashShopDelivery.Address.Slot);
			if (Convert.ToInt64(sqliteCommand3.ExecuteScalar()) != 0L)
			{
				return null;
			}
			sqliteCommand3.Parameters.AddWithValue("$key", $"disjoint:{key}:{num2}");
			sqliteCommand3.Parameters.AddWithValue("$item", cashShopDelivery.Item);
			sqliteCommand3.Parameters.AddWithValue("$state", cashShopDelivery.State);
			sqliteCommand3.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
			sqliteCommand3.Parameters.AddWithValue("$auxiliary", cashShopDelivery.Auxiliary);
			sqliteCommand3.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($character,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
			sqliteCommand3.ExecuteNonQuery();
			bool accountSlot = SqliteAccountCommonItemStore.IsAccountSpace(cashShopDelivery.Address.Space);
			if (accountSlot && (cashShopDelivery.Item != BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(2))
				|| BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6)) is 0 or > int.MaxValue
				|| cashShopDelivery.Sockets.Length != 0 || cashShopDelivery.Auxiliary.Length != 0
				|| cashShopDelivery.Fusion is { Length: > 0 } || cashShopDelivery.AvatarSuffix != 0))
				return null;
			if (accountSlot || responseForRewards != null)
			{
				sqliteCommand3.CommandText = "SELECT last_insert_rowid()";
				long instance = Convert.ToInt64(sqliteCommand3.ExecuteScalar());
				if (accountSlot && !SqliteAccountCommonItemStore.PlacePlannedGrant(sqliteConnection, sqliteTransaction,
					account, character, instance, cashShopDelivery.Address.Space))
					return null;
				if (responseForRewards != null)
					list.Add(new InventoryItemRecord(instance, cashShopDelivery.Item, cashShopDelivery.Address, cashShopDelivery.State.ToArray(), cashShopDelivery.Sockets.ToArray(), cashShopDelivery.Auxiliary.ToArray()));
			}
		}
		if (!AddArmory(sqliteConnection, sqliteTransaction, character, armory) || !ChangeCollection(sqliteConnection, sqliteTransaction, character, collection))
		{
			return null;
		}
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		if (responseForRewards != null)
		{
			response = responseForRewards(list);
			length = response.Length;
			if ((length > 65536 || length == 0) ? true : false)
			{
				throw new InvalidDataException("Invalid generated disjoint receipt");
			}
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		if ((object)trainingMission != null && (trainingMission.Step != 9 || !SqliteBoostUpTrainingStore.CompleteMission(sqliteConnection, sqliteTransaction, account, character, trainingMission)))
		{
			return null;
		}
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	public bool HasCharacterGrant(long account, long character, string key)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM character_inventory_grant g JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND g.grant_key=$k";
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() != null;
    }

    public bool ApplyDungeonReward(long account, long character, string key, long expectedExperience, uint experience, byte level, uint gold, InventoryGrant? item = null, IReadOnlyList<CashShopDelivery>? deliveries = null, IReadOnlyList<InventoryStackUpdate>? stackUpdates = null, AdventureCheckpoint? adventure = null, IReadOnlyList<InventoryItemRecord>? expectedInventory = null, IReadOnlyList<QuestRecord>? expectedQuests = null, uint goldCost = 0u, DevilContractUse? devilUse = null, CharacterFatigueConsumption? fatigue = null, SpecialDungeonMail? mail = null, PlayerDrop? playerDrop = null)
	{
		SqliteAdventureStore.Validate(adventure);
        if (fatigue != null) SqliteFatigueStore.Validate(fatigue);
		if ((object)devilUse != null)
		{
			SqliteDevilContractStore.Validate(devilUse);
		}
		if (deliveries == null)
		{
			deliveries = Array.Empty<CashShopDelivery>();
		}
		if (stackUpdates == null)
		{
			stackUpdates = Array.Empty<InventoryStackUpdate>();
		}
		InventoryStackUpdates.Validate(stackUpdates);
		if (!key.StartsWith("ordinary:", StringComparison.Ordinal) || key.Length > 160 || expectedExperience < 0 || level == 0 || ((object)item != null && (item.Item == 0 || item.PreferredAddress.Slot < 0 || item.State.Length != 212)) || deliveries.Count > 1024 || deliveries.Select((CashShopDelivery d) => d.Address).Distinct().Count() != deliveries.Count || deliveries.Any((CashShopDelivery d) => d.Item == 0 || d.Address.Slot < 0 || d.State.Length != 212))
		{
			throw new ArgumentException("Invalid ordinary reward");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT experience FROM character WHERE character_id=$id AND account_id=$account";
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_inventory_grant WHERE character_id=$id AND grant_key=$key";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 0L)
		{
			return playerDrop == null && ((object)adventure == null || SqliteAdventureStore.Matches(sqliteConnection, sqliteTransaction, character, adventure));
		}
		if (playerDrop != null && (playerDrop.Receipt != key || !TakeDrop(sqliteCommand, playerDrop))) return false;
		if (num != expectedExperience)
		{
			return false;
		}
		if ((object)devilUse != null && !SqliteDevilContractStore.Consume(sqliteConnection, sqliteTransaction, account, character, devilUse))
		{
			return false;
		}
        if (fatigue != null && !SqliteFatigueStore.Apply(sqliteConnection, sqliteTransaction,
            new SpecialDungeonOwner(account, character), fatigue)) return false;
		if (expectedInventory != null)
		{
			sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$id ORDER BY instance_id";
			List<InventoryItemRecord> list = new List<InventoryItemRecord>();
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					list.Add(Read(sqliteDataReader));
				}
			}
			InventoryItemRecord[] expected = expectedInventory.OrderBy((InventoryItemRecord i) => i.Instance).ToArray();
			if (list.Count != expected.Length || list.Where((InventoryItemRecord row, int i) => row.Instance != expected[i].Instance || row.Item != expected[i].Item || row.Address != expected[i].Address || !((ReadOnlySpan<byte>)row.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected[i].State) || !((ReadOnlySpan<byte>)row.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected[i].Sockets) || !((ReadOnlySpan<byte>)row.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected[i].Auxiliary)).Any())
			{
				return false;
			}
		}
		if (expectedQuests != null)
		{
			sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id ORDER BY quest_id";
			List<QuestRecord> list2 = new List<QuestRecord>();
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list2.Add(new QuestRecord((ushort)sqliteDataReader2.GetInt32(0), (uint)sqliteDataReader2.GetInt64(1)));
				}
			}
			if (!list2.SequenceEqual(expectedQuests.OrderBy((QuestRecord q) => q.Id)))
			{
				return false;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$total", checked(num + experience));
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level WHERE character_id=$id AND level<=$level";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return false;
		}
		if (gold != 0 || goldCost != 0)
		{
			sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$id),0)";
			long num2 = ClampGold(Convert.ToInt64(sqliteCommand.ExecuteScalar()));
			if (num2 < goldCost)
			{
				return false;
			}
			long nextGold = ClampGold(num2 - (long)goldCost + gold);
			sqliteCommand.Parameters.AddWithValue("$gold", nextGold);
			sqliteCommand.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold)\nON CONFLICT(character_id) DO UPDATE SET gold=excluded.gold;";
			sqliteCommand.ExecuteNonQuery();
		}
		if ((object)item != null)
		{
			sqliteCommand.Parameters.AddWithValue("$space", item.PreferredAddress.Space);
			sqliteCommand.Parameters.AddWithValue("$slot", item.PreferredAddress.Slot);
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$id AND space=$space AND slot=$slot";
			if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 0L)
			{
				return false;
			}
			sqliteCommand.Parameters.AddWithValue("$item", item.Item);
			sqliteCommand.Parameters.AddWithValue("$state", item.State);
			sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\nVALUES($id,$key,$item,$space,$slot,$state,X'',X'');";
			sqliteCommand.ExecuteNonQuery();
		}
		if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, stackUpdates))
		{
			return false;
		}
		for (int num3 = 0; num3 < deliveries.Count; num3++)
		{
			CashShopDelivery cashShopDelivery = deliveries[num3];
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.Parameters.AddWithValue("$id", character);
			sqliteCommand2.Parameters.AddWithValue("$space", cashShopDelivery.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", cashShopDelivery.Address.Slot);
			sqliteCommand2.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$id AND space=$space AND slot=$slot";
			if (Convert.ToInt64(sqliteCommand2.ExecuteScalar()) != 0L)
			{
				return false;
			}
			sqliteCommand2.Parameters.AddWithValue("$key", $"{key}:{num3}");
			sqliteCommand2.Parameters.AddWithValue("$item", cashShopDelivery.Item);
			sqliteCommand2.Parameters.AddWithValue("$state", cashShopDelivery.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$auxiliary", cashShopDelivery.Auxiliary);
			sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
			sqliteCommand2.ExecuteNonQuery();
		}
		if ((object)adventure != null && !SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, character, adventure))
		{
			return false;
		}
		sqliteCommand.CommandText = "INSERT INTO character_inventory_grant(character_id,grant_key) VALUES($id,$key)";
		sqliteCommand.ExecuteNonQuery();
        if (!QueueCardMail(sqliteConnection, sqliteTransaction, account, character, mail)) return false;
        if (factory.PlayTasks is { } tasks && Cn110PlayTasksR28.OrdinaryReceipt(key) is { } goal)
            tasks.Record(sqliteConnection, sqliteTransaction, account, character, goal);
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		sqliteTransaction.Commit();
		return true;
	}

	public int SacrosanctUpgradeCount(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS account_sacrosanct_upgrade(account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE, count INTEGER NOT NULL CHECK(count >= 0))";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT count FROM account_sacrosanct_upgrade WHERE account_id=$account";
		object obj = sqliteCommand.ExecuteScalar();
		return (obj != null && obj != DBNull.Value) ? Convert.ToInt32(obj) : 0;
	}

	public InventoryUseResult? EnhanceOnce(long account, long character, string key, byte[] identity, InventoryItemRecord? target, byte[]? replacement, IReadOnlyList<EquipmentMaterialConsumption> materials, uint expectedGold, uint goldCost, IReadOnlyList<EquipmentSharedConsumption> shared, byte[] response, uint? replacementItem = null, InventoryUseCooldown? cooldown = null, IReadOnlyList<CashShopDelivery>? deliveries = null, IReadOnlyList<EquipmentReplacement>? replacements = null, IReadOnlyList<ArmoryChange>? armory = null, IReadOnlyList<OptionCollectionChange>? collection = null, byte[]? replacementFusion = null, NpcFavorChange? npcFavor = null, IReadOnlyList<EquipmentRelocation>? relocations = null, EmblemUpgradeProgressChange? emblemProgress = null, EquipmentAccountGoldConsumption? accountGold = null, bool returnDestroyedFusion = false, DevilContractUse? devilUse = null, CharacterFatigueConsumption? fatigue = null, BoostUpTrainingState? trainingMission = null, IReadOnlyList<InventoryCraftRevision>? craftRevisions = null, byte[]? replacementAuxiliary = null, SubjugationProgress? subjugation = null, ArmoryExtractionQuota? extractionQuota = null, IReadOnlyList<EquipmentMaterialConsumption>? vaultMaterials = null, ushort vaultInitialCapacity = 24, Cn110ExpertJobChange? expertJob = null, Cn110UpgradePotionCheck? potionCheck = null, Cn110MonsterGrade? monsterGrade = null, bool allowMaterialMetadata = false, AdventureCheckpoint? adventureR380 = null, DiregieUnlockChange? diregieUnlock = null, int? sacrosanctAccountLimit = null, SpecialDungeonMail? mail = null, IReadOnlyList<(int Offset, int Length)>? allowedStateByteRanges = null, long? titleLotterySource = null, HolyArmoryChange? holyArmory = null)
	{
		if (deliveries == null)
		{
			deliveries = Array.Empty<CashShopDelivery>();
		}
		if (replacements == null)
		{
			replacements = Array.Empty<EquipmentReplacement>();
		}
		if (armory == null)
		{
			armory = Array.Empty<ArmoryChange>();
		}
		if (collection == null)
		{
			collection = Array.Empty<OptionCollectionChange>();
		}
		if (relocations == null)
		{
			relocations = Array.Empty<EquipmentRelocation>();
		}
		ValidateCollection(collection);
		if (replacementAuxiliary != null && (target == null || replacement == null || replacementAuxiliary.Length > 65536))
            throw new ArgumentException("Invalid replacement appearance data");
        if (craftRevisions == null)
		{
			craftRevisions = Array.Empty<InventoryCraftRevision>();
		}
		if (craftRevisions.Count > 64 || craftRevisions.Select((InventoryCraftRevision r) => r.Instance).Distinct().Count() != craftRevisions.Count || craftRevisions.Any((InventoryCraftRevision r) => r.Instance <= 0 || r.Expected < 0 || r.Expected == long.MaxValue || (r.Instance != target?.Instance && !replacements.Any((EquipmentReplacement v) => v.Before.Instance == r.Instance))))
		{
			throw new ArgumentException("Invalid craft revision guards");
		}
		if ((object)npcFavor != null)
		{
			SqliteNpcFavorStore.Validate(npcFavor);
		}
		if ((object)devilUse != null)
		{
			SqliteDevilContractStore.Validate(devilUse);
		}
		if ((object)fatigue != null)
		{
			SqliteFatigueStore.Validate(fatigue);
		}
        SqliteAdventureStore.Validate(adventureR380); // R380 atomic paid entry
        if (diregieUnlock != null)
        {
            SqliteDiregieUnlockStore.Validate(diregieUnlock);
        }
		bool flag = string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int num = response.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			bool flag2 = (object)target != null;
			if (flag2)
			{
				bool flag5 = target.State.Length != 212;
				if (!flag5)
				{
					uint item = target.Item;
					bool flag6 = ((item == 0 || item == uint.MaxValue) ? true : false);
					flag5 = flag6;
				}
				flag2 = flag5;
			}
			flag4 = flag2;
		}
		bool flag7 = flag4 || ((object)target == null && (replacement != null || (deliveries.Count == 0 && replacements.Count == 0 && relocations.Count == 0 && collection.Count == 0 && (object)npcFavor == null && (object)devilUse == null && (object)fatigue == null && monsterGrade == null && holyArmory == null))) || (replacement != null && (replacement.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(replacement.AsSpan(2)) != (replacementItem ?? target.Item)));
		if (!flag7)
		{
			bool flag2;
			switch (replacementItem)
			{
			case uint.MaxValue:
			case 0u:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag7 = flag2;
		}
		(byte Table, long Instance)? targetKey = target is null ? null : RowKey(target);
		if (flag7 || (replacementItem.HasValue && replacement == null) || materials.Count > 64 || materials.Select((EquipmentMaterialConsumption m) => RowKey(m.Item)).Distinct().Count() != materials.Count || materials.Any((EquipmentMaterialConsumption m) => (targetKey.HasValue && RowKey(m.Item) == targetKey.Value) || m.Item.State.Length != 212 || (m.Item.Address.Space != 0 && !SqliteAccountCommonItemStore.IsAccountSpace(m.Item.Address.Space)) || (!allowMaterialMetadata && (m.Item.Sockets.Length != 0 || m.Item.Auxiliary.Length != 0)) || m.Count == 0 || m.Count > BinaryPrimitives.ReadUInt32LittleEndian(m.Item.State.AsSpan(6))) || shared.Select((EquipmentSharedConsumption m) => m.Item).Distinct().Count() != shared.Count || shared.Any((EquipmentSharedConsumption m) => !SqliteAccountMaterialStore.Contains(m.Item) || m.Count == 0 || m.Count > m.Expected) || goldCost > expectedGold)
		{
			throw new ArgumentException("Invalid equipment enhancement transaction");
		}
		if (replacements.Count > 128 || replacements.Select((EquipmentReplacement r) => RowKey(r.Before)).Distinct().Count() != replacements.Count || replacements.Any((EquipmentReplacement r) =>
		{
			byte[] fusion = r.Fusion;
			var rKey = RowKey(r.Before);
			bool flag8 = (fusion != null && fusion.Length > 262144) || (r.Fusion != null && (r.After == null || SqliteAccountCommonItemStore.IsAccountSpace(r.Before.Address.Space))) || (targetKey.HasValue && rKey == targetKey.Value) || materials.Any((EquipmentMaterialConsumption m) => RowKey(m.Item) == rKey) || r.Before.State.Length != 212;
			if (!flag8)
			{
				bool flag9 = r.After != null;
				if (flag9)
				{
					bool flag10 = r.After.Length != 212;
					if (!flag10)
					{
						uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(r.After.AsSpan(2));
						bool flag11 = ((num5 > int.MaxValue || num5 == 0) ? true : false);
						flag10 = flag11;
					}
					flag9 = flag10;
				}
				flag8 = flag9;
			}
			return flag8;
		}))
		{
			throw new ArgumentException("Invalid equipment replacements");
		}
		if (armory.Count > 2048 || armory.Select((ArmoryChange r) => r.Item).Distinct().Count() != armory.Count || armory.Any((ArmoryChange r) =>
		{
			uint item2 = r.Item;
			bool flag8 = ((item2 > int.MaxValue || item2 == 0) ? true : false);
			return flag8 || r.Maximum > int.MaxValue || r.Expected > int.MaxValue || r.Required > r.Expected || r.Expected + r.Delta < 0 || r.Expected + r.Delta > r.Maximum;
		}))
		{
			throw new ArgumentException("Invalid armory changes");
		}
		if (relocations.Count > 64 || relocations.Select((EquipmentRelocation r) => RowKey(r.Before)).Distinct().Count() != relocations.Count || relocations.Select((EquipmentRelocation r) => r.Destination).Distinct().Count() != relocations.Count || relocations.Any((EquipmentRelocation r) => r.Before.Instance <= 0 || r.Before.State.Length != 212 || (r.AfterState != null && (r.AfterState.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(r.AfterState.AsSpan(2)) != r.Before.Item)) || r.Destination.Slot < 0 || r.Before.Address.Space == byte.MaxValue || r.Destination.Space == byte.MaxValue || r.Before.Address == r.Destination || (targetKey.HasValue && RowKey(r.Before) == targetKey.Value) || replacements.Any((EquipmentReplacement v) => RowKey(v.Before) == RowKey(r.Before)) || materials.Any((EquipmentMaterialConsumption v) => RowKey(v.Item) == RowKey(r.Before)) || deliveries.Any((CashShopDelivery v) => v.Address == r.Destination)))
		{
			throw new ArgumentException("Invalid equipment relocations");
		}
		if (deliveries.Count > 1024 || deliveries.Select((CashShopDelivery d) => d.Address).Distinct().Count() != deliveries.Count || deliveries.Any((CashShopDelivery d) =>
		{
			int num5;
			if (d.Instance >= 0)
			{
				byte[] fusion = d.Fusion;
				num5 = ((fusion != null && fusion.Length > 262144) ? 1 : 0);
			}
			else
			{
				num5 = 1;
			}
			bool flag8 = (byte)num5 != 0;
			if (!flag8)
			{
				uint item2 = d.Item;
				bool flag9 = ((item2 > int.MaxValue || item2 == 0) ? true : false);
				flag8 = flag9;
			}
			return flag8 || d.Address.Slot < 0 || d.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(d.State.AsSpan(2)) != d.Item;
		}))
		{
			throw new ArgumentException("Invalid equipment creation deliveries");
		}
		if ((replacementFusion != null && replacementFusion.Length > 262144) || (replacementFusion != null && ((object)target == null || replacement == null)))
		{
			throw new ArgumentException("Invalid fusion replacement");
		}
		if (returnDestroyedFusion)
		{
			byte[] array = target?.Fusion;
			if (array == null || array.Length <= 0 || replacement != null)
			{
				throw new ArgumentException("Fusion return requires an attached target being destroyed");
			}
		}
		if ((object)cooldown != null && (string.IsNullOrWhiteSpace(cooldown.Key) || cooldown.Key.Length > 128 || cooldown.NowMilliseconds < 0 || cooldown.UntilMilliseconds < cooldown.NowMilliseconds))
		{
			throw new ArgumentException("Invalid enhancement cooldown");
		}
		if ((object)accountGold != null && (accountGold.Capacity == 0 || accountGold.Count == 0 || accountGold.Count > accountGold.Expected))
		{
			throw new ArgumentException("Invalid equipment account-vault gold consumption");
		}
		if (allowedStateByteRanges != null && (object)target != null && replacement != null)
		{
			if (target.State.Length != 212 || replacement.Length != 212)
			{
				throw new ArgumentException("Invalid equipment enhancement transaction");
			}
			for (int rangeIndex = 0; rangeIndex < allowedStateByteRanges.Count; rangeIndex++)
			{
				(int Offset, int Length) range = allowedStateByteRanges[rangeIndex];
				if (range.Offset < 0 || range.Length <= 0 || (long)range.Offset + range.Length > 212)
				{
					throw new ArgumentException($"Invalid allowed state byte range ({range.Offset}, {range.Length})");
				}
			}
			for (int i = 0; i < 212; i++)
			{
				if (target.State[i] == replacement[i])
				{
					continue;
				}
				bool allowed = false;
				for (int rangeIndex = 0; rangeIndex < allowedStateByteRanges.Count; rangeIndex++)
				{
					(int Offset, int Length) range = allowedStateByteRanges[rangeIndex];
					if (i >= range.Offset && i < range.Offset + range.Length)
					{
						allowed = true;
						break;
					}
				}
				if (!allowed)
				{
					throw new ArgumentException($"State mutation outside allowed byte ranges at offset {i}");
				}
			}
		}
		SqliteConnection connection = factory.Open();
		SqliteTransaction transaction;
		try
		{
			transaction = connection.BeginTransaction(deferred: false);
			try
			{
				using SqliteCommand sqliteCommand = connection.CreateCommand();
				sqliteCommand.Transaction = transaction;
				sqliteCommand.Parameters.AddWithValue("$account", account);
				sqliteCommand.Parameters.AddWithValue("$character", character);
				sqliteCommand.Parameters.AddWithValue("$key", key);
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
				{
					return null;
				}
				byte[] array2 = SHA256.HashData(identity);
				sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
				using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
				{
					if (sqliteDataReader.Read())
					{
						return ((ReadOnlySpan<byte>)array2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
					}
				}
				if (holyArmory != null && !ApplyHolyArmory(connection, transaction, account, character, holyArmory, armory))
					return null;
				if (monsterGrade != null && !AdvanceMonsterGrade(connection,transaction,character,monsterGrade)) return null;
                if (potionCheck != null && ReadUpgradePotion(connection, transaction, account, character, potionCheck.Mode, potionCheck.Now) != potionCheck.Effect) return null;
                if (!AdvanceCraftRevisions(connection, transaction, character, craftRevisions, array2))
				{
					return null;
				}
				sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
				long actualEnhanceGold = Convert.ToInt64(sqliteCommand.ExecuteScalar());
				if (ClampGoldToUInt32(actualEnhanceGold) != expectedGold)
				{
					return null;
				}
				if ((object)devilUse != null && !SqliteDevilContractStore.Consume(connection, transaction, account, character, devilUse))
				{
					return null;
				}
				if (subjugation != null && !Cn110SubjugationStore.Matches(connection, transaction, account, character, subjugation)) return null;
                if (!Cn110ArmoryTransactions.Apply(connection, transaction, account, character, extractionQuota, vaultMaterials, vaultInitialCapacity)) return null;
                if (expertJob != null && !Cn110ExpertJobTransactions.Apply(connection, transaction, account, character, expertJob)) return null;
				if ((object)fatigue != null && !SqliteFatigueStore.Apply(connection, transaction, new SpecialDungeonOwner(account, character), fatigue))
				{
					return null;
				}
				if ((object)cooldown != null)
				{
					sqliteCommand.Parameters.AddWithValue("$cooldown", cooldown.Key);
					sqliteCommand.Parameters.AddWithValue("$until", cooldown.UntilMilliseconds);
					sqliteCommand.CommandText = "SELECT until_ms FROM character_item_cooldown WHERE character_id=$character AND cooldown_key=$cooldown";
					if (sqliteCommand.ExecuteScalar() is long num2 && num2 > cooldown.NowMilliseconds)
					{
						return null;
					}
					sqliteCommand.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($character,$cooldown,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$until";
					sqliteCommand.ExecuteNonQuery();
				}
				if ((object)target != null && !Replace(target, replacement, replacementFusion, replacementAuxiliary))
				{
					return null;
				}
				foreach (EquipmentReplacement replacement2 in replacements)
				{
					if (!Replace(replacement2.Before, replacement2.After, replacement2.Fusion))
					{
						return null;
					}
				}
				if (!RelocateEquipment(connection, transaction, character, relocations))
				{
					return null;
				}
				if (!ChangeArmory(connection, transaction, character, armory) || !ChangeCollection(connection, transaction, character, collection))
				{
					return null;
				}
				if ((object)npcFavor != null && !SqliteNpcFavorStore.Apply(connection, transaction, character, npcFavor))
				{
					return null;
				}
				if ((object)emblemProgress != null && !SqliteEmblemUpgradeStore.Apply(connection, transaction, character, emblemProgress))
				{
					return null;
				}
				foreach (EquipmentMaterialConsumption material in materials)
				{
					uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(material.Item.State.AsSpan(6));
					byte[] array3 = material.Item.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), num3 - material.Count);
					if (!Replace(material.Item, (num3 == material.Count) ? null : array3))
					{
						return null;
					}
				}
				SqliteAccountMaterialStore.Normalize(connection, transaction, account);
				foreach (EquipmentSharedConsumption item3 in shared)
				{
					using SqliteCommand sqliteCommand2 = connection.CreateCommand();
					sqliteCommand2.Transaction = transaction;
					sqliteCommand2.CommandText = "UPDATE account_material SET count=count-$count WHERE account_id=$account AND item_id=$item AND count=$expected";
					sqliteCommand2.Parameters.AddWithValue("$account", account);
					sqliteCommand2.Parameters.AddWithValue("$item", item3.Item);
					sqliteCommand2.Parameters.AddWithValue("$count", item3.Count);
					sqliteCommand2.Parameters.AddWithValue("$expected", item3.Expected);
					if (sqliteCommand2.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
				if (goldCost != 0)
				{
					sqliteCommand.Parameters.AddWithValue("$afterGold", (long)(expectedGold - goldCost));
					sqliteCommand.Parameters.AddWithValue("$rawGold", actualEnhanceGold);
					sqliteCommand.CommandText = "UPDATE character_wallet SET gold=$afterGold WHERE character_id=$character AND gold=$rawGold";
					if (sqliteCommand.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
				if ((object)accountGold != null)
				{
					using SqliteCommand sqliteCommand3 = connection.CreateCommand();
					sqliteCommand3.Transaction = transaction;
					sqliteCommand3.CommandText = "UPDATE account_storage SET gold=gold-$cost WHERE account_id=$account AND capacity=$capacity AND gold=$expected";
					sqliteCommand3.Parameters.AddWithValue("$account", account);
					sqliteCommand3.Parameters.AddWithValue("$capacity", accountGold.Capacity);
					sqliteCommand3.Parameters.AddWithValue("$expected", accountGold.Expected);
					sqliteCommand3.Parameters.AddWithValue("$cost", accountGold.Count);
					if (sqliteCommand3.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
				for (int num4 = 0; num4 < deliveries.Count; num4++)
				{
					CashShopDelivery cashShopDelivery = deliveries[num4];
					using SqliteCommand sqliteCommand4 = connection.CreateCommand();
					sqliteCommand4.Transaction = transaction;
					sqliteCommand4.Parameters.AddWithValue("$character", character);
					sqliteCommand4.Parameters.AddWithValue("$space", cashShopDelivery.Address.Space);
					sqliteCommand4.Parameters.AddWithValue("$slot", cashShopDelivery.Address.Slot);
					sqliteCommand4.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot";
					if (Convert.ToInt32(sqliteCommand4.ExecuteScalar()) != 0)
					{
						return null;
					}
					sqliteCommand4.Parameters.AddWithValue("$grant", $"equipment:{key}:{num4}");
					sqliteCommand4.Parameters.AddWithValue("$item", cashShopDelivery.Item);
					sqliteCommand4.Parameters.AddWithValue("$state", cashShopDelivery.State);
					sqliteCommand4.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
					sqliteCommand4.Parameters.AddWithValue("$auxiliary", cashShopDelivery.Auxiliary);
					sqliteCommand4.Parameters.AddWithValue("$fusion", cashShopDelivery.Fusion ?? Array.Empty<byte>());
					sqliteCommand4.Parameters.AddWithValue("$avatarSuffix", (long)cashShopDelivery.AvatarSuffix);
					sqliteCommand4.Parameters.AddWithValue("$instance", (cashShopDelivery.Instance == 0L) ? DBNull.Value : ((object)cashShopDelivery.Instance));
					sqliteCommand4.CommandText = "INSERT INTO character_item(instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($instance,$character,$grant,$item,$space,$slot,$state,$sockets,$auxiliary,$fusion,$avatarSuffix)";
					sqliteCommand4.ExecuteNonQuery();
				}
				SqliteAccountMaterialStore.Normalize(connection, transaction, account);
                if (adventureR380 != null && !SqliteAdventureStore.Apply(connection, transaction, character, adventureR380)) return null; // R380
                if (diregieUnlock != null && !SqliteDiregieUnlockStore.Apply(connection, transaction, character, diregieUnlock)) return null;
				if (sacrosanctAccountLimit.HasValue)
				{
					int limit = sacrosanctAccountLimit.GetValueOrDefault();
					if (limit <= 0)
					{
						return null;
					}
					using SqliteCommand sacrosanctCommand = connection.CreateCommand();
					sacrosanctCommand.Transaction = transaction;
					sacrosanctCommand.CommandText = "CREATE TABLE IF NOT EXISTS account_sacrosanct_upgrade(account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE, count INTEGER NOT NULL CHECK(count >= 0))";
					sacrosanctCommand.ExecuteNonQuery();
					sacrosanctCommand.Parameters.AddWithValue("$account", account);
					sacrosanctCommand.Parameters.AddWithValue("$limit", limit);
					sacrosanctCommand.CommandText = "INSERT INTO account_sacrosanct_upgrade(account_id, count) VALUES($account, 1) ON CONFLICT(account_id) DO UPDATE SET count = count + 1 WHERE count < $limit";
					if (sacrosanctCommand.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
				if (mail != null && !QueueMail(connection, transaction, account, character, mail.Request, mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt))
				{
					return null;
				}
				sqliteCommand.Parameters.AddWithValue("$hash", array2);
				sqliteCommand.Parameters.AddWithValue("$response", response);
				sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
				sqliteCommand.ExecuteNonQuery();
				// C27 passes exactly the opened instance; never count its keys, fees or double-draw prizes.
				if (titleLotterySource.HasValue)
				{
					if (materials.Count == 0 || materials[0].Item.Instance != titleLotterySource.Value || materials[0].Count != 1)
						return null;
					RecordTitleUse(connection, transaction, character, materials[0].Item.Item);
				}
				if ((object)trainingMission != null && (trainingMission.Step != 10 || !SqliteBoostUpTrainingStore.CompleteMission(connection, transaction, account, character, trainingMission)))
				{
					return null;
				}
				transaction.Commit();
				return new InventoryUseResult(Replayed: false, response.ToArray());
			}
			finally
			{
				if (transaction != null)
				{
					((IDisposable)transaction).Dispose();
				}
			}
		}
		finally
		{
			if (connection != null)
			{
				((IDisposable)connection).Dispose();
			}
		}
		bool Replace(InventoryItemRecord before, byte[]? after, byte[]? fusion = null, byte[]? auxiliary = null)
		{
			if (SqliteAccountCommonItemStore.IsAccountSpace(before.Address.Space))
			{
				return SqliteAccountCommonItemStore.Replace(connection, transaction, account, before, after);
			}
			if (after == null)
			{
				byte[] fusion2 = before.Fusion;
				if (fusion2 != null && fusion2.Length > 0)
				{
					if (!returnDestroyedFusion || before.Instance != target.Instance)
					{
						return false;
					}
					InventoryItemRecord original = FusionItemSnapshot.Restore(before.Fusion);
					CashShopDelivery[] array4 = deliveries.Where((CashShopDelivery d) => d.Instance == original.Instance).ToArray();
					if (original.Instance == before.Instance || array4.Length != 1)
					{
						return false;
					}
					CashShopDelivery cashShopDelivery2 = array4[0];
					byte[] array5 = original.State.ToArray();
					BinaryPrimitives.WriteInt16LittleEndian(array5, cashShopDelivery2.Address.Slot);
					if (cashShopDelivery2.Item == original.Item && cashShopDelivery2.Address.Space == 0)
					{
						fusion2 = cashShopDelivery2.Fusion;
						if ((fusion2 == null || fusion2.Length <= 0) && ((ReadOnlySpan<byte>)array5.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cashShopDelivery2.State) && ((ReadOnlySpan<byte>)original.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cashShopDelivery2.Sockets) && ((ReadOnlySpan<byte>)original.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cashShopDelivery2.Auxiliary))
						{
							goto IL_0199;
						}
					}
					return false;
				}
			}
			goto IL_0199;
			IL_0199:
			using SqliteCommand sqliteCommand5 = connection.CreateCommand();
			sqliteCommand5.Transaction = transaction;
			sqliteCommand5.CommandText = ((after == null) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$after,item_id=$afterItem,fusion=$afterFusion,auxiliary=$afterAuxiliary") + " WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=$beforeFusion";
			sqliteCommand5.Parameters.AddWithValue("$character", character);
			sqliteCommand5.Parameters.AddWithValue("$instance", before.Instance);
			sqliteCommand5.Parameters.AddWithValue("$item", before.Item);
			sqliteCommand5.Parameters.AddWithValue("$space", before.Address.Space);
			sqliteCommand5.Parameters.AddWithValue("$slot", before.Address.Slot);
			sqliteCommand5.Parameters.AddWithValue("$before", before.State);
			sqliteCommand5.Parameters.AddWithValue("$sockets", before.Sockets);
			sqliteCommand5.Parameters.AddWithValue("$auxiliary", before.Auxiliary);
			sqliteCommand5.Parameters.AddWithValue("$beforeFusion", before.Fusion ?? Array.Empty<byte>());
			if (after != null)
			{
				sqliteCommand5.Parameters.AddWithValue("$after", after);
				sqliteCommand5.Parameters.AddWithValue("$afterItem", BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(2)));
				sqliteCommand5.Parameters.AddWithValue("$afterFusion", fusion ?? before.Fusion ?? Array.Empty<byte>());
                sqliteCommand5.Parameters.AddWithValue("$afterAuxiliary", auxiliary ?? before.Auxiliary);
			}
			return sqliteCommand5.ExecuteNonQuery() == 1;
		}
		static (byte Table, long Instance) RowKey(InventoryItemRecord inventoryItemRecord)
		{
			return (Table: (byte)(SqliteAccountCommonItemStore.IsAccountSpace(inventoryItemRecord.Address.Space) ? inventoryItemRecord.Address.Space : 0), Instance: inventoryItemRecord.Instance);
		}
	}

	public InventoryUseResult? PayImageCommunication(CharacterRecord before, ushort quest, IReadOnlyList<QuestRecord> active, IReadOnlyList<uint> completed, int expectedGold, int charge, string key, byte[] identity, byte[] response)
	{
		bool flag = charge <= 0 || expectedGold < charge || !active.Any((QuestRecord q) => q.Id == quest && q.Remaining != 0) || completed.Contains(quest) || string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int num = response.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new ArgumentException("Invalid image communication payment");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", before.Id);
		sqliteCommand.Parameters.AddWithValue("$account", before.AccountId);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = SqliteCharacterStore.Read(sqliteDataReader);
		}
		byte[] array = SHA256.HashData(identity);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$id AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader2.Read())
			{
				return ((ReadOnlySpan<byte>)((byte[])sqliteDataReader2[0]).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader2[1]) : null;
			}
		}
		if (characterRecord with
		{
			NameBytes = before.NameBytes, CreationOptions = before.CreationOptions
		} != before || !characterRecord.NameBytes.AsSpan().SequenceEqual(before.NameBytes)
			|| !characterRecord.CreationOptions.AsSpan().SequenceEqual(before.CreationOptions))
		{
			return null;
		}
		sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id ORDER BY quest_id";
		List<QuestRecord> list = new List<QuestRecord>();
		using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader3.Read())
			{
				list.Add(new QuestRecord((ushort)sqliteDataReader3.GetInt32(0), (uint)sqliteDataReader3.GetInt64(1)));
			}
		}
		if (!list.SequenceEqual(active.OrderBy((QuestRecord q) => q.Id)))
		{
			return null;
		}
		sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id ORDER BY quest_id";
		List<uint> list2 = new List<uint>();
		using (SqliteDataReader sqliteDataReader4 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader4.Read())
			{
				list2.Add((uint)sqliteDataReader4.GetInt32(0));
			}
		}
		if (!list2.SequenceEqual(completed.Order()))
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$gold", expectedGold);
		sqliteCommand.Parameters.AddWithValue("$charge", charge);
		sqliteCommand.CommandText = "UPDATE character_wallet SET gold=gold-$charge WHERE character_id=$id AND gold=$gold";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($id,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	public IReadOnlyList<GmCharacter> GmCharacters()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT account_id,character_id,name FROM character ORDER BY character_id LIMIT 1000";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<GmCharacter> list = new List<GmCharacter>();
		while (sqliteDataReader.Read())
		{
			list.Add(new GmCharacter(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1), sqliteDataReader.GetString(2)));
		}
		return list;
	}

	public IReadOnlyList<StoredMail> Mail(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT m.mail_id,m.item_id,m.quantity,m.state,m.sockets,m.auxiliary,m.sender,m.created_at,m.expires_at,m.status,m.fusion,m.avatar_suffix\r\nFROM character_mail m JOIN character c USING(character_id)\r\nWHERE c.account_id=$account AND c.character_id=$character AND m.deleted_at IS NULL ORDER BY (m.status=0) DESC,m.mail_id DESC LIMIT 1000";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<StoredMail> list = new List<StoredMail>();
		while (sqliteDataReader.Read())
		{
			list.Add(new StoredMail(sqliteDataReader.GetInt64(0), checked(new MailAttachment((uint)sqliteDataReader.GetInt64(1), (uint)sqliteDataReader.GetInt64(2), (byte[])sqliteDataReader[3], (byte[])sqliteDataReader[4], (byte[])sqliteDataReader[5])
			{
				Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader[10]),
				AvatarSuffix = (uint)sqliteDataReader.GetInt64(11)
			}), sqliteDataReader.GetString(6), sqliteDataReader.GetInt64(7), sqliteDataReader.GetInt64(8), sqliteDataReader.GetInt32(9)));
		}
		return list;
	}

	public int GetWeiyangFunding(long characterId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand cmd = connection.CreateCommand();
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS cn110_weiyang_funding(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, pledged_gold INTEGER NOT NULL DEFAULT 0); SELECT pledged_gold FROM cn110_weiyang_funding WHERE character_id=$c";
		cmd.Parameters.AddWithValue("$c", characterId);
		object? val = cmd.ExecuteScalar();
		return val is long l ? checked((int)l) : 0;
	}

	public void SetWeiyangFunding(long characterId, int amount)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand cmd = connection.CreateCommand();
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS cn110_weiyang_funding(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, pledged_gold INTEGER NOT NULL DEFAULT 0); INSERT INTO cn110_weiyang_funding(character_id, pledged_gold) VALUES($c, $a) ON CONFLICT(character_id) DO UPDATE SET pledged_gold=excluded.pledged_gold";
		cmd.Parameters.AddWithValue("$c", characterId);
		cmd.Parameters.AddWithValue("$a", amount);
		cmd.ExecuteNonQuery();
	}

	public bool QueueMail(long account, long character, Guid request, string sender, IReadOnlyList<MailAttachment> attachments, long now, long expires)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		if (!QueueMail(sqliteConnection, sqliteTransaction, account, character, request, sender, attachments, now, expires))
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static bool QueueMail(SqliteConnection connection, SqliteTransaction transaction, long account, long character, Guid request, string sender, IReadOnlyList<MailAttachment> attachments, long now, long expires)
	{
		bool flag = request == Guid.Empty;
		if (!flag)
		{
			int byteCount = Encoding.UTF8.GetByteCount(sender);
			bool flag2 = ((byteCount < 1 || byteCount > 29) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || now < 0 || expires <= now;
		if (!flag3)
		{
			int byteCount = attachments.Count;
			bool flag2 = ((byteCount < 1 || byteCount > 100) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || attachments.Any((MailAttachment a) =>
		{
			uint item = a.Item;
			bool flag4 = ((item == 0 || item == uint.MaxValue) ? true : false);
			bool flag5 = flag4;
			if (!flag5)
			{
				uint quantity = a.Quantity;
				bool flag6 = ((quantity > int.MaxValue || quantity == 0) ? true : false);
				flag5 = flag6;
			}
			if (!flag5 && a.State.Length == 212 && a.Sockets.Length <= 65536 && a.Auxiliary.Length <= 65536)
			{
				byte[] fusion = a.Fusion;
				if (fusion == null || fusion.Length <= 262144)
				{
					fusion = a.Fusion;
					if (fusion != null && fusion.Length > 0)
					{
						return a.Quantity != 1;
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw new ArgumentException("Invalid mail delivery");
		}
		if (attachments.Any((MailAttachment a) =>
		{
			if (a.Item == 1)
			{
				if (a.Sockets.Length == 0 && a.Auxiliary.Length == 0)
				{
					byte[] fusion = a.Fusion;
					if (fusion == null || fusion.Length <= 0)
					{
						return !((ReadOnlySpan<byte>)a.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)MailAttachment.Gold(a.Quantity).State);
					}
				}
				return true;
			}
			return false;
		}))
		{
			throw new ArgumentException("Invalid gold attachment");
		}
		string text = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { account, character, sender, attachments })));
		using (SqliteCommand sqliteCommand = connection.CreateCommand())
		{
			sqliteCommand.Transaction = transaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$request", request.ToString("N"));
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
			if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
			{
				flag3 = false;
			}
			else
			{
				sqliteCommand.CommandText = "SELECT fingerprint FROM gm_mail_request WHERE request_id=$request";
				if (sqliteCommand.ExecuteScalar() is string text2)
				{
					if (text2 != text)
					{
						throw new InvalidDataException("Request ID belongs to a different delivery");
					}
					flag3 = true;
				}
				else
				{
					sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_mail WHERE character_id=$character AND status=0 AND expires_at>$now";
					sqliteCommand.Parameters.AddWithValue("$now", now);
					if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) + attachments.Count > 100)
					{
						throw new InvalidDataException("Mailbox is full");
					}
					sqliteCommand.Parameters.AddWithValue("$hash", text);
					sqliteCommand.CommandText = "INSERT INTO gm_mail_request(request_id,fingerprint,character_id,created_at) VALUES($request,$hash,$character,$now)";
					sqliteCommand.ExecuteNonQuery();
					sqliteCommand.Parameters.AddWithValue("$sender", sender);
					sqliteCommand.Parameters.AddWithValue("$expires", expires);
					sqliteCommand.Parameters.AddWithValue("$item", 0);
					sqliteCommand.Parameters.AddWithValue("$quantity", 0);
					sqliteCommand.Parameters.AddWithValue("$state", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$sockets", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$aux", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$fusion", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$avatarSuffix", 0L);
					foreach (MailAttachment attachment in attachments)
					{
						sqliteCommand.Parameters["$item"].Value = attachment.Item;
						sqliteCommand.Parameters["$quantity"].Value = attachment.Quantity;
						sqliteCommand.Parameters["$state"].Value = attachment.State;
						sqliteCommand.Parameters["$sockets"].Value = attachment.Sockets;
						sqliteCommand.Parameters["$aux"].Value = attachment.Auxiliary;
						sqliteCommand.Parameters["$fusion"].Value = attachment.Fusion ?? Array.Empty<byte>();
						sqliteCommand.Parameters["$avatarSuffix"].Value = (long)attachment.AvatarSuffix;
						sqliteCommand.CommandText = "INSERT INTO character_mail(request_id,character_id,item_id,quantity,state,sockets,auxiliary,sender,created_at,expires_at,fusion,avatar_suffix)\r\nVALUES($request,$character,$item,$quantity,$state,$sockets,$aux,$sender,$now,$expires,$fusion,$avatarSuffix)";
						sqliteCommand.ExecuteNonQuery();
					}
					flag3 = true;
				}
			}
		}
		return flag3;
	}

	public bool CancelMail(long account, long character, long id)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE character_mail SET status=2 WHERE mail_id=$id AND character_id=$character AND status=0\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$id", id);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public bool ClaimMail(long account, long character, IReadOnlyList<long> ids, long now, Func<IReadOnlyList<InventoryItemRecord>, IReadOnlyList<MailAttachment>, MailDeliveryPlan?> allocate)
	{
		int count = ids.Count;
		bool flag = ((count < 1 || count > 100) ? true : false);
		if (flag || ids.Any((long id) => id <= 0) || ids.Distinct().Count() != ids.Count)
		{
			throw new ArgumentException("Invalid mail selection");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
			List<MailAttachment> list;
			List<long> list2;
			List<InventoryItemRecord> list3;
			checked
			{
				if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
				{
					flag = false;
				}
				else
				{
					list = new List<MailAttachment>();
					list2 = new List<long>();
					sqliteCommand.Parameters.AddWithValue("$id", 0);
					foreach (long id in ids)
					{
						sqliteCommand.Parameters["$id"].Value = id;
						sqliteCommand.CommandText = "SELECT item_id,quantity,state,sockets,auxiliary,status,expires_at,fusion,avatar_suffix FROM character_mail WHERE mail_id=$id AND character_id=$character";
						using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
						if (!sqliteDataReader.Read() || sqliteDataReader.GetInt32(5) == 2)
						{
							flag = false;
						}
						else
						{
							if (sqliteDataReader.GetInt32(5) == 1)
							{
								goto end_IL_013f;
							}
							if (sqliteDataReader.GetInt64(6) > now)
							{
								list2.Add(id);
								list.Add(new MailAttachment((uint)sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), (byte[])sqliteDataReader[2], (byte[])sqliteDataReader[3], (byte[])sqliteDataReader[4])
								{
									Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader[7]),
									AvatarSuffix = (uint)sqliteDataReader.GetInt64(8)
								});
								goto end_IL_013f;
							}
							flag = false;
						}
						goto end_IL_007f;
						end_IL_013f:;
					}
					if (list2.Count == 0)
					{
						flag = true;
					}
					else
					{
						sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character";
						list3 = new List<InventoryItemRecord>();
						using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
						{
							while (sqliteDataReader2.Read())
							{
								list3.Add(Read(sqliteDataReader2));
							}
						}
						ulong num = list.Where((MailAttachment a) => a.Item == 1).Aggregate(0uL, (ulong sum, MailAttachment a) => sum + a.Quantity);
						if (num > uint.MaxValue)
						{
							flag = false;
						}
						else
						{
							if (num == 0L)
							{
								goto IL_0329;
							}
							sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
							long num2 = Convert.ToInt64(sqliteCommand.ExecuteScalar());
							if (num2 >= 0 && num2 <= 4294967295L - (long)num)
							{
								sqliteCommand.Parameters.AddWithValue("$gold", num2 + (long)num);
								sqliteCommand.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($character,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=$gold";
								sqliteCommand.ExecuteNonQuery();
								goto IL_0329;
							}
							flag = false;
						}
					}
				}
				goto end_IL_007f;
			}
			IL_0329:
			MailDeliveryPlan mailDeliveryPlan = allocate(list3, list.Where((MailAttachment a) => a.Item != 1).ToArray());
			if ((object)mailDeliveryPlan == null)
			{
				flag = false;
			}
			else
			{
				InventoryStackUpdates.Validate(mailDeliveryPlan.Updates);
				if (mailDeliveryPlan.Items.Count > 1024 || mailDeliveryPlan.Items.Any((CashShopDelivery i) => i.State.Length != 212 || i.Address.Slot < 0) || mailDeliveryPlan.Items.Select((CashShopDelivery i) => i.Address).Distinct().Count() != mailDeliveryPlan.Items.Count)
				{
					throw new InvalidDataException("Invalid mail allocation");
				}
				if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, mailDeliveryPlan.Updates))
				{
					flag = false;
				}
				else
				{
					sqliteCommand.Parameters.AddWithValue("$grant", "");
					sqliteCommand.Parameters.AddWithValue("$item", 0);
					sqliteCommand.Parameters.AddWithValue("$space", 0);
					sqliteCommand.Parameters.AddWithValue("$slot", 0);
					sqliteCommand.Parameters.AddWithValue("$state", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$sockets", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$aux", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$fusion", Array.Empty<byte>());
					sqliteCommand.Parameters.AddWithValue("$avatarSuffix", 0L);
					int num3 = 0;
					while (true)
					{
						if (num3 < mailDeliveryPlan.Items.Count)
						{
							CashShopDelivery cashShopDelivery = mailDeliveryPlan.Items[num3];
							sqliteCommand.Parameters["$space"].Value = cashShopDelivery.Address.Space;
							sqliteCommand.Parameters["$slot"].Value = cashShopDelivery.Address.Slot;
							sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot";
							if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 0L)
							{
								flag = false;
								break;
							}
							sqliteCommand.Parameters["$grant"].Value = $"mail:{list2[0]}:{num3}";
							sqliteCommand.Parameters["$item"].Value = cashShopDelivery.Item;
							sqliteCommand.Parameters["$state"].Value = cashShopDelivery.State;
							sqliteCommand.Parameters["$sockets"].Value = cashShopDelivery.Sockets;
							sqliteCommand.Parameters["$aux"].Value = cashShopDelivery.Auxiliary;
							sqliteCommand.Parameters["$fusion"].Value = cashShopDelivery.Fusion ?? Array.Empty<byte>();
							sqliteCommand.Parameters["$avatarSuffix"].Value = (long)cashShopDelivery.AvatarSuffix;
							sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix)\r\nVALUES($character,$grant,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix)";
							sqliteCommand.ExecuteNonQuery();
							num3++;
							continue;
						}
						sqliteCommand.Parameters.AddWithValue("$now", now);
						foreach (long item in list2)
						{
							sqliteCommand.Parameters["$id"].Value = item;
							sqliteCommand.CommandText = "UPDATE character_mail SET status=1,claimed_at=$now WHERE mail_id=$id AND status=0";
							if (sqliteCommand.ExecuteNonQuery() != 1)
							{
								flag = false;
								goto end_IL_069d;
							}
						}
						SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
						sqliteTransaction.Commit();
						flag = true;
						break;
						end_IL_069d:
						break;
					}
				}
			}
			end_IL_007f:;
		}
		return flag;
	}

	public bool PayOdysseyReward(long account, long character, OdysseyRewardDebt debt, Func<IReadOnlyList<InventoryItemRecord>, OdysseyInventoryPlan?> plan, long now)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		OdysseyProgress odysseyProgress = SqliteOdysseyStore.Read(sqliteConnection, sqliteTransaction, account, character);
		if ((object)odysseyProgress == null || !odysseyProgress.Character.CreatedAsOdyssey)
		{
			return false;
		}
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$key", debt.Key);
		sqliteCommand.CommandText = "SELECT item_id,quantity,mail,paid,equipment_grade FROM character_odyssey_reward WHERE character_id=$c AND reward_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return false;
			}
			if (sqliteDataReader.GetInt64(0) != debt.Item || sqliteDataReader.GetInt64(1) != debt.Count || sqliteDataReader.GetBoolean(2) != debt.Mail || (sqliteDataReader.IsDBNull(4) ? ((byte?)null) : new byte?(sqliteDataReader.GetByte(4))) != debt.EquipmentGrade)
			{
				throw new InvalidDataException("Odyssey payout identity changed");
			}
			if (sqliteDataReader.GetBoolean(3))
			{
				return true;
			}
		}
		sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c ORDER BY instance_id";
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader2.Read())
			{
				list.Add(Read(sqliteDataReader2));
			}
		}
		OdysseyInventoryPlan odysseyInventoryPlan = plan(debt.Mail ? new List<InventoryItemRecord>() : list);
		if ((object)odysseyInventoryPlan == null)
		{
			return false;
		}
		if (odysseyInventoryPlan.NewItems.Any((CashShopDelivery i) => i.State.Length != 212 || i.Item == 0 || i.Address.Slot < 0) || odysseyInventoryPlan.NewItems.Select((CashShopDelivery i) => i.Address).Distinct().Count() != odysseyInventoryPlan.NewItems.Length)
		{
			throw new InvalidDataException("Invalid Odyssey inventory plan");
		}
		InventoryStackUpdates.Validate(odysseyInventoryPlan.Updates);
		if (debt.Mail)
		{
			if (odysseyInventoryPlan.Updates.Length != 0 || odysseyInventoryPlan.NewItems.Length != 1 || odysseyInventoryPlan.NewItems[0].Item != debt.Item)
			{
				throw new InvalidDataException("Odyssey mail reward must be a complete single attachment");
			}
			CashShopDelivery cashShopDelivery = odysseyInventoryPlan.NewItems[0];
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"odyssey:{account}:{character}:{debt.Key}"))[..16]);
			try
			{
				if (!QueueMail(sqliteConnection, sqliteTransaction, account, character, request, "奥德赛", new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(debt.Item, debt.Count, cashShopDelivery.State, cashShopDelivery.Sockets, cashShopDelivery.Auxiliary)
				{
					Fusion = cashShopDelivery.Fusion,
					AvatarSuffix = cashShopDelivery.AvatarSuffix
				}), now, checked(now + 2592000)))
				{
					return false;
				}
			}
			catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
			{
				return false;
			}
		}
		else
		{
			if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, odysseyInventoryPlan.Updates))
			{
				return false;
			}
			for (int num = 0; num < odysseyInventoryPlan.NewItems.Length; num++)
			{
				CashShopDelivery cashShopDelivery2 = odysseyInventoryPlan.NewItems[num];
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.Parameters.AddWithValue("$c", character);
				sqliteCommand2.Parameters.AddWithValue("$key", $"odyssey:{debt.Key}:{num}");
				sqliteCommand2.Parameters.AddWithValue("$item", cashShopDelivery2.Item);
				sqliteCommand2.Parameters.AddWithValue("$space", cashShopDelivery2.Address.Space);
				sqliteCommand2.Parameters.AddWithValue("$slot", cashShopDelivery2.Address.Slot);
				sqliteCommand2.Parameters.AddWithValue("$state", cashShopDelivery2.State);
				sqliteCommand2.Parameters.AddWithValue("$sockets", cashShopDelivery2.Sockets);
				sqliteCommand2.Parameters.AddWithValue("$aux", cashShopDelivery2.Auxiliary);
				sqliteCommand2.Parameters.AddWithValue("$fusion", cashShopDelivery2.Fusion ?? Array.Empty<byte>());
				sqliteCommand2.Parameters.AddWithValue("$avatarSuffix", (long)cashShopDelivery2.AvatarSuffix);
				sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix)\r\nVALUES($c,$key,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix);";
				sqliteCommand2.ExecuteNonQuery();
			}
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		}
		sqliteCommand.CommandText = "UPDATE character_odyssey_reward SET paid=1 WHERE character_id=$c AND reward_key=$key AND paid=0";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidOperationException("Odyssey debt changed under payout lock");
		}
		sqliteTransaction.Commit();
		return true;
	}

	public IReadOnlyList<CollectedOption> OptionCollection(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT o.part,o.option_id,o.quantity FROM character_option_collection o JOIN character c USING(character_id) WHERE c.character_id=$character AND c.account_id=$account ORDER BY o.part,o.option_id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<CollectedOption> list = new List<CollectedOption>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new CollectedOption(sqliteDataReader.GetInt32(0), (ushort)sqliteDataReader.GetInt32(1), (uint)sqliteDataReader.GetInt64(2))));
		}
		return list;
	}

	private static void ValidateCollection(IReadOnlyList<OptionCollectionChange> changes)
	{
		if (changes.Count > 4096 || changes.Select((OptionCollectionChange c) => (Part: c.Part, Option: c.Option)).Distinct().Count() != changes.Count || changes.Any((OptionCollectionChange c) =>
		{
			int part = c.Part;
			bool flag = ((part < 14 || part > 25 || part == 24) ? true : false);
			bool flag2 = flag || c.Option == 0;
			if (!flag2)
			{
				uint maximum = c.Maximum;
				bool flag3 = ((maximum > int.MaxValue || maximum == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2 || c.Expected > c.Maximum || c.Expected + c.Delta < 0 || c.Expected + c.Delta > c.Maximum;
		}))
		{
			throw new ArgumentException("Invalid option collection changes");
		}
	}

	private static bool ChangeCollection(SqliteConnection db, SqliteTransaction tx, long character, IReadOnlyList<OptionCollectionChange> changes)
	{
		foreach (OptionCollectionChange change in changes)
		{
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$part", change.Part);
			sqliteCommand.Parameters.AddWithValue("$option", change.Option);
			sqliteCommand.Parameters.AddWithValue("$expected", change.Expected);
			sqliteCommand.Parameters.AddWithValue("$next", change.Expected + change.Delta);
			sqliteCommand.CommandText = "UPDATE character_option_collection SET quantity=$next WHERE character_id=$character AND part=$part AND option_id=$option AND quantity=$expected";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				if (change.Expected != 0 || change.Delta < 0)
				{
					return false;
				}
				sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_option_collection(character_id,part,option_id,quantity) VALUES($character,$part,$option,$next)";
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return false;
				}
			}
		}
		return true;
	}

	private static void ValidateQuota(SpecialDungeonQuotaCredit value)
	{
		if (new string[4] { value.Content, value.Period, value.SpentCounter, value.CreditCounter }.Any((string v) => string.IsNullOrWhiteSpace(v) || v.Length > 128) || value.Stage < -1 || value.SpentCounter == value.CreditCounter || value.ExpectedSpent < 0 || value.ExpectedCredit < 0 || value.Amount <= 0 || (long)value.ExpectedCredit + (long)value.Amount > value.ExpectedSpent || value.ValidUntil <= 0)
		{
			throw new ArgumentException("Invalid dungeon quota credit");
		}
	}

	private bool ApplyQuota(SqliteConnection db, SqliteTransaction tx, long character, SpecialDungeonQuotaCredit value)
	{
		if (Clock.GetUtcNow().ToUnixTimeSeconds() >= value.ValidUntil)
		{
			return false;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$content", value.Content);
		sqliteCommand.Parameters.AddWithValue("$period", value.Period);
		sqliteCommand.Parameters.AddWithValue("$stage", value.Stage);
		sqliteCommand.Parameters.AddWithValue("$counter", value.SpentCounter);
		sqliteCommand.CommandText = "SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1 LIMIT 1";
		if (sqliteCommand.ExecuteScalar() != null)
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT count FROM special_dungeon_usage WHERE character_id=$character AND content=$content AND period=$period AND stage=$stage AND counter=$counter";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0)) != value.ExpectedSpent)
		{
			return false;
		}
		sqliteCommand.Parameters["$counter"].Value = value.CreditCounter;
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0)) != value.ExpectedCredit)
		{
			return false;
		}
		sqliteCommand.Parameters.AddWithValue("$next", checked(value.ExpectedCredit + value.Amount));
		sqliteCommand.CommandText = "INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count) VALUES($character,$content,$period,$counter,$stage,$next) ON CONFLICT(character_id,content,period,counter,stage) DO UPDATE SET count=excluded.count";
		sqliteCommand.ExecuteNonQuery();
		return true;
	}

	public bool Relocate(long account, long character, IReadOnlyList<(InventoryItemRecord Item, ItemAddress Destination)> moves)
	{
		if (moves.Select(((InventoryItemRecord Item, ItemAddress Destination) m) => m.Item.Instance).Distinct().Count() != moves.Count || moves.Select(((InventoryItemRecord Item, ItemAddress Destination) m) => m.Destination).Distinct().Count() != moves.Count || moves.Any(((InventoryItemRecord Item, ItemAddress Destination) m) => m.Destination.Slot < 0 || m.Item.State.Length < 2))
		{
			throw new ArgumentException("Invalid inventory relocation");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		foreach (var (inventoryItemRecord, itemAddress) in moves)
		{
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "UPDATE character_item SET space=$space,slot=$slot,state=$new\nWHERE character_id=$character AND instance_id=$instance AND item_id=$item\nAND space=$oldSpace AND slot=$oldSlot AND state=$old\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)\nAND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot)";
			byte[] array = inventoryItemRecord.State.ToArray();
			BinaryPrimitives.WriteInt16LittleEndian(array, itemAddress.Slot);
			sqliteCommand.Parameters.AddWithValue("$space", itemAddress.Space);
			sqliteCommand.Parameters.AddWithValue("$slot", itemAddress.Slot);
			sqliteCommand.Parameters.AddWithValue("$new", array);
			sqliteCommand.Parameters.AddWithValue("$old", inventoryItemRecord.State);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$instance", inventoryItemRecord.Instance);
			sqliteCommand.Parameters.AddWithValue("$item", inventoryItemRecord.Item);
			sqliteCommand.Parameters.AddWithValue("$oldSpace", inventoryItemRecord.Address.Space);
			sqliteCommand.Parameters.AddWithValue("$oldSlot", inventoryItemRecord.Address.Slot);
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static bool RelocateEquipment(SqliteConnection connection, SqliteTransaction transaction, long character, IReadOnlyList<EquipmentRelocation> moves)
	{
		if (moves.Count == 0)
		{
			return true;
		}
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT slot FROM character_item WHERE character_id=$character AND space=255";
		sqliteCommand.Parameters.AddWithValue("$character", character);
		HashSet<int> hashSet = new HashSet<int>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				hashSet.Add(sqliteDataReader.GetInt32(0));
			}
		}
		List<(EquipmentRelocation, int)> list = new List<(EquipmentRelocation, int)>();
		int i = 0;
		foreach (EquipmentRelocation move in moves)
		{
			for (; i <= 32767 && hashSet.Contains(i); i++)
			{
			}
			if (i > 32767)
			{
				return false;
			}
			using SqliteCommand sqliteCommand2 = connection.CreateCommand();
			sqliteCommand2.Transaction = transaction;
			sqliteCommand2.CommandText = "UPDATE character_item SET space=255,slot=$temporary\r\nWHERE character_id=$character AND instance_id=$instance AND item_id=$item\r\n    AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets\r\n    AND auxiliary=$auxiliary AND fusion=$fusion";
			sqliteCommand2.Parameters.AddWithValue("$character", character);
			sqliteCommand2.Parameters.AddWithValue("$instance", move.Before.Instance);
			sqliteCommand2.Parameters.AddWithValue("$item", move.Before.Item);
			sqliteCommand2.Parameters.AddWithValue("$space", move.Before.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", move.Before.Address.Slot);
			sqliteCommand2.Parameters.AddWithValue("$state", move.Before.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", move.Before.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$auxiliary", move.Before.Auxiliary);
			sqliteCommand2.Parameters.AddWithValue("$fusion", move.Before.Fusion ?? Array.Empty<byte>());
			sqliteCommand2.Parameters.AddWithValue("$temporary", i);
			if (sqliteCommand2.ExecuteNonQuery() != 1)
			{
				return false;
			}
			list.Add((move, i++));
		}
		foreach (var (equipmentRelocation, num) in list)
		{
			using SqliteCommand sqliteCommand3 = connection.CreateCommand();
			sqliteCommand3.Transaction = transaction;
			sqliteCommand3.Parameters.AddWithValue("$character", character);
			sqliteCommand3.Parameters.AddWithValue("$instance", equipmentRelocation.Before.Instance);
			sqliteCommand3.Parameters.AddWithValue("$space", equipmentRelocation.Destination.Space);
			sqliteCommand3.Parameters.AddWithValue("$slot", equipmentRelocation.Destination.Slot);
			sqliteCommand3.Parameters.AddWithValue("$temporary", num);
			sqliteCommand3.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot)";
			if (Convert.ToInt32(sqliteCommand3.ExecuteScalar()) != 0)
			{
				return false;
			}
			byte[] state = (equipmentRelocation.AfterState ?? equipmentRelocation.Before.State).ToArray();
			if (state.Length >= 2)
			{
				BinaryPrimitives.WriteInt16LittleEndian(state.AsSpan(0, 2), equipmentRelocation.Destination.Slot);
			}
			sqliteCommand3.Parameters.AddWithValue("$state", state);
			sqliteCommand3.CommandText = "UPDATE character_item SET space=$space,slot=$slot,state=$state WHERE character_id=$character AND instance_id=$instance AND space=255 AND slot=$temporary";
			if (sqliteCommand3.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		return true;
	}

	public InventoryUseResult? SellOnce(long account, long character, string key, byte[] identity, IReadOnlyList<InventorySale> rows, uint expectedGold, uint proceeds, byte[] response)
	{
		bool flag = string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int num = response.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			int num = rows.Count;
			bool flag2 = ((num > 255 || num == 0) ? true : false);
			flag4 = flag2;
		}
		if (flag4 || rows.Select((InventorySale r) => r.Before.Instance).Distinct().Count() != rows.Count || rows.Any((InventorySale r) =>
		{
			byte[] fusion = r.Before.Fusion;
			return (fusion != null && fusion.Length > 0) || r.Before.State.Length != 212 || (r.Remaining != null && r.Remaining.Length != 212);
		}))
		{
			throw new ArgumentException("Invalid sale transaction");
		}
		uint num2 = checked(expectedGold + proceeds);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
		byte[] array = SHA256.HashData(identity);
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
			}
		}
		sqliteCommand.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
		if (ClampGoldToUInt32(Convert.ToInt64(sqliteCommand.ExecuteScalar())) != expectedGold)
		{
			return null;
		}
		foreach (InventorySale row in rows)
		{
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			InventoryItemRecord before = row.Before;
			sqliteCommand2.Parameters.AddWithValue("$character", character);
			sqliteCommand2.Parameters.AddWithValue("$instance", before.Instance);
			sqliteCommand2.Parameters.AddWithValue("$item", before.Item);
			sqliteCommand2.Parameters.AddWithValue("$space", before.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", before.Address.Slot);
			sqliteCommand2.Parameters.AddWithValue("$before", before.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", before.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$auxiliary", before.Auxiliary);
			if (row.Remaining == null)
			{
				sqliteCommand2.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary";
			}
			else
			{
				sqliteCommand2.Parameters.AddWithValue("$remaining", row.Remaining);
				sqliteCommand2.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary";
			}
			if (sqliteCommand2.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$gold", num2);
		sqliteCommand.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($character,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=$gold";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	public InventoryUseResult? SelectEquipmentOnce(CharacterRecord owner, string key, byte[] identity, IReadOnlyList<ItemAddress> scope, IReadOnlyList<InventoryItemRecord> before, IReadOnlyList<CashShopDelivery> after, byte[] response)
	{
		int length = key.Length;
		bool flag = ((length > 128 || length == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int num = identity.Length;
			bool flag3 = ((num > 65536 || num == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			int num = response.Length;
			bool flag3 = ((num > 65536 || num == 0) ? true : false);
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			int num = scope.Count;
			bool flag3 = ((num > 64 || num == 0) ? true : false);
			flag5 = flag3;
		}
		if (flag5 || scope.Distinct().Count() != scope.Count || scope.Any((ItemAddress a) => a.Slot < 0 || a.Space == byte.MaxValue) || before.Any((InventoryItemRecord i) => !scope.Contains(i.Address) || i.Instance <= 0) || before.Select((InventoryItemRecord i) => i.Address).Distinct().Count() != before.Count || before.Select((InventoryItemRecord i) => i.Instance).Distinct().Count() != before.Count || after.Any((CashShopDelivery i) =>
		{
			bool flag6 = !scope.Contains(i.Address) || i.Instance < 0 || i.State.Length != 212;
			if (!flag6)
			{
				uint item2 = i.Item;
				bool flag7 = ((item2 > int.MaxValue || item2 == 0) ? true : false);
				flag6 = flag7;
			}
			return flag6 || BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) != i.Item || (i.Instance > 0 && !before.Any((InventoryItemRecord b) => b.Instance == i.Instance && Same(b, i)));
		}) || after.Select((CashShopDelivery i) => i.Address).Distinct().Count() != after.Count || (from i in after
			where i.Instance > 0
			select i.Instance).Distinct().Count() != Enumerable.Count(after, (CashShopDelivery i) => i.Instance > 0))
		{
			throw new ArgumentException("Invalid virtual equipment selection");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$a", owner.AccountId);
			sqliteCommand.Parameters.AddWithValue("$c", owner.Id);
			sqliteCommand.Parameters.AddWithValue("$job", owner.Job);
			sqliteCommand.Parameters.AddWithValue("$growth", owner.Growth);
			sqliteCommand.Parameters.AddWithValue("$level", owner.Level);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND job=$job AND growth=$growth AND level=$level)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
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
			foreach (ItemAddress address in scope)
			{
				sqliteCommand.Parameters.AddWithValue("$space", address.Space);
				sqliteCommand.Parameters.AddWithValue("$slot", address.Slot);
				sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot";
				InventoryItemRecord inventoryItemRecord;
				using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
				{
					inventoryItemRecord = (sqliteDataReader2.Read() ? Read(sqliteDataReader2) : null);
				}
				InventoryItemRecord inventoryItemRecord2 = before.SingleOrDefault((InventoryItemRecord i) => i.Address == address);
				bool num2;
				if ((object)inventoryItemRecord != null)
				{
					if ((object)inventoryItemRecord2 == null || inventoryItemRecord.Instance != inventoryItemRecord2.Instance)
					{
						goto IL_04fd;
					}
					num2 = !Same(inventoryItemRecord, new CashShopDelivery(inventoryItemRecord2.Item, inventoryItemRecord2.Address, inventoryItemRecord2.State, inventoryItemRecord2.Sockets, inventoryItemRecord2.Auxiliary)
					{
						Fusion = inventoryItemRecord2.Fusion,
						AvatarSuffix = inventoryItemRecord2.AvatarSuffix
					});
				}
				else
				{
					num2 = (object)inventoryItemRecord2 != null;
				}
				if (!num2)
				{
					sqliteCommand.Parameters.RemoveAt("$space");
					sqliteCommand.Parameters.RemoveAt("$slot");
					continue;
				}
				goto IL_04fd;
				IL_04fd:
				return null;
			}
			foreach (InventoryItemRecord item in before)
			{
				sqliteCommand.Parameters.AddWithValue("$i", item.Instance);
				sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$i OR look_instance=$i)";
				if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
				{
					return null;
				}
				if (!after.Any((CashShopDelivery a) => a.Instance == item.Instance))
				{
					sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$i";
					if (sqliteCommand.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
				sqliteCommand.Parameters.RemoveAt("$i");
			}
			EquipmentRelocation[] moves = (from i in after
				where i.Instance > 0
				select new EquipmentRelocation(before.Single((InventoryItemRecord b) => b.Instance == i.Instance), i.Address) into m
				where m.Before.Address != m.Destination
				select m).ToArray();
			if (!RelocateEquipment(sqliteConnection, sqliteTransaction, owner.Id, moves))
			{
				return null;
			}
			foreach (CashShopDelivery item3 in after.Where((CashShopDelivery i) => i.Instance == 0))
			{
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($c,$g,$t,$s,$p,$b,$x,$y,$f,$avatarSuffix)";
				sqliteCommand2.Parameters.AddWithValue("$c", owner.Id);
				sqliteCommand2.Parameters.AddWithValue("$g", $"selection:{key}:{item3.Address.Space}:{item3.Address.Slot}");
				sqliteCommand2.Parameters.AddWithValue("$t", item3.Item);
				sqliteCommand2.Parameters.AddWithValue("$s", item3.Address.Space);
				sqliteCommand2.Parameters.AddWithValue("$p", item3.Address.Slot);
				sqliteCommand2.Parameters.AddWithValue("$b", item3.State);
				sqliteCommand2.Parameters.AddWithValue("$x", item3.Sockets);
				sqliteCommand2.Parameters.AddWithValue("$y", item3.Auxiliary);
				sqliteCommand2.Parameters.AddWithValue("$f", item3.Fusion ?? Array.Empty<byte>());
				sqliteCommand2.Parameters.AddWithValue("$avatarSuffix", (long)item3.AvatarSuffix);
				sqliteCommand2.ExecuteNonQuery();
			}
			sqliteCommand.Parameters.AddWithValue("$hash", array);
			sqliteCommand.Parameters.AddWithValue("$body", response);
			sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$key,$hash,$body)";
			sqliteCommand.ExecuteNonQuery();
			sqliteTransaction.Commit();
			return new InventoryUseResult(Replayed: false, response.ToArray());
		}
		static bool Same(InventoryItemRecord a, CashShopDelivery b)
		{
			if (a.Item == b.Item && ((ReadOnlySpan<byte>)a.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.State) && a.AvatarSuffix == b.AvatarSuffix && ((ReadOnlySpan<byte>)a.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.Sockets) && ((ReadOnlySpan<byte>)a.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)b.Auxiliary))
			{
				return ((ReadOnlySpan<byte>)(a.Fusion ?? Array.Empty<byte>()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(b.Fusion ?? Array.Empty<byte>()));
			}
			return false;
		}
	}

	public bool ConsumeSharedMaterials(long account, long character, IReadOnlyDictionary<uint, uint> costs,
		CubeContractConsumption? cubeContract = null, (ushort Sequence, byte[] Identity)? cast = null)
	{
		int count = costs.Count;
		bool flag = ((count > 32 || count == 0) ? true : false);
		if (flag || costs.Any((KeyValuePair<uint, uint> c) =>
		{
			bool flag2 = !SqliteAccountMaterialStore.Contains(c.Key);
			if (!flag2)
			{
				uint value = c.Value;
				bool flag3 = ((value > int.MaxValue || value == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2;
		}))
		{
			return false;
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
			{
				flag = false;
			}
			else if (cast is { } packet && !ReserveCast(sqliteCommand, packet))
			{
				// A matching committed cast is a retry. The success reply is deterministic.
				return true;
			}
			else if ((object)cubeContract != null && !SqliteCubeContractStore.AllowsConsumption(sqliteConnection, sqliteTransaction, account, character, cubeContract))
			{
				flag = false;
			}
			else
			{
				SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
				foreach (var (num3, num4) in costs)
				{
					using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
					sqliteCommand2.Transaction = sqliteTransaction;
					sqliteCommand2.CommandText = "UPDATE account_material SET count=count-$cost WHERE account_id=$account AND item_id=$item AND count>=$cost";
					sqliteCommand2.Parameters.AddWithValue("$account", account);
					sqliteCommand2.Parameters.AddWithValue("$item", num3);
					sqliteCommand2.Parameters.AddWithValue("$cost", num4);
					if (sqliteCommand2.ExecuteNonQuery() == 1)
					{
						goto end_IL_0107;
					}
					flag = false;
					goto end_IL_005f;
					end_IL_0107:;
				}
				sqliteTransaction.Commit();
				flag = true;
			}
			end_IL_005f:;
		}
		return flag;

		// Same lifetime and sequence-reuse policy as R130, but the reservation and debit
		// must commit together. Keep at most one receipt per character and sequence.
		bool ReserveCast(SqliteCommand cmd, (ushort Sequence, byte[] Identity) packet)
		{
			long now = Clock.GetUtcNow().ToUnixTimeSeconds();
			cmd.Parameters.AddWithValue("$sequence", packet.Sequence);
			cmd.Parameters.AddWithValue("$hash", SHA256.HashData(packet.Identity));
			cmd.Parameters.AddWithValue("$now", now);
			cmd.CommandText = """
				INSERT INTO cn110_economic_wire_r130(account_id,character_id,family,sequence,fingerprint,operation_key,expires_at)
				VALUES($account,$character,'skill-material-cast',$sequence,$hash,'consumed',$now+900)
				ON CONFLICT(account_id,character_id,family,sequence) DO UPDATE
				SET fingerprint=excluded.fingerprint, expires_at=excluded.expires_at
				WHERE expires_at < $now OR fingerprint <> excluded.fingerprint
				""";
			return cmd.ExecuteNonQuery() == 1;
		}
	}

	public SpecialDungeonCommitResult? CommitSpecialDungeon(SpecialDungeonOwner actor, SpecialDungeonCheckpoint state, IReadOnlyList<SpecialDungeonOwner> roster, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> economy, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null, bool requireActiveReplay = false, string? playClearCounter = null, IReadOnlyList<SqliteAdventureStore.TunerCheckpointR167>? adventureR410 = null) =>
		CommitSpecialDungeonDetailed(actor, state, roster, key, identity, response, economy, quests, requireActiveReplay, playClearCounter, adventureR410, orphanReleases: null).Result;

	public SpecialDungeonCommitAttempt CommitSpecialDungeonDetailed(SpecialDungeonOwner actor, SpecialDungeonCheckpoint state, IReadOnlyList<SpecialDungeonOwner> roster, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> economy, IReadOnlyList<SpecialDungeonQuestProgress>? quests = null, bool requireActiveReplay = false, string? playClearCounter = null, IReadOnlyList<SqliteAdventureStore.TunerCheckpointR167>? adventureR410 = null, SpecialDungeonOrphanReleasePlan? orphanReleases = null)
	{
		ValidateSpecialDungeon(actor, state, roster, key, identity, response, economy);
		ValidateOrphanReleasePlan(state, orphanReleases);
        if (adventureR410 != null)
        {
            if (state.ExpectedRevision != -1 || adventureR410.Count != roster.Count ||
                adventureR410.Select(member => member.Owner).Distinct().Count() != adventureR410.Count ||
                !adventureR410.Select(member => member.Owner).ToHashSet().SetEquals(roster))
                throw new ArgumentException("Invalid R410 tuner atomic admission roster");
            foreach (SqliteAdventureStore.TunerCheckpointR167 member in adventureR410)
            {
                SqliteAdventureStore.Validate(member.Checkpoint);
                if (member.Checkpoint.ExpectedRevision != -1 || member.Checkpoint.Closed ||
                    member.Checkpoint.RunId != state.RunId)
                    throw new ArgumentException("Invalid R410 tuner atomic admission checkpoint");
            }
        }
		if (quests == null)
		{
			quests = Array.Empty<SpecialDungeonQuestProgress>();
		}
		if (quests.Count > 4096 || quests.Any((SpecialDungeonQuestProgress q) =>
		{
			if (roster.Contains(q.Owner) && q.Progress.Quest != 0 && q.Progress.Expected != 0 && q.Progress.Remaining < q.Progress.Expected)
			{
				string huntEvent2 = q.HuntEvent;
				if (huntEvent2 != null)
				{
					if (!string.IsNullOrWhiteSpace(huntEvent2) && huntEvent2.Length <= 160)
					{
						return q.Progress.Remaining + 1 != q.Progress.Expected;
					}
					return true;
				}
				return false;
			}
			return true;
		}) || quests.Select((SpecialDungeonQuestProgress q) => (Character: q.Owner.Character, Quest: q.Progress.Quest)).Distinct().Count() != quests.Count)
		{
			throw new ArgumentException("Invalid special dungeon quest progress");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		foreach (SpecialDungeonOwner item2 in roster)
		{
			using SqliteCommand sqliteCommand = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)", ("$c", item2.Character), ("$a", item2.Account));
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.CharacterUnavailable);
			}
		}
		using (SqliteCommand sqliteCommand2 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT account_id,character_id FROM special_dungeon_member WHERE run_id=$r", ("$r", state.RunId)))
		{
			HashSet<SpecialDungeonOwner> hashSet = new HashSet<SpecialDungeonOwner>();
			using (SqliteDataReader sqliteDataReader = sqliteCommand2.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					hashSet.Add(new SpecialDungeonOwner(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1)));
				}
			}
			if ((hashSet.Count != 0 && !hashSet.SetEquals(roster)) || (hashSet.Count == 0 && state.ExpectedRevision >= 0))
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.RunRosterConflict);
			}
		}
		using (SqliteCommand sqliteCommand3 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT content,rules_hash FROM special_dungeon_run WHERE run_id=$r", ("$r", state.RunId)))
		{
			using SqliteDataReader sqliteDataReader2 = sqliteCommand3.ExecuteReader();
			if (sqliteDataReader2.Read() && (sqliteDataReader2.GetString(0) != state.Content || sqliteDataReader2.GetString(1) != state.RulesHash))
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.RunRulesConflict);
			}
		}
		byte[] array = SHA256.HashData(identity);
		SpecialDungeonCommitResult specialDungeonCommitResult = null;
		using (SqliteCommand sqliteCommand4 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT request_hash,revision,response FROM special_dungeon_receipt WHERE run_id=$r AND operation_key=$k", ("$r", state.RunId), ("$k", key)))
		{
			using SqliteDataReader sqliteDataReader3 = sqliteCommand4.ExecuteReader();
			if (sqliteDataReader3.Read())
			{
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader3[0]))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReceiptConflict);
				}
				specialDungeonCommitResult = new SpecialDungeonCommitResult(Replayed: true, sqliteDataReader3.GetInt64(1), (byte[])sqliteDataReader3[2]);
			}
		}
		if ((object)specialDungeonCommitResult != null)
		{
			if (requireActiveReplay)
			{
				using SqliteCommand sqliteCommand5 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT EXISTS(SELECT 1 FROM special_dungeon_run WHERE run_id=$r AND closed=0)", ("$r", state.RunId));
				if (Convert.ToInt32(sqliteCommand5.ExecuteScalar()) != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReplayNotActive);
				}
				foreach (SpecialDungeonOwner item3 in roster)
				{
					using SqliteCommand sqliteCommand6 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT EXISTS(SELECT 1 FROM special_dungeon_member WHERE run_id=$r AND character_id=$c AND account_id=$a AND active=1)", ("$r", state.RunId), ("$c", item3.Character), ("$a", item3.Account));
					if (Convert.ToInt32(sqliteCommand6.ExecuteScalar()) != 1)
					{
						return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReplayNotActive);
					}
				}
			}
			return new SpecialDungeonCommitAttempt(specialDungeonCommitResult);
		}

		if (orphanReleases != null && (orphanReleases.SpecialDungeons.Count > 0 || orphanReleases.Adventures.Count > 0))
		{
			if (!ApplyOrphanReleasePlan(sqliteConnection, sqliteTransaction, orphanReleases))
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.OrphanReclaimConflict);
			}
		}

		if (state.ActivateMembers)
		{
			if (state.ExpectedRevision < 0 || state.Closed || state.ReleasedOwners.Count != 0 ||
				state.Content is not ("subjugation-party:anton" or "subjugation-party:luke"))
				throw new ArgumentException("Invalid reserved member activation");
			using SqliteCommand ready = SpecialStatement(sqliteConnection, sqliteTransaction, """
				SELECT count(*) FROM special_dungeon_member m
				WHERE m.run_id=$r AND m.active=0
				  AND EXISTS(SELECT 1 FROM special_dungeon_receipt p
				    WHERE p.run_id=$r AND p.operation_key='party-ready-all')
				  AND EXISTS(SELECT 1 FROM special_dungeon_receipt p
				    WHERE p.run_id=$r AND p.operation_key='party-economy-quote')
				""", ("$r", state.RunId));
			if (Convert.ToInt32(ready.ExecuteScalar()) != roster.Count) return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReservedActivationConflict);
			IReadOnlyList<SpecialDungeonLockOccupancy> reservedBlocks = CollectBlockingLocks(sqliteConnection, sqliteTransaction, roster);
			if (reservedBlocks.Count > 0)
			{
				return new SpecialDungeonCommitAttempt(
					null,
					reservedBlocks.Any(b => b.IsSpecialDungeon) ? SpecialDungeonRejectReason.OccupiedBySpecialDungeon : SpecialDungeonRejectReason.OccupiedByAdventure,
					reservedBlocks);
			}
			SubjugationPartyIntent? intent = JsonSerializer.Deserialize<SubjugationPartyIntent>(state.Payload);
			if (intent == null || intent.RunId != state.RunId ||
				!intent.Roster.Select(s => new SpecialDungeonOwner(s.Account, s.Character)).ToHashSet().SetEquals(roster))
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReservedActivationConflict);
			var progress = new SubjugationProgress(intent.Content, intent.Day, intent.Stage, intent.StageCount)
				{ EntryRoster = intent.Roster };
			if (!Cn110SubjugationStore.Matches(sqliteConnection, sqliteTransaction,
				actor.Account, actor.Character, progress)) return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReservedActivationConflict);
		}
		if (state.ExpectedRevision == -1)
		{
			IReadOnlyList<SpecialDungeonLockOccupancy> blockingLocks = CollectBlockingLocks(sqliteConnection, sqliteTransaction, roster);
			if (blockingLocks.Count > 0)
			{
				return new SpecialDungeonCommitAttempt(
					null,
					blockingLocks.Any(b => b.IsSpecialDungeon) ? SpecialDungeonRejectReason.OccupiedBySpecialDungeon : SpecialDungeonRejectReason.OccupiedByAdventure,
					blockingLocks);
			}
            if (adventureR410 != null)
            {
                foreach (SqliteAdventureStore.TunerCheckpointR167 member in adventureR410)
                    if (!SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction,
                        member.Owner.Character, member.Checkpoint))
                        return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.OccupiedByAdventure, CollectBlockingLocks(sqliteConnection, sqliteTransaction, roster));
            }
			using SqliteCommand sqliteCommand8 = SpecialStatement(sqliteConnection, sqliteTransaction, "INSERT OR IGNORE INTO special_dungeon_run(run_id,content,rules_hash,revision,payload,closed) VALUES($r,$c,$h,0,$p,$closed)", ("$r", state.RunId), ("$c", state.Content), ("$h", state.RulesHash), ("$p", state.Payload), ("$closed", state.Closed ? 1 : 0));
			if (sqliteCommand8.ExecuteNonQuery() != 1)
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.RunAlreadyExists);
			}
			foreach (SpecialDungeonOwner item5 in roster)
			{
				using SqliteCommand sqliteCommand9 = SpecialStatement(sqliteConnection, sqliteTransaction, "INSERT INTO special_dungeon_member(run_id,character_id,account_id,active) VALUES($r,$c,$a,1)", ("$r", state.RunId), ("$c", item5.Character), ("$a", item5.Account));
				sqliteCommand9.ExecuteNonQuery();
			}
		}
		else
		{
			using SqliteCommand sqliteCommand10 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE special_dungeon_run SET revision=revision+1,payload=$p,closed=$closed\r\nWHERE run_id=$r AND content=$c AND rules_hash=$h AND revision=$v AND closed=0", ("$r", state.RunId), ("$c", state.Content), ("$h", state.RulesHash), ("$v", state.ExpectedRevision), ("$p", state.Payload), ("$closed", state.Closed ? 1 : 0));
			if (sqliteCommand10.ExecuteNonQuery() != 1)
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.VersionOrClosedConflict);
			}
			if (state.ActivateMembers)
			{
				using SqliteCommand activate = SpecialStatement(sqliteConnection, sqliteTransaction,
					"UPDATE special_dungeon_member SET active=1 WHERE run_id=$r AND active=0",
					("$r", state.RunId));
				if (activate.ExecuteNonQuery() != roster.Count) return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.ReservedActivationConflict);
			}
		}
		foreach (SpecialDungeonQuestProgress quest in quests)
		{
			DungeonQuestProgress progress = quest.Progress;
			using SqliteCommand sqliteCommand11 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE character_quest SET remaining=$next WHERE character_id=$c AND quest_id=$q AND remaining=$before", ("$c", quest.Owner.Character), ("$q", progress.Quest), ("$before", progress.Expected), ("$next", progress.Remaining));
			if (sqliteCommand11.ExecuteNonQuery() != 1)
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.QuestStateConflict);
			}
			string huntEvent = quest.HuntEvent;
			if (huntEvent == null)
			{
				continue;
			}
			using SqliteCommand sqliteCommand12 = SpecialStatement(sqliteConnection, sqliteTransaction, "INSERT OR IGNORE INTO character_quest_event(character_id,quest_id,event_key) VALUES($c,$q,$event)", ("$c", quest.Owner.Character), ("$q", progress.Quest), ("$event", huntEvent));
			if (sqliteCommand12.ExecuteNonQuery() != 1)
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.QuestStateConflict);
			}
		}
		foreach (SpecialDungeonEconomy item6 in economy)
		{
			long character = item6.Owner.Character;
			long account = item6.Owner.Account;
			AsrahanLibraryProgressChange asrahanLibraryProgress = item6.AsrahanLibraryProgress;
			if ((object)asrahanLibraryProgress != null)
			{
				if (state.Content != "asrahan-library")
				{
					throw new ArgumentException("Library progress requires its owning expedition");
				}
				if (!SqliteAsrahanLibraryProgressStore.Apply(sqliteConnection, sqliteTransaction, item6.Owner, asrahanLibraryProgress))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			DazzlementChange dazzlement = item6.Dazzlement;
			if ((object)dazzlement != null)
			{
				string content = state.Content;
				if ((!(content == "dazzlement") && !(content == "dazzlement-claim")) || 1 == 0)
				{
					throw new ArgumentException("Dazzlement stash requires its owning expedition or claim");
				}
				if (!SqliteDazzlementStore.Apply(sqliteConnection, sqliteTransaction, item6.Owner, dazzlement))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			ArbitratorProgressChange arbitratorProgress = item6.ArbitratorProgress;
			if ((object)arbitratorProgress != null)
			{
				if (state.Content != "arbitrator")
				{
					throw new ArgumentException("Arbitrator progress requires its owning expedition");
				}
				if (!SqliteArbitratorProgressStore.Apply(sqliteConnection, sqliteTransaction, item6.Owner, arbitratorProgress))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			WatcherGaugeChange watcherGauge = item6.WatcherGauge;
			if ((object)watcherGauge != null)
			{
				if (state.Content != "watcher")
				{
					throw new ArgumentException("Watcher gauge requires its owning expedition");
				}
				if (!SqliteWatcherGaugeStore.Apply(sqliteConnection, sqliteTransaction, item6.Owner, watcherGauge))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			RubyCurseAccountChange rubyCurse = item6.RubyCurse;
			if ((object)rubyCurse != null)
			{
				if (state.Content != "ruby-curse" || Enumerable.Count(economy, (SpecialDungeonEconomy e) => (object)e.RubyCurse != null && e.Owner.Account == account) != 1)
				{
					throw new ArgumentException("Ruby checkpoint requires its owning expedition");
				}
				if (!SqliteRubyCurseStore.Apply(sqliteConnection, sqliteTransaction, account, rubyCurse))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			SpecialDungeonCharacterBinding characterBinding = item6.CharacterBinding;
			if ((object)characterBinding != null)
			{
				bool flag = characterBinding.Group <= 0 || characterBinding.Maximum <= 0 || string.IsNullOrWhiteSpace(characterBinding.Period) || characterBinding.Period.Length > 64;
				if (!flag)
				{
					bool flag2 = (object)item6.Fatigue == null;
					if (flag2)
					{
						string content = state.Content;
						bool flag3 = ((content == "grave" || content == "dazzlement") ? true : false);
						flag2 = !flag3;
					}
					flag = flag2 && (!(state.Content == "modern-raid:13") || state.ExpectedRevision < 0);
				}
				if (flag)
				{
					throw new ArgumentException("Guide character binding requires a valid atomic admission");
				}
				if (!SqliteSpecialDungeonBindings.Apply(sqliteConnection, sqliteTransaction, item6.Owner, characterBinding))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.UsageLimitOrCounterConflict);
				}
			}
			SpecialDungeonExperience experience = item6.Experience;
			if ((object)experience != null)
			{
				long? expectedAccountExperience = experience.ExpectedAccountExperience;
				if (expectedAccountExperience.HasValue)
				{
					long valueOrDefault = expectedAccountExperience.GetValueOrDefault();
					using SqliteCommand sqliteCommand13 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a", ("$a", account));
					if (Convert.ToInt64(sqliteCommand13.ExecuteScalar()) != valueOrDefault)
					{
						return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
					}
				}
				using SqliteCommand sqliteCommand14 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE character SET experience=$next,level=$level WHERE account_id=$a AND character_id=$c AND experience=$before AND level=$old", ("$a", account), ("$c", character), ("$before", experience.ExpectedExperience), ("$old", experience.ExpectedLevel), ("$next", checked(experience.ExpectedExperience + experience.Amount)), ("$level", experience.Level));
				if (sqliteCommand14.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			CharacterFatigueConsumption fatigue = item6.Fatigue;
			if ((object)fatigue != null && !SqliteFatigueStore.Apply(sqliteConnection, sqliteTransaction, item6.Owner, fatigue))
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
			}
			foreach (SpecialDungeonUsage item7 in item6.Usage)
			{
				string value = (item7.AccountScope ? "special_dungeon_account_usage" : "special_dungeon_usage");
				string value2 = (item7.AccountScope ? "account_id" : "character_id");
				long num = (item7.AccountScope ? account : character);
				int? expectedCount = item7.ExpectedCount;
				if (expectedCount.HasValue)
				{
					int valueOrDefault2 = expectedCount.GetValueOrDefault();
					using SqliteCommand sqliteCommand15 = SpecialStatement(sqliteConnection, sqliteTransaction, $"SELECT count FROM {value}\r\nWHERE {value2}=$c AND content=$content AND period=$period AND counter=$counter AND stage=$stage", ("$c", num), ("$content", state.Content), ("$period", item7.Period), ("$counter", item7.Counter), ("$stage", item7.Stage));
					if (Convert.ToInt32(sqliteCommand15.ExecuteScalar() ?? ((object)0)) != valueOrDefault2)
					{
						return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.UsageLimitOrCounterConflict);
					}
				}
				if (item7.Amount == 0)
				{
					continue;
				}
				using SqliteCommand sqliteCommand16 = SpecialStatement(sqliteConnection, sqliteTransaction, $"INSERT INTO {value} VALUES($c,$content,$period,$counter,$stage,$amount)\r\nON CONFLICT({value2},content,period,counter,stage) DO UPDATE SET count=count+$amount\r\nWHERE count <= $maximum-$amount", ("$c", num), ("$content", state.Content), ("$period", item7.Period), ("$counter", item7.Counter), ("$stage", item7.Stage), ("$amount", item7.Amount), ("$maximum", item7.Maximum));
				if (sqliteCommand16.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.UsageLimitOrCounterConflict);
				}
			}
			using (SqliteCommand sqliteCommand17 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$c),0)", ("$c", character)))
			{
				if (ClampGold(Convert.ToInt64(sqliteCommand17.ExecuteScalar())) != item6.ExpectedGold)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			if (item6.GoldCost != 0 || item6.GoldReward != 0)
			{
				long nextGold = ClampGold((long)item6.ExpectedGold - (long)item6.GoldCost + item6.GoldReward);
				using SqliteCommand sqliteCommand18 = SpecialStatement(sqliteConnection, sqliteTransaction, "INSERT INTO character_wallet(character_id,gold) VALUES($c,$next) ON CONFLICT(character_id) DO UPDATE SET gold=$next", ("$c", character), ("$next", nextGold));
				sqliteCommand18.ExecuteNonQuery();
			}
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
			foreach (EquipmentSharedConsumption item8 in item6.Shared)
			{
				using SqliteCommand sqliteCommand19 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE account_material SET count=count-$count WHERE account_id=$a AND item_id=$item AND count=$before", ("$a", account), ("$item", item8.Item), ("$before", item8.Expected), ("$count", item8.Count));
				if (sqliteCommand19.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			if (item6.TunerPass is { } pass)
            {
                bool sharedPass = SqliteAccountCommonItemStore.IsAccountSpace(pass.Address.Space);
                string table = pass.Address.Space switch { 0 => "character_item", 44 => "account_inventory_item",
                    45 => "account_common_item", _ => throw new InvalidDataException("Invalid tuner pass storage") };
                string ownerColumn = sharedPass ? "account_id" : "character_id";
                string location = sharedPass ? "" : " AND space=0";
                using var held = SpecialStatement(sqliteConnection, sqliteTransaction,
                    $"SELECT EXISTS(SELECT 1 FROM {table} WHERE {ownerColumn}=$owner AND slot=$slot AND instance_id=$i AND item_id=$item AND state=$state{location})",
                    ("$owner", sharedPass ? account : character), ("$slot",pass.Address.Slot), ("$i",pass.Instance),
                    ("$item",pass.Item), ("$state",pass.State));
                if (Convert.ToInt32(held.ExecuteScalar()) != 1) return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
            }
            foreach (InventoryItemRecord instanceConsumption in item6.InstanceConsumptions)
			{
				using SqliteCommand sqliteCommand20 = SpecialStatement(sqliteConnection, sqliteTransaction, "DELETE FROM character_item WHERE character_id=$c AND instance_id=$i AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion", ("$c", character), ("$i", instanceConsumption.Instance), ("$item", instanceConsumption.Item), ("$space", instanceConsumption.Address.Space), ("$slot", instanceConsumption.Address.Slot), ("$before", instanceConsumption.State), ("$sockets", instanceConsumption.Sockets), ("$aux", instanceConsumption.Auxiliary), ("$fusion", instanceConsumption.Fusion ?? Array.Empty<byte>()));
				if (sqliteCommand20.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			foreach (EquipmentMaterialConsumption material in item6.Materials)
			{
				InventoryItemRecord item = material.Item;
				byte[] array2 = item.State.ToArray();
				uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(6)) - material.Count;
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num2);
				if (SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space))
				{
					if (!SqliteAccountCommonItemStore.Replace(sqliteConnection, sqliteTransaction, account, item, (num2 == 0) ? null : array2))
					{
						return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
					}
					continue;
				}
				using SqliteCommand sqliteCommand21 = SpecialStatement(sqliteConnection, sqliteTransaction, ((num2 == 0) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$next") + " WHERE character_id=$c AND instance_id=$i AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion", ("$c", character), ("$i", item.Instance), ("$item", item.Item), ("$space", item.Address.Space), ("$slot", item.Address.Slot), ("$before", item.State), ("$sockets", item.Sockets), ("$aux", item.Auxiliary), ("$fusion", item.Fusion ?? Array.Empty<byte>()), ("$next", array2));
				if (sqliteCommand21.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, item6.StackUpdates))
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
			}
			for (int num3 = 0; num3 < item6.Deliveries.Count; num3++)
			{
				CashShopDelivery cashShopDelivery = item6.Deliveries[num3];
				if (cashShopDelivery.Address.Space == 36)
				{
					using SqliteCommand sqliteCommand22 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT COALESCE((SELECT count FROM account_material WHERE account_id=$a AND item_id=$item),0)", ("$a", account), ("$item", cashShopDelivery.Item));
					if (Convert.ToInt64(sqliteCommand22.ExecuteScalar()) + BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6)) > int.MaxValue)
					{
						return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
					}
				}
				using SqliteCommand sqliteCommand23 = SpecialStatement(sqliteConnection, sqliteTransaction, "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot)", ("$c", character), ("$space", cashShopDelivery.Address.Space), ("$slot", cashShopDelivery.Address.Slot));
				if (Convert.ToInt32(sqliteCommand23.ExecuteScalar()) != 0)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
				sqliteCommand23.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix) VALUES($c,$grant,$item,$space,$slot,$state,$sockets,$aux,$fusion,$avatarSuffix)";
				sqliteCommand23.Parameters.AddWithValue("$grant", $"special:{state.RunId}:{key}:{num3}");
				sqliteCommand23.Parameters.AddWithValue("$item", cashShopDelivery.Item);
				sqliteCommand23.Parameters.AddWithValue("$state", cashShopDelivery.State);
				sqliteCommand23.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
				sqliteCommand23.Parameters.AddWithValue("$aux", cashShopDelivery.Auxiliary);
				sqliteCommand23.Parameters.AddWithValue("$fusion", cashShopDelivery.Fusion ?? Array.Empty<byte>());
				sqliteCommand23.Parameters.AddWithValue("$avatarSuffix", (long)cashShopDelivery.AvatarSuffix);
				sqliteCommand23.ExecuteNonQuery();
			}
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
			SpecialDungeonMail mail = item6.Mail;
			if ((object)mail == null)
			{
				continue;
			}
			try
			{
				if (!QueueMail(sqliteConnection, sqliteTransaction, account, character, mail.Request, mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt))
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
				}
			}
			catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
			{
				return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.EconomyOrInventoryConflict);
			}
		}
		if (!Cn110DungeonEntryLedger.Apply(sqliteConnection, sqliteTransaction, state, roster, economy)) return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.UsageLimitOrCounterConflict);
        if (playClearCounter != null && factory.PlayTasks is { } playTasks)
        {
            var qualified=economy.Where(plan=>plan.Usage.Any(u=>u.Counter==playClearCounter && !u.CheckOnly && u.Amount>0)).ToArray();
            string source=FormattableString.Invariant($"{state.Content}:{qualified.Length}");
            foreach (var plan in qualified)
            {
                playTasks.Record(sqliteConnection,sqliteTransaction,plan.Owner.Account,plan.Owner.Character,PlayGoalR28.Clear);
                playTasks.RecordMist(sqliteConnection,sqliteTransaction,plan.Owner.Account,plan.Owner.Character,source);
            }
        }
		long num4 = state.ExpectedRevision + 1;
		if (state.Closed)
		{
			using SqliteCommand sqliteCommand24 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE special_dungeon_member SET active=0 WHERE run_id=$r", ("$r", state.RunId));
			sqliteCommand24.ExecuteNonQuery();
		}
		else
		{
			foreach (SpecialDungeonOwner releasedOwner in state.ReleasedOwners)
			{
				using SqliteCommand sqliteCommand25 = SpecialStatement(sqliteConnection, sqliteTransaction, "UPDATE special_dungeon_member SET active=0 WHERE run_id=$r AND character_id=$c AND account_id=$a", ("$r", state.RunId), ("$c", releasedOwner.Character), ("$a", releasedOwner.Account));
				if (sqliteCommand25.ExecuteNonQuery() != 1)
				{
					return new SpecialDungeonCommitAttempt(null, SpecialDungeonRejectReason.RunRosterConflict);
				}
			}
		}
		using (SqliteCommand sqliteCommand26 = SpecialStatement(sqliteConnection, sqliteTransaction, "INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response) VALUES($r,$k,$hash,$v,$response)", ("$r", state.RunId), ("$k", key), ("$hash", array), ("$v", num4), ("$response", response)))
		{
			sqliteCommand26.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return new SpecialDungeonCommitAttempt(new SpecialDungeonCommitResult(Replayed: false, num4, response.ToArray()));
	}

	private static void ValidateOrphanReleasePlan(SpecialDungeonCheckpoint state, SpecialDungeonOrphanReleasePlan? plan)
	{
		if (plan == null || (plan.SpecialDungeons.Count == 0 && plan.Adventures.Count == 0))
		{
			return;
		}
		if (state.ExpectedRevision != -1)
		{
			throw new ArgumentException("Orphan release plan requires a fresh admission");
		}
		HashSet<string> seenRuns = new HashSet<string>(StringComparer.Ordinal);
		foreach (SpecialDungeonReclaimTarget t in plan.SpecialDungeons)
		{
			if (!Guid.TryParseExact(t.RunId, "N", out Guid parsed) || parsed == Guid.Empty || t.RunId == state.RunId ||
				string.IsNullOrWhiteSpace(t.ExpectedContent) || t.ExpectedContent.Length > 80 ||
				t.ExpectedRulesHash.Length != 64 || t.ExpectedRulesHash.Any(c => !Uri.IsHexDigit(c)) ||
				t.ExpectedRevision < 0 || t.MemberOwnersToDeactivate.Count == 0 ||
				t.MemberOwnersToDeactivate.Distinct().Count() != t.MemberOwnersToDeactivate.Count ||
				(t.UpdatedClosedPayload is { Length: 0 or > 2097152 }) ||
				!seenRuns.Add(t.RunId))
			{
				throw new ArgumentException("Invalid special dungeon orphan reclaim target");
			}
		}
		HashSet<long> seenChars = new HashSet<long>();
		foreach (AdventureReclaimTarget a in plan.Adventures)
		{
			if (string.IsNullOrWhiteSpace(a.RunId) || a.RunId.Length > 64 || a.ExpectedRevision < 0 ||
				(a.UpdatedClosedPayload is { Length: 0 or > 2097152 }) ||
				!seenChars.Add(a.Owner.Character))
			{
				throw new ArgumentException("Invalid adventure orphan reclaim target");
			}
		}
	}

	private static bool ApplyOrphanReleasePlan(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOrphanReleasePlan plan)
	{
		foreach (SpecialDungeonReclaimTarget t in plan.SpecialDungeons)
		{
			using (SqliteCommand check = SpecialStatement(db, tx,
				"SELECT content,rules_hash,revision,closed FROM special_dungeon_run WHERE run_id=$r",
				("$r", t.RunId)))
			{
				using SqliteDataReader reader = check.ExecuteReader();
				if (!reader.Read() ||
					reader.GetString(0) != t.ExpectedContent ||
					reader.GetString(1) != t.ExpectedRulesHash ||
					reader.GetInt64(2) != t.ExpectedRevision ||
					reader.GetBoolean(3) != t.ExpectAlreadyClosed)
				{
					return false;
				}
			}
			foreach (SpecialDungeonOwner owner in t.MemberOwnersToDeactivate)
			{
				using SqliteCommand deactivate = SpecialStatement(db, tx,
					"UPDATE special_dungeon_member SET active=0 WHERE run_id=$r AND character_id=$c AND account_id=$a AND active=1",
					("$r", t.RunId), ("$c", owner.Character), ("$a", owner.Account));
				if (deactivate.ExecuteNonQuery() != 1)
				{
					return false;
				}
			}
			if (!t.ExpectAlreadyClosed)
			{
				using SqliteCommand closeRun = SpecialStatement(db, tx,
					"UPDATE special_dungeon_run SET revision=revision+1,payload=COALESCE($p,payload),closed=1 " +
					"WHERE run_id=$r AND content=$c AND rules_hash=$h AND revision=$v AND closed=0 " +
					"AND NOT EXISTS(SELECT 1 FROM special_dungeon_member m WHERE m.run_id=$r AND m.active=1)",
					("$r", t.RunId), ("$c", t.ExpectedContent), ("$h", t.ExpectedRulesHash),
					("$v", t.ExpectedRevision), ("$p", (object)t.UpdatedClosedPayload ?? DBNull.Value));
				if (closeRun.ExecuteNonQuery() != 1)
				{
					return false;
				}
			}
			else
			{
				using SqliteCommand remainingActive = SpecialStatement(db, tx,
					"SELECT EXISTS(SELECT 1 FROM special_dungeon_member m WHERE m.run_id=$r AND m.active=1)",
					("$r", t.RunId));
				if (Convert.ToInt32(remainingActive.ExecuteScalar()) != 0)
				{
					return false;
				}
			}
		}
		foreach (AdventureReclaimTarget a in plan.Adventures)
		{
			using SqliteCommand closeAdv = SpecialStatement(db, tx,
				"UPDATE character_adventure_state SET revision=revision+1,payload=COALESCE($p,payload),closed=1 " +
				"WHERE character_id=$c AND run_id=$r AND revision=$v AND closed=0 " +
				"AND EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)",
				("$c", a.Owner.Character), ("$a", a.Owner.Account), ("$r", a.RunId),
				("$v", a.ExpectedRevision), ("$p", (object)a.UpdatedClosedPayload ?? DBNull.Value));
			if (closeAdv.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		return true;
	}

	private static IReadOnlyList<SpecialDungeonLockOccupancy> CollectBlockingLocks(SqliteConnection db, SqliteTransaction tx, IReadOnlyList<SpecialDungeonOwner> roster)
	{
		List<SpecialDungeonLockOccupancy> blocks = new List<SpecialDungeonLockOccupancy>();
		foreach (SpecialDungeonOwner owner in roster)
		{
			using (SqliteCommand sd = SpecialStatement(db, tx,
				"SELECT m.account_id,r.run_id,r.content,r.rules_hash,r.revision,r.payload,r.closed " +
				"FROM special_dungeon_member m JOIN special_dungeon_run r ON r.run_id=m.run_id " +
				"WHERE m.character_id=$c AND m.active=1",
				("$c", owner.Character)))
			{
				using SqliteDataReader reader = sd.ExecuteReader();
				if (reader.Read())
				{
					string runId = reader.GetString(1);
					SpecialDungeonOwner memberOwner = new SpecialDungeonOwner(reader.GetInt64(0), owner.Character);
					string content = reader.GetString(2);
					string rulesHash = reader.GetString(3);
					long revision = reader.GetInt64(4);
					byte[] payload = (byte[])reader[5];
					bool closed = reader.GetBoolean(6);
					List<SpecialDungeonOwner> activeOwners = new List<SpecialDungeonOwner>();
					using SqliteCommand activeCmd = SpecialStatement(db, tx,
						"SELECT account_id,character_id FROM special_dungeon_member WHERE run_id=$r AND active=1 ORDER BY character_id",
						("$r", runId));
					using SqliteDataReader activeReader = activeCmd.ExecuteReader();
					while (activeReader.Read())
					{
						activeOwners.Add(new SpecialDungeonOwner(activeReader.GetInt64(0), activeReader.GetInt64(1)));
					}
					blocks.Add(new SpecialDungeonLockOccupancy(memberOwner, true, runId, content, rulesHash, revision, payload, closed, activeOwners));
				}
			}
			using (SqliteCommand adv = SpecialStatement(db, tx,
				"SELECT run_id,revision,payload,closed FROM character_adventure_state WHERE character_id=$c AND closed=0",
				("$c", owner.Character)))
			{
				using SqliteDataReader reader = adv.ExecuteReader();
				if (reader.Read())
				{
					blocks.Add(new SpecialDungeonLockOccupancy(
						owner,
						false,
						reader.GetString(0),
						string.Empty,
						string.Empty,
						reader.GetInt64(1),
						(byte[])reader[2],
						reader.GetBoolean(3),
						new[] { owner }));
				}
			}
		}
		return blocks;
	}

	private static SqliteCommand SpecialStatement(SqliteConnection db, SqliteTransaction tx, string sql, params (string Key, object Value)[] parameters)
	{
		SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = sql;
		for (int i = 0; i < parameters.Length; i++)
		{
			var (parameterName, value) = parameters[i];
			sqliteCommand.Parameters.AddWithValue(parameterName, value);
		}
		return sqliteCommand;
	}

	private static void ValidateSpecialDungeon(SpecialDungeonOwner actor, SpecialDungeonCheckpoint state, IReadOnlyList<SpecialDungeonOwner> roster, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> economy)
	{
		bool flag = !Guid.TryParseExact(state.RunId, "N", out var result) || result == Guid.Empty || string.IsNullOrWhiteSpace(state.Content) || state.Content.Length > 80 || state.RulesHash.Length != 64 || state.RulesHash.Any((char c) => !Uri.IsHexDigit(c)) || state.ExpectedRevision < -1 || state.ExpectedRevision == long.MaxValue;
		if (!flag)
		{
			int num = state.Payload.Length;
			bool flag2 = ((num > 2097152 || num == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag3)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			int num = response.Length;
			bool flag2 = ((num > 2097152 || num == 0) ? true : false);
			flag4 = flag2;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			int num = roster.Count;
			bool flag2 = ((num > 64 || num == 0) ? true : false);
			flag5 = flag2;
		}
		if (flag5 || roster.Any((SpecialDungeonOwner o) => o.Account < 0 || o.Character <= 0) || !roster.Contains(actor) || roster.Select((SpecialDungeonOwner o) => o.Character).Distinct().Count() != roster.Count || roster.Select((SpecialDungeonOwner o) => o.Account).Distinct().Count() != roster.Count || state.ReleasedOwners.Any((SpecialDungeonOwner o) => !roster.Contains(o)) || state.ReleasedOwners.Distinct().Count() != state.ReleasedOwners.Count || (state.ExpectedRevision == -1 && state.ReleasedOwners.Count != 0) || economy.Select((SpecialDungeonEconomy specialDungeonEconomy) => specialDungeonEconomy.Owner).Distinct().Count() != economy.Count || economy.Any((SpecialDungeonEconomy specialDungeonEconomy) => !roster.Contains(specialDungeonEconomy.Owner)))
		{
			throw new ArgumentException("Invalid special dungeon transition");
		}
		foreach (SpecialDungeonEconomy e in economy)
		{
			InventoryStackUpdates.Validate(e.StackUpdates);
			if (e.InstanceConsumptions.Count > 1024 || e.InstanceConsumptions.Select((InventoryItemRecord i) => i.Instance).Distinct().Count() != e.InstanceConsumptions.Count || e.InstanceConsumptions.Any((InventoryItemRecord i) =>
			{
				bool flag6 = i.Instance <= 0;
				if (!flag6)
				{
					uint item = i.Item;
					bool flag7 = ((item > int.MaxValue || item <= 1) ? true : false);
					flag6 = flag7;
				}
				if (!flag6 && i.State.Length == 212 && i.Sockets.Length <= 65536 && i.Auxiliary.Length <= 65536)
				{
					byte[] fusion = i.Fusion;
					if (fusion == null || fusion.Length <= 0)
					{
						if (i.Address.Space == 48)
						{
							short slot = i.Address.Slot;
							if (slot >= 0 && slot < 100)
							{
								goto IL_0115;
							}
						}
						if (i.Address.Space == 0 && i.Address.Slot >= 2)
						{
							goto IL_0115;
						}
					}
				}
				goto IL_01b5;
				IL_01b5:
				return true;
				IL_0115:
				if (BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) == i.Item && BinaryPrimitives.ReadInt16LittleEndian(i.State) == i.Address.Slot && !SqliteAccountMaterialStore.Contains(i.Item) && !e.Materials.Any((EquipmentMaterialConsumption m) => m.Item.Instance == i.Instance))
				{
					return e.StackUpdates.Any((InventoryStackUpdate u) => u.Before.Instance == i.Instance);
				}
				goto IL_01b5;
			}))
			{
				throw new ArgumentException("Invalid full-instance consumption");
			}
			CharacterFatigueConsumption fatigue = e.Fatigue;
			if ((object)fatigue != null)
			{
				SqliteFatigueStore.Validate(fatigue);
			}
			SpecialDungeonExperience experience = e.Experience;
			if ((object)experience != null && (experience.ExpectedExperience < 0 || experience.Amount == 0 || experience.ExpectedLevel == 0 || experience.Level < experience.ExpectedLevel || experience.ExpectedAccountExperience < 0 || experience.ExpectedExperience > long.MaxValue - (long)experience.Amount))
			{
				throw new ArgumentException("Invalid special dungeon experience");
			}
			if (e.GoldCost > e.ExpectedGold || e.Materials.Count > 1024 || e.Materials.Select((EquipmentMaterialConsumption m) => m.Item.Instance).Distinct().Count() != e.Materials.Count || e.Materials.Any((EquipmentMaterialConsumption m) =>
			{
				int num2;
				if (m.Item.Instance > 0 && ((m.Item.Address.Space == 0 && m.Item.Address.Slot >= 2) || (SqliteAccountCommonItemStore.IsAccountSpace(m.Item.Address.Space) && m.Item.Address.Slot >= 0 && m.Item.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(m.Item.Address.Space))) && m.Item.State.Length == 212)
				{
					byte[] fusion = m.Item.Fusion;
					if ((fusion == null || fusion.Length <= 0) && m.Item.Sockets.Length == 0)
					{
						num2 = ((m.Item.Auxiliary.Length != 0) ? 1 : 0);
						goto IL_012d;
					}
				}
				num2 = 1;
				goto IL_012d;
				IL_012d:
				bool flag6 = (byte)num2 != 0;
				if (!flag6)
				{
					uint item = m.Item.Item;
					bool flag7 = ((item > int.MaxValue || item == 0) ? true : false);
					flag6 = flag7;
				}
				if (!flag6 && !SqliteAccountMaterialStore.Contains(m.Item.Item) && BinaryPrimitives.ReadUInt32LittleEndian(m.Item.State.AsSpan(2)) == m.Item.Item && m.Count != 0 && m.Count <= BinaryPrimitives.ReadUInt32LittleEndian(m.Item.State.AsSpan(6)))
				{
					return e.StackUpdates.Any((InventoryStackUpdate u) => u.Before.Instance == m.Item.Instance);
				}
				return true;
			}) || e.Shared.Select((EquipmentSharedConsumption s) => s.Item).Distinct().Count() != e.Shared.Count || e.Shared.Any((EquipmentSharedConsumption s) => !SqliteAccountMaterialStore.Contains(s.Item) || s.Count == 0 || s.Count > s.Expected || s.Expected > int.MaxValue) || e.Deliveries.Count > 1024 || e.Deliveries.Select((CashShopDelivery d) => d.Address).Distinct().Count() != e.Deliveries.Count || e.Deliveries.Any((CashShopDelivery d) => !ValidSpecialDungeonDelivery(d)) || e.Usage.Select((SpecialDungeonUsage u) => (AccountScope: u.AccountScope, Period: u.Period, Counter: u.Counter, Stage: u.Stage)).Distinct().Count() != e.Usage.Count || e.Usage.Any((SpecialDungeonUsage u) => string.IsNullOrWhiteSpace(u.Period) || u.Period.Length > 64 || string.IsNullOrWhiteSpace(u.Counter) || u.Counter.Length > 64 || u.Stage < -1 || u.Amount < 0 || u.Maximum < u.Amount || u.ExpectedCount < 0 || (u.CheckOnly && (u.Amount != 0 || !u.ExpectedCount.HasValue)) || (!u.CheckOnly && u.Amount == 0 && (!u.ExpectedCount.HasValue || (u.ExpectedCount < u.Maximum && !state.ReleasedOwners.Contains(e.Owner))))))
			{
				throw new ArgumentException("Invalid special dungeon economy");
			}
		}
	}

	private static bool ValidSpecialDungeonDelivery(CashShopDelivery d)
	{
		bool flag = d.Instance != 0;
		if (!flag)
		{
			uint item = d.Item;
			bool flag2 = ((item > int.MaxValue || item <= 1) ? true : false);
			flag = flag2;
		}
		if (!flag && d.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(d.State.AsSpan(2)) == d.Item && BinaryPrimitives.ReadInt16LittleEndian(d.State) == d.Address.Slot)
		{
			byte[] fusion = d.Fusion;
			if (fusion == null || fusion.Length <= 262144)
			{
				int num = SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(d.Item);
				if (num < 0)
				{
					if (d.Address.Space != 0 || d.Address.Slot < 2)
					{
						if (SqliteAccountCommonItemStore.IsAccountSpace(d.Address.Space) && d.Address.Slot >= 0 && d.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(d.Address.Space))
						{
							uint item = BinaryPrimitives.ReadUInt32LittleEndian(d.State.AsSpan(6));
							if (item != 0 && item <= int.MaxValue && d.Sockets.Length == 0 && d.Auxiliary.Length == 0)
							{
								fusion = d.Fusion;
								return fusion == null || fusion.Length <= 0;
							}
						}
						return false;
					}
					return true;
				}
				uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(d.State.AsSpan(6));
				if (d.Address.Space == 36 && d.Address.Slot == 363 + num && num2 != 0 && num2 <= int.MaxValue && d.Sockets.Length == 0 && d.Auxiliary.Length == 0)
				{
					fusion = d.Fusion;
					return fusion == null || fusion.Length <= 0;
				}
				return false;
			}
		}
		return false;
	}

	public IReadOnlyList<StarEmblemRecord> StarEmblems(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT star_group,star_slot,item_id,state FROM character_star_emblem\nWHERE character_id=$character AND EXISTS(\n    SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)\nORDER BY star_group,star_slot";
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<StarEmblemRecord> list = new List<StarEmblemRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(new StarEmblemRecord(sqliteDataReader.GetInt32(0), sqliteDataReader.GetInt32(1), checked((uint)sqliteDataReader.GetInt64(2)), (byte[])sqliteDataReader[3]));
		}
		return list;
	}

	public InventoryUseResult? ExchangeStarEmblem(long account, long character, string key, byte[] identity, int group, int slot, StarEmblemRecord? previous, InventoryItemRecord? source, IReadOnlyList<CashShopDelivery> rewards, IReadOnlyList<InventoryStackUpdate> updates, byte[] response)
	{
		int num;
		switch (group)
		{
		case 0:
		case 1:
		case 2:
		case 3:
			num = 4;
			break;
		case 4:
			num = 6;
			break;
		case 5:
		case 6:
			num = 2;
			break;
		default:
			num = 0;
			break;
		}
		int num2 = num;
		num = key.Length;
		bool flag = ((num > 128 || num == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int num3 = identity.Length;
			bool flag3 = ((num3 > 65536 || num3 == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			int num3 = response.Length;
			bool flag3 = ((num3 > 65536 || num3 == 0) ? true : false);
			flag4 = flag3;
		}
		if (flag4 || slot < 0 || slot >= num2 || ((object)source == null && (object)previous == null) || ((object)previous != null && (previous.Group != group || previous.Slot != slot || previous.State.Length != 212)) || ((object)source != null && (source.Address.Space != 0 || source.State.Length != 212 || source.Sockets.Length != 0 || source.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) == 0)) || rewards.Count > 1 || rewards.Any((CashShopDelivery r) => r.State.Length != 212 || r.Address.Space != 0))
		{
			throw new ArgumentException("Invalid star exchange plan");
		}
		InventoryStackUpdates.Validate(updates);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.Parameters.AddWithValue("$group", group);
		sqliteCommand.Parameters.AddWithValue("$slot", slot);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return null;
		}
		byte[] array = SHA256.HashData(identity);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
			}
		}
		sqliteCommand.CommandText = "SELECT item_id,state FROM character_star_emblem WHERE character_id=$character AND star_group=$group AND star_slot=$slot";
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			bool flag5 = sqliteDataReader2.Read();
			if (flag5 != ((object)previous != null) || (flag5 && (sqliteDataReader2.GetInt64(0) != previous.Item || !((ReadOnlySpan<byte>)previous.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader2[1]))))
			{
				return null;
			}
		}
		if ((object)source != null)
		{
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.Parameters.AddWithValue("$character", character);
			sqliteCommand2.Parameters.AddWithValue("$instance", source.Instance);
			sqliteCommand2.Parameters.AddWithValue("$item", source.Item);
			sqliteCommand2.Parameters.AddWithValue("$slot", source.Address.Slot);
			sqliteCommand2.Parameters.AddWithValue("$before", source.State);
			uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
			byte[] array2 = source.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num4 - 1);
			sqliteCommand2.Parameters.AddWithValue("$remaining", array2);
			sqliteCommand2.CommandText = ((num4 == 1) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$remaining") + " WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=0 AND slot=$slot AND state=$before AND sockets=X'' AND auxiliary=X''";
			if (sqliteCommand2.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
		sqliteCommand.CommandText = "DELETE FROM character_star_emblem WHERE character_id=$character AND star_group=$group AND star_slot=$slot";
		sqliteCommand.ExecuteNonQuery();
		if ((object)source != null)
		{
			byte[] array3 = source.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), 1u);
			sqliteCommand.Parameters.AddWithValue("$item", source.Item);
			sqliteCommand.Parameters.AddWithValue("$state", array3);
			sqliteCommand.CommandText = "INSERT INTO character_star_emblem(character_id,star_group,star_slot,item_id,state) VALUES($character,$group,$slot,$item,$state)";
			sqliteCommand.ExecuteNonQuery();
		}
		if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, updates))
		{
			return null;
		}
		foreach (CashShopDelivery reward in rewards)
		{
			using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
			sqliteCommand3.Transaction = sqliteTransaction;
			sqliteCommand3.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=0 AND slot=$slot";
			sqliteCommand3.Parameters.AddWithValue("$character", character);
			sqliteCommand3.Parameters.AddWithValue("$slot", reward.Address.Slot);
			if (Convert.ToInt32(sqliteCommand3.ExecuteScalar()) != 0)
			{
				return null;
			}
			sqliteCommand3.Parameters.AddWithValue("$key", "star:" + key);
			sqliteCommand3.Parameters.AddWithValue("$item", reward.Item);
			sqliteCommand3.Parameters.AddWithValue("$state", reward.State);
			sqliteCommand3.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($character,$key,$item,0,$slot,$state,X'',X'')";
			sqliteCommand3.ExecuteNonQuery();
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	private static bool ApplyTravel(SqliteConnection db, SqliteTransaction tx, long account, long character, InventoryTravelUpdate? travel)
	{
		if ((object)travel == null)
		{
			return true;
		}
		CharacterRecord before = travel.Before;
		if (before.AccountId != account || before.Id != character || travel.Complete.Any((ushort q) => !travel.Active.Any((QuestRecord a) => a.Id == q)))
		{
			return false;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id ORDER BY quest_id";
		List<QuestRecord> list = new List<QuestRecord>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add(new QuestRecord((ushort)sqliteDataReader.GetInt32(0), (uint)sqliteDataReader.GetInt64(1)));
			}
		}
		if (!list.SequenceEqual(travel.Active.OrderBy((QuestRecord q) => q.Id)))
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id ORDER BY quest_id";
		List<uint> list2 = new List<uint>();
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader2.Read())
			{
				list2.Add((uint)sqliteDataReader2.GetInt32(0));
			}
		}
		if (!list2.SequenceEqual(travel.Completed.Order()))
		{
			return false;
		}
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$level", before.Level);
		sqliteCommand.Parameters.AddWithValue("$oldtown", before.TownId);
		sqliteCommand.Parameters.AddWithValue("$oldarea", before.AreaId);
		sqliteCommand.Parameters.AddWithValue("$oldx", before.X);
		sqliteCommand.Parameters.AddWithValue("$oldy", before.Y);
		sqliteCommand.Parameters.AddWithValue("$oldstate", before.TownState);
		CharacterLocation destination = travel.Destination;
		sqliteCommand.Parameters.AddWithValue("$town", destination.TownId);
		sqliteCommand.Parameters.AddWithValue("$area", destination.AreaId);
		sqliteCommand.Parameters.AddWithValue("$x", destination.X);
		sqliteCommand.Parameters.AddWithValue("$y", destination.Y);
		sqliteCommand.Parameters.AddWithValue("$state", destination.State);
		sqliteCommand.CommandText = "UPDATE character SET town_id=$town,area_id=$area,town_x=$x,town_y=$y,town_state=$state WHERE character_id=$id AND account_id=$account AND level=$level AND town_id=$oldtown AND area_id=$oldarea AND town_x=$oldx AND town_y=$oldy AND town_state=$oldstate";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return false;
		}
		sqliteCommand.Parameters.AddWithValue("$quest", 0);
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest";
		foreach (ushort item in travel.Complete)
		{
			sqliteCommand.Parameters["$quest"].Value = item;
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		return true;
	}

	public IReadOnlyDictionary<string, long> ItemUseCooldowns(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT u.cooldown_key,u.until_ms FROM character_item_cooldown u JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		Dictionary<string, long> dictionary = new Dictionary<string, long>(StringComparer.Ordinal);
		while (sqliteDataReader.Read())
		{
			dictionary.Add(sqliteDataReader.GetString(0), sqliteDataReader.GetInt64(1));
		}
		return dictionary;
	}

	public InventoryUseResult? FindUse(long account, long character, string key, byte[] requestIdentity)
	{
		bool flag = string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num = requestIdentity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid item use identity");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT u.request_hash,u.response FROM character_item_use u\r\nJOIN character c ON c.character_id=u.character_id\r\nWHERE u.character_id=$character AND c.account_id=$account AND u.operation_key=$key";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		if (!((ReadOnlySpan<byte>)SHA256.HashData(requestIdentity).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]))
		{
			throw new InvalidDataException("Item use key already belongs to another request");
		}
		return new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]);
	}

	private static void RecordTitleUse(SqliteConnection connection, SqliteTransaction transaction, long character, uint item)
	{
		using var usage = connection.CreateCommand();
		usage.Transaction = transaction;
		usage.Parameters.AddWithValue("$character", character);
		usage.Parameters.AddWithValue("$item", (long)item);
		usage.CommandText = TitleUseSchema + """
                    INSERT INTO character_title_use_count(character_id,item_id,use_level,uses)
                    SELECT character_id,$item,level,1 FROM character WHERE character_id=$character
                    ON CONFLICT(character_id,item_id,use_level) DO UPDATE SET uses=MIN(65535,uses+1)
                    """;
		usage.ExecuteNonQuery();
	}

	public const string TitleUseSchema = """
        CREATE TABLE IF NOT EXISTS character_title_use_count(
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            item_id INTEGER NOT NULL, use_level INTEGER NOT NULL, uses INTEGER NOT NULL,
            PRIMARY KEY(character_id,item_id,use_level)
        );
        """;

	public InventoryUseResult? UseOnce(long account, long character, string key, byte[] requestIdentity, InventoryItemRecord source, byte[]? remaining, IReadOnlyList<InventoryGrant> rewards, byte[] response, IReadOnlyList<InventoryStackUpdate>? stackUpdates = null, InventoryUseCooldown? cooldown = null, IReadOnlyList<PremiumGrant>? premiums = null, long nowSeconds = 0L, IReadOnlyList<InventoryConsumption>? materials = null, AdventureCheckpoint? adventure = null, InventoryTravelUpdate? travel = null, IReadOnlyList<EquipmentSharedConsumption>? sharedMaterials = null, SkinUnlock? skinUnlock = null, SpecialDungeonCheckpoint? specialDungeon = null, SpecialDungeonMail? mail = null, IReadOnlyList<CashShopDelivery>? fullDeliveries = null, WatcherGaugeChange? watcherGauge = null, ArbitratorProgressChange? arbitratorProgress = null, SpecialDungeonQuotaCredit? quotaCredit = null, AsrahanLibraryProgressChange? asrahanLibraryProgress = null, DungeonUsageDebit? dungeonUsage = null, CreatureSatietyChange? creatureSatiety = null, RosterBackgroundUnlock? rosterBackground = null, CharacterFatigueRecovery? fatigueRecovery = null, byte equipmentSlotUnlock = 0, BoostUpTrainingStart? boostUpTraining = null, BoostUpTrainingState? boostUpTrainingExpected = null, CharacterNameChange? characterName = null, ushort moodUnlock = 0, AvatarExpansionGrant? avatarExpansion = null, AvatarPresetExpansion? avatarPreset = null, StoryBookUnlock? storyBook = null, Cn110UpgradePotionEffect? upgradePotion = null, Cn110CreatureNameChange? creatureName = null, Cn110MonsterPiece? monsterPiece = null, bool markExperiencePotion = false, CharacterCapacityGrant? characterCapacity = null, InventoryExpansionGrant? inventoryExpansion = null, CharacterProficiencyChange? proficiency = null, bool recordTitleUse = false)
	{
		if (equipmentSlotUnlock != 0 && (equipmentSlotUnlock & (equipmentSlotUnlock - 1)) != 0)
		{
			throw new ArgumentException("An item may unlock only one equipment slot");
		}
		if (inventoryExpansion != null && (inventoryExpansion.Expected is not (0 or 8 or 16) || inventoryExpansion.Target != inventoryExpansion.Expected + 8))
		{
			throw new ArgumentException("Invalid inventory expansion");
		}
		SqliteAdventureStore.Validate(adventure);
		if ((object)fatigueRecovery != null)
		{
			SqliteFatigueStore.Validate(fatigueRecovery);
		}
		if ((object)dungeonUsage != null)
		{
			SqliteDungeonUsageStore.Validate(dungeonUsage);
		}
		if ((object)quotaCredit != null)
		{
			ValidateQuota(quotaCredit);
		}
		if ((object)watcherGauge != null)
		{
			SqliteWatcherGaugeStore.Validate(watcherGauge);
		}
		if ((object)arbitratorProgress != null)
		{
			SqliteArbitratorProgressStore.Validate(arbitratorProgress);
		}
		if ((object)asrahanLibraryProgress != null)
		{
			SqliteAsrahanLibraryProgressStore.Validate(asrahanLibraryProgress);
		}
		SqliteSpecialDungeonStore.ValidateUpdate(specialDungeon);
		if ((object)adventure != null && (object)specialDungeon != null)
		{
			throw new ArgumentException("Item use cannot belong to two adventures");
		}
		bool flag;
		if ((object)skinUnlock != null)
		{
			if (skinUnlock.AllSkins().Any((uint skin) => skin == 0 || skin == uint.MaxValue))
			{
				flag = true;
				goto IL_00af;
			}
		}
		flag = false;
		goto IL_00af;
		IL_0315:
		int num;
		bool flag2 = (byte)num != 0;
		if (!flag2)
		{
			int num2 = response.Length;
			bool flag3 = ((num2 > 65536 || num2 == 0) ? true : false);
			flag2 = flag3;
		}
		IReadOnlyList<CashShopDelivery> readOnlyList;
		if (flag2 || readOnlyList.Count > 1024 || readOnlyList.Any((CashShopDelivery r) =>
		{
			uint item = r.Item;
			bool flag4 = ((item == 0 || item == uint.MaxValue) ? true : false);
			return flag4 || r.Address.Slot < 0 || r.State.Length != 212 || r.Sockets.Length > 65536 || r.Auxiliary.Length > 65536;
		}) || readOnlyList.Select((CashShopDelivery r) => r.Address).Distinct().Count() != readOnlyList.Count)
		{
			throw new ArgumentException("Invalid resolved item use");
		}
		foreach (CashShopDelivery item2 in readOnlyList)
		{
			byte[] fusion = item2.Fusion;
			if (fusion != null && fusion.Length > 0)
			{
				FusionItemSnapshot.Restore(fusion);
			}
		}
		if ((object)cooldown != null && (string.IsNullOrWhiteSpace(cooldown.Key) || cooldown.Key.Length > 128 || cooldown.NowMilliseconds < 0 || cooldown.UntilMilliseconds < cooldown.NowMilliseconds))
		{
			throw new ArgumentException("Invalid item cooldown");
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$key", key);
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
			if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
			{
				return null;
			}
			if ((object)boostUpTrainingExpected != null)
			{
				BoostUpTrainingState boostUpTrainingState = SqliteBoostUpTrainingStore.Read(sqliteConnection, sqliteTransaction, account, character);
				if ((object)boostUpTrainingState == null || !SqliteBoostUpTrainingStore.Same(boostUpTrainingState, boostUpTrainingExpected))
				{
					return null;
				}
			}
			byte[] array = SHA256.HashData(requestIdentity);
			sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
				}
			}
			if (sharedMaterials.Count != 0)
			{
				SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
				foreach (EquipmentSharedConsumption sharedMaterial in sharedMaterials)
				{
					using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
					sqliteCommand2.Transaction = sqliteTransaction;
					sqliteCommand2.CommandText = "UPDATE account_material SET count=count-$count WHERE account_id=$account AND item_id=$item AND count=$expected";
					sqliteCommand2.Parameters.AddWithValue("$account", account);
					sqliteCommand2.Parameters.AddWithValue("$item", sharedMaterial.Item);
					sqliteCommand2.Parameters.AddWithValue("$count", sharedMaterial.Count);
					sqliteCommand2.Parameters.AddWithValue("$expected", sharedMaterial.Expected);
					if (sqliteCommand2.ExecuteNonQuery() != 1)
					{
						return null;
					}
				}
			}
			if ((object)cooldown != null)
			{
				sqliteCommand.Parameters.AddWithValue("$cooldown", cooldown.Key);
				sqliteCommand.Parameters.AddWithValue("$until", cooldown.UntilMilliseconds);
				sqliteCommand.CommandText = "SELECT until_ms FROM character_item_cooldown WHERE character_id=$character AND cooldown_key=$cooldown";
				if (sqliteCommand.ExecuteScalar() is long num3 && num3 > cooldown.NowMilliseconds)
				{
					return null;
				}
				sqliteCommand.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($character,$cooldown,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$until";
				sqliteCommand.ExecuteNonQuery();
			}
			if (markExperiencePotion)
            {
                if (cooldown == null || (cooldown.Key != "group:99" && cooldown.Key != "group:326") || source.Address.Space != 0) return null;
                sqliteCommand.Parameters.AddWithValue("$effectKey", FormattableString.Invariant($"experience-potion:{source.Item}"));
                sqliteCommand.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($character,$effectKey,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$until";
                sqliteCommand.ExecuteNonQuery();
            }
            if (monsterPiece != null && !AddMonsterPiece(sqliteConnection,sqliteTransaction,character,monsterPiece)) return null;
            if (upgradePotion != null && !ActivateUpgradePotion(sqliteConnection, sqliteTransaction, account, character, upgradePotion, cooldown, source)) return null;
            if (creatureName != null && !RenameCreature(sqliteConnection, sqliteTransaction, account, character, creatureName)) return null;
            if (characterName != null && !Cn110CharacterNameStore.Apply(sqliteConnection, sqliteTransaction, account, character, characterName)) return null;
			sqliteCommand.Parameters.AddWithValue("$instance", source.Instance);
            sqliteCommand.CommandText = source.Address.Space == 12
                ? "SELECT instance_id,item_id,12,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM account_storage_item JOIN account_storage USING(account_id) WHERE account_id=$account AND instance_id=$instance AND slot<capacity"
                : "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character AND instance_id=$instance";
			InventoryItemRecord inventoryItemRecord;
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader2.Read())
				{
					return null;
				}
				inventoryItemRecord = Read(sqliteDataReader2);
			}
			if (inventoryItemRecord.Item != source.Item || inventoryItemRecord.Address != source.Address || !((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.State) || !((ReadOnlySpan<byte>)inventoryItemRecord.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.Sockets) || !((ReadOnlySpan<byte>)inventoryItemRecord.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.Auxiliary) || !((ReadOnlySpan<byte>)(inventoryItemRecord.Fusion ?? Array.Empty<byte>()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(source.Fusion ?? Array.Empty<byte>())))
			{
				return null;
			}
			if (remaining == null)
            {
                sqliteCommand.CommandText = source.Address.Space == 12
                    ? "DELETE FROM account_storage_item WHERE account_id=$account AND instance_id=$instance"
                    : "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
            }
            else
            {
                sqliteCommand.Parameters.AddWithValue("$remaining", remaining);
                sqliteCommand.CommandText = source.Address.Space == 12
                    ? "UPDATE account_storage_item SET state=$remaining WHERE account_id=$account AND instance_id=$instance"
                    : "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance";
            }
			sqliteCommand.ExecuteNonQuery();
			foreach (InventoryConsumption material in materials)
			{
				if (SqliteAccountCommonItemStore.IsAccountSpace(material.Before.Address.Space))
				{
					if (!SqliteAccountCommonItemStore.Replace(sqliteConnection, sqliteTransaction, account, material.Before, material.Remaining))
					{
						return null;
					}
					continue;
				}
				sqliteCommand.Parameters["$instance"].Value = material.Before.Instance;
				sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$character AND instance_id=$instance";
				using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
				{
					if (!sqliteDataReader3.Read())
					{
						return null;
					}
					InventoryItemRecord inventoryItemRecord2 = Read(sqliteDataReader3);
					InventoryItemRecord before = material.Before;
					if (inventoryItemRecord2.Item != before.Item || inventoryItemRecord2.Address != before.Address || !((ReadOnlySpan<byte>)inventoryItemRecord2.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)before.State) || !((ReadOnlySpan<byte>)inventoryItemRecord2.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)before.Sockets) || !((ReadOnlySpan<byte>)inventoryItemRecord2.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)before.Auxiliary) || !((ReadOnlySpan<byte>)(inventoryItemRecord2.Fusion ?? Array.Empty<byte>()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(before.Fusion ?? Array.Empty<byte>())))
					{
						return null;
					}
				}
				if (material.Remaining == null)
				{
					sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
				}
				else
				{
					if (sqliteCommand.Parameters.Contains("$remaining"))
					{
						sqliteCommand.Parameters["$remaining"].Value = material.Remaining;
					}
					else
					{
						sqliteCommand.Parameters.AddWithValue("$remaining", material.Remaining);
					}
					sqliteCommand.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance";
				}
				sqliteCommand.ExecuteNonQuery();
			}
			if ((object)quotaCredit != null && !ApplyQuota(sqliteConnection, sqliteTransaction, character, quotaCredit))
			{
				return null;
			}
			if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, stackUpdates))
			{
				return null;
			}
			sqliteCommand.Parameters.AddWithValue("$space", 0);
			sqliteCommand.Parameters.AddWithValue("$slot", 0);
			sqliteCommand.Parameters.AddWithValue("$item", 0);
			sqliteCommand.Parameters.AddWithValue("$state", Array.Empty<byte>());
			sqliteCommand.Parameters.AddWithValue("$grant", "");
			sqliteCommand.Parameters.AddWithValue("$sockets", Array.Empty<byte>());
			sqliteCommand.Parameters.AddWithValue("$auxiliary", Array.Empty<byte>());
			sqliteCommand.Parameters.AddWithValue("$fusion", Array.Empty<byte>());
			sqliteCommand.Parameters.AddWithValue("$avatarSuffix", 0L);
			for (int num4 = 0; num4 < readOnlyList.Count; num4++)
			{
				CashShopDelivery cashShopDelivery = readOnlyList[num4];
				sqliteCommand.Parameters["$space"].Value = cashShopDelivery.Address.Space;
				sqliteCommand.Parameters["$slot"].Value = cashShopDelivery.Address.Slot;
				sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot";
				if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 0L)
				{
					return null;
				}
				sqliteCommand.Parameters["$item"].Value = cashShopDelivery.Item;
				sqliteCommand.Parameters["$state"].Value = cashShopDelivery.State;
				sqliteCommand.Parameters["$sockets"].Value = cashShopDelivery.Sockets;
				sqliteCommand.Parameters["$auxiliary"].Value = cashShopDelivery.Auxiliary;
				sqliteCommand.Parameters["$fusion"].Value = cashShopDelivery.Fusion ?? Array.Empty<byte>();
				sqliteCommand.Parameters["$avatarSuffix"].Value = (long)cashShopDelivery.AvatarSuffix;
				sqliteCommand.Parameters["$grant"].Value = $"use:{key}:{num4}";
				sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix)\r\nVALUES($character,$grant,$item,$space,$slot,$state,$sockets,$auxiliary,$fusion,$avatarSuffix);";
				sqliteCommand.ExecuteNonQuery();
			}
			if (!ApplyTravel(sqliteConnection, sqliteTransaction, account, character, travel))
			{
				return null;
			}
            if (travel != null && travel.Before.TownId != travel.Destination.TownId)
                factory.PlayTasks?.Record(sqliteConnection, sqliteTransaction, account, character, PlayGoalR28.Travel);
			if ((object)watcherGauge != null && !SqliteWatcherGaugeStore.Apply(sqliteConnection, sqliteTransaction, new SpecialDungeonOwner(account, character), watcherGauge))
			{
				return null;
			}
			if ((object)arbitratorProgress != null && !SqliteArbitratorProgressStore.Apply(sqliteConnection, sqliteTransaction, new SpecialDungeonOwner(account, character), arbitratorProgress))
			{
				return null;
			}
			if ((object)asrahanLibraryProgress != null && !SqliteAsrahanLibraryProgressStore.Apply(sqliteConnection, sqliteTransaction, new SpecialDungeonOwner(account, character), asrahanLibraryProgress))
			{
				return null;
			}
			if ((object)adventure != null && !SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, character, adventure))
			{
				return null;
			}
			if (adventure?.EntryGuests is { } guests)
			{
				if (guests.Length is < 1 or > 3 || adventure.ExpectedRevision != -1 || adventure.Closed)
					throw new ArgumentException("Invalid shared ticket admission");
				foreach (var guest in guests)
				{
					using var owner = sqliteConnection.CreateCommand();
					owner.Transaction = sqliteTransaction;
					owner.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
					owner.Parameters.AddWithValue("$a", guest.Account);
					owner.Parameters.AddWithValue("$c", guest.Character);
					if (guest.Account == account || owner.ExecuteScalar() == null ||
						!SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, guest.Character, adventure))
						return null;
				}
			}
			if ((object)specialDungeon != null && !SqliteSpecialDungeonStore.ApplyUpdate(sqliteConnection, sqliteTransaction, account, character, specialDungeon))
			{
				return null;
			}
			if ((object)dungeonUsage != null && !SqliteDungeonUsageStore.Apply(sqliteConnection, sqliteTransaction, account, character, dungeonUsage))
			{
				return null;
			}
			if ((object)creatureSatiety != null && !SqliteCreatureStore.Feed(sqliteConnection, sqliteTransaction, account, character, creatureSatiety))
			{
				return null;
			}
			SqlitePremiumStore.Apply(sqliteConnection, sqliteTransaction, account, premiums, nowSeconds);
			if (storyBook != null && (storyBook.Item != source.Item || remaining != null || rewards.Count != 0 ||
                !Cn110StoryBookStore.Unlock(sqliteConnection, sqliteTransaction, account, character, storyBook))) return null;
            if (avatarPreset != null && !Cn110AvatarPresetStore.Expand(sqliteConnection, sqliteTransaction, account, character, avatarPreset)) return null;
            if (avatarExpansion != null && !Cn110AvatarCapacityStore.Apply(sqliteConnection, sqliteTransaction, account, character, avatarExpansion)) return null;
            if (characterCapacity != null && !Cn110CharacterCapacityR1791.Apply(sqliteConnection, sqliteTransaction, account, characterCapacity)) return null;
            if (inventoryExpansion != null)
            {
                using SqliteCommand invExpCmd = sqliteConnection.CreateCommand();
                invExpCmd.Transaction = sqliteTransaction;
                invExpCmd.Parameters.AddWithValue("$character", character);
                invExpCmd.CommandText = "SELECT COALESCE((SELECT expansion FROM character_inventory_capacity WHERE character_id=$character),0)";
                if (Convert.ToInt32(invExpCmd.ExecuteScalar()) != inventoryExpansion.Expected)
                {
                    return null;
                }
                invExpCmd.Parameters.AddWithValue("$target", inventoryExpansion.Target);
                invExpCmd.CommandText = "INSERT INTO character_inventory_capacity(character_id,expansion) VALUES($character,$target) ON CONFLICT(character_id) DO UPDATE SET expansion=$target";
                invExpCmd.ExecuteNonQuery();
            }
            if (moodUnlock != 0 && !Cn110MoodStore.Unlock(sqliteConnection, sqliteTransaction, account, moodUnlock)) return null;
            if ((object)skinUnlock != null && !SqliteSkinStore.Unlock(sqliteConnection, sqliteTransaction, account, character, skinUnlock))
			{
				return null;
			}
			if ((object)rosterBackground != null && !SqliteRosterBackgroundStore.Unlock(sqliteConnection, sqliteTransaction, account, rosterBackground))
			{
				return null;
			}
			if ((object)fatigueRecovery != null && (fatigueRecovery.Item != source.Item || !SqliteFatigueStore.Recover(sqliteConnection, sqliteTransaction, account, character, fatigueRecovery)))
			{
				return null;
			}
			if (equipmentSlotUnlock != 0)
			{
				sqliteCommand.Parameters.AddWithValue("$slotUnlock", equipmentSlotUnlock);
				sqliteCommand.CommandText = "UPDATE character SET equipment_slot_flags=equipment_slot_flags|$slotUnlock\r\nWHERE character_id=$character AND account_id=$account AND (equipment_slot_flags&$slotUnlock)=0";
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return null;
				}
			}
			if ((object)mail != null && !QueueMail(sqliteConnection, sqliteTransaction, account, character, mail.Request, mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt))
			{
				return null;
			}
			sqliteCommand.Parameters.AddWithValue("$hash", array);
			sqliteCommand.Parameters.AddWithValue("$response", response);
			sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
			sqliteCommand.ExecuteNonQuery();
			// Only an actual one-unit debit counts. Replays returned before the mutation;
			// practice preserves and unlimited effects leave the source stack unchanged.
			if (recordTitleUse && source.State.Length == 212 && (remaining == null || remaining.Length == 212) &&
				(long)BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) -
				(remaining == null ? 0L : BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(6))) == 1)
				RecordTitleUse(sqliteConnection, sqliteTransaction, character, source.Item);
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
			if ((object)quotaCredit != null && Clock.GetUtcNow().ToUnixTimeSeconds() >= quotaCredit.ValidUntil)
			{
				return null;
			}
			if ((object)rosterBackground != null && rosterBackground.ExpiresAt != 0L)
			{
				if (Clock.GetUtcNow().ToUnixTimeSeconds() >= rosterBackground.ExpiresAt)
				{
					return null;
				}
			}
			if ((object)fatigueRecovery != null && Clock.GetUtcNow().ToUnixTimeSeconds() >= fatigueRecovery.ValidUntil)
			{
				return null;
			}
			if ((object)boostUpTraining != null && ((boostUpTraining.ValidUntil != 0L && Clock.GetUtcNow().ToUnixTimeSeconds() >= boostUpTraining.ValidUntil) || !SqliteBoostUpTrainingStore.Start(sqliteConnection, sqliteTransaction, account, character, boostUpTraining)))
			{
				return null;
			}
			if (proficiency != null && !SqliteProficiencyStore.Apply(sqliteConnection, sqliteTransaction, character, proficiency))
			{
				return null;
			}
			sqliteTransaction.Commit();
			return new InventoryUseResult(Replayed: false, response.ToArray());
		}
		IL_00af:
		if (flag)
		{
			throw new ArgumentException("Invalid skin unlock identity");
		}
		if (stackUpdates == null)
		{
			stackUpdates = Array.Empty<InventoryStackUpdate>();
		}
		if (premiums == null)
		{
			premiums = Array.Empty<PremiumGrant>();
		}
		if (materials == null)
		{
			materials = Array.Empty<InventoryConsumption>();
		}
		if (sharedMaterials == null)
		{
			sharedMaterials = Array.Empty<EquipmentSharedConsumption>();
		}
		if (sharedMaterials.Select((EquipmentSharedConsumption m) => m.Item).Distinct().Count() != sharedMaterials.Count || sharedMaterials.Any((EquipmentSharedConsumption m) => !SqliteAccountMaterialStore.Contains(m.Item) || m.Count == 0 || m.Count > m.Expected))
		{
			throw new ArgumentException("Invalid shared item-use materials");
		}
		if (materials.Count > 1024 || materials.Any((InventoryConsumption m) => m.Before.Instance == source.Instance || m.Before.State.Length != 212 || (m.Remaining != null && m.Remaining.Length != 212)) || materials.Select((InventoryConsumption m) => m.Before.Instance).Distinct().Count() != materials.Count || stackUpdates.Any((InventoryStackUpdate u) => materials.Any((InventoryConsumption m) => m.Before.Instance == u.Before.Instance)))
		{
			throw new ArgumentException("Invalid or overlapping item-use materials");
		}
		SqlitePremiumStore.Validate(premiums, nowSeconds);
		InventoryStackUpdates.Validate(stackUpdates);
		if (fullDeliveries != null && rewards.Count != 0)
		{
			throw new ArgumentException("Duplicate item-use delivery sources");
		}
		readOnlyList = fullDeliveries ?? rewards.Select((InventoryGrant r) => new CashShopDelivery(r.Item, r.PreferredAddress, r.State, Array.Empty<byte>(), Array.Empty<byte>())).ToArray();
		if (stackUpdates.Any((InventoryStackUpdate u) => u.Before.Instance == source.Instance))
		{
			throw new ArgumentException("Source consumption cannot also be a stack grant");
		}
		flag = string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num2 = requestIdentity.Length;
			bool flag3 = ((num2 > 65536 || num2 == 0) ? true : false);
			flag = flag3;
		}
		if (!flag && source.State.Length == 212)
		{
			byte[] fusion2 = source.Fusion;
			if ((fusion2 == null || fusion2.Length <= 0) && !materials.Any((InventoryConsumption m) =>
			{
				byte[] fusion3 = m.Before.Fusion;
				return fusion3 != null && fusion3.Length > 0;
			}))
			{
				num = ((remaining != null && remaining.Length != 212) ? 1 : 0);
				goto IL_0315;
			}
		}
		num = 1;
		goto IL_0315;
	}
}
