using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OptionSystems(SqliteInventoryStore store, PvfContentStore stackables, Cn115Inventory inventory, PvfEquipmentOptions options, PvfOptionSystemsCatalog rules, TimeProvider? time = null, Cn115BootstrapOptions? wire = null)
{
	private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();

	private InventoryItemRecord Equipment(CharacterRecord character, IReadOnlyList<InventoryItemRecord> rows, ItemAddress address, uint id)
	{
		InventoryItemRecord inventoryItemRecord = rows.SingleOrDefault((InventoryItemRecord i) => i.Address == address) ?? throw new InvalidDataException("Missing owned equipment");
		if (inventoryItemRecord.Item == id && inventoryItemRecord.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == id && inventoryItemRecord.Sockets.Length == 0 && inventoryItemRecord.Auxiliary.Length == 0 && inventory.CanPlace(character, inventoryItemRecord, address) && !Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, Now, inventory.ItemsNeverExpire))
		{
			PvfContentRecord pvfContentRecord = inventory.Equipment(id);
			if ((object)pvfContentRecord != null && rules.Limit(pvfContentRecord, options.HasOptions(id)) != 0L)
			{
				return inventoryItemRecord;
			}
		}
		throw new InvalidDataException("Ineligible option-system equipment");
	}

	private Cn115EquipmentPayment.Plan Pay(CharacterRecord character, IReadOnlyList<InventoryItemRecord> rows, IReadOnlyDictionary<uint, uint> costs, short ticketSlot = 0, uint[]? tickets = null)
	{
		InventoryItemRecord inventoryItemRecord = null;
		if (ticketSlot > 0)
		{
			inventoryItemRecord = rows.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, ticketSlot));
			if ((object)inventoryItemRecord == null || tickets == null || !tickets.Contains(inventoryItemRecord.Item))
			{
				throw new InvalidDataException("Invalid option-system coupon");
			}
			costs = new Dictionary<uint, uint> { [inventoryItemRecord.Item] = 1u };
		}
		return Cn115EquipmentPayment.Quote(store, character, stackables, rows, costs, inventory.ItemsNeverExpire, Now, inventoryItemRecord);
	}

	private InventoryUseResult Commit(CharacterRecord character, string key, byte[] identity, InventoryItemRecord target, byte[]? after, Cn115EquipmentPayment.Plan payment, byte[] response, IReadOnlyList<EquipmentReplacement>? replacements = null, IReadOnlyList<OptionCollectionChange>? collection = null)
	{
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, after, payment.Materials, payment.GoldBefore, payment.GoldCost, payment.Shared, response, null, null, null, replacements, null, collection) ?? throw new InvalidDataException("Equipment, materials or balances changed before commit");
	}

	public InventoryUseResult Grow(CharacterRecord character, string key, byte[] identity)
	{
		OptionGrowthCn115.Request request = OptionGrowthCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> rows = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = Equipment(character, rows, new ItemAddress(request.Space, request.Slot), request.Item);
		ulong num = rules.Limit(inventory.Equipment(inventoryItemRecord.Item), options.HasOptions(inventoryItemRecord.Item));
		ulong num2 = EquipmentOptionStateCn115.Experience(inventoryItemRecord.State);
		if (num2 >= num)
		{
			throw new InvalidDataException("Equipment option growth is already capped");
		}
		(ulong, Dictionary<uint, uint>) tuple = rules.GrowthQuote(request.Counts);
		ulong experience = Math.Min(num, checked(num2 + tuple.Item1));
		return Commit(character, key, identity, inventoryItemRecord, EquipmentOptionStateCn115.WithExperience(inventoryItemRecord.State, experience), Pay(character, rows, tuple.Item2, 0), OptionGrowthCn115.Success(0, wire?.OptionGrowthResultFlag ?? 0));
	}

	public InventoryUseResult Transfer(CharacterRecord character, string key, byte[] identity)
	{
		OptionTransferCn115.Request r = OptionTransferCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> rows = store.List(character.AccountId, character.Id);
		InventoryItemRecord target = Equipment(character, rows, new ItemAddress(r.Space, r.Slot), r.Item);
		inventory.TrainingRestrictions?.RequireAllowed(target, "restrict transmit option");
		byte b = (byte)(1 << (int)r.Index);
		int part;
		if (options.IsCustom(target.Item))
		{
			byte b2 = EquipmentOptionStateCn115.TransferMask(target.State);
			if (b2 == 0 || b2 == b)
			{
				options.ValidateSaved(target.Item, target.State);
				part = PvfOptionCollectionCatalog.Part(inventory.Equipment(target.Item));
				if (r.CollectionOption != 0)
				{
					CollectedOption collectedOption = store.OptionCollection(character.AccountId, character.Id).SingleOrDefault((CollectedOption c) => c.Part == part && c.Option == r.CollectionOption);
					if ((object)collectedOption == null || collectedOption.Count == 0)
					{
						throw new InvalidDataException("Collection option is not owned");
					}
					return Commit(character, key, identity, target, ReplaceChoice(r.CollectionOption, EquipmentOptionStateCn115.Experience(target.State)), Pay(character, rows, rules.TransferCosts, r.TicketSlot, rules.TransferTickets), OptionTransferCn115.Success(level: false, 0), null, new global::_003C_003Ez__ReadOnlySingleElementList<OptionCollectionChange>(new OptionCollectionChange(part, r.CollectionOption, collectedOption.Count, -1, rules.Collection.Maximum)));
				}
				InventoryItemRecord inventoryItemRecord = Equipment(character, rows, new ItemAddress(0, r.SourceSlot), r.SourceItem);
				inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord, "restrict transmit option");
				PvfEquipmentRules.Rule rule = inventory.Rule(target.Item);
				PvfEquipmentRules.Rule rule2 = inventory.Rule(inventoryItemRecord.Item);
				if (inventoryItemRecord.Instance != target.Instance)
				{
					byte[] fusion = inventoryItemRecord.Fusion;
					if ((fusion == null || fusion.Length <= 0) && EquipmentFusionCn115.StoneId(inventoryItemRecord.State) == 0 && options.IsCustom(inventoryItemRecord.Item) && !(rule.Type != rule2.Type) && rule.MinimumLevel == rule2.MinimumLevel)
					{
						options.ValidateSaved(inventoryItemRecord.Item, inventoryItemRecord.State);
						ushort choice = BinaryPrimitives.ReadUInt16LittleEndian(inventoryItemRecord.State.AsSpan(154 + r.SourceIndex * 2));
						ulong num = Math.Max(EquipmentOptionStateCn115.Experience(target.State), EquipmentOptionStateCn115.Experience(inventoryItemRecord.State));
						if (num > rules.Limit(inventory.Equipment(target.Item), hasOptions: true))
						{
							throw new InvalidDataException("Invalid saved growth experience");
						}
						byte[] after = ReplaceChoice(choice, num);
						return Commit(character, key, identity, inventoryItemRecord, null, Pay(character, rows, rules.TransferCosts, r.TicketSlot, rules.TransferTickets), OptionTransferCn115.Success(level: false, 0), new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentReplacement>(new EquipmentReplacement(target, after)));
					}
				}
				throw new InvalidDataException("Incompatible source custom equipment");
			}
		}
		throw new InvalidDataException("This equipment permits transfer at another option position");
		byte[] ReplaceChoice(ushort num2, ulong experience)
		{
			if (!rules.Collection.Allows(part, num2) || Enumerable.Range(0, 4).Any((int i) => BinaryPrimitives.ReadUInt16LittleEndian(target.State.AsSpan(154 + i * 2)) == num2))
			{
				throw new InvalidDataException("Duplicate or incompatible transfer option");
			}
			return EquipmentOptionStateCn115.WithTransfer(target.State, r.Index, num2, experience);
		}
	}

	public InventoryUseResult TransferLevel(CharacterRecord character, string key, byte[] identity)
	{
		OptionTransferCn115.LevelRequest levelRequest = OptionTransferCn115.ParseLevel(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> rows = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = Equipment(character, rows, new ItemAddress(levelRequest.Space, levelRequest.Slot), levelRequest.Item);
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord, "restrict transmit option");
		InventoryItemRecord inventoryItemRecord2 = Equipment(character, rows, new ItemAddress(0, levelRequest.SourceSlot), levelRequest.SourceItem);
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, "restrict transmit option");
		PvfEquipmentRules.Rule rule = inventory.Rule(inventoryItemRecord.Item);
		PvfEquipmentRules.Rule rule2 = inventory.Rule(inventoryItemRecord2.Item);
		ulong num = EquipmentOptionStateCn115.Experience(inventoryItemRecord.State);
		ulong num2 = EquipmentOptionStateCn115.Experience(inventoryItemRecord2.State);
		if (inventoryItemRecord.Instance == inventoryItemRecord2.Instance || rule.Type != rule2.Type || rule.MinimumLevel != rule2.MinimumLevel || num2 <= num || num2 > rules.Limit(inventory.Equipment(inventoryItemRecord.Item), hasOptions: true))
		{
			throw new InvalidDataException("Incompatible level-transfer source or experience");
		}
		return Commit(character, key, identity, inventoryItemRecord, EquipmentOptionStateCn115.WithExperience(inventoryItemRecord.State, num2), Pay(character, rows, rules.LevelTransferCosts(rule2.MinimumLevel, rule.MinimumLevel), levelRequest.TicketSlot, rules.LevelTickets), OptionTransferCn115.Success(level: true, wire?.OptionLevelTransferResultFlag ?? 0), new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentReplacement>(new EquipmentReplacement(inventoryItemRecord2, EquipmentOptionStateCn115.WithExperience(inventoryItemRecord2.State, 0uL))));
	}
}
