using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115PrimerTransform(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options)
{
	internal sealed record MissingSource(short Slot, uint Item, uint ArmoryStock, uint ArmoryUsed, int BagAvailable, int BagTotal, int WornCount);

	public Cn110EquipmentBulkPayments? BulkPayments { get; init; }
	public PvfEquipment115? AwakeningCatalog { get; init; }
	public InventoryUseResult Transform(CharacterRecord character, string key, byte[] identity)
	{
		return Transform(character, key, identity, out _);
	}
	public InventoryUseResult Transform(CharacterRecord character, string key, byte[] identity, out bool mailed)
	{
		return Transform(character, key, identity, out mailed, null);
	}
	public InventoryUseResult Transform(CharacterRecord character, string key, byte[] identity, out bool mailed, Action<string, TimeSpan>? phase)
	{
		mailed = false;
		long phaseAt = Stopwatch.GetTimestamp();
		void Phase(string name)
		{
			if (phase == null) return;
			long now = Stopwatch.GetTimestamp();
			phase(name, Stopwatch.GetElapsedTime(phaseAt, now));
			phaseAt = now;
		}
		PrimerTransformCn115.Request request = PrimerTransformCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (character.Level < 115 || request.SingleWindow > 1)
		{
			throw new InvalidDataException("Invalid oath exchange character/window");
		}
		Phase("lookup");
		inventory.Armory.Initialize(character);
		PvfEquipmentArmory catalog = inventory.Armory.Catalog;
		Dictionary<uint, uint> stock = store.Armory(character.AccountId, character.Id).ToDictionary((ArmoryItemRecord r) => r.Item, (ArmoryItemRecord r) => r.Quantity);
		IReadOnlyList<InventoryItemRecord> ownedList = store.List(character.AccountId, character.Id);
		Dictionary<ItemAddress, InventoryItemRecord> owned = ownedList.ToDictionary((InventoryItemRecord r) => r.Address);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Phase("armory-init");

		// Stage 1: validate every non-empty row (slot 49 + 38..48) and collect participating rows.
		// Empty rows are excluded and their equipped items can never be pulled away by another slot.
		List<Cn110EquipmentWave2.ActivePrimerRow> activeRowList = new List<Cn110EquipmentWave2.ActivePrimerRow>(12);
		Dictionary<short, Cn110EquipmentWave2.ActivePrimerRow> activeRows = new Dictionary<short, Cn110EquipmentWave2.ActivePrimerRow>(12);
		foreach (var (dstSlot, entry) in new (short Slot, PrimerTransformCn115.Entry Entry)[1] { (PrimerTransformCn115.OathSlot, request.Oath) }
			.Concat(request.Crystals.Select((PrimerTransformCn115.Entry entry, int index) => (Slot: PrimerTransformCn115.CrystalSlot(index), Entry: entry)))
			.Where(((short Slot, PrimerTransformCn115.Entry Entry) r) => !r.Entry.Empty))
		{
			PvfContentRecord definition = inventory.Equipment(entry.Item) ?? throw new InvalidDataException("Missing oath/crystal definition");
			PvfEquipmentRules.Rule rule = inventory.Rule(entry.Item) ?? throw new InvalidDataException("Invalid oath/crystal rules");
			if (rule.Type != ((dstSlot == PrimerTransformCn115.OathSlot) ? "[oath]" : "[primer]") || rule.MinimumLevel != 115 || !catalog.Contains(entry.Item))
			{
				throw new InvalidDataException("Item does not match the current oath/crystal row");
			}
			if (!Cn115EquipmentSlots.PrimerFits(dstSlot, rule.Type, PvfNpcShopCatalog.Scalar(definition, "[rarity]")))
			{
				throw new InvalidDataException("Crystal rarity does not fit the current CN slot");
			}
			var activeRow = new Cn110EquipmentWave2.ActivePrimerRow(dstSlot, entry, definition, rule);
			activeRowList.Add(activeRow);
			activeRows[dstSlot] = activeRow;
		}
		Phase("validate");

		HashSet<long> claimed = new HashSet<long>();
		Dictionary<uint, uint> armoryUsed = new Dictionary<uint, uint>();
		Dictionary<uint, long> materialCosts = new Dictionary<uint, long>();
		List<EquipmentRelocation> relocations = new List<EquipmentRelocation>();
		List<CashShopDelivery> deliveries = new List<CashShopDelivery>();
		List<EquipmentReplacement> replacements = new List<EquipmentReplacement>();
		List<MailAttachment> mailAttachments = new List<MailAttachment>();
		Dictionary<short, int> deliveryIndexBySlot = new Dictionary<short, int>();
		Dictionary<short, int> relocationIndexBySlot = new Dictionary<short, int>();
		Dictionary<long, byte[]> returnedStateOverrides = new Dictionary<long, byte[]>();
		Dictionary<uint, long> tuneRefundRewards = new Dictionary<uint, long>();
		HashSet<ItemAddress> reserved = ownedList.Select((InventoryItemRecord i) => i.Address).ToHashSet();
		Dictionary<short, ItemAddress> preferredReturnBagSlot = new Dictionary<short, ItemAddress>();

		// Stage 2: resolve explicit worn-to-worn crystal move graph (pure cycles and open directed chains).
		HashSet<short> assignedDestinations = Cn110EquipmentWave2.PlanWornPrimerMoves(
			activeRows,
			character,
			inventory,
			owned,
			now,
			options.LocalPermanentItems,
			(PvfEquipmentRules.Rule r) => Eligible(character, r),
			claimed,
			relocations);
		for (int stage2Idx = 0; stage2Idx < relocations.Count; stage2Idx++)
		{
			relocationIndexBySlot[relocations[stage2Idx].Destination.Slot] = stage2Idx;
		}
		Phase("plan-moves");

		// Stage 3: order-independent global allocation across all remaining changing destinations.
		List<Cn110EquipmentWave2.ActivePrimerRow> pendingTargets = new List<Cn110EquipmentWave2.ActivePrimerRow>();
		HashSet<short> pendingSlots = new HashSet<short>();
		foreach (Cn110EquipmentWave2.ActivePrimerRow row in activeRowList)
		{
			if (assignedDestinations.Contains(row.Slot))
			{
				continue;
			}
			InventoryItemRecord? worn = owned.GetValueOrDefault(new ItemAddress(3, row.Slot));
			if (worn?.Item == row.Entry.Item)
			{
				continue;
			}
			pendingTargets.Add(row);
			pendingSlots.Add(row.Slot);
		}

		// Collect every displaced worn item from all changing slots upfront regardless of slot order.
		List<InventoryItemRecord> displacedOld = new List<InventoryItemRecord>();
		foreach (Cn110EquipmentWave2.ActivePrimerRow row in activeRowList)
		{
			if (!pendingSlots.Contains(row.Slot) && !assignedDestinations.Contains(row.Slot))
			{
				continue;
			}
			if (owned.TryGetValue(new ItemAddress(3, row.Slot), out InventoryItemRecord? worn) && !claimed.Contains(worn.Instance))
			{
				displacedOld.Add(worn);
			}
		}

		bool IsBagPrimerSlot(short slot) => slot >= 3 && slot <= options.EquipmentBagLastSlot;

		foreach (Cn110EquipmentWave2.ActivePrimerRow row in pendingTargets)
		{
			short dst = row.Slot;
			PrimerTransformCn115.Entry entry = row.Entry;
			ItemAddress targetAddress = new ItemAddress(3, dst);
			if (!Eligible(character, row.Rule))
			{
				throw new InvalidDataException("Character cannot equip the selected oath/crystal");
			}

			// Priority 1: reuse a displaced worn primer from another changing crystal slot (no armory stock or payment cost).
			if (dst >= PrimerTransformCn115.CrystalFirstSlot && dst < PrimerTransformCn115.CrystalFirstSlot + PrimerTransformCn115.CrystalCount)
			{
				InventoryItemRecord? reusable = (from c in displacedOld
					where c.Item == entry.Item
						&& c.Address.Space == 3
						&& c.Address.Slot >= PrimerTransformCn115.CrystalFirstSlot
						&& c.Address.Slot < PrimerTransformCn115.CrystalFirstSlot + PrimerTransformCn115.CrystalCount
						&& c.Address.Slot != dst
						&& !claimed.Contains(c.Instance)
						&& Cn110EquipmentWave2.IsUsablePrimerInstance(c, now, options.LocalPermanentItems)
						&& inventory.CanPlace(character, c, targetAddress)
					orderby (c.Address == new ItemAddress(entry.Space, entry.Slot)) ? 0 : 1, c.Address.Slot
					select c).FirstOrDefault();
				if (reusable != null)
				{
					claimed.Add(reusable.Instance);
					relocationIndexBySlot[dst] = relocations.Count;
					relocations.Add(new EquipmentRelocation(reusable, targetAddress));
					continue;
				}
			}

			PvfEquipment115.Material[] cost = catalog.TransformCost(row.Definition, request.MaterialGroup)
				?? throw new InvalidDataException("No current PVF oath/crystal payment group");

			// Honor explicit client-selected bag source (entry.Space == 0) before consuming armory stock.
			InventoryItemRecord? explicitBagItem = entry.Space == 0 && IsBagPrimerSlot(entry.Slot)
				? ownedList.FirstOrDefault((InventoryItemRecord i) =>
					i.Item == entry.Item
					&& i.Address == new ItemAddress(0, entry.Slot)
					&& !claimed.Contains(i.Instance)
					&& Cn110EquipmentWave2.IsUsablePrimerInstance(i, now, options.LocalPermanentItems)
					&& inventory.CanPlace(character, i, targetAddress))
				: null;

			if (explicitBagItem != null)
			{
				claimed.Add(explicitBagItem.Instance);
				relocationIndexBySlot[dst] = relocations.Count;
				relocations.Add(new EquipmentRelocation(explicitBagItem, targetAddress));
				reserved.Remove(explicitBagItem.Address);
				if (explicitBagItem.Address.Slot >= 9)
				{
					preferredReturnBagSlot[dst] = explicitBagItem.Address;
				}
			}
			// Priority 2: extract from character armory stock.
			else if (stock.GetValueOrDefault(entry.Item) > armoryUsed.GetValueOrDefault(entry.Item))
			{
				byte[] state = Cn110EquipmentWave2.MarkArmory(inventory.NewItemState(entry.Item, 999999995u));
				BinaryPrimitives.WriteInt16LittleEndian(state.AsSpan(0, 2), dst);
				armoryUsed[entry.Item] = checked(armoryUsed.GetValueOrDefault(entry.Item) + 1);
				deliveryIndexBySlot[dst] = deliveries.Count;
				deliveries.Add(new CashShopDelivery(entry.Item, targetAddress, state, Array.Empty<byte>(), Array.Empty<byte>()));
			}
			else
			{
				// Priority 3: pull an eligible instance from equipment bag slots 9..EquipmentBagLastSlot (or quickbar 3..8).
				InventoryItemRecord? bagItem = (from i in ownedList
					where i.Item == entry.Item
						&& i.Address.Space == 0
						&& IsBagPrimerSlot(i.Address.Slot)
						&& !claimed.Contains(i.Instance)
						&& Cn110EquipmentWave2.IsUsablePrimerInstance(i, now, options.LocalPermanentItems)
						&& inventory.CanPlace(character, i, targetAddress)
					orderby (i.Address == new ItemAddress(entry.Space, entry.Slot)) ? 0 : 1,
						(i.Address.Slot >= 9) ? 0 : 1,
						i.Address.Slot
					select i).FirstOrDefault();
				if ((object)bagItem == null)
				{
					uint armoryStock = stock.GetValueOrDefault(entry.Item);
					uint usedCount = armoryUsed.GetValueOrDefault(entry.Item);
					int bagTotal = ownedList.Count((InventoryItemRecord i) => i.Item == entry.Item && i.Address.Space == 0 && IsBagPrimerSlot(i.Address.Slot));
					int wornCount = ownedList.Count((InventoryItemRecord i) => i.Item == entry.Item && i.Address.Space == 3);
					InvalidDataException missing = new InvalidDataException($"No owned oath/crystal source (slot={dst} item={entry.Item} src={entry.Space}:{entry.Slot} armory={armoryStock} used={usedCount} bag=0/{bagTotal} worn={wornCount})");
					missing.Data[typeof(Cn115PrimerTransform)] = new MissingSource(dst, entry.Item, armoryStock, usedCount, 0, bagTotal, wornCount);
					throw missing;
				}
				claimed.Add(bagItem.Instance);
				relocationIndexBySlot[dst] = relocations.Count;
				relocations.Add(new EquipmentRelocation(bagItem, targetAddress));
				reserved.Remove(bagItem.Address);
				if (bagItem.Address.Slot >= 9)
				{
					preferredReturnBagSlot[dst] = bagItem.Address;
				}
			}

			foreach (PvfEquipment115.Material material in cost)
			{
				materialCosts[material.Item] = checked(materialCosts.GetValueOrDefault(material.Item) + material.Count);
			}
		}
		Phase("allocate");

		// Stage 3.5: transfer awakening tune level (state[197]) for same-rarity transform,
		// or refund cumulative awakening souls on cross-rarity transform (1.1.0 B18-01).
		PvfEquipment115? effectiveAwakening = AwakeningCatalog;
		foreach (Cn110EquipmentWave2.ActivePrimerRow row in activeRowList)
		{
			if (!pendingSlots.Contains(row.Slot) && !assignedDestinations.Contains(row.Slot))
			{
				continue;
			}
			if (!owned.TryGetValue(new ItemAddress(3, row.Slot), out InventoryItemRecord? oldWorn) || claimed.Contains(oldWorn.Instance))
			{
				continue;
			}
			byte oldTune = EquipmentAwakeningCn115.Level(oldWorn.State);
			if (oldTune == 0)
			{
				continue;
			}
			PvfContentRecord? oldDef = inventory.Equipment(oldWorn.Item);
			uint oldRarity = oldDef != null ? PvfNpcShopCatalog.Scalar(oldDef, "[rarity]") : uint.MaxValue;
			uint newRarity = PvfNpcShopCatalog.Scalar(row.Definition, "[rarity]");
			if (oldRarity != uint.MaxValue && oldRarity == newRarity)
			{
				if (deliveryIndexBySlot.TryGetValue(row.Slot, out int dIdx) && deliveries[dIdx].State[197] == 0)
				{
					byte[] tuned = deliveries[dIdx].State.ToArray();
					tuned[197] = oldTune;
					deliveries[dIdx] = deliveries[dIdx] with { State = tuned };
					byte[] clearedOld = oldWorn.State.ToArray();
					clearedOld[197] = 0;
					returnedStateOverrides[oldWorn.Instance] = clearedOld;
				}
				else if (relocationIndexBySlot.TryGetValue(row.Slot, out int rIdx))
				{
					byte[] baseState = relocations[rIdx].AfterState ?? relocations[rIdx].Before.State;
					if (baseState[197] == 0)
					{
						byte[] tuned = baseState.ToArray();
						tuned[197] = oldTune;
						relocations[rIdx] = relocations[rIdx] with { AfterState = tuned };
						byte[] clearedOld = oldWorn.State.ToArray();
						clearedOld[197] = 0;
						returnedStateOverrides[oldWorn.Instance] = clearedOld;
					}
				}
			}
			else
			{
				if (effectiveAwakening == null)
				{
					try { effectiveAwakening = PvfEquipment115.Default; }
					catch (InvalidOperationException) { effectiveAwakening = null; }
				}
				PvfEquipment115.AwakeningQuote? refundQuote = effectiveAwakening?.Quote(oldWorn.Item, oldTune, request.MaterialGroup)
					?? effectiveAwakening?.Quote(oldWorn.Item, oldTune, 1)
					?? effectiveAwakening?.Quote(oldWorn.Item, oldTune, 0)
					?? effectiveAwakening?.Quote(oldWorn.Item, oldTune, 2);
				if (refundQuote != null)
				{
					byte[] clearedOld = oldWorn.State.ToArray();
					clearedOld[197] = 0;
					returnedStateOverrides[oldWorn.Instance] = clearedOld;
					foreach (PvfEquipment115.Material m in refundQuote.Refund)
					{
						if (m.Item != 0 && m.Count > 0)
						{
							tuneRefundRewards[m.Item] = checked(tuneRefundRewards.GetValueOrDefault(m.Item) + m.Count);
						}
					}
				}
			}
		}
		Phase("awaken");

		// Stage 4: return every un-reused displaced worn item to the equipment bag,
		// overflowing cleanly to character mail when the equipment bag is full (1.1.0 B18-04).
		foreach (InventoryItemRecord old in displacedOld)
		{
			if (claimed.Contains(old.Instance))
			{
				continue;
			}
			if (preferredReturnBagSlot.TryGetValue(old.Address.Slot, out ItemAddress preferred) && !reserved.Contains(preferred))
			{
				claimed.Add(old.Instance);
				reserved.Add(preferred);
				relocations.Add(new EquipmentRelocation(old, preferred, returnedStateOverrides.GetValueOrDefault(old.Instance)));
			}
		}
		foreach (InventoryItemRecord old in displacedOld)
		{
			if (claimed.Contains(old.Instance))
			{
				continue;
			}
			ItemAddress freeSlot = (from s in Enumerable.Range(9, options.EquipmentBagLastSlot - 8)
				select new ItemAddress(0, (short)s)).FirstOrDefault((ItemAddress a) => !reserved.Contains(a), new ItemAddress(byte.MaxValue, 0));
			if (freeSlot.Space == byte.MaxValue)
			{
				claimed.Add(old.Instance);
				byte[] mailState = (returnedStateOverrides.GetValueOrDefault(old.Instance) ?? old.State).ToArray();
				BinaryPrimitives.WriteInt16LittleEndian(mailState.AsSpan(0, 2), 0);
				replacements.Add(new EquipmentReplacement(old, null));
				mailAttachments.Add(new MailAttachment(old.Item, 1u, mailState, old.Sockets, old.Auxiliary)
				{
					Fusion = old.Fusion,
					AvatarSuffix = old.AvatarSuffix
				});
				continue;
			}
			claimed.Add(old.Instance);
			reserved.Add(freeSlot);
			relocations.Add(new EquipmentRelocation(old, freeSlot, returnedStateOverrides.GetValueOrDefault(old.Instance)));
		}
		Phase("return-slots");

		byte[] response = PrimerTransformCn115.Result(success: true, 0, request, options.ArmoryTransformResultValue);
		if (relocations.Count == 0 && deliveries.Count == 0 && replacements.Count == 0)
		{
			Phase("commit");
			return new InventoryUseResult(Replayed: false, response);
		}
		// Offset overlapping cross-rarity awakening refunds against same-batch material costs
		// without driving materialCosts negative (keeps plan.Credits empty and avoids false shortages).
		foreach (uint refundKey in tuneRefundRewards.Keys.ToArray())
		{
			if (materialCosts.TryGetValue(refundKey, out long needed) && needed > 0)
			{
				long refund = tuneRefundRewards[refundKey];
				long offset = Math.Min(needed, refund);
				if (needed == offset)
				{
					materialCosts.Remove(refundKey);
				}
				else
				{
					materialCosts[refundKey] = needed - offset;
				}
				if (refund == offset)
				{
					tuneRefundRewards.Remove(refundKey);
				}
				else
				{
					tuneRefundRewards[refundKey] = refund - offset;
				}
			}
		}
		var payment = BulkPayments?.QuoteSelected(character, ownedList, materialCosts);
		Cn115EquipmentCosts.Plan plan = payment?.Bag ?? new Cn115EquipmentCosts(store, delivery, options).Quote(character, ownedList, materialCosts);
		if (plan.Credits.Length != 0)
		{
			throw new InvalidDataException("Unexpected oath exchange credit");
		}
		if (tuneRefundRewards.Count > 0)
		{
			(uint Item, uint Count)[] refundItems = tuneRefundRewards.Select((KeyValuePair<uint, long> kv) => (kv.Key, checked((uint)kv.Value))).ToArray();
			InventoryItemRecord[] postPaymentOwned = Cn110ArmoryCosts.AfterPayment(ownedList, plan.Materials);
			var refundPlan = delivery.Plan(postPaymentOwned, refundItems);
			HashSet<long> busyInstances = plan.Materials
				.Where((EquipmentMaterialConsumption m) => !SqliteAccountCommonItemStore.IsAccountSpace(m.Item.Address.Space))
				.Select((EquipmentMaterialConsumption m) => m.Item.Instance)
				.Concat(replacements.Select((EquipmentReplacement r) => r.Before.Instance))
				.Concat(relocations.Select((EquipmentRelocation r) => r.Before.Instance))
				.ToHashSet();
			HashSet<ItemAddress> busyAddresses = deliveries.Select((CashShopDelivery d) => d.Address)
				.Concat(relocations.Select((EquipmentRelocation r) => r.Destination))
				.ToHashSet();
			if (refundPlan != null
				&& !refundPlan.Updates.Any((InventoryStackUpdate u) => busyInstances.Contains(u.Before.Instance))
				&& !refundPlan.NewItems.Any((CashShopDelivery d) => busyAddresses.Contains(d.Address)))
			{
				deliveries.AddRange(refundPlan.NewItems);
				replacements.AddRange(refundPlan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)));
			}
			else
			{
				foreach (var (refundItem, refundCount) in refundItems)
				{
					Cn115StackGrantPlanner.Plan? mailSplit = delivery.Stackable(refundItem) != null
						? delivery.Plan(Array.Empty<InventoryItemRecord>(), [(refundItem, refundCount)], allowQuestItems: true)
						: null;
					if (mailSplit != null && mailSplit.NewItems.Length > 0)
					{
						foreach (CashShopDelivery part in mailSplit.NewItems)
						{
							byte[] partState = part.State.ToArray();
							BinaryPrimitives.WriteInt16LittleEndian(partState.AsSpan(0, 2), 0);
							mailAttachments.Add(new MailAttachment(
								part.Item,
								BinaryPrimitives.ReadUInt32LittleEndian(partState.AsSpan(6)),
								partState,
								part.Sockets,
								part.Auxiliary));
						}
					}
					else
					{
						byte[] refundState = new byte[212];
						BinaryPrimitives.WriteUInt32LittleEndian(refundState.AsSpan(2), refundItem);
						BinaryPrimitives.WriteUInt32LittleEndian(refundState.AsSpan(6), refundCount);
						mailAttachments.Add(new MailAttachment(refundItem, refundCount, refundState, Array.Empty<byte>(), Array.Empty<byte>()));
					}
				}
			}
		}
		Phase("payment-quote");
		long nowUnix = now.ToUnixTimeSeconds();
		Guid mailReq = new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"primer-transform:{character.AccountId}:{character.Id}:{key}")).AsSpan(0, 16));
		SpecialDungeonMail? overflowMail = mailAttachments.Count > 0
			? new SpecialDungeonMail(mailReq, "誓约变换返还", nowUnix, checked(nowUnix + 30L * 86400), mailAttachments.ToArray())
			: null;
		mailed = overflowMail != null;
		ArmoryChange[] armoryChanges = armoryUsed.Select((KeyValuePair<uint, uint> r) => new ArmoryChange(r.Key, stock[r.Key], -checked((int)r.Value), catalog.Maximum(inventory.Equipment(r.Key)), r.Value)).ToArray();
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint gold = plan.Gold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		InventoryUseResult result = sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, gold, goldCost, shared, response, null, null, deliveries, replacements, armoryChanges, null, null, null, relocations, null, accountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity, mail: overflowMail) ?? throw new InvalidDataException("Oath/crystal ownership or payment changed");
		Phase("commit");
		return result;
	}

	private bool Eligible(CharacterRecord character, PvfEquipmentRules.Rule rule)
	{
		string text = inventory.JobToken(character);
		if (text != null)
		{
			return PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, text, rule.Type);
		}
		return false;
	}
}
