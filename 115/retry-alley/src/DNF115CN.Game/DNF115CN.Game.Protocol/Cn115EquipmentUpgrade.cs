using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentUpgrade(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfEquipmentUpgradeCatalog catalog, PvfOptionSystemsCatalog? growth)
{
	public sealed record Outcome(InventoryUseResult Result, bool Worn, uint Before, uint After);

	public sealed class MaterialShortage : Exception
	{
		public MaterialShortage(string message)
			: base(message)
		{
		}
	}

	public Outcome Upgrade(CharacterRecord character, string key, EquipmentUpgradeCn115.Request request)
	{
		byte[] array = EquipmentUpgradeCn115.Identity(request);
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.List(character.AccountId, character.Id);
		ItemAddress address = new ItemAddress(request.Space, request.Slot);
		InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == address) ?? throw new InvalidDataException("Upgrade target is not owned");
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, array);
		if ((object)inventoryUseResult != null)
		{
			return new Outcome(inventoryUseResult, request.Space == 3, inventoryItemRecord.Item, inventoryItemRecord.Item);
		}
		PvfEquipmentUpgradeCatalog.Group obj = catalog.Groups[request.Mode];
		if (!obj.Upgrades.TryGetValue(inventoryItemRecord.Item, out var value))
		{
			throw new InvalidDataException("Item is not listed for this upgrade");
		}
		PvfContentRecord pvfContentRecord = inventory.Equipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing upgrade source definition");
		PvfEquipmentRules.Rule rule = inventory.Rule(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing upgrade source rules");
		if ((object)inventory.Rule(value) == null)
		{
			throw new InvalidDataException("Missing upgrade result definition");
		}
		if (inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || (request.Space == 0 && request.Slot < 9))
		{
			throw new InvalidDataException("Invalid upgrade target instance");
		}
		ulong num = EquipmentOptionStateCn115.Experience(inventoryItemRecord.State);
		if (num < obj.RequiredExperience)
		{
			throw new InvalidDataException("Option growth experience is below the upgrade requirement");
		}
		if (obj.RequiredOptionLevel > 0 && !pvfContentRecord.Sections.TryGetProperty("[is not NewRandomOption]", out var _) && (growth == null || growth.Level(rule.MinimumLevel, num) < obj.RequiredOptionLevel))
		{
			throw new InvalidDataException("Option level is below the upgrade requirement");
		}
		byte[] array2 = inventoryItemRecord.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), value);
		if (request.Space == 3 && !inventory.CanPlace(character, inventoryItemRecord with
		{
			Item = value,
			State = array2
		}, address))
		{
			throw new InvalidDataException("Character cannot wear the upgraded equipment");
		}
		Dictionary<uint, long> dictionary = new Dictionary<uint, long>();
		foreach (var cost in obj.Costs)
		{
			uint item = cost.Item;
			uint item2 = cost.Count;
			dictionary[item] = checked(dictionary.GetValueOrDefault(item) + item2);
		}
		Cn115EquipmentCosts.Plan plan;
		try
		{
			plan = new Cn115EquipmentCosts(store, delivery, options).Quote(character, readOnlyList, dictionary);
		}
		catch (InvalidDataException ex)
		{
			throw new MaterialShortage(ex.Message);
		}
		byte[] response = EquipmentUpgradeCn115.Success(request.Slot, value);
		return new Outcome(store.EnhanceOnce(character.AccountId, character.Id, key, array, inventoryItemRecord, array2, plan.Materials, plan.Gold, plan.GoldCost, plan.Shared, response, value) ?? throw new InvalidDataException("Upgrade target or materials changed before commit"), request.Space == 3, inventoryItemRecord.Item, value);
	}
}
