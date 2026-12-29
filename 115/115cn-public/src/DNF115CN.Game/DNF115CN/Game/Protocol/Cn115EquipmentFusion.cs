using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentFusion(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery)
{
	public PvfContentStore? MaterialCatalog { get; set; }

	public IReadOnlyDictionary<uint, uint> FusionCosts { get; set; } = new Dictionary<uint, uint>();

	public IReadOnlyDictionary<uint, uint> SeparationCosts { get; set; } = new Dictionary<uint, uint>();

	private InventoryItemRecord Owned(CharacterRecord character, IReadOnlyList<InventoryItemRecord> rows, ItemAddress address, uint item)
	{
		InventoryItemRecord inventoryItemRecord = rows.SingleOrDefault((InventoryItemRecord i) => i.Address == address && i.Item == item) ?? throw new InvalidDataException("Fusion equipment no longer occupies the selected slot");
		if (inventoryItemRecord.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != item
			|| inventoryItemRecord.State[13] != 0
			|| inventoryItemRecord.State[109] != 0
			|| Cn110InventorySortLocks.Locked(inventoryItemRecord.State)
			|| !inventory.CanPlace(character, inventoryItemRecord, address)
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Invalid, locked, sealed or expired fusion equipment");
		}
		return inventoryItemRecord;
	}

	internal static void RequireCompatible(Cn115Inventory inventory, InventoryItemRecord target, InventoryItemRecord stone)
	{
		PvfEquipmentRules.Rule rule = inventory.Rule(target.Item);
		PvfContentRecord pvfContentRecord = inventory.Equipment(stone.Item);
		PvfEquipmentRules.Rule rule2 = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord));
		bool flag;
		switch (rule?.MinimumLevel)
		{
		case 105:
		case 110:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag && !(rule2?.Type != "[amalgamation stone]") && pvfContentRecord.Sections.TryGetProperty("[amalgamation part]", out var value) && value.GetArrayLength() == 1 && value[0].GetArrayLength() == 1 && !(value[0][0].GetString() != rule.Type))
		{
			byte[] fusion = stone.Fusion;
			if ((fusion == null || fusion.Length <= 0) && EquipmentFusionCn115.StoneId(stone.State) == 0 && ((ReadOnlySpan<byte>)stone.State.AsSpan(154, 8)).IndexOfAnyExcept((byte)0) < 0)
			{
				if (rule.Type == "[weapon]")
				{
					PvfContentRecord pvfContentRecord2 = inventory.Equipment(target.Item);
					if (!pvfContentRecord.Sections.TryGetProperty("[sub type]", out var value2) || !pvfContentRecord2.Sections.TryGetProperty("[sub type]", out var value3) || value2.GetRawText() != value3.GetRawText() || (!rule2.Jobs.Contains("[all]") && !rule.Jobs.Intersect(rule2.Jobs).Any()))
					{
						throw new InvalidDataException("Fusion weapon subtype or job differs");
					}
				}
				return;
			}
		}
		throw new InvalidDataException("Incompatible fusion part or unverified option-bearing stone");
	}

	internal static InventoryItemRecord? Attached(InventoryItemRecord target)
	{
		uint num = EquipmentFusionCn115.StoneId(target.State);
		byte[] fusion = target.Fusion;
		if (fusion == null || fusion.Length <= 0)
		{
			if (num != 0 || (target.State[123] & 4) != 0)
			{
				throw new InvalidDataException("Missing original fusion stone snapshot");
			}
			return null;
		}
		InventoryItemRecord inventoryItemRecord = FusionItemSnapshot.Restore(target.Fusion);
		if (num != inventoryItemRecord.Item || (target.State[123] & 4) == 0)
		{
			throw new InvalidDataException("Fusion state and snapshot disagree");
		}
		return inventoryItemRecord;
	}

	private static CashShopDelivery ReturnTo(InventoryItemRecord stone, ItemAddress address)
	{
		byte[] array = stone.State.ToArray();
		BinaryPrimitives.WriteInt16LittleEndian(array, address.Slot);
		return new CashShopDelivery(stone.Item, address, array, stone.Sockets.ToArray(), stone.Auxiliary.ToArray())
		{
			Instance = stone.Instance
		};
	}

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity, bool separate)
	{
		EquipmentFusionCn115.Request request = EquipmentFusionCn115.Parse(identity, separate);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (request.Context != 0)
		{
			throw new InvalidDataException("This context uses a different equipment fusion system");
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.Items(character);
		InventoryItemRecord inventoryItemRecord = Owned(character, readOnlyList, new ItemAddress(request.Space, request.Slot), request.Item);
		InventoryItemRecord inventoryItemRecord2 = Attached(inventoryItemRecord);
		List<EquipmentReplacement> list = new List<EquipmentReplacement>();
		List<CashShopDelivery> list2 = new List<CashShopDelivery>();
		byte[] array;
		byte[] array2;
		byte[] array3;
		if (separate)
		{
			if ((object)inventoryItemRecord2 == null)
			{
				throw new InvalidDataException("Equipment has no saved fusion stone");
			}
			RequireCompatible(inventory, inventoryItemRecord, inventoryItemRecord2);
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(readOnlyList, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((inventoryItemRecord2.Item, 1u)), null, new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(inventoryItemRecord2.Item, 1u, inventoryItemRecord2.State, inventoryItemRecord2.Sockets, inventoryItemRecord2.Auxiliary))) ?? throw new InvalidDataException("No equipment slot for separated stone");
			CashShopDelivery cashShopDelivery = ReturnTo(inventoryItemRecord2, plan.NewItems.Single().Address);
			list2.Add(cashShopDelivery);
			array = EquipmentFusionCn115.WithStone(inventoryItemRecord.State, 0u);
			array2 = Array.Empty<byte>();
			array3 = EquipmentFusionCn115.Success(request, cashShopDelivery.Address.Slot, cashShopDelivery.Item);
		}
		else
		{
			InventoryItemRecord inventoryItemRecord3 = Owned(character, readOnlyList, new ItemAddress(0, request.StoneSlot), request.Stone);
			if (inventoryItemRecord3.Instance == inventoryItemRecord.Instance)
			{
				throw new InvalidDataException("Cannot fuse equipment into itself");
			}
			RequireCompatible(inventory, inventoryItemRecord, inventoryItemRecord3);
			if ((object)inventoryItemRecord2 != null)
			{
				RequireCompatible(inventory, inventoryItemRecord, inventoryItemRecord2);
				if (inventoryItemRecord2.Item == inventoryItemRecord3.Item)
				{
					throw new InvalidDataException("This fixed stone is already attached");
				}
				list2.Add(ReturnTo(inventoryItemRecord2, inventoryItemRecord3.Address));
			}
			list.Add(new EquipmentReplacement(inventoryItemRecord3, null));
			array2 = FusionItemSnapshot.Capture(inventoryItemRecord3);
			array = EquipmentFusionCn115.WithStone(inventoryItemRecord.State, inventoryItemRecord3.Item);
			array3 = EquipmentFusionCn115.Success(request);
		}
		IReadOnlyDictionary<uint, uint> readOnlyDictionary = (separate ? SeparationCosts : FusionCosts);
		Cn115EquipmentPayment.Plan plan2 = ((readOnlyDictionary.Count == 0) ? new Cn115EquipmentPayment.Plan(checked((uint)store.Gold(character.AccountId, character.Id)), 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>()) : Cn115EquipmentPayment.Quote(store, character, MaterialCatalog ?? throw new InvalidDataException("Missing fusion pricing material catalog"), readOnlyList, readOnlyDictionary, inventory.ItemsNeverExpire, DateTimeOffset.UtcNow));
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] replacement = array;
		EquipmentMaterialConsumption[] materials = plan2.Materials;
		uint goldBefore = plan2.GoldBefore;
		uint goldCost = plan2.GoldCost;
		EquipmentSharedConsumption[] shared = plan2.Shared;
		byte[] response = array3;
		IReadOnlyList<EquipmentReplacement> replacements = list;
		IReadOnlyList<CashShopDelivery> deliveries = list2;
		byte[] replacementFusion = array2;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, inventoryItemRecord, replacement, materials, goldBefore, goldCost, shared, response, null, null, deliveries, replacements, null, null, replacementFusion) ?? throw new InvalidDataException("Fusion inventory changed before commit");
	}
}
