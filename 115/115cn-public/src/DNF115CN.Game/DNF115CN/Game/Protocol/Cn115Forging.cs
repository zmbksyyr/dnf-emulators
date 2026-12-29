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
	private static readonly (int Offset, int Length)[] ForgingStateRanges = [(EquipmentForgingCn115.LevelOffset, 1)];

	public Func<long, byte, int>? GuildForgingBonusPercent { get; set; }
	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		ForgingCn115.Request r = ForgingCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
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
		DateTimeOffset utcNow = (time ?? TimeProvider.System).GetUtcNow();
		if (inventoryItemRecord.Item != r.Item
			|| inventoryItemRecord2.Instance == inventoryItemRecord.Instance
			|| inventoryItemRecord.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item
			|| inventoryItemRecord.State[13] != 0
			|| inventoryItemRecord.State[109] != 0
			|| Cn110InventorySortLocks.Locked(inventoryItemRecord.State)
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, utcNow, inventory.ItemsNeverExpire)
			|| inventoryItemRecord2.State.Length != 212
			|| inventoryItemRecord2.Sockets.Length != 0
			|| inventoryItemRecord2.Auxiliary.Length != 0)
		{
			throw new InvalidDataException("Forging instance mismatch");
		}
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord, "restrict separate");
		PvfContentRecord target = equipment.FindEquipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing weapon PVF");
		byte b = EquipmentForgingCn115.Read(inventoryItemRecord.State);
		catalog.RequireWeapon(target, b);
		PvfContentRecord source2 = stackables.FindStackable(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing forging material PVF");
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source2);
		if (!Cn115MaterialInventory.CanConsume(inventoryItemRecord2, rule) || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(2)) != inventoryItemRecord2.Item || Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Invalid forging material instance");
		}
		InventoryUseCooldown inventoryUseCooldown = null;
		uint num;
		uint num3;
		uint expectedGold;
		bool flag2;
		byte b2;
		checked
		{
			bool fixedTicket = source2.Sections.TryGetProperty(Cn110ForgingTicket.Tag, out _);
            bool portable = !fixedTicket && Cn110ForgingTicket.IsPortable(source2);
            var quote = fixedTicket ? null : catalog.Quote(target, b);
            var outcome = fixedTicket ? Cn110ForgingTicket.Read(source2, target, b, catalog.Maximum)
                : (Level: checked((byte)(b + 1)), Weight: quote!.SuccessWeight);
            if (!fixedTicket && !portable)
            {
				if (r.Mode != 0 || inventoryItemRecord2.Item != quote!.Item)
				{
					throw new InvalidDataException("Wrong forging material");
				}
				num = quote.Count;
			}
			else
			{
				string job = inventory.JobToken(character) ?? throw new InvalidDataException("Missing forging profession token");
                var rule2 = fixedTicket
                    ? PvfPortableForging.RequireEligibility(source2, target, character, job, inventory.ItemsNeverExpire, true)
                    : PvfPortableForging.Require(source2, target, b, character, job, inventory.ItemsNeverExpire);
				num = 1u;
				if (rule2.CooldownMilliseconds > 0)
				{
					long num2 = utcNow.ToUnixTimeMilliseconds();
					int? cooldownGroup = rule2.CooldownGroup;
					string key2;
					if (cooldownGroup.HasValue)
					{
						int valueOrDefault = cooldownGroup.GetValueOrDefault();
						key2 = $"group:{valueOrDefault}";
					}
					else
					{
						key2 = $"item:{inventoryItemRecord2.Item}";
					}
					inventoryUseCooldown = new InventoryUseCooldown(key2, num2, num2 + rule2.CooldownMilliseconds);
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
			int guildForgingBoost = fixedTicket
				? 0
				: ((GuildForgingBonusPercent ?? inventory.GuildForgingBonusPercent)?.Invoke(character.Id, b) ?? 0) * 100;
			flag2 = num4 < Math.Min(10000, outcome.Weight + guildForgingBoost);
			b2 = flag2 ? outcome.Level : b;
		}
		byte[] response = ForgingCn115.Success(r, num3 - num, b, b2, flag2);
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] replacement = EquipmentForgingCn115.Apply(inventoryItemRecord.State, b2);
		_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption> materials = new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord2, num));
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		InventoryUseCooldown cooldown = inventoryUseCooldown;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, inventoryItemRecord, replacement, materials, expectedGold, 0u, shared, response, null, cooldown, allowedStateByteRanges: ForgingStateRanges) ?? throw new InvalidDataException("Forging source or target changed before commit");
	}
}
