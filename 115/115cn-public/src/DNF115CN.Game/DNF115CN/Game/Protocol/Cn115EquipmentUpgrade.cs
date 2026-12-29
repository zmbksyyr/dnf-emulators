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
	private static readonly (int Offset, int Length)[] ItemIdOnlyRanges = [(2, 4)];
	private static readonly (int Offset, int Length)[] ItemIdAndRandomOptionRanges = [(2, 4), (154, 21)];

	public Cn110EquipmentBulkPayments? BulkPayments { get; init; }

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
		InventoryItemRecord? existing = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == address);
		InventoryUseResult? inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, array);
		if ((object?)inventoryUseResult != null)
		{
			uint replayItem = existing?.Item ?? 0u;
			return new Outcome(inventoryUseResult, request.Space == 3, replayItem, replayItem);
		}
		InventoryItemRecord inventoryItemRecord = existing ?? throw new InvalidDataException("Upgrade target is not owned");
		PvfEquipmentUpgradeCatalog.Group obj = catalog.Groups[request.Mode];
		if (!obj.Upgrades.TryGetValue(inventoryItemRecord.Item, out var value))
		{
			throw new InvalidDataException("Item is not listed for this upgrade");
		}
		PvfContentRecord pvfContentRecord = inventory.Equipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing upgrade source definition");
		PvfEquipmentRules.Rule rule = inventory.Rule(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing upgrade source rules");
		PvfContentRecord? targetDef = inventory.Equipment(value);
		if ((object)inventory.Rule(value) == null)
		{
			throw new InvalidDataException("Missing upgrade result definition");
		}
		if (inventoryItemRecord.State.Length != 212
			|| BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item
			|| (request.Space == 0 && request.Slot < 9)
			|| inventoryItemRecord.State[13] != 0
			|| inventoryItemRecord.State[109] != 0
			|| Cn110InventorySortLocks.Locked(inventoryItemRecord.State)
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
		{
			throw new InvalidDataException("Invalid, locked, sealed or expired upgrade target instance");
		}
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord, "restrict upgrade");
		bool isLimited = catalog.Limited.Contains(inventoryItemRecord.Item) || catalog.Limited.Contains(value);
		if (isLimited && store.SacrosanctUpgradeCount(character.AccountId) >= catalog.AccountLimit)
		{
			throw new InvalidDataException("Account sacrosanct upgrade limit reached");
		}
		ulong num = EquipmentOptionStateCn115.Experience(inventoryItemRecord.State);
		if (num < obj.RequiredExperience)
		{
			throw new InvalidDataException("Option growth experience is below the upgrade requirement");
		}
		bool isWeapon = string.Equals(rule.Type, "[weapon]", StringComparison.OrdinalIgnoreCase);
		if (obj.RequiredOptionLevel > 0 && !isWeapon && !pvfContentRecord.Sections.TryGetProperty("[is not NewRandomOption]", out var _) && (growth == null || growth.Level(rule.MinimumLevel, num) < obj.RequiredOptionLevel))
		{
			throw new InvalidDataException("Option level is below the upgrade requirement");
		}
		byte[] array2 = inventoryItemRecord.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), value);
		bool clearRandomOptions = request.Mode == 2 && !isWeapon && (targetDef == null || !targetDef.Sections.TryGetProperty("[create random option]", out var _));
		if (clearRandomOptions)
		{
			array2.AsSpan(154, 21).Clear();
		}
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
		Cn110ArmoryCosts.Payment? payment = null;
		Cn115EquipmentCosts.Plan plan;
		try
		{
			if (BulkPayments != null) payment = BulkPayments.QuoteSelected(character, readOnlyList, dictionary);
            plan = payment?.Bag ?? new Cn115EquipmentCosts(store, delivery, options).Quote(character, readOnlyList, dictionary);
		}
		catch (InvalidDataException ex)
		{
			throw new MaterialShortage(ex.Message);
		}
		byte[] response = EquipmentUpgradeCn115.Success(request.Slot, value);
		return new Outcome(store.EnhanceOnce(character.AccountId, character.Id, key, array, inventoryItemRecord, array2, plan.Materials, plan.Gold, plan.GoldCost, plan.Shared, response, value, accountGold: plan.AccountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity, sacrosanctAccountLimit: isLimited ? catalog.AccountLimit : null, allowedStateByteRanges: clearRandomOptions ? ItemIdAndRandomOptionRanges : ItemIdOnlyRanges) ?? throw new InvalidDataException("Upgrade target, limit or materials changed before commit"), request.Space == 3, inventoryItemRecord.Item, value);
	}
}
