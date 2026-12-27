using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangCraftRequests(Cn115WeiyangCraft economics, SqliteInventoryStore store, Cn115Inventory inventory, PvfWeiyangCatalog catalog, PvfWeiyangCompoundOutcomeCatalog outcomes, PvfWeiyangFusionCatalog fusion, PvfWeiyangRewardCatalog rewards, Cn115WeiyangInstances instances, Cn115WeiyangCraftDecisions? decisions = null)
{
	private readonly Cn115WeiyangCraftDecisions draws = decisions ?? new Cn115WeiyangCraftDecisions();

	public static byte[] Identity(ushort op, ReadOnlySpan<byte> body, bool ignorePrefix = false)
	{
		return op switch
		{
			1784 => WeiyangCraftCn115.BuildCompound(WeiyangCraftCn115.ParseCompound(body) with
			{
				Prefix = (byte)((!ignorePrefix) ? body[0] : 0)
			}), 
			1824 => WeiyangCraftCn115.BuildCompassFusion(WeiyangCraftCn115.ParseCompassFusion(body) with
			{
				Prefix = (byte)((!ignorePrefix) ? body[0] : 0)
			}), 
			1785 => WeiyangCraftCn115.BuildSealing(WeiyangCraftCn115.ParseSealing(body) with
			{
				Prefix = (byte)((!ignorePrefix) ? body[0] : 0)
			}), 
			1823 => WeiyangCraftCn115.BuildCompassCompound(WeiyangCraftCn115.ParseCompassCompound(body) with
			{
				Prefix = (byte)((!ignorePrefix) ? body[0] : 0)
			}), 
			_ => throw new InvalidDataException("Unsupported Weiyang craft opcode"), 
		};
	}

	public Cn115WeiyangCraftIntent PrepareIntent(CharacterRecord character, ushort op, ReadOnlySpan<byte> body, InventoryCraftState? snapshot = null)
	{
		byte[] array = Identity(op, body, ignorePrefix: true);
		InventoryCraftState state = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
		if (state.Account != character.AccountId || state.Character != character.Id)
		{
			throw new InvalidDataException("Craft snapshot belongs to another character");
		}
		HashSet<ItemAddress> addresses = new HashSet<ItemAddress>();
		uint? compoundMaterial = null;
		byte materialSpace = 0;
		int materialSlot;
		bool flag2;
		switch (op)
		{
		case 1784:
		{
			WeiyangCraftCn115.Compound compound = WeiyangCraftCn115.ParseCompound(array);
			int slot = compound.FirstSlot;
			bool flag = ((slot < 0 || slot >= 200) ? true : false);
			flag2 = flag;
			if (!flag2)
			{
				int secondSlot = compound.SecondSlot;
				bool flag3 = ((secondSlot < 0 || secondSlot >= 200) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				throw new InvalidDataException("Invalid compound input slot");
			}
			addresses.Add(new ItemAddress(47, (short)compound.FirstSlot));
			addresses.Add(new ItemAddress(47, (short)compound.SecondSlot));
			materialSlot = compound.MaterialSlot;
			compoundMaterial = economics.RequestedCompoundMaterial(compound);
			break;
		}
		case 1785:
		{
			WeiyangCraftCn115.Sealing sealing = WeiyangCraftCn115.ParseSealing(array);
			int slot = sealing.Slot;
			if ((slot < 0 || slot >= 200) ? true : false)
			{
				throw new InvalidDataException("Invalid sealing source slot");
			}
			addresses.Add(new ItemAddress(47, (short)sealing.Slot));
			materialSlot = sealing.MaterialSlot;
			break;
		}
		case 1823:
		{
			WeiyangCraftCn115.CompassCompound compassCompound = WeiyangCraftCn115.ParseCompassCompound(array);
			WeiyangCraftCn115.CompassInput[] array2 = new WeiyangCraftCn115.CompassInput[4] { compassCompound.First, compassCompound.Second, compassCompound.Third, compassCompound.Fourth };
			for (int slot = 0; slot < array2.Length; slot++)
			{
				WeiyangCraftCn115.CompassInput compassInput = array2[slot];
				int secondSlot = compassInput.Slot;
				if ((secondSlot < 0 || secondSlot >= 100) ? true : false)
				{
					throw new InvalidDataException("Invalid compass compound slot");
				}
				addresses.Add(new ItemAddress(48, (short)compassInput.Slot));
			}
			materialSlot = -1;
			break;
		}
		default:
		{
			WeiyangCraftCn115.CompassFusion compassFusion = WeiyangCraftCn115.ParseCompassFusion(array);
			int slot = compassFusion.Slot;
			if ((slot < 0 || slot >= 100) ? true : false)
			{
				throw new InvalidDataException("Invalid fusion input slot");
			}
			addresses.Add(new ItemAddress(48, (short)compassFusion.Slot));
			materialSlot = compassFusion.MaterialSlot;
			slot = compassFusion.UnverifiedTail;
			if ((slot != 0 && slot != 47) || 1 == 0)
			{
				throw new InvalidDataException("Unsupported fusion material inventory");
			}
			materialSpace = (byte)compassFusion.UnverifiedTail;
			break;
		}
		}
		flag2 = materialSlot < -1 || materialSlot > 32767;
		if (!flag2)
		{
			bool flag = materialSlot == -1;
			if (flag)
			{
				bool flag3 = ((op == 1784 || op == 1785 || op == 1823) ? true : false);
				flag = !flag3;
			}
			flag2 = flag;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid craft material slot");
		}
		InventoryItemRecord material = materialSlot == -1 ? null :
            state.Items.SingleOrDefault(i => i.Address == new ItemAddress(materialSpace, (short)materialSlot));
        if (materialSlot != -1 && ((material == null && !compoundMaterial.HasValue) ||
            (material != null && compoundMaterial.HasValue && material.Item != compoundMaterial.Value)))
            throw new InvalidDataException("Selected material does not match current craft recipe");
		if (materialSpace == 47 && (object)material != null)
		{
			addresses.Add(material.Address);
		}
		InventoryItemRecord[] array3 = (from i in state.Items
			where addresses.Contains(i.Address) || (materialSpace == 0 && i.Address.Space == 0 && i.Item == (compoundMaterial ?? material?.Item))
			select i with
			{
				State = i.State.ToArray(),
				Sockets = i.Sockets.ToArray(),
				Auxiliary = i.Auxiliary.ToArray(),
				Fusion = i.Fusion?.ToArray()
			}).ToArray();
		InventoryCraftState state2 = new InventoryCraftState(state.Account, state.Character, state.Gold, array3, array3.Where((InventoryItemRecord i) =>
		{
			byte space = i.Address.Space;
			return (uint)(space - 47) <= 1u;
		}).ToDictionary((InventoryItemRecord i) => i.Instance, (InventoryItemRecord i) => state.Revisions[i.Instance]))
		{
			AccountVault = state.AccountVault
		};
		return new Cn115WeiyangCraftIntent(op, array, state2, Cn115WeiyangCraftViews.Key(op, array, state2));
	}

	public InventoryUseResult ExecutePrepared(CharacterRecord character, Cn115WeiyangCraftIntent intent)
	{
		if (intent.State.Account != character.AccountId || intent.State.Character != character.Id || intent.Key != Cn115WeiyangCraftViews.Key(intent.Operation, intent.Identity, intent.State))
		{
			throw new InvalidDataException("Craft intent ownership or complete input snapshot changed");
		}
		return Execute(character, intent.Key, intent.Operation, intent.Identity, intent.State);
	}

	public InventoryUseResult Execute(CharacterRecord character, string key, ushort op, ReadOnlySpan<byte> body, InventoryCraftState? snapshot = null)
	{
		byte[] requestIdentity = Identity(op, body);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, requestIdentity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		try
		{
			InventoryCraftState snapshot2 = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
			return op switch
			{
				1784 => Compound(character, key, WeiyangCraftCn115.ParseCompound(body), snapshot2), 
				1824 => Fuse(character, key, WeiyangCraftCn115.ParseCompassFusion(body), snapshot2), 
				1785 => Seal(character, key, WeiyangCraftCn115.ParseSealing(body), snapshot2), 
				1823 => CompoundCompasses(character, key, WeiyangCraftCn115.ParseCompassCompound(body), snapshot2), 
				_ => throw new InvalidDataException("Unsupported Weiyang craft opcode"), 
			};
		}
		catch (InvalidDataException)
		{
			InventoryUseResult inventoryUseResult2 = store.FindUse(character.AccountId, character.Id, key, requestIdentity);
			if ((object)inventoryUseResult2 != null)
			{
				return inventoryUseResult2;
			}
			throw;
		}
	}

	private InventoryUseResult Compound(CharacterRecord character, string key, WeiyangCraftCn115.Compound request, InventoryCraftState snapshot)
	{
		IReadOnlyList<InventoryItemRecord> rows = snapshot.Items;
		InventoryItemRecord inventoryItemRecord = Source(request.FirstSlot, request.FirstItem);
		InventoryItemRecord inventoryItemRecord2 = Source(request.SecondSlot, request.SecondItem);
		if (inventoryItemRecord.Instance == inventoryItemRecord2.Instance)
		{
			throw new InvalidDataException("Compound requires distinct instances");
		}
		bool flag = inventoryItemRecord.Address.Slot < 100;
		if (flag != inventoryItemRecord2.Address.Slot < 100)
		{
			throw new InvalidDataException("Compound compartments differ");
		}
		string a = Trade(inventoryItemRecord);
		string b = Trade(inventoryItemRecord2);
		string trade = (new string[3] { "trade", "seal", "unseal" })[PvfWeiyangCompoundOutcomeCatalog.Pick("compound.trade", outcomes.Rates(flag, "trade", a, b), draws.WeightedIndex)];
		PvfWeiyangCompoundOutcomeCatalog.Odd odd;
		WeiyangOddCn115.Option[] options;
		if (flag)
		{
			int rank = PvfWeiyangCompoundOutcomeCatalog.Pick("compound.real.rarity", outcomes.Rates(real: true, "rarity", Rarity(inventoryItemRecord), Rarity(inventoryItemRecord2)), draws.WeightedIndex) + 1;
			odd = outcomes.Real.SingleOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == trade && o.Options == rank) ?? throw new InvalidDataException("Missing current real output");
			options = draws.RealOptions?.Invoke(odd, inventoryItemRecord, inventoryItemRecord2) ?? throw new InvalidDataException("Unresolved Weiyang generation rule: compound.real.option-selection/value/duplicates");
		}
		else
		{
			PvfWeiyangCompoundOutcomeCatalog.Odd[] array = outcomes.Virtual.Where((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == trade).ToArray();
			if (draws.VirtualOutcome == null)
			{
				throw new InvalidDataException("Unresolved Weiyang generation rule: compound.virtual.strategy/grade/color-inheritance");
			}
			(uint Item, WeiyangOddCn115.Option[] Options) selected = draws.VirtualOutcome(outcomes, array, inventoryItemRecord, inventoryItemRecord2);
			odd = array.SingleOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Item == selected.Item) ?? throw new InvalidDataException("Virtual result is not a current PVF candidate");
			options = selected.Options;
		}
		CashShopDelivery resolved = instances.Odd(odd, (short)Math.Min(request.FirstSlot, request.SecondSlot), options, draws.OddQuality);
		return economics.CompoundOnce(character, key, request, resolved, snapshot) ?? throw new InvalidDataException("Compound inventory changed before atomic commit");
		string Rarity(InventoryItemRecord item)
		{
			PvfContentRecord? pvfContentRecord = inventory.Equipment(item.Item);
			if ((object)pvfContentRecord != null)
			{
				return PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]") switch
				{
					2u => "rare", 
					3u => "unique", 
					6u => "legendary", 
					4u => "epic", 
					_ => throw new InvalidDataException("Unknown odd rarity"), 
				};
			}
			throw new InvalidDataException("Missing odd metadata");
		}
		InventoryItemRecord Source(int slot, uint item)
		{
			if (slot >= 0 && slot < 200)
			{
				InventoryItemRecord inventoryItemRecord3 = rows.SingleOrDefault((InventoryItemRecord r) => r.Address == new ItemAddress(47, (short)slot));
				if ((object)inventoryItemRecord3 != null && inventoryItemRecord3.Item == item)
				{
					return inventoryItemRecord3;
				}
			}
			throw new InvalidDataException("Owned unequipped compound source is absent");
		}
	}

	private string Trade(InventoryItemRecord item)
	{
		if (item.State.Length != 212 || item.State[13] > 1)
		{
			throw new InvalidDataException("Invalid full odd trade state");
		}
		JsonElement[] array = PvfUpgradeTicket.Values(inventory.Equipment(item.Item) ?? throw new InvalidDataException("Missing odd metadata"), "[attach type]");
		if (array.Length != 1)
		{
			throw new InvalidDataException("Missing attachment kind");
		}
		string text = array[0].GetString();
		if (!(text == "[trade]"))
		{
			if (text == "[sealing]")
			{
				return (item.State[13] == 1) ? "seal" : "unseal";
			}
			throw new InvalidDataException("Unsupported odd attachment kind");
		}
		return "trade";
	}

	private static bool IsBoundRecord(PvfContentRecord? record, byte sealedFlag)
	{
		if (record == null)
		{
			return false;
		}
		JsonElement[] attach = PvfUpgradeTicket.Values(record, "[attach type]");
		if (attach.Length != 1)
		{
			return false;
		}
		return attach[0].GetString() switch
		{
			"[trade]" or "[trade delete]" or "[account]" or "[account equipped not trade]" or "[equipped]" => true,
			"[sealing]" => sealedFlag == 0,
			_ => false,
		};
	}

	private uint ResolveBoundCompass(uint compassItem, bool materialIsBound)
	{
		if (!materialIsBound || IsBoundRecord(inventory.Stackable(compassItem), 0))
		{
			return compassItem;
		}
		if (!catalog.Routes.TryGetValue(checked((int)compassItem), out (PvfWeiyangCatalog.Floor Floor, PvfWeiyangCatalog.Route Route) routeInfo))
		{
			throw new InvalidDataException("Compass route missing");
		}
		int? partyLimit = catalog.Dungeons[routeInfo.Route.Dungeon].PartyLimit;
		uint? accountCompass = null;
		uint? boundCompass = null;
		foreach (PvfWeiyangCatalog.Route route in routeInfo.Floor.Routes)
		{
			PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[route.Dungeon];
			if (dungeon.Type != "miang devil palace" || dungeon.PartyLimit != partyLimit)
			{
				continue;
			}
			PvfContentRecord? routeDef = inventory.Stackable((uint)route.Item);
			if (routeDef == null)
			{
				continue;
			}
			JsonElement[] attach = PvfUpgradeTicket.Values(routeDef, "[attach type]");
			if (attach.Length != 1)
			{
				continue;
			}
			string? kind = attach[0].GetString();
			if (kind == "[account]" && !accountCompass.HasValue)
			{
				accountCompass = (uint)route.Item;
			}
			else if ((kind == "[trade]" || kind == "[trade delete]") && !boundCompass.HasValue)
			{
				boundCompass = (uint)route.Item;
			}
		}
		return accountCompass ?? boundCompass ?? throw new InvalidDataException("Cannot fuse bound material into tradable compass without a bound compass equivalent");
	}

	private InventoryUseResult Fuse(CharacterRecord character, string key, WeiyangCraftCn115.CompassFusion request, InventoryCraftState snapshot)
	{
		int slot = request.Slot;
		bool flag = ((slot < 0 || slot >= 100) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int materialSlot = request.MaterialSlot;
			bool flag3 = ((materialSlot < 0 || materialSlot > 32767) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid fusion slot");
		}
		IReadOnlyList<InventoryItemRecord> items = snapshot.Items;
		InventoryItemRecord inventoryItemRecord = items.SingleOrDefault((InventoryItemRecord r) => r.Address == new ItemAddress(48, (short)request.Slot));
		if ((object)inventoryItemRecord == null || inventoryItemRecord.Item != request.Item || inventoryItemRecord.State.Length != 212 || inventoryItemRecord.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord.State) || !catalog.Routes.TryGetValue(checked((int)inventoryItemRecord.Item), out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value))
		{
			throw new InvalidDataException("Owned current fusion compass is absent or locked");
		}
		if (catalog.Dungeons[value.Item2.Dungeon].Type != "miang devil palace")
		{
			throw new InvalidDataException("Damaged or trial compasses cannot be fused");
		}
		if (request.UnverifiedTail == 47)
		{
			InventoryItemRecord inventoryItemRecord2 = items.SingleOrDefault((InventoryItemRecord r) => r.Address == new ItemAddress(47, (short)request.MaterialSlot));
			if ((object)inventoryItemRecord2 == null || inventoryItemRecord2.State.Length != 212 || inventoryItemRecord2.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord2.State))
			{
				throw new InvalidDataException("Owned fusion jade is absent or locked");
			}
			byte[] resolvedCore = draws.JadeCompass?.Invoke(inventoryItemRecord, inventoryItemRecord2) ?? throw new InvalidDataException("Unresolved Weiyang generation rule: fusion.jade-population");
			bool materialIsBound = IsBoundRecord(inventory.Equipment(inventoryItemRecord2.Item), inventoryItemRecord2.State[13]);
			uint targetCompass = ResolveBoundCompass(inventoryItemRecord.Item, materialIsBound);
			if (targetCompass != inventoryItemRecord.Item)
			{
				resolvedCore = resolvedCore.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(resolvedCore.AsSpan(2), targetCompass);
			}
			return economics.JadeCompassFusionOnce(character, key, request, resolvedCore, snapshot) ?? throw new InvalidDataException("Jade fusion inventory changed before atomic commit");
		}
		if (request.UnverifiedTail != 0)
		{
			throw new InvalidDataException("Unsupported fusion material inventory");
		}
		InventoryItemRecord inventoryItemRecord3 = items.SingleOrDefault((InventoryItemRecord r) => r.Address == new ItemAddress(0, (short)request.MaterialSlot));
		if ((object)inventoryItemRecord3 == null || !fusion.MaterialItems.Contains(inventoryItemRecord3.Item))
		{
			throw new InvalidDataException("Owned current fusion material is absent");
		}
		PvfWeiyangRewardCatalog.Floor floor = rewards.Floors[value.Item1.Number];
		HashSet<byte> hashSet = (from c in floor.Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0).SelectMany((PvfWeiyangRewardCatalog.CompassGroup g) => g.Choices.Where((PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight > 0))
			select c.Option).ToHashSet();
		hashSet.UnionWith((catalog.Dungeons[value.Item2.Dungeon].PartyLimit == 1) ? fusion.SingleAdditionalOptions : fusion.PartyAdditionalOptions);
		byte[] options = draws.CompassOptions?.Invoke(inventoryItemRecord, inventoryItemRecord3, floor, fusion) ?? throw new InvalidDataException("Unresolved Weiyang generation rule: fusion.normal-slot-selection/outcome/additional-event");
		byte[] array = Cn115WeiyangInstances.Compass(inventoryItemRecord, options, hashSet);
		fusion.ValidateNormalOptionMutation(inventoryItemRecord.State.AsSpan(128, 8), array.AsSpan(128, 8));
		bool matIsBound = IsBoundRecord(inventory.Stackable(inventoryItemRecord3.Item), 0);
		uint resolvedCompass = ResolveBoundCompass(inventoryItemRecord.Item, matIsBound);
		if (resolvedCompass != inventoryItemRecord.Item)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), resolvedCompass);
		}
		return economics.CompassFusionOnce(character, key, request, fusion, array, snapshot) ?? throw new InvalidDataException("Fusion inventory changed before atomic commit");
	}

	private InventoryUseResult Seal(CharacterRecord character, string key, WeiyangCraftCn115.Sealing request, InventoryCraftState snapshot)
	{
		int slot = request.Slot;
		if ((slot < 0 || slot >= 200) ? true : false)
		{
			throw new InvalidDataException("Invalid unsealed source slot");
		}
		InventoryItemRecord source = snapshot.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(47, (short)request.Slot));
		if ((object)source == null || source.Item != request.Item || source.State.Length != 212 || source.State[13] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item || Cn110InventorySortLocks.Locked(source.State) || source.State[109] != 0)
		{
			throw new InvalidDataException("Owned unsealed source is absent or locked");
		}
		JsonElement[] sourceAttach = PvfUpgradeTicket.Values(inventory.Equipment(source.Item) ?? throw new InvalidDataException("Missing odd metadata"), "[attach type]");
		if (sourceAttach.Length != 1 || sourceAttach[0].GetString() != "[sealing]")
		{
			throw new InvalidDataException("Untradeable odd cannot be sealed");
		}
		bool flag = source.Address.Slot < 100;
		WeiyangOddCn115.Option[] options = (from o in WeiyangOddCn115.Read(source.State, flag)
			where o.Id != 0
			select o).ToArray();
		PvfWeiyangCompoundOutcomeCatalog.Odd[] array = (flag ? outcomes.Real : outcomes.Virtual).Where((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == "seal" && o.Options == options.Length && o.Mounts.Distinct().Order().SequenceEqual(inventory.OddMounts(source.Item).Order())).ToArray();
		PvfWeiyangSealingCatalog pvfWeiyangSealingCatalog = new PvfWeiyangSealingCatalog(catalog);
		pvfWeiyangSealingCatalog.Quote(source.State, flag);
		if (draws.SealingItem == null)
		{
			throw new InvalidDataException("Unresolved Weiyang rule: sealing.eligibility/product-conversion");
		}
		uint selected = draws.SealingItem(source, array);
		if (!array.Any((PvfWeiyangCompoundOutcomeCatalog.Odd c) => c.Item == selected))
		{
			throw new InvalidDataException("Sealing output is not an equivalent PVF sealed candidate");
		}
		byte[] array2 = source.State.ToArray();
		BinaryPrimitives.WriteInt16LittleEndian(array2, source.Address.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), selected);
		array2[13] = 1;
		Cn115WeiyangCraft.SealingPlan plan = economics.PrepareSealing(character, request, pvfWeiyangSealingCatalog, array2, snapshot);
		return economics.CommitSealing(character, key, plan) ?? throw new InvalidDataException("Sealing complete input/version changed before commit");
	}

	private InventoryUseResult CompoundCompasses(CharacterRecord character, string key, WeiyangCraftCn115.CompassCompound request, InventoryCraftState snapshot)
	{
		InventoryItemRecord[] array = new WeiyangCraftCn115.CompassInput[4] { request.First, request.Second, request.Third, request.Fourth }.Select((WeiyangCraftCn115.CompassInput input) =>
		{
			int slot = input.Slot;
			if ((slot < 0 || slot >= 100) ? true : false)
			{
				throw new InvalidDataException("Invalid compass compound slot");
			}
			InventoryItemRecord inventoryItemRecord = snapshot.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)input.Slot));
			if ((object)inventoryItemRecord == null || inventoryItemRecord.Item != input.Item || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || !catalog.Routes.ContainsKey(checked((int)inventoryItemRecord.Item)))
			{
				throw new InvalidDataException("Owned current compass input is absent");
			}
			return inventoryItemRecord;
		}).ToArray();
		if (array.Select((InventoryItemRecord i) => i.Instance).Distinct().Count() != 4)
		{
			throw new InvalidDataException("Compass compound requires four distinct instances");
		}
		catalog.ValidateCompassCompoundInputs(array.Select((InventoryItemRecord i) => i.Item).ToArray());
		if (draws.CompassCompound == null)
		{
			throw new InvalidDataException("Unresolved Weiyang rule: compass-compound.output-floor/trade/options/fees");
		}
		Cn115WeiyangCompassCompoundDecision cn115WeiyangCompassCompoundDecision = draws.CompassCompound(array, catalog);
		if (catalog.Routes.TryGetValue(checked((int)cn115WeiyangCompassCompoundDecision.Item), out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value))
		{
			byte[] instanceData = cn115WeiyangCompassCompoundDecision.InstanceData;
			if (instanceData != null && instanceData.Length == 16)
			{
				catalog.ValidateCompassCompoundOutput(array.Select((InventoryItemRecord i) => i.Item).ToArray(), cn115WeiyangCompassCompoundDecision.Item);
				HashSet<byte> allowed = (from c in rewards.Floors[value.Item1.Number].Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0).SelectMany((PvfWeiyangRewardCatalog.CompassGroup g) => g.Choices.Where((PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight > 0))
					select c.Option).ToHashSet();
				allowed.UnionWith(fusion.SingleAdditionalOptions);
				if (cn115WeiyangCompassCompoundDecision.InstanceData.Take(8).Any((byte id) => id != 0 && !allowed.Contains(id)))
				{
					throw new InvalidDataException("Compass compound output has a foreign current-floor option");
				}
				short num = array.Min((InventoryItemRecord i) => i.Address.Slot);
				byte[] array2 = inventory.NewGroundState(cn115WeiyangCompassCompoundDecision.Item, 1u);
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), cn115WeiyangCompassCompoundDecision.Quality);
				BinaryPrimitives.WriteInt16LittleEndian(array2, num);
				cn115WeiyangCompassCompoundDecision.InstanceData.CopyTo(array2, 128);
				Cn115WeiyangCraft.CompassCompoundPlan plan = economics.PrepareCompassCompound(character, request, catalog, new CashShopDelivery(cn115WeiyangCompassCompoundDecision.Item, new ItemAddress(48, num), array2, Array.Empty<byte>(), Array.Empty<byte>()), cn115WeiyangCompassCompoundDecision.GoldCost, snapshot);
				return economics.CommitCompassCompound(character, key, plan) ?? throw new InvalidDataException("Compass compound complete input/version changed before commit");
			}
		}
		throw new InvalidDataException("Compass compound output route or complete special data is invalid");
	}
}
