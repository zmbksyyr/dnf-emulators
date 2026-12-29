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
		if (inventoryItemRecord.State.Length != 212 || inventoryItemRecord2.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) == 0 || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire) || Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, null, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Avatar conversion eligibility or expiry failed");
		}
		// Having a deletion time (even in the future) makes this target ineligible.
		// This is not a decision based on an event end date or the global expiry switch.
		if (inventoryItemRecord.Item == 490720223 &&
			BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(Cn115ItemExpiration.Offset)) is not (0u or uint.MaxValue))
			throw new InvalidDataException("Rare clone conversion requires an untimed avatar");
		uint num = catalog.Replacement(pvfContentRecord, equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing avatar PVF"));
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(inventoryItemRecord2.State.AsSpan(11));
		checked
		{
			inventory.NewAvatarState(num, (byte)num2);
			byte[] array = inventoryItemRecord2.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), num);
			return store.EnhanceOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord2, array, new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord, 1u)), (uint)store.Gold(character.AccountId, character.Id), 0u, Array.Empty<EquipmentSharedConsumption>(), EtcItemCn115.Result(r, 0), num) ?? throw new InvalidDataException("Avatar or ticket changed before commit");
		}
	}
}
