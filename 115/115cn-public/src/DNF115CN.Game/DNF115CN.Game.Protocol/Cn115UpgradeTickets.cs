using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115UpgradeTickets(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, Func<int, int>? random = null, PvfPortableAmplification? portable = null, TimeProvider? time = null, PvfPortableReinforcement? reinforcement = null, PvfPaidUpgrade? paid = null)
{
	private sealed record Protection(InventoryItemRecord Item, byte Floor, bool Super);

	private sealed record DestructionPlan(CashShopDelivery[] NewItems, EquipmentReplacement[] Updates, UpgradeTicketCn115.DestructionReward[] Rewards);

	private static readonly HashSet<string> SupportedSections = new HashSet<string>
	{
		"[equipment reinforcement ticket]", "[equipment amplify reinforcement ticket]", "[check usable itemlevel]", "[reinforcement usable item list]", "[possible equipment part]", "[unused rarity]", "[action usable place]", "[trade limit]", "[trade only auction]", "[fatiguetime monthly delete]",
		"[icon marks]", "[need material]", "[impossible contents]", "[item category]", "[purchase limit]", "[hide booster info]", "[name2]", "[open confirm ui path]", "[open confirm input message]", "[explain alpha]",
		"[mileage item version]"
	};

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		UpgradeTicketCn115.Request r = UpgradeTicketCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		bool flag = r.Mode > 1;
		if (!flag)
		{
			byte targetSpace = r.TargetSpace;
			bool flag2 = ((targetSpace == 0 || targetSpace == 3) ? true : false);
			flag = !flag2;
		}
		if (flag || r.SourceSpace != 0 || r.SourceSlot < 0 || r.TargetSlot < 0 || r.ProtectionSlot < -1)
		{
			throw new InvalidDataException("Unsupported upgrade ticket positions or protection");
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot));
		InventoryItemRecord inventoryItemRecord2 = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(r.TargetSpace, r.TargetSlot)) ?? throw new InvalidDataException("Missing owned target");
		if (inventoryItemRecord2.Item != r.TargetItem)
		{
			throw new InvalidDataException("Upgrade target identity mismatch");
		}
		inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, (r.Mode == 1) ? "restrict amplify" : "restrict upgrade");
		int num = r.SourceSlot - 363;
		uint num2 = inventoryItemRecord?.Item ?? ((num >= 0 && num < SqliteAccountMaterialStore.ItemIds.Count) ? SqliteAccountMaterialStore.ItemIds[num] : 0);
		PvfPaidUpgrade? pvfPaidUpgrade = paid;
		if (pvfPaidUpgrade != null && pvfPaidUpgrade.IsMaterial(r.Mode, num2, r.Safe))
		{
			return UsePaid(character, key, identity, r, readOnlyList, inventoryItemRecord, num2, inventoryItemRecord2);
		}
		if (r.Safe)
		{
			throw new InvalidDataException("Safe upgrade requires current safe material");
		}
		if ((object)inventoryItemRecord == null)
		{
			throw new InvalidDataException("Missing owned ticket");
		}
		if (inventoryItemRecord2.Item != r.TargetItem || inventoryItemRecord.Instance == inventoryItemRecord2.Instance || inventoryItemRecord.State.Length != 212 || inventoryItemRecord2.State.Length != 212)
		{
			throw new InvalidDataException("Upgrade target identity mismatch");
		}
		PvfContentRecord script = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Ticket PVF missing");
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State);
		bool flag3 = PvfPortableAmplification.Matches(script);
		bool flag4 = PvfPortableReinforcement.Matches(script);
		bool isPortable = flag3 | flag4;
		PvfContentRecord pvfContentRecord = equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Target is not equipment");
		Protection protection = ((r.ProtectionSlot == -1) ? null : RequireProtection(character, readOnlyList, r, inventoryItemRecord, state.Reinforcement));
		if ((object)protection != null && !isPortable)
		{
			throw new InvalidDataException("Fixed tickets do not use protection");
		}
		PvfPortableAmplification.Step step;
		if (flag3)
		{
			step = (portable ?? throw new InvalidDataException("Portable amplification catalog unavailable")).Require(script, state.Reinforcement, (object)protection != null || paid != null);
		}
		else
		{
			step = (flag4 ? (reinforcement ?? throw new InvalidDataException("Portable reinforcement catalog unavailable")).Require(script, state.Reinforcement, PvfEquipmentRules.Read(pvfContentRecord)?.Type == "[weapon]", (object)protection != null || paid != null) : null);
		}
		PvfUpgradeTicket pvfUpgradeTicket;
		if (flag3)
		{
			pvfUpgradeTicket = PvfPortableAmplification.TargetRule(script, state.Reinforcement);
		}
		else
		{
			pvfUpgradeTicket = (flag4 ? PvfPortableReinforcement.TargetRule(script, state.Reinforcement) : PvfUpgradeTicket.Read(script));
		}
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		if (num3 == 0 || pvfUpgradeTicket.Mode != r.Mode || character.Level < rule.MinimumLevel || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, (time ?? TimeProvider.System).GetUtcNow(), options.LocalPermanentItems) || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))) || rule.UnhandledSections.Any((string s) => !SupportedSections.Contains(s) && (!isPortable || !PvfPortableAmplification.SupportsMetadata(script, s, inventory.ItemsNeverExpire))))
		{
			throw new InvalidDataException("Ticket eligibility or additional rule not satisfied");
		}
		JsonElement[] array = PvfUpgradeTicket.Values(script, "[action usable place]");
		if (array.Length != 0 && !array.Any((JsonElement p) =>
		{
			string text = p.GetString();
			return (text == "[village]" || text == "[seria room]") ? true : false;
		}))
		{
			throw new InvalidDataException("Ticket cannot be used in town");
		}
		pvfUpgradeTicket.RequireTarget(script, pvfContentRecord);
		if (flag3 && (PvfUpgradeTicket.Values(pvfContentRecord, "[rarity]").Single().GetInt32() < 2 || PvfUpgradeTicket.Values(pvfContentRecord, "[impossible contents]").Any((JsonElement v) => v.GetString() == "amplify upgrade")))
		{
			throw new InvalidDataException("Equipment does not allow portable amplification");
		}
		if (flag4 && PvfUpgradeTicket.Values(pvfContentRecord, "[impossible contents]").Any((JsonElement v) =>
		{
			string text = v.GetString();
			return (text == "upgrade" || text == "reinforce") ? true : false;
		}))
		{
			throw new InvalidDataException("Equipment does not allow portable reinforcement");
		}
		if (pvfUpgradeTicket.Mode == 0)
		{
			flag = state.AmplifyType != 0 || state.AmplifyValue != 0;
		}
		else
		{
			byte targetSpace = state.AmplifyType;
			bool flag2 = ((targetSpace < 1 || targetSpace > 4) ? true : false);
			flag = flag2 || state.AmplifyValue == 0;
		}
		if (flag)
		{
			throw new InvalidDataException("Ticket does not match the target amplification state");
		}
		if (state.Reinforcement >= pvfUpgradeTicket.Level)
		{
			throw new InvalidDataException("Ticket would not increase the target level");
		}
		DestructionPlan destructionPlan = (((object)step != null && step.Penalty == 3 && (object)protection == null) ? PlanDestruction(readOnlyList, inventoryItemRecord2, new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(inventoryItemRecord, 1u)), r.Mode, state.Reinforcement, pvfContentRecord) : null);
		int num4 = (isPortable ? 100000 : 100);
		int num5 = (random ?? new Func<int, int>(RandomNumberGenerator.GetInt32))(num4);
		if (num5 < 0 || num5 >= num4)
		{
			throw new InvalidDataException("Invalid upgrade roll");
		}
		bool flag5 = num5 < (((object)step == null) ? pvfUpgradeTicket.Percent : (num4 - step.FailureWeight));
		byte b = (((object)step != null && step.Penalty == 2) ? ((byte)Math.Max(0, state.Reinforcement - step.Decrease)) : state.Reinforcement);
		bool flag6 = !flag5 && (object)protection != null && (((object)step != null && step.Penalty == 3) || (protection.Super && b < protection.Floor));
		if (flag6)
		{
			b = protection.Floor;
		}
		bool flag7 = !flag5 && (object)step != null && step.Penalty == 3 && !flag6;
		EquipmentEnhancementCn115.State state2 = state with
		{
			Reinforcement = (flag5 ? pvfUpgradeTicket.Level : b)
		};
		uint num6 = checked((uint)store.Gold(character.AccountId, character.Id));
		byte[] response = UpgradeTicketCn115.Success(r, num3 - 1, state.Reinforcement, state2.Reinforcement, flag5, num6, isPortable ? ResultExtension(inventoryItemRecord2.State) : Convert.FromHexString(options.UpgradeTicketStateExtension), Convert.FromHexString(options.UpgradeTicketResultTrailer), (!isPortable) ? ((byte)1) : ((byte)0), (byte)(flag6 ? 2 : ((byte)(step?.Penalty ?? 1))), (short)(flag6 ? protection.Item.Address.Slot : (-1)), flag7 ? destructionPlan.Rewards : null);
		long num7 = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();
		object obj;
		if (!isPortable || rule.CooldownMilliseconds <= 0)
		{
			obj = null;
		}
		else
		{
			int? cooldownGroup = rule.CooldownGroup;
			string key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{inventoryItemRecord.Item}";
			}
			obj = new InventoryUseCooldown(key2, num7, checked(num7 + rule.CooldownMilliseconds));
		}
		InventoryUseCooldown inventoryUseCooldown = (InventoryUseCooldown)obj;
		EquipmentMaterialConsumption[] materials = ((!flag6) ? new EquipmentMaterialConsumption[1]
		{
			new EquipmentMaterialConsumption(inventoryItemRecord, 1u)
		} : new EquipmentMaterialConsumption[2]
		{
			new EquipmentMaterialConsumption(inventoryItemRecord, 1u),
			new EquipmentMaterialConsumption(protection.Item, 1u)
		});
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] replacement = (flag7 ? null : EquipmentEnhancementCn115.Apply(inventoryItemRecord2.State, state2));
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		InventoryUseCooldown cooldown = inventoryUseCooldown;
		IReadOnlyList<CashShopDelivery> deliveries = (flag7 ? destructionPlan.NewItems : null);
		IReadOnlyList<EquipmentReplacement> replacements = (flag7 ? destructionPlan.Updates : null);
		int num8;
		if (flag7)
		{
			byte[] fusion = inventoryItemRecord2.Fusion;
			num8 = ((fusion != null && fusion.Length > 0) ? 1 : 0);
		}
		else
		{
			num8 = 0;
		}
		flag = (byte)num8 != 0;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, inventoryItemRecord2, replacement, materials, num6, 0u, shared, response, null, cooldown, deliveries, replacements, null, null, null, null, null, null, null, flag) ?? throw new InvalidDataException("Ticket or target changed before commit");
	}

	private InventoryUseResult UsePaid(CharacterRecord character, string key, byte[] identity, UpgradeTicketCn115.Request r, IReadOnlyList<InventoryItemRecord> items, InventoryItemRecord? source, uint material, InventoryItemRecord target)
	{
		if (target.Item != r.TargetItem || target.State.Length != 212 || source?.Instance == target.Instance)
		{
			throw new InvalidDataException("Paid-upgrade target identity mismatch");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(target.State);
		byte amplifyType;
		bool flag;
		if (r.Mode == 0)
		{
			flag = state.AmplifyType != 0 || state.AmplifyValue != 0;
		}
		else
		{
			amplifyType = state.AmplifyType;
			bool flag2 = ((amplifyType < 1 || amplifyType > 4) ? true : false);
			flag = flag2 || state.AmplifyValue == 0;
		}
		if (flag)
		{
			throw new InvalidDataException("Paid upgrade does not match amplification state");
		}
		if (r.Safe && r.ProtectionSlot != -1)
		{
			throw new InvalidDataException("Safe upgrade does not consume protection");
		}
		Protection protection = ((r.ProtectionSlot == -1) ? null : RequireProtection(character, items, r, source ?? target, state.Reinforcement));
		PvfContentRecord pvfContentRecord = equipment.FindEquipment(target.Item) ?? throw new InvalidDataException("Equipment PVF missing");
		amplifyType = state.Reinforcement;
		int num = ((amplifyType >= 4 && amplifyType <= 13) ? (175 + state.Reinforcement - 4) : (-1));
		PvfPaidUpgrade.Quote quote = paid.Require(r.Mode, state.Reinforcement, pvfContentRecord, protectedDestruction: true, r.Safe, (byte)((num >= 0) ? target.State[num] : 0));
		if ((quote.Material != material && quote.AlternativeMaterial != material) || quote.Count == 0)
		{
			throw new InvalidDataException("Incorrect paid-upgrade material");
		}
		uint num2 = checked((uint)store.Gold(character.AccountId, character.Id));
		if (num2 < quote.Gold)
		{
			throw new InvalidDataException("Insufficient upgrade gold");
		}
		List<EquipmentMaterialConsumption> list = new List<EquipmentMaterialConsumption>();
		EquipmentSharedConsumption[] array = Array.Empty<EquipmentSharedConsumption>();
		uint remaining;
		if (SqliteAccountMaterialStore.Contains(material))
		{
			if ((object)source != null)
			{
				throw new InvalidDataException("Shared material must use its current unified slot");
			}
			uint valueOrDefault = store.SharedMaterials(character.AccountId).GetValueOrDefault(material);
			if (valueOrDefault < quote.Count)
			{
				throw new InvalidDataException("Insufficient shared upgrade material");
			}
			remaining = valueOrDefault - quote.Count;
			array = new EquipmentSharedConsumption[1]
			{
				new EquipmentSharedConsumption(material, valueOrDefault, quote.Count)
			};
		}
		else
		{
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(stackables.FindStackable(material) ?? throw new InvalidDataException("Material PVF missing"));
			if ((object)source == null || source.State.Length != 212 || source.Sockets.Length != 0 || source.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != material || !Cn115MaterialInventory.CanConsume(source, rule) || Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, (time ?? TimeProvider.System).GetUtcNow(), options.LocalPermanentItems))
			{
				throw new InvalidDataException("Invalid owned upgrade material");
			}
			uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
			if (num3 < quote.Count)
			{
				throw new InvalidDataException("Insufficient upgrade material");
			}
			remaining = num3 - quote.Count;
			list.Add(new EquipmentMaterialConsumption(source, quote.Count));
		}
		DestructionPlan destructionPlan = ((quote.Outcome.Penalty == 3 && (object)protection == null) ? PlanDestruction(items, target, list, r.Mode, state.Reinforcement, pvfContentRecord) : null);
		int num4 = (random ?? new Func<int, int>(RandomNumberGenerator.GetInt32))(100000);
		if ((num4 < 0 || num4 >= 100000) ? true : false)
		{
			throw new InvalidDataException("Invalid paid-upgrade roll");
		}
		bool flag3 = num4 < 100000 - quote.Outcome.FailureWeight;
		byte b = ((quote.Outcome.Penalty == 2) ? ((byte)Math.Max(0, state.Reinforcement - quote.Outcome.Decrease)) : state.Reinforcement);
		bool flag4 = !flag3 && (object)protection != null && (quote.Outcome.Penalty == 3 || (protection.Super && b < protection.Floor));
		if (flag4)
		{
			b = protection.Floor;
			list.Add(new EquipmentMaterialConsumption(protection.Item, 1u));
		}
		bool flag5 = !flag3 && quote.Outcome.Penalty == 3 && !flag4;
		EquipmentEnhancementCn115.State state2 = state with
		{
			Reinforcement = (flag3 ? checked((byte)(state.Reinforcement + 1)) : b)
		};
		byte[] array2 = EquipmentEnhancementCn115.Apply(target.State, state2);
		if (r.Safe && num >= 0)
		{
			array2[num] = (byte)((!flag3) ? ((byte)Math.Min(255, array2[num] + quote.FailureIncrement)) : 0);
		}
		byte[] array3 = ResultExtension(array2);
		byte[] response = UpgradeTicketCn115.Success(r, remaining, state.Reinforcement, state2.Reinforcement, flag3, 0u, array3, Convert.FromHexString(options.UpgradeTicketResultTrailer), 0, (byte)(flag4 ? 2 : ((byte)quote.Outcome.Penalty)), (short)(flag4 ? protection.Item.Address.Slot : (-1)), flag5 ? destructionPlan.Rewards : null);
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] replacement = (flag5 ? null : array2);
		uint gold = quote.Gold;
		EquipmentSharedConsumption[] shared = array;
		IReadOnlyList<CashShopDelivery> deliveries = (flag5 ? destructionPlan.NewItems : null);
		IReadOnlyList<EquipmentReplacement> replacements = (flag5 ? destructionPlan.Updates : null);
		int num5;
		if (flag5)
		{
			byte[] fusion = target.Fusion;
			num5 = ((fusion != null && fusion.Length > 0) ? 1 : 0);
		}
		else
		{
			num5 = 0;
		}
		flag = (byte)num5 != 0;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, target, replacement, list, num2, gold, shared, response, null, null, deliveries, replacements, null, null, null, null, null, null, null, flag) ?? throw new InvalidDataException("Paid-upgrade state changed before commit");
	}

	private static byte[] ResultExtension(byte[] state)
	{
		byte[] array = new byte[12];
		state.AsSpan(121, 2).CopyTo(array);
		state.AsSpan(175, 10).CopyTo(array.AsSpan(2));
		return array;
	}

	private DestructionPlan PlanDestruction(IReadOnlyList<InventoryItemRecord> items, InventoryItemRecord target, IReadOnlyList<EquipmentMaterialConsumption> costs, byte mode, byte level, PvfContentRecord script)
	{
		InventoryItemRecord attached = Cn115EquipmentFusion.Attached(target);
		if ((object)attached != null)
		{
			Cn115EquipmentFusion.RequireCompatible(inventory, target, attached);
		}
		(uint Item, uint Count) bonus = (paid ?? throw new InvalidDataException("Destruction rules unavailable")).DestructionBonus(mode, level, script);
		if (bonus.Count == 0 && (object)attached == null)
		{
			return new DestructionPlan(Array.Empty<CashShopDelivery>(), Array.Empty<EquipmentReplacement>(), Array.Empty<UpgradeTicketCn115.DestructionReward>());
		}
		if (costs.Any((EquipmentMaterialConsumption c) => c.Item.Item == bonus.Item))
		{
			throw new InvalidDataException("Destruction reward overlaps payment material");
		}
		Cn115ShopInventory cn115ShopInventory = new Cn115ShopInventory(stackables, inventory, options);
		if (bonus.Count != 0 && cn115ShopInventory.Destination(bonus.Item).Space != 0)
		{
			throw new InvalidDataException("Unsupported destruction reward destination");
		}
		InventoryItemRecord[] stored = items.Where((InventoryItemRecord i) => i.Instance != target.Instance).Select((InventoryItemRecord i) =>
		{
			EquipmentMaterialConsumption equipmentMaterialConsumption = costs.SingleOrDefault((EquipmentMaterialConsumption c) => c.Item.Instance == i.Instance);
			if ((object)equipmentMaterialConsumption == null)
			{
				return i;
			}
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6));
			if (num == equipmentMaterialConsumption.Count)
			{
				return (InventoryItemRecord)null;
			}
			byte[] array4 = i.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(6), num - equipmentMaterialConsumption.Count);
			return i with
			{
				State = array4
			};
		}).OfType<InventoryItemRecord>()
			.ToArray();
		List<(uint, uint)> list = new List<(uint, uint)>();
		List<MailAttachment> list2 = new List<MailAttachment>();
		if ((object)attached != null)
		{
			list.Add((attached.Item, 1u));
			list2.Add(new MailAttachment(attached.Item, 1u, attached.State, attached.Sockets, attached.Auxiliary));
		}
		if (bonus.Count != 0)
		{
			list.Add(bonus);
			byte[] array = new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), bonus.Item);
			list2.Add(new MailAttachment(bonus.Item, bonus.Count, array, Array.Empty<byte>(), Array.Empty<byte>()));
		}
		Cn115StackGrantPlanner.Plan plan = cn115ShopInventory.Plan(stored, list, null, list2) ?? throw new InvalidDataException("Insufficient room for destruction reward or original fusion stone");
		CashShopDelivery[] array2 = plan.NewItems.Select((CashShopDelivery i) => ((object)attached == null || i.Item != attached.Item) ? i : i with
		{
			Instance = attached.Instance
		}).ToArray();
		UpgradeTicketCn115.DestructionReward[] array3 = (from i in array2
			where i.Item == bonus.Item
			select new UpgradeTicketCn115.DestructionReward(i.Address.Slot, i.Item, BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)))).Concat(plan.Updates.Select((InventoryStackUpdate u) => new UpgradeTicketCn115.DestructionReward(u.Before.Address.Slot, u.Before.Item, BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6))))).ToArray();
		if (array3.Length > 255)
		{
			throw new InvalidDataException("Too many destruction reward stacks");
		}
		return new DestructionPlan(array2, plan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)).ToArray(), array3);
	}

	private Protection RequireProtection(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, UpgradeTicketCn115.Request request, InventoryItemRecord source, byte level)
	{
		InventoryItemRecord inventoryItemRecord = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.ProtectionSlot)) ?? throw new InvalidDataException("Missing selected protection ticket");
		PvfContentRecord script = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing protection PVF");
		JsonElement[] array = PvfUpgradeTicket.Values(script, "[action type]");
		string text = ((request.Mode == 0) ? "[protect equipment]" : "[amplify protect equipment]");
		string text2 = ((request.Mode == 0) ? "[new protect equipment]" : "[new amplify protect equipment]");
		bool flag = array.Length == 2 && array[0].GetString() == text2;
		if ((array.Length != 1 || !(array[0].GetString() == text)) && !flag)
		{
			throw new InvalidDataException("Protection type does not match upgrade");
		}
		byte b = (byte)(flag ? array[1].GetByte() : 0);
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
		if (inventoryItemRecord.Instance == source.Instance || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) == 0 || inventoryItemRecord.Sockets.Length != 0 || inventoryItemRecord.Auxiliary.Length != 0 || !Cn115MaterialInventory.CanConsume(inventoryItemRecord, PvfStackableInventoryRules.Read(script)) || level <= b || b > 31 || character.Level < rule.MinimumLevel || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, (time ?? TimeProvider.System).GetUtcNow(), options.LocalPermanentItems) || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))) || rule.UnhandledSections.Any((string s) => !SupportedSections.Contains(s) && !PvfPortableAmplification.SupportsMetadata(script, s, inventory.ItemsNeverExpire)))
		{
			throw new InvalidDataException("Protection ticket is not usable");
		}
		return new Protection(inventoryItemRecord, b, flag);
	}
}
