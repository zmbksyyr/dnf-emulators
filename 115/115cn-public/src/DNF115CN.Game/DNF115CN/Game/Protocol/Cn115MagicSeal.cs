using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115MagicSeal(SqliteInventoryStore store, PvfMagicSealCatalog catalog)
{
	public sealed record Result(long Instance, short Slot, uint Item, uint Cost, bool Replay, byte[] State);

	public Result Unseal(CharacterRecord character, short slot)
	{
		InventoryItemRecord inventoryItemRecord = store.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, slot)) ?? throw new InvalidDataException("Missing owned unseal item");
		PvfMagicSealCatalog.Rule rule = catalog.Find(inventoryItemRecord.Item) ?? throw new InvalidDataException("Item is not registered for magic unseal");
		if (slot < 9 || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item)
		{
			throw new InvalidDataException("Invalid unseal instance");
		}
		if (MagicSealCn115.Read(inventoryItemRecord.State).Length != 0)
		{
			return new Result(inventoryItemRecord.Instance, slot, inventoryItemRecord.Item, 0u, Replay: true, inventoryItemRecord.State.ToArray());
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt64LittleEndian(array, inventoryItemRecord.Instance);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), inventoryItemRecord.Item);
		string key = $"magic-unseal:v1:{inventoryItemRecord.Instance}";
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, array);
		if ((object)inventoryUseResult != null)
		{
			return new Result(inventoryItemRecord.Instance, slot, inventoryItemRecord.Item, 0u, Replay: true, inventoryUseResult.Response);
		}
		uint num = checked((uint)store.Gold(character.AccountId, character.Id));
		if (num < rule.Cost)
		{
			throw new InvalidDataException("Insufficient unseal gold");
		}
		byte[] array2 = MagicSealCn115.Apply(inventoryItemRecord.State, catalog.Roll(rule, Random.Shared));
		InventoryUseResult inventoryUseResult2 = store.EnhanceOnce(character.AccountId, character.Id, key, array, inventoryItemRecord, array2, Array.Empty<EquipmentMaterialConsumption>(), num, rule.Cost, Array.Empty<EquipmentSharedConsumption>(), array2) ?? throw new InvalidDataException("Unseal inventory changed before commit");
		return new Result(inventoryItemRecord.Instance, slot, inventoryItemRecord.Item, (!inventoryUseResult2.Replayed) ? rule.Cost : 0u, inventoryUseResult2.Replayed, inventoryUseResult2.Response);
	}
}
