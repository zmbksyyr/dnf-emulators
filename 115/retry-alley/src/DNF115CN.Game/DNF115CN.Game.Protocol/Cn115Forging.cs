using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Forging(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, Cn115Inventory inventory, PvfForgingCatalog catalog, Func<int, int>? random = null, TimeProvider? time = null)
{
	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
		=> Use(character, key, identity, null);

	internal InventoryUseResult Use(CharacterRecord character, string key, byte[] identity, Action? ensureCurrent)
	{
		byte[] requestIdentity = identity.AsSpan().ToArray();
		return UseDecoded(character, key, requestIdentity, ForgingCn115.Parse(requestIdentity), ensureCurrent);
	}

	private InventoryUseResult UseDecoded(CharacterRecord character, string key, byte[] identity, ForgingCn115.Request r, Action? ensureCurrent)
	{
		ensureCurrent?.Invoke();
		InventoryUseResult? inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		ensureCurrent?.Invoke();
		if (inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		byte space = r.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		if (!flag || r.Slot < 0 || r.MaterialSlot < 0 || r.MaterialSpace != 0 || r.Mode > 1)
		{
			throw new InvalidDataException("Unsupported forging positions or mode");
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(r.Space, r.Slot)) ?? throw new InvalidDataException("Missing owned forging target");
		InventoryItemRecord inventoryItemRecord2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.MaterialSlot)) ?? throw new InvalidDataException("Missing owned forging material");
		if (inventoryItemRecord.Item != r.Item || inventoryItemRecord2.Instance == inventoryItemRecord.Instance || inventoryItemRecord.State.Length != 212 || inventoryItemRecord2.State.Length != 212 || inventoryItemRecord2.Sockets.Length != 0 || inventoryItemRecord2.Auxiliary.Length != 0)
		{
			throw new InvalidDataException("Forging instance mismatch");
		}
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord, "restrict separate");
		PvfContentRecord target = equipment.FindEquipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing weapon PVF");
		byte b = EquipmentForgingCn115.Read(inventoryItemRecord.State);
		PvfForgingCatalog.UpgradeQuote upgradeQuote = catalog.Quote(target, b);
		PvfContentRecord source2 = stackables.FindStackable(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing forging material PVF");
		TimeProvider clock = time ?? TimeProvider.System;
		DateTimeOffset utcNow = clock.GetUtcNow();
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source2);
		if (!Cn115MaterialInventory.CanConsume(inventoryItemRecord2, rule) || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(2)) != inventoryItemRecord2.Item)
		{
			throw new InvalidDataException("Invalid forging material instance");
		}
		void RequireUnexpired(DateTimeOffset now)
		{
			if (Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
				throw new InvalidDataException("Forging material expired");
		}
		RequireUnexpired(utcNow);

		// R44 runs the cooldown clock before the first new-use validation under the lock.
		// Share that sample for the first expiry check; the pre-commit check samples anew.
		DateTimeOffset? lockedAt = null;
		void ValidateNewUse()
		{
			DateTimeOffset now = lockedAt ?? clock.GetUtcNow();
			lockedAt = null;
			RequireUnexpired(now);
		}
		InventoryUseCooldown? inventoryUseCooldown = null;
		uint num;
		uint num3;
		uint expectedGold;
		bool flag2;
		byte b2;
		checked
		{
			if (r.Mode == 0)
			{
				if (inventoryItemRecord2.Item != upgradeQuote.Item)
				{
					throw new InvalidDataException("Wrong forging material");
				}
				num = upgradeQuote.Count;
			}
			else
			{
				PvfConsumableRules.Rule rule2 = PvfPortableForging.Require(source2, target, b, character, inventory.JobToken(character), inventory.ItemsNeverExpire);
				num = 1u;
				if (rule2.CooldownMilliseconds > 0)
				{
					long num2 = utcNow.ToUnixTimeMilliseconds();
					int? cooldownGroup = rule2.CooldownGroup;
					object key2;
					if (cooldownGroup.HasValue)
					{
						int valueOrDefault = cooldownGroup.GetValueOrDefault();
						key2 = $"group:{valueOrDefault}";
					}
					else
					{
						key2 = $"item:{inventoryItemRecord2.Item}";
					}
					inventoryUseCooldown = new InventoryUseCooldown((string)key2, num2, num2 + rule2.CooldownMilliseconds)
					{
						CurrentUnixMilliseconds = () => (lockedAt = clock.GetUtcNow()).Value.ToUnixTimeMilliseconds()
					};
				}
			}
			num3 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(6));
			if (num3 < num)
			{
				throw new InvalidDataException("Insufficient forging material");
			}
			expectedGold = (uint)store.Gold(character.AccountId, character.Id);
			int num4 = (random ?? new Func<int, int>(RandomNumberGenerator.GetInt32))(10000);
			if ((num4 < 0 || num4 >= 10000) ? true : false)
			{
				throw new InvalidDataException("Invalid forging roll");
			}
			flag2 = num4 < upgradeQuote.SuccessWeight;
			b2 = (flag2 ? ((byte)(b + 1)) : b);
		}
		byte[] response = ForgingCn115.Success(r, num3 - num, b, b2, flag2);
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] replacement = EquipmentForgingCn115.Apply(inventoryItemRecord.State, b2);
		global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption> materials = new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord2, num));
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		ensureCurrent?.Invoke();
		return sqliteInventoryStore.EnhanceOnceValidated(ValidateNewUse, accountId, id, key, identity,
			inventoryItemRecord, replacement, materials, expectedGold, 0u, shared, response,
			cooldown: inventoryUseCooldown, ensureCurrentSelection: ensureCurrent)
			?? throw new InvalidDataException("Forging source, target, gold, receipt or cooldown changed before commit");
	}
}
