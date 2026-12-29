using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SoleEquipment(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfSoleEquipmentCatalog catalog, Func<int, int, int>? random = null)
{
    public Cn115Storage? PrecisionStorage(CharacterRecord character) => inventory.EquipmentVault is { } vault &&
        (options.ArmoryUseVaultMaterials || options.PermitSelectedVaultMaterials && vault.Enabled(character)) ? vault.Storage : null;

	public InventoryUseResult Execute(CharacterRecord character, ushort op, string key, byte[] identity)
	{
		if ((uint)(op - 2289) > 1u)
		{
			throw new InvalidDataException("Unknown sole operation");
		}
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = null;
		byte[] array = null;
		CashShopDelivery[] array2 = Array.Empty<CashShopDelivery>();
		IReadOnlyDictionary<uint, long> costs;
		if (op == 2289)
		{
			SoleEquipmentCn115.QualityRequest request = SoleEquipmentCn115.ParseQuality(identity);
			bool flag = request.MaterialGroup < 0;
			if (!flag)
			{
				byte space = request.Space;
				bool flag2 = ((space == 0 || space == 3) ? true : false);
				flag = !flag2;
			}
			if (flag || request.Slot < 0)
			{
				throw new InvalidDataException("Unsupported sole precision payment or address");
			}
			inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.Space, request.Slot)) ?? throw new InvalidDataException("Missing owned sole equipment");
			byte b = SoleEquipmentCn115.Quality(inventoryItemRecord.State);
			// As with awakening, a sorting lock does not prevent an in-place change.
			if (BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item
				|| (object)inventory.Rule(inventoryItemRecord.Item) == null
				|| inventoryItemRecord.State[13] != 0
				|| inventoryItemRecord.State[109] != 0
				|| Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Invalid, locked, sealed or expired sole equipment");
			}
			PvfSoleEquipmentCatalog.Rule rule = catalog.Find(inventoryItemRecord.Item) ?? throw new InvalidDataException("Not a PVF sole equipment");
			if (b >= rule.Maximum)
			{
				throw new InvalidDataException("Sole precision already at maximum");
			}
			costs = rule.QualityCosts.GetValueOrDefault(request.MaterialGroup) ?? throw new InvalidDataException("Missing PVF sole quality payment group");
			int num = (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(5, 21);
			if ((num < 5 || num > 20) ? true : false)
			{
				throw new InvalidDataException("Invalid local sole precision roll");
			}
			array = SoleEquipmentCn115.WithQuality(inventoryItemRecord.State, checked((byte)Math.Min(rule.Maximum, b + num)));
		}
		else
		{
			SoleEquipmentCn115.CreateRequest createRequest = SoleEquipmentCn115.ParseCreate(identity);
			costs = (catalog.Find(createRequest.Item) ?? throw new InvalidDataException("Missing PVF sole creation recipe")).CreateCosts.GetValueOrDefault(createRequest.MaterialGroup) ?? throw new InvalidDataException("Missing PVF sole creation payment group");
			if ((object)inventory.Rule(createRequest.Item) == null)
			{
				throw new InvalidDataException("Missing sole equipment definition");
			}
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(readOnlyList, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((createRequest.Item, 1u))) ?? throw new InvalidDataException("Sole equipment does not fit the bag");
			if (plan.Updates.Length != 0 || plan.NewItems.Length != 1)
			{
				throw new InvalidDataException("Sole creation must grant one instance");
			}
			array2 = plan.NewItems;
		}
		var payment = op == SoleEquipmentCn115.QualityOpCode && PrecisionStorage(character) is { } vault
            ? new Cn110ArmoryCosts(store, delivery, options, vault).Quote(character, readOnlyList, costs, allowAccountGold: false)
            : null;
        Cn115EquipmentCosts.Plan plan2 = payment?.Bag ?? new Cn115EquipmentCosts(store, delivery, options).Quote(character, readOnlyList, costs);
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		InventoryItemRecord target = inventoryItemRecord;
		byte[] replacement = array;
		EquipmentMaterialConsumption[] materials = plan2.Materials;
		uint gold = plan2.Gold;
		uint goldCost = plan2.GoldCost;
		EquipmentSharedConsumption[] shared = plan2.Shared;
		byte[] response = SoleEquipmentCn115.Result(success: true, 0);
		IReadOnlyList<CashShopDelivery> deliveries = array2;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, target, replacement, materials, gold, goldCost, shared, response, null, null, deliveries, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Sole equipment or materials changed before commit");
	}
}
