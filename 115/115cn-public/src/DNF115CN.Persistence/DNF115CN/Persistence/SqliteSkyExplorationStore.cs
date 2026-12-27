using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus Status, uint UsedCount, int ReducedSeconds, uint RemainingSeconds, SkyExplorationState? State);

public sealed record SkyExplorationClaimOutcome(SkyExplorationMutationStatus Status, bool DeliveredByMail, SkyExplorationState? State);

public sealed record SkyExplorationStartOutcome(SkyExplorationMutationStatus Status, bool UsedFreeEntry, SkyExplorationState? State);

public sealed record SkyExplorationState(byte State, byte ActiveRoute, uint StartUnixTime, uint AccelCount, byte[] WeeklyFreeUsed)
{
	public static SkyExplorationState Idle(byte[]? weeklyFreeUsed = null)
	{
		byte[] array = new byte[5];
		weeklyFreeUsed?.AsSpan(0, Math.Min(5, weeklyFreeUsed.Length)).CopyTo(array);
		return new SkyExplorationState(0, byte.MaxValue, 0u, 0u, array);
	}
}

public sealed class SqliteSkyExplorationStore(SqliteConnectionFactory factory)
{
	public const int MaxRoutes = 5;

	public void EnsureSchema()
	{
		SqliteConnection val = factory.Open();
		try
		{
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				EnsureSchema(val, val2);
				((DbTransaction)(object)val2).Commit();
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static void EnsureSchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "CREATE TABLE IF NOT EXISTS account_sky_exploration (\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    state INTEGER NOT NULL DEFAULT 0 CHECK(state IN (0, 1, 2)),\n    route_index INTEGER NOT NULL DEFAULT 255 CHECK(route_index BETWEEN 0 AND 255),\n    start_unix INTEGER NOT NULL DEFAULT 0 CHECK(start_unix >= 0),\n    accel_count INTEGER NOT NULL DEFAULT 0 CHECK(accel_count >= 0),\n    updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at >= 0)\n);\nCREATE TABLE IF NOT EXISTS account_sky_exploration_weekly (\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    route_index INTEGER NOT NULL CHECK(route_index BETWEEN 0 AND 4),\n    week_key TEXT NOT NULL,\n    used_count INTEGER NOT NULL DEFAULT 0 CHECK(used_count >= 0),\n    PRIMARY KEY (account_id, route_index)\n);";
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public SkyExplorationState Read(long account, string weekKey)
	{
		SqliteConnection val = factory.Open();
		try
		{
			SqliteTransaction val2 = val.BeginTransaction(true);
			try
			{
				SkyExplorationState result = ReadInternal(val, val2, account, weekKey);
				((DbTransaction)(object)val2).Commit();
				return result;
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public SkyExplorationStartOutcome Start(long account, long character, byte routeIndex, byte weeklyFreeLimit, string weekKey, uint nowUnix, bool expectFree, IReadOnlyList<EquipmentMaterialConsumption> bagMaterials, IReadOnlyList<EquipmentSharedConsumption> sharedMaterials, IReadOnlyList<EquipmentMaterialConsumption> vaultMaterials, ushort vaultInitialCapacity)
	{
		if (routeIndex >= 5)
		{
			throw new ArgumentOutOfRangeException("routeIndex");
		}
		SqliteConnection val = factory.Open();
		try
		{
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				EnsureSchema(val, val2);
				if (!OwnsCharacter(val, val2, account, character))
				{
					return new SkyExplorationStartOutcome(SkyExplorationMutationStatus.Conflict, UsedFreeEntry: false, null);
				}
				SkyExplorationState skyExplorationState = ReadInternal(val, val2, account, weekKey);
				if (skyExplorationState.State != 0)
				{
					return new SkyExplorationStartOutcome(SkyExplorationMutationStatus.AlreadyActive, UsedFreeEntry: false, skyExplorationState);
				}
				byte b = skyExplorationState.WeeklyFreeUsed[routeIndex];
				bool flag = b < weeklyFreeLimit;
				if (flag != expectFree)
				{
					return new SkyExplorationStartOutcome(SkyExplorationMutationStatus.Conflict, UsedFreeEntry: false, skyExplorationState);
				}
				if (flag)
				{
					int num = b + 1;
					SqliteCommand val3 = val.CreateCommand();
					try
					{
						val3.Transaction = val2;
						((DbCommand)(object)val3).CommandText = "INSERT INTO account_sky_exploration_weekly(account_id, route_index, week_key, used_count)\nVALUES($account, $route, $week, 1)\nON CONFLICT(account_id, route_index)\nDO UPDATE SET used_count = $nextUsed, week_key = $week;";
						val3.Parameters.AddWithValue("$account", (object)account);
						val3.Parameters.AddWithValue("$route", (object)(int)routeIndex);
						val3.Parameters.AddWithValue("$week", (object)weekKey);
						val3.Parameters.AddWithValue("$nextUsed", (object)num);
						((DbCommand)(object)val3).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
				}
				else if (!ConsumeMaterials(val, val2, account, character, bagMaterials, sharedMaterials, vaultMaterials, vaultInitialCapacity))
				{
					return new SkyExplorationStartOutcome(SkyExplorationMutationStatus.Conflict, UsedFreeEntry: false, skyExplorationState);
				}
				WriteState(val, val2, account, 1, routeIndex, nowUnix, 0u, nowUnix);
				SkyExplorationState state = ReadInternal(val, val2, account, weekKey);
				((DbTransaction)(object)val2).Commit();
				return new SkyExplorationStartOutcome(SkyExplorationMutationStatus.Success, flag, state);
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public SkyExplorationAccelerateOutcome Accelerate(long account, long character, byte expectedRoute, uint expectedStartUnix, uint expectedAccelCount, int routeDurationSeconds, int reduceSecondsPerItem, uint actualCount, string weekKey, uint nowUnix, IReadOnlyList<EquipmentMaterialConsumption> bagMaterials, IReadOnlyList<EquipmentSharedConsumption> sharedMaterials, IReadOnlyList<EquipmentMaterialConsumption> vaultMaterials, ushort vaultInitialCapacity)
	{
		if (actualCount == 0 || routeDurationSeconds <= 0 || reduceSecondsPerItem <= 0)
		{
			throw new ArgumentOutOfRangeException("actualCount");
		}
		SqliteConnection val = factory.Open();
		try
		{
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				EnsureSchema(val, val2);
				if (!OwnsCharacter(val, val2, account, character))
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.Conflict, 0u, 0, 0u, null);
				}
				SkyExplorationState skyExplorationState = ReadInternal(val, val2, account, weekKey);
				if (skyExplorationState.State == 0)
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.NotExploring, 0u, 0, 0u, skyExplorationState);
				}
				if (skyExplorationState.State == 2)
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.AlreadyCompleted, 0u, 0, 0u, skyExplorationState);
				}
				if (skyExplorationState.ActiveRoute != expectedRoute || skyExplorationState.StartUnixTime != expectedStartUnix || skyExplorationState.AccelCount != expectedAccelCount)
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.Conflict, 0u, 0, 0u, skyExplorationState);
				}
				long num = Math.Max(0L, (long)nowUnix - (long)skyExplorationState.StartUnixTime);
				long num2 = skyExplorationState.AccelCount * reduceSecondsPerItem;
				long num3 = routeDurationSeconds - num - num2;
				if (num3 <= 0)
				{
					WriteState(val, val2, account, 2, skyExplorationState.ActiveRoute, skyExplorationState.StartUnixTime, skyExplorationState.AccelCount, nowUnix);
					SkyExplorationState state = ReadInternal(val, val2, account, weekKey);
					((DbTransaction)(object)val2).Commit();
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.AlreadyCompleted, 0u, 0, 0u, state);
				}
				long num4 = (num3 + reduceSecondsPerItem - 1) / reduceSecondsPerItem;
				if (actualCount > num4)
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.Conflict, 0u, 0, (uint)num3, skyExplorationState);
				}
				if (!ConsumeMaterials(val, val2, account, character, bagMaterials, sharedMaterials, vaultMaterials, vaultInitialCapacity))
				{
					return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.Conflict, 0u, 0, (uint)num3, skyExplorationState);
				}
				uint accelCount = checked(skyExplorationState.AccelCount + actualCount);
				long num5 = actualCount * reduceSecondsPerItem;
				int reducedSeconds = checked((int)Math.Min(num3, num5));
				long num6 = Math.Max(0L, num3 - num5);
				byte state2 = (byte)((num6 > 0) ? 1 : 2);
				WriteState(val, val2, account, state2, skyExplorationState.ActiveRoute, skyExplorationState.StartUnixTime, accelCount, nowUnix);
				SkyExplorationState state3 = ReadInternal(val, val2, account, weekKey);
				((DbTransaction)(object)val2).Commit();
				return new SkyExplorationAccelerateOutcome(SkyExplorationMutationStatus.Success, actualCount, reducedSeconds, checked((uint)num6), state3);
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public SkyExplorationClaimOutcome ClaimReward(long account, long character, byte expectedRoute, int routeDurationSeconds, int reduceSecondsPerItem, string weekKey, uint nowUnix, IReadOnlyList<(uint ItemId, uint Count)> sharedRewards, IReadOnlyList<CashShopDelivery>? bagDeliveries, IReadOnlyList<EquipmentReplacement>? bagUpdates, string? mailSender, IReadOnlyList<MailAttachment>? mailAttachments, string grantKeyPrefix)
	{
		SqliteConnection val = factory.Open();
		try
		{
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				EnsureSchema(val, val2);
				if (!OwnsCharacter(val, val2, account, character))
				{
					return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Conflict, DeliveredByMail: false, null);
				}
				SkyExplorationState skyExplorationState = ReadInternal(val, val2, account, weekKey);
				if (skyExplorationState.State == 0)
				{
					return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.NotReady, DeliveredByMail: false, skyExplorationState);
				}
				if (skyExplorationState.ActiveRoute != expectedRoute)
				{
					return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Conflict, DeliveredByMail: false, skyExplorationState);
				}
				if (skyExplorationState.State == 1)
				{
					long num = Math.Max(0L, (long)nowUnix - (long)skyExplorationState.StartUnixTime);
					long num2 = skyExplorationState.AccelCount * reduceSecondsPerItem;
					if (routeDurationSeconds - num - num2 > 0)
					{
						return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.NotReady, DeliveredByMail: false, skyExplorationState);
					}
				}
				bool deliveredByMail = false;
				if (mailAttachments != null && mailAttachments.Count > 0)
				{
					string sender = (string.IsNullOrWhiteSpace(mailSender) ? "绯焰之艾莉娅" : mailSender);
					Guid mailReq = new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"sky-exploration-mail:{account}:{character}:{weekKey}:{expectedRoute}:{skyExplorationState.StartUnixTime}")).AsSpan(0, 16));
					try
					{
						if (!SqliteInventoryStore.QueueMail(val, val2, account, character, mailReq, sender, mailAttachments, nowUnix, (long)nowUnix + 2592000L))
						{
							return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Conflict, DeliveredByMail: false, skyExplorationState);
						}
						deliveredByMail = true;
					}
					catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
					{
						return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.MailboxFull, DeliveredByMail: false, skyExplorationState);
					}
				}
				else
				{
					if (bagUpdates != null)
					{
						foreach (EquipmentReplacement bagUpdate in bagUpdates)
						{
							if (!ReplaceItem(val, val2, account, character, bagUpdate.Before, bagUpdate.After))
							{
								return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Conflict, DeliveredByMail: false, skyExplorationState);
							}
						}
					}
					if (bagDeliveries != null)
					{
						int num3 = 0;
						foreach (CashShopDelivery bagDelivery in bagDeliveries)
						{
							if (!InsertDelivery(val, val2, character, $"{grantKeyPrefix}:{num3++}", bagDelivery))
							{
								return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Conflict, DeliveredByMail: false, skyExplorationState);
							}
						}
					}
					SqliteAccountMaterialStore.Normalize(val, val2, account);
				}
				foreach (var (item, num4) in sharedRewards)
				{
					if (num4 != 0)
					{
						SqliteAccountMaterialStore.Add(val, val2, account, item, num4);
					}
				}
				WriteState(val, val2, account, 0, byte.MaxValue, 0u, 0u, nowUnix);
				SkyExplorationState state = ReadInternal(val, val2, account, weekKey);
				((DbTransaction)(object)val2).Commit();
				return new SkyExplorationClaimOutcome(SkyExplorationMutationStatus.Success, deliveredByMail, state);
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool OwnsCharacter(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
			val.Parameters.AddWithValue("$character", (object)character);
			val.Parameters.AddWithValue("$account", (object)account);
			return Convert.ToInt32(((DbCommand)(object)val).ExecuteScalar()) == 1;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static SkyExplorationState ReadInternal(SqliteConnection connection, SqliteTransaction transaction, long account, string weekKey)
	{
		byte state = 0;
		byte activeRoute = byte.MaxValue;
		uint startUnixTime = 0u;
		uint accelCount = 0u;
		byte[] array = new byte[5];
		checked
		{
			if (TableExists(connection, transaction, "account_sky_exploration"))
			{
				SqliteCommand val = connection.CreateCommand();
				try
				{
					val.Transaction = transaction;
					((DbCommand)(object)val).CommandText = "SELECT state, route_index, start_unix, accel_count FROM account_sky_exploration WHERE account_id=$account";
					val.Parameters.AddWithValue("$account", (object)account);
					SqliteDataReader val2 = val.ExecuteReader();
					try
					{
						if (((DbDataReader)(object)val2).Read())
						{
							state = (byte)((DbDataReader)(object)val2).GetInt32(0);
							activeRoute = (byte)((DbDataReader)(object)val2).GetInt32(1);
							startUnixTime = (uint)((DbDataReader)(object)val2).GetInt64(2);
							accelCount = (uint)((DbDataReader)(object)val2).GetInt64(3);
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
		}
		if (TableExists(connection, transaction, "account_sky_exploration_weekly"))
		{
			SqliteCommand val3 = connection.CreateCommand();
			try
			{
				val3.Transaction = transaction;
				((DbCommand)(object)val3).CommandText = "SELECT route_index, used_count FROM account_sky_exploration_weekly WHERE account_id=$account AND week_key=$week";
				val3.Parameters.AddWithValue("$account", (object)account);
				val3.Parameters.AddWithValue("$week", (object)weekKey);
				SqliteDataReader val4 = val3.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val4).Read())
					{
						int @int = ((DbDataReader)(object)val4).GetInt32(0);
						int int2 = ((DbDataReader)(object)val4).GetInt32(1);
						if (@int >= 0 && @int < 5)
						{
							array[@int] = (byte)Math.Clamp(int2, 0, 255);
						}
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val3)?.Dispose();
			}
		}
		return new SkyExplorationState(state, activeRoute, startUnixTime, accelCount, array);
	}

	private static void WriteState(SqliteConnection connection, SqliteTransaction transaction, long account, byte state, byte routeIndex, uint startUnix, uint accelCount, uint updatedAt)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "INSERT INTO account_sky_exploration(account_id, state, route_index, start_unix, accel_count, updated_at)\nVALUES($account, $state, $route, $start, $accel, $now)\nON CONFLICT(account_id)\nDO UPDATE SET state=$state, route_index=$route, start_unix=$start, accel_count=$accel, updated_at=$now;";
			val.Parameters.AddWithValue("$account", (object)account);
			val.Parameters.AddWithValue("$state", (object)(int)state);
			val.Parameters.AddWithValue("$route", (object)(int)routeIndex);
			val.Parameters.AddWithValue("$start", (object)(long)startUnix);
			val.Parameters.AddWithValue("$accel", (object)(long)accelCount);
			val.Parameters.AddWithValue("$now", (object)(long)updatedAt);
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool ConsumeMaterials(SqliteConnection connection, SqliteTransaction transaction, long account, long character, IReadOnlyList<EquipmentMaterialConsumption> bagMaterials, IReadOnlyList<EquipmentSharedConsumption> sharedMaterials, IReadOnlyList<EquipmentMaterialConsumption> vaultMaterials, ushort vaultInitialCapacity)
	{
		if (vaultMaterials.Count > 0 && !Cn110ArmoryTransactions.Apply(connection, transaction, account, character, null, vaultMaterials, vaultInitialCapacity))
		{
			return false;
		}
		foreach (EquipmentMaterialConsumption bagMaterial in bagMaterials)
		{
			if (bagMaterial.Item.State.Length != 212 || bagMaterial.Count == 0)
			{
				return false;
			}
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(bagMaterial.Item.State.AsSpan(6));
			if (bagMaterial.Count > num)
			{
				return false;
			}
			byte[] array = null;
			if (num > bagMaterial.Count)
			{
				array = bagMaterial.Item.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - bagMaterial.Count);
			}
			if (!ReplaceItem(connection, transaction, account, character, bagMaterial.Item, array))
			{
				return false;
			}
		}
		if (sharedMaterials.Count > 0)
		{
			SqliteAccountMaterialStore.Normalize(connection, transaction, account);
			foreach (EquipmentSharedConsumption sharedMaterial in sharedMaterials)
			{
				SqliteCommand val = connection.CreateCommand();
				try
				{
					val.Transaction = transaction;
					((DbCommand)(object)val).CommandText = "UPDATE account_material SET count=count-$count WHERE account_id=$account AND item_id=$item AND count=$expected";
					val.Parameters.AddWithValue("$account", (object)account);
					val.Parameters.AddWithValue("$item", (object)(long)sharedMaterial.Item);
					val.Parameters.AddWithValue("$count", (object)(long)sharedMaterial.Count);
					val.Parameters.AddWithValue("$expected", (object)(long)sharedMaterial.Expected);
					if (((DbCommand)(object)val).ExecuteNonQuery() != 1)
					{
						return false;
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
		}
		return true;
	}

	private static bool ReplaceItem(SqliteConnection connection, SqliteTransaction transaction, long account, long character, InventoryItemRecord before, byte[]? after)
	{
		if (SqliteAccountCommonItemStore.IsAccountSpace(before.Address.Space))
		{
			return SqliteAccountCommonItemStore.Replace(connection, transaction, account, before, after);
		}
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = ((after == null) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$after") + " WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=$fusion";
			val.Parameters.AddWithValue("$character", (object)character);
			val.Parameters.AddWithValue("$instance", (object)before.Instance);
			val.Parameters.AddWithValue("$item", (object)(long)before.Item);
			val.Parameters.AddWithValue("$space", (object)(int)before.Address.Space);
			val.Parameters.AddWithValue("$slot", (object)(int)before.Address.Slot);
			val.Parameters.AddWithValue("$before", (object)before.State);
			val.Parameters.AddWithValue("$sockets", (object)before.Sockets);
			val.Parameters.AddWithValue("$auxiliary", (object)before.Auxiliary);
			val.Parameters.AddWithValue("$fusion", (object)(before.Fusion ?? Array.Empty<byte>()));
			if (after != null)
			{
				val.Parameters.AddWithValue("$after", (object)after);
			}
			return ((DbCommand)(object)val).ExecuteNonQuery() == 1;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool InsertDelivery(SqliteConnection connection, SqliteTransaction transaction, long character, string grantKey, CashShopDelivery delivery)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot)";
			val.Parameters.AddWithValue("$character", (object)character);
			val.Parameters.AddWithValue("$space", (object)(int)delivery.Address.Space);
			val.Parameters.AddWithValue("$slot", (object)(int)delivery.Address.Slot);
			if (Convert.ToInt32(((DbCommand)(object)val).ExecuteScalar()) != 0)
			{
				return false;
			}
			SqliteCommand val2 = connection.CreateCommand();
			try
			{
				val2.Transaction = transaction;
				((DbCommand)(object)val2).CommandText = "INSERT INTO character_item(instance_id, character_id, grant_key, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix)\nVALUES($instance, $character, $grant, $item, $space, $slot, $state, $sockets, $auxiliary, $fusion, $avatarSuffix);";
				val2.Parameters.AddWithValue("$instance", (delivery.Instance == 0L) ? DBNull.Value : ((object)delivery.Instance));
				val2.Parameters.AddWithValue("$character", (object)character);
				val2.Parameters.AddWithValue("$grant", (object)grantKey);
				val2.Parameters.AddWithValue("$item", (object)(long)delivery.Item);
				val2.Parameters.AddWithValue("$space", (object)(int)delivery.Address.Space);
				val2.Parameters.AddWithValue("$slot", (object)(int)delivery.Address.Slot);
				val2.Parameters.AddWithValue("$state", (object)delivery.State);
				val2.Parameters.AddWithValue("$sockets", (object)delivery.Sockets);
				val2.Parameters.AddWithValue("$auxiliary", (object)delivery.Auxiliary);
				val2.Parameters.AddWithValue("$fusion", (object)(delivery.Fusion ?? Array.Empty<byte>()));
				val2.Parameters.AddWithValue("$avatarSuffix", (object)(long)delivery.AvatarSuffix);
				return ((DbCommand)(object)val2).ExecuteNonQuery() == 1;
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool TableExists(SqliteConnection connection, SqliteTransaction transaction, string tableName)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t)";
			val.Parameters.AddWithValue("$t", (object)tableName);
			return Convert.ToInt32(((DbCommand)(object)val).ExecuteScalar()) == 1;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}
}


public enum SkyExplorationMutationStatus
{
	Success,
	Conflict,
	AlreadyActive,
	NotExploring,
	AlreadyCompleted,
	NotReady,
	MailboxFull
}

