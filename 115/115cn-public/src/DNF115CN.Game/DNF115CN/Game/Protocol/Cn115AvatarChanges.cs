using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AvatarChanges(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, Cn115Inventory inventory, PvfAvatarChangeCatalog catalog)
{
	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (r.Action != 66 || r.SourceSpace != 0 || r.TargetSpace != 1)
		{
			throw new InvalidDataException("Unsupported etc-item action or positions");
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned conversion ticket");
		InventoryItemRecord inventoryItemRecord2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(1, r.TargetSlot)) ?? throw new InvalidDataException("Missing owned avatar");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing ticket PVF");
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		if (inventoryItemRecord.State.Length != 212 || inventoryItemRecord2.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(2)) != inventoryItemRecord2.Item || inventoryItemRecord2.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord2.State) || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) == 0 || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire) || Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, null, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Avatar conversion eligibility, lock or expiry failed");
		}
		uint num = catalog.Replacement(pvfContentRecord, equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing avatar PVF"));
		bool isClone = inventory.IsClone(num);
		IReadOnlyDictionary<long, long> links = store.AppearanceLinks(character.AccountId, character.Id);
		if ((isClone && links.Values.Contains(inventoryItemRecord2.Instance)) || (!isClone && links.ContainsKey(inventoryItemRecord2.Instance)))
		{
			throw new InvalidDataException("Avatar is linked as an active clone appearance");
		}
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(inventoryItemRecord2.State.AsSpan(11));
		checked
		{
			inventory.NewAvatarState(num, (byte)num2);
			byte[] array = inventoryItemRecord2.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), num);
			Cn115ItemExpiration.Clear(array);
			InventoryUseCooldown? cooldown = null;
			if (rule.CooldownMilliseconds != 0)
			{
				long nowMs = utcNow.ToUnixTimeMilliseconds();
				string cooldownKey = rule.CooldownGroup is int group ? $"group:{group}" : $"item:{inventoryItemRecord.Item}";
				cooldown = new InventoryUseCooldown(cooldownKey, nowMs, nowMs + rule.CooldownMilliseconds);
			}
			byte[]? replacementAuxiliary = isClone && inventoryItemRecord2.Auxiliary.Length != 0 ? Array.Empty<byte>() : null;
			return store.EnhanceOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord2, array, new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord, 1u)), (uint)store.Gold(character.AccountId, character.Id), 0u, Array.Empty<EquipmentSharedConsumption>(), EtcItemCn115.Result(r, 0), num, cooldown: cooldown, replacementAuxiliary: replacementAuxiliary) ?? throw new InvalidDataException("Avatar, ticket or cooldown changed before commit");
		}
	}
}
