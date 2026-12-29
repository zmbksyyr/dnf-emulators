using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentInheritance(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, PvfEquipmentInheritance catalog, Cn115Inventory inventory, TimeProvider? clock = null)
{
	public Cn110EquipmentBulkPayments? BulkPayments { get; init; }
	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentInheritCn115.Request request = EquipmentInheritCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (request.Mode != 0 || request.Entries.Any((EquipmentInheritCn115.Entry e) => e.Variant != 0))
		{
			throw new InvalidDataException("This inheritance context uses another client workflow");
		}
		DateTimeOffset now = (clock ?? TimeProvider.System).GetUtcNow();
		IReadOnlyList<InventoryItemRecord> items = store.List(character.AccountId, character.Id);
		HashSet<long> used = new HashSet<long>();
		List<EquipmentReplacement> list = new List<EquipmentReplacement>();
		Dictionary<uint, uint> dictionary = Cn110InheritancePricing.BatchCosts(catalog, request.Entries.Select(e => e.CostItem));
		EquipmentInheritCn115.Entry[] entries = request.Entries;
		foreach (EquipmentInheritCn115.Entry entry in entries)
		{
			InventoryItemRecord inventoryItemRecord = Owned(entry.A);
			InventoryItemRecord inventoryItemRecord2 = Owned(entry.B);
			catalog.RequirePair(equipment.FindEquipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing inheritance equipment PVF"), equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing inheritance equipment PVF"));
			EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord.State);
			byte b = EquipmentForgingCn115.Read(inventoryItemRecord.State);
			if (state.Reinforcement == 0 && state.Card == 0 && state.AmplifyType == 0 && b == 0)
			{
				throw new InvalidDataException("Material equipment has no transferable enhancement");
			}
			byte[] state2 = EquipmentInheritanceStateCn115.Exchange(inventoryItemRecord.State, inventoryItemRecord2.State);
			byte[] state3 = EquipmentInheritanceStateCn115.Exchange(inventoryItemRecord2.State, inventoryItemRecord.State);
			InventoryItemRecord inventoryItemRecord3 = Cn115EquipmentFusion.Attached(inventoryItemRecord);
			InventoryItemRecord inventoryItemRecord4 = Cn115EquipmentFusion.Attached(inventoryItemRecord2);
			if ((object)inventoryItemRecord3 != null)
			{
				Cn115EquipmentFusion.RequireCompatible(inventory, inventoryItemRecord2, inventoryItemRecord3);
			}
			if ((object)inventoryItemRecord4 != null)
			{
				Cn115EquipmentFusion.RequireCompatible(inventory, inventoryItemRecord, inventoryItemRecord4);
			}
			state2 = EquipmentFusionCn115.WithStone(state2, inventoryItemRecord4?.Item ?? 0);
			state3 = EquipmentFusionCn115.WithStone(state3, inventoryItemRecord3?.Item ?? 0);
			list.Add(new EquipmentReplacement(inventoryItemRecord, state2)
			{
				Fusion = (inventoryItemRecord2.Fusion ?? Array.Empty<byte>())
			});
			list.Add(new EquipmentReplacement(inventoryItemRecord2, state3)
			{
				Fusion = (inventoryItemRecord.Fusion ?? Array.Empty<byte>())
			});
			// Payment alternatives were validated and aggregated for the full batch above.
		}
		var bulk = BulkPayments;
        var payment = bulk?.QuoteSelected(character, items, dictionary.ToDictionary(c => c.Key, c => (long)c.Value));
        Cn115EquipmentPayment.Plan plan = payment != null
            ? new(payment.Bag.Gold, payment.Bag.GoldCost, payment.Bag.Materials, payment.Bag.Shared)
            : Cn115EquipmentPayment.Quote(store, character, stackables, items, dictionary, inventory.ItemsNeverExpire, now);
		byte[] response = EquipmentInheritCn115.Success(request.Entries.Select((EquipmentInheritCn115.Entry e) => new EquipmentInheritCn115.ResultItem(e.Index, e.B)).ToArray(), 0u, 0);
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint goldBefore = plan.GoldBefore;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		IReadOnlyList<EquipmentReplacement> replacements = list;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, goldBefore, goldCost, shared, response, null, null, null, replacements, accountGold: payment?.Bag.AccountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: bulk?.Capacity ?? 24) ?? throw new InvalidDataException("Inheritance equipment or payment changed before commit");
		InventoryItemRecord Owned(EquipmentInheritCn115.Item selection)
		{
			byte space = selection.Space;
			bool flag = ((space == 0 || space == 3) ? true : false);
			if (!flag || selection.Slot < 0)
			{
				throw new InvalidDataException("Invalid inheritance address");
			}
			InventoryItemRecord inventoryItemRecord5 = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(selection.Space, selection.Slot) && i.Item == selection.Template) ?? throw new InvalidDataException("Inheritance equipment is no longer in its owned slot");
			if (!used.Add(inventoryItemRecord5.Instance) || !inventory.CanPlace(character, inventoryItemRecord5, inventoryItemRecord5.Address) || Cn115ItemExpiration.IsExpired(inventoryItemRecord5.State, null, now, inventory.ItemsNeverExpire))
			{
				throw new InvalidDataException("Duplicate, invalid or expired inheritance equipment");
			}
			if (EquipmentEnhancementCn115.Read(inventoryItemRecord5.State).AmplifyType > 4)
			{
				throw new InvalidDataException("Corrupted or invalid amplification state");
			}
			inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord5, "restrict transmit option");
			if (inventoryItemRecord5.State[13] != 0 || inventoryItemRecord5.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord5.State))
			{
				throw new InvalidDataException("Sealed or locked equipment cannot inherit");
			}
			return inventoryItemRecord5;
		}
	}
}
