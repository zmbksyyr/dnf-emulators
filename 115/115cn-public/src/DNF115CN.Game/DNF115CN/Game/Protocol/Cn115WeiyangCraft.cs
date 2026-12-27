using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangCraft(PvfContentStore content, PvfWeiyangCompoundCostCatalog costs, Cn115Inventory inventory, SqliteInventoryStore store)
{
	public Cn115Storage? Vault { get; init; }
    public ushort InitialVaultCapacity { get; init; } = 24;

    public sealed record FusionPlan(long Account, long Character, byte[] Identity, InventoryItemRecord Source, EquipmentMaterialConsumption Material, uint ExpectedGold, byte[] Replacement, byte[] Response)
	{
		public IReadOnlyList<InventoryCraftRevision> Revisions { get; set; } = Array.Empty<InventoryCraftRevision>();
	}

	public sealed record Plan(long Account, long Character, byte[] Identity, InventoryItemRecord First, InventoryItemRecord Second, EquipmentMaterialConsumption[] Materials, uint ExpectedGold, uint GoldCost, CashShopDelivery Output, byte[] Response)
	{
		public IReadOnlyList<InventoryCraftRevision> Revisions { get; set; } = Array.Empty<InventoryCraftRevision>();

		public EquipmentMaterialConsumption[] VaultMaterials { get; init; } = [];
        public EquipmentAccountGoldConsumption? AccountGold { get; set; }
	}

	public sealed record SealingPlan(long Account, long Character, byte[] Identity, InventoryItemRecord Source, EquipmentMaterialConsumption[] Materials, uint ExpectedGold, byte[] Replacement, byte[] Response, InventoryCraftRevision Revision);

	public sealed record CompassCompoundPlan(long Account, long Character, byte[] Identity, InventoryItemRecord[] Sources, uint ExpectedGold, uint GoldCost, CashShopDelivery Output, byte[] Response, InventoryCraftRevision[] Revisions)
    {
        public EquipmentAccountGoldConsumption? AccountGold { get; init; }
    }

	public FusionPlan PrepareCompassFusion(CharacterRecord character, WeiyangCraftCn115.CompassFusion request, PvfWeiyangFusionCatalog rules, byte[] resolvedCore, InventoryCraftState? snapshot = null)
	{
		byte[] identity = WeiyangCraftCn115.BuildCompassFusion(request);
		bool flag = request.UnverifiedTail != 0;
		if (!flag)
		{
			int slot = request.Slot;
			bool flag2 = ((slot < 0 || slot >= 100) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int slot = request.MaterialSlot;
			bool flag2 = ((slot < 0 || slot > 32767) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new InvalidDataException("Fusion source or material slot is invalid");
		}
		InventoryCraftState inventoryCraftState = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
		if (inventoryCraftState.Account != character.AccountId || inventoryCraftState.Character != character.Id)
		{
			throw new InvalidDataException("Fusion snapshot belongs to another character");
		}
		IReadOnlyList<InventoryItemRecord> items = inventoryCraftState.Items;
		InventoryItemRecord inventoryItemRecord = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)request.Slot));
		InventoryItemRecord inventoryItemRecord2;
		PvfContentRecord pvfContentRecord2 = default;
		int num;
		if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == request.Item && inventoryItemRecord.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item && inventoryItemRecord.State[109] == 0 && !Cn110InventorySortLocks.Locked(inventoryItemRecord.State))
		{
			PvfContentRecord pvfContentRecord = content.FindStackable(inventoryItemRecord.Item);
			if ((object)pvfContentRecord != null && !(PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[compass]"))
			{
				uint resolvedItem = resolvedCore.Length == 212 ? BinaryPrimitives.ReadUInt32LittleEndian(resolvedCore.AsSpan(2)) : 0u;
				PvfContentRecord? resolvedDef = resolvedItem == inventoryItemRecord.Item ? pvfContentRecord : content.FindStackable(resolvedItem);
				if (resolvedCore.Length != 212 || resolvedDef == null || PvfStackableInventoryRules.Read(resolvedDef).Type != "[compass]")
				{
					throw new InvalidDataException("Fusion must preserve a valid compass identity");
				}
				rules.ValidateNormalOptionMutation(inventoryItemRecord.State.AsSpan(128, 8), resolvedCore.AsSpan(128, 8));
				inventoryItemRecord2 = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)request.MaterialSlot));
				if ((object)inventoryItemRecord2 != null && rules.MaterialItems.Contains(inventoryItemRecord2.Item) && inventoryItemRecord2.State.Length == 212 && inventoryItemRecord2.Sockets.Length == 0 && inventoryItemRecord2.Auxiliary.Length == 0)
				{
					byte[] fusion = inventoryItemRecord2.Fusion;
					if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(2)) == inventoryItemRecord2.Item && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(6)) >= 1)
					{
						pvfContentRecord2 = content.FindStackable(inventoryItemRecord2.Item);
						num = (((object)pvfContentRecord2 == null) ? 1 : 0);
						goto IL_0294;
					}
				}
				num = 1;
				goto IL_0294;
			}
		}
		throw new InvalidDataException("Fusion compass is absent, locked, foreign or changed");
		IL_0294:
		flag3 = (byte)num != 0;
		if (!flag3)
		{
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord2);
			string type = rule.Type;
			flag = (type == "[material]" || type == "[material expert job]") && !Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire);
			flag3 = !flag;
		}
		if (flag3)
		{
			throw new InvalidDataException("Selected fusion material is absent or invalid");
		}
		byte[] array = resolvedCore.ToArray();
		BinaryPrimitives.WriteInt16LittleEndian(array, inventoryItemRecord.Address.Slot);
		return new FusionPlan(character.AccountId, character.Id, identity, inventoryItemRecord, new EquipmentMaterialConsumption(inventoryItemRecord2, 1u), inventoryCraftState.Gold, array, WeiyangCraftCn115.BuildResult(new WeiyangCraftCn115.Result(0, inventoryItemRecord.Address.Slot)))
		{
			Revisions = new _003C_003Ez__ReadOnlySingleElementList<InventoryCraftRevision>(new InventoryCraftRevision(inventoryItemRecord.Instance, inventoryCraftState.Revisions[inventoryItemRecord.Instance]))
		};
	}

	public InventoryUseResult? CommitCompassFusion(CharacterRecord character, string operationKey, FusionPlan plan)
	{
		if (plan.Account != character.AccountId || plan.Character != character.Id)
		{
			throw new InvalidDataException("Fusion plan belongs to another character");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] identity = plan.Identity;
		InventoryItemRecord source = plan.Source;
		byte[] replacement = plan.Replacement;
		_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption> materials = new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(plan.Material);
		uint expectedGold = plan.ExpectedGold;
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		byte[] response = plan.Response;
		IReadOnlyList<InventoryCraftRevision> revisions = plan.Revisions;
		uint resolvedItem = BinaryPrimitives.ReadUInt32LittleEndian(replacement.AsSpan(2));
		uint? replacementItem = resolvedItem != source.Item ? resolvedItem : null;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, operationKey, identity, source, replacement, materials, expectedGold, 0u, shared, response, replacementItem, null, null, null, null, null, null, null, null, null, null, returnDestroyedFusion: false, null, null, null, revisions);
	}

	public InventoryUseResult? CompassFusionOnce(CharacterRecord character, string operationKey, WeiyangCraftCn115.CompassFusion request, PvfWeiyangFusionCatalog rules, byte[] resolvedCore, InventoryCraftState? snapshot = null)
	{
		byte[] identity = WeiyangCraftCn115.BuildCompassFusion(request);
		return CraftOnce(character, operationKey, identity, () => CommitCompassFusion(character, operationKey, PrepareCompassFusion(character, request, rules, resolvedCore, snapshot)));
	}

	public InventoryUseResult? JadeCompassFusionOnce(CharacterRecord character, string operationKey, WeiyangCraftCn115.CompassFusion request, byte[] resolvedCore, InventoryCraftState snapshot)
	{
		byte[] identity = WeiyangCraftCn115.BuildCompassFusion(request);
		return CraftOnce(character, operationKey, identity, () =>
		{
			bool flag = request.UnverifiedTail != 47;
			if (!flag)
			{
				int slot = request.Slot;
				bool flag2 = ((slot < 0 || slot >= 100) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int slot = request.MaterialSlot;
				bool flag2 = ((slot < 100 || slot >= 200) ? true : false);
				flag3 = flag2;
			}
			if (flag3 || snapshot.Account != character.AccountId || snapshot.Character != character.Id)
			{
				throw new InvalidDataException("Invalid jade fusion identity");
			}
			InventoryItemRecord inventoryItemRecord = snapshot.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)request.Slot));
			InventoryItemRecord inventoryItemRecord2 = snapshot.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(47, (short)request.MaterialSlot));
			if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == request.Item && (object)inventoryItemRecord2 != null && inventoryItemRecord.State.Length == 212 && inventoryItemRecord2.State.Length == 212 && resolvedCore.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(2)) == inventoryItemRecord2.Item && inventoryItemRecord.State[109] == 0 && !Cn110InventorySortLocks.Locked(inventoryItemRecord.State) && inventoryItemRecord2.State[109] == 0 && !Cn110InventorySortLocks.Locked(inventoryItemRecord2.State))
			{
				PvfContentRecord pvfContentRecord = content.FindStackable(inventoryItemRecord.Item);
				uint resolvedItem = BinaryPrimitives.ReadUInt32LittleEndian(resolvedCore.AsSpan(2));
				PvfContentRecord? resolvedDef = resolvedItem == inventoryItemRecord.Item ? pvfContentRecord : content.FindStackable(resolvedItem);
				if ((object)pvfContentRecord != null && !(PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[compass]") && resolvedDef != null && PvfStackableInventoryRules.Read(resolvedDef).Type == "[compass]")
				{
					PvfWeiyangOddCatalog.Mount[] array = inventory.OddMounts(inventoryItemRecord2.Item);
					if (array != null && array.Length > 0 && !array.Contains(PvfWeiyangOddCatalog.Mount.Real, null))
					{
						if (!((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan(0, 2)).SequenceEqual((ReadOnlySpan<byte>)resolvedCore.AsSpan(0, 2)) || !((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan(6, 131)).SequenceEqual((ReadOnlySpan<byte>)resolvedCore.AsSpan(6, 131)) || !((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan(140)).SequenceEqual((ReadOnlySpan<byte>)resolvedCore.AsSpan(140)) || resolvedCore[137] < inventoryItemRecord.State[137] || BinaryPrimitives.ReadUInt16LittleEndian(resolvedCore.AsSpan(138)) <= BinaryPrimitives.ReadUInt16LittleEndian(inventoryItemRecord.State.AsSpan(138)))
						{
							throw new InvalidDataException("Jade fusion may only increase population and accumulated power");
						}
						SqliteInventoryStore sqliteInventoryStore = store;
						long accountId = character.AccountId;
						long id = character.Id;
						string key = operationKey;
						byte[] identity2 = identity;
						byte[] replacement = resolvedCore;
						EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
						uint gold = snapshot.Gold;
						EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
						byte[] response = WeiyangCraftCn115.BuildResult(new WeiyangCraftCn115.Result(0, inventoryItemRecord.Address.Slot));
						IReadOnlyList<EquipmentReplacement> replacements = new _003C_003Ez__ReadOnlySingleElementList<EquipmentReplacement>(new EquipmentReplacement(inventoryItemRecord2, null));
						IReadOnlyList<InventoryCraftRevision> craftRevisions = new _003C_003Ez__ReadOnlyArray<InventoryCraftRevision>(new InventoryCraftRevision[2]
						{
							new InventoryCraftRevision(inventoryItemRecord.Instance, snapshot.Revisions[inventoryItemRecord.Instance]),
							new InventoryCraftRevision(inventoryItemRecord2.Instance, snapshot.Revisions[inventoryItemRecord2.Instance])
						});
						uint? replacementItem = resolvedItem != inventoryItemRecord.Item ? resolvedItem : null;
						return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity2, inventoryItemRecord, replacement, materials, gold, 0u, shared, response, replacementItem, null, null, replacements, null, null, null, null, null, null, null, returnDestroyedFusion: false, null, null, null, craftRevisions);
					}
				}
			}
			throw new InvalidDataException("Invalid owned jade fusion instances");
		});
	}

	private (bool Real, string Rarity) Describe(uint item)
	{
		PvfContentRecord? item2 = content.FindEquipment(item) ?? throw new InvalidDataException("Odd definition is missing");
		PvfWeiyangOddCatalog.Mount[] array = inventory.OddMounts(item);
		if (PvfEquipmentRules.Read(item2)?.Type != "[odd]" || array.Length == 0)
		{
			throw new InvalidDataException("Source is not a current-client odd");
		}
		string item3 = PvfNpcShopCatalog.Scalar(item2, "[rarity]") switch
		{
			2u => "rare", 
			3u => "unique", 
			6u => "legendary", 
			4u => "epic", 
			_ => throw new InvalidDataException("Unsupported odd rarity"), 
		};
		return (Real: array.Length == 1 && array[0] == PvfWeiyangOddCatalog.Mount.Real, Rarity: item3);
	}

	internal uint RequestedCompoundMaterial(WeiyangCraftCn115.Compound request)
    {
        var first = Describe(request.FirstItem);
        var second = Describe(request.SecondItem);
        var required = costs.Quote(first.Real, first.Rarity, second.Rarity, (PvfWeiyangCompoundCostCatalog.CostMode)request.CostMode)
            .Where(row => row.Item != 0 && row.Count > 0).ToArray();
        if (required.Length != 1) throw new InvalidDataException("Invalid compound material recipe");
        return required[0].Item;
    }

    public Plan PrepareCompound(CharacterRecord character, WeiyangCraftCn115.Compound request, CashShopDelivery resolved, InventoryCraftState? snapshot = null)
	{
		byte[] identity = WeiyangCraftCn115.BuildCompound(request);
		InventoryCraftState inventoryCraftState = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
		if (inventoryCraftState.Account != character.AccountId || inventoryCraftState.Character != character.Id)
		{
			throw new InvalidDataException("Compound snapshot belongs to another character");
		}
		IReadOnlyList<InventoryItemRecord> stored = inventoryCraftState.Items;
		InventoryItemRecord inventoryItemRecord = Owned(request.FirstSlot, request.FirstItem);
		InventoryItemRecord inventoryItemRecord2 = Owned(request.SecondSlot, request.SecondItem);
		if (inventoryItemRecord.Instance == inventoryItemRecord2.Instance)
		{
			throw new InvalidDataException("Compound requires two distinct instances");
		}
		(bool, string) tuple = Describe(inventoryItemRecord.Item);
		(bool, string) tuple2 = Describe(inventoryItemRecord2.Item);
		(bool, string) tuple3 = Describe(resolved.Item);
		if (tuple.Item1 != tuple2.Item1 || tuple3.Item1 != tuple.Item1 || tuple.Item1 != inventoryItemRecord.Address.Slot < 100 || tuple2.Item1 != inventoryItemRecord2.Address.Slot < 100)
		{
			throw new InvalidDataException("Compound odd types or compartments differ");
		}
		if (resolved.Address.Space != 47 || (resolved.Address != inventoryItemRecord.Address && resolved.Address != inventoryItemRecord2.Address) || resolved.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(resolved.State.AsSpan(2)) != resolved.Item)
		{
			throw new InvalidDataException("Resolved compound result has invalid identity or destination");
		}
		PvfWeiyangCompoundCostCatalog.Cost[] source = costs.Quote(tuple.Item1, tuple.Item2, tuple2.Item2, (PvfWeiyangCompoundCostCatalog.CostMode)request.CostMode);
		PvfWeiyangCompoundCostCatalog.Cost[] array = source.Where((PvfWeiyangCompoundCostCatalog.Cost c) => c.Item != 0 && c.Count > 0).ToArray();
		if (array.Length != 1) throw new InvalidDataException("Compound material plan is unsupported");
        var cost = array[0];
        var materials = Cn110SpecialDungeonTransitions.CompoundMaterials(inventoryCraftState, Vault, content,
            request.MaterialSlot, checked((uint)cost.Item), checked((uint)cost.Count), inventory.ItemsNeverExpire);
        uint gold = inventoryCraftState.Gold;
        uint price = checked((uint)source.Where(c => c.Item == 0).Sum(c => (long)c.Count));
        var accountGold = Cn110SpecialDungeonTransitions.SplitGold(inventoryCraftState, price, out uint num4);
        CashShopDelivery cashShopDelivery = resolved with
		{
			State = resolved.State.ToArray(),
			Sockets = resolved.Sockets.ToArray(),
			Auxiliary = resolved.Auxiliary.ToArray()
		};
		BinaryPrimitives.WriteInt16LittleEndian(cashShopDelivery.State, cashShopDelivery.Address.Slot);
		return new Plan(character.AccountId, character.Id, identity, inventoryItemRecord, inventoryItemRecord2, materials.Bag, gold, num4, cashShopDelivery, WeiyangCraftCn115.BuildResult(new WeiyangCraftCn115.Result(0, cashShopDelivery.Address.Slot)))
		{
			VaultMaterials = materials.Vault,
			AccountGold = accountGold,
			Revisions = new _003C_003Ez__ReadOnlyArray<InventoryCraftRevision>(new InventoryCraftRevision[2]
			{
				new InventoryCraftRevision(inventoryItemRecord.Instance, inventoryCraftState.Revisions[inventoryItemRecord.Instance]),
				new InventoryCraftRevision(inventoryItemRecord2.Instance, inventoryCraftState.Revisions[inventoryItemRecord2.Instance])
			})
		};
		InventoryItemRecord Owned(int slot, uint item)
		{
			if ((slot < 0 || slot >= 200) ? true : false)
			{
				throw new InvalidDataException("Compound source must be in the unequipped odd bag");
			}
			InventoryItemRecord inventoryItemRecord3 = stored.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(47, (short)slot)) ?? throw new InvalidDataException("Compound source is absent or foreign");
			if (inventoryItemRecord3.Item != item || inventoryItemRecord3.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord3.State.AsSpan(2)) != item || inventoryItemRecord3.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord3.State))
			{
				throw new InvalidDataException("Compound source identity changed or locked");
			}
			return inventoryItemRecord3;
		}
	}

	public InventoryUseResult? CommitCompound(CharacterRecord character, string operationKey, Plan plan)
	{
		if (plan.Account != character.AccountId || plan.Character != character.Id)
		{
			throw new InvalidDataException("Compound plan belongs to another character");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] identity = plan.Identity;
		InventoryItemRecord first = plan.First;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint expectedGold = plan.ExpectedGold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		byte[] response = plan.Response;
		IReadOnlyList<CashShopDelivery> deliveries = new _003C_003Ez__ReadOnlySingleElementList<CashShopDelivery>(plan.Output);
		IReadOnlyList<EquipmentReplacement> replacements = new _003C_003Ez__ReadOnlySingleElementList<EquipmentReplacement>(new EquipmentReplacement(plan.Second, null));
		IReadOnlyList<InventoryCraftRevision> revisions = plan.Revisions;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, operationKey, identity, first, null, materials, expectedGold, goldCost, shared, response, null, null, deliveries, replacements, null, null, null, null, null, null, accountGold, returnDestroyedFusion: false, null, null, null, revisions, vaultMaterials: plan.VaultMaterials, vaultInitialCapacity: InitialVaultCapacity);
	}

	public InventoryUseResult? CompoundOnce(CharacterRecord character, string operationKey, WeiyangCraftCn115.Compound request, CashShopDelivery resolved, InventoryCraftState? snapshot = null)
	{
		byte[] identity = WeiyangCraftCn115.BuildCompound(request);
		return CraftOnce(character, operationKey, identity, () => CommitCompound(character, operationKey, PrepareCompound(character, request, resolved, snapshot)));
	}

	private InventoryUseResult? CraftOnce(CharacterRecord character, string key, byte[] identity, Func<InventoryUseResult?> commit)
	{
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		try
		{
			return commit() ?? store.FindUse(character.AccountId, character.Id, key, identity);
		}
		catch (InvalidDataException)
		{
			InventoryUseResult inventoryUseResult2 = store.FindUse(character.AccountId, character.Id, key, identity);
			if ((object)inventoryUseResult2 != null)
			{
				return inventoryUseResult2;
			}
			throw;
		}
	}

	private EquipmentMaterialConsumption[] SelectedMaterials(InventoryCraftState state, int slot, uint item, int count)
	{
		if (count < 0)
		{
			throw new InvalidDataException("Negative authored material cost");
		}
		if (count == 0)
		{
			return Array.Empty<EquipmentMaterialConsumption>();
		}
		if ((slot < 0 || slot > 32767) ? true : false)
		{
			throw new InvalidDataException("Invalid selected material slot");
		}
		InventoryItemRecord selected = state.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)slot));
		PvfContentRecord pvfContentRecord = default;
		int num;
		if ((object)selected != null && Valid(selected))
		{
			pvfContentRecord = content.FindStackable(item);
			num = (((object)pvfContentRecord == null) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		DateTimeOffset now = DateTimeOffset.UtcNow;
		PvfStackableInventoryRules.Rule? matRule = null;
		if (!flag)
		{
			matRule = PvfStackableInventoryRules.Read(pvfContentRecord);
			string type = matRule.Type;
			flag = (type != "[material]" && type != "[material expert job]") || Cn115ItemExpiration.IsExpired(selected.State, matRule.ExpirationLocal, now, inventory.ItemsNeverExpire);
		}
		if (flag)
		{
			throw new InvalidDataException("Selected authored material is absent, expired or invalid");
		}
		uint num2 = checked((uint)count);
		List<EquipmentMaterialConsumption> list = new List<EquipmentMaterialConsumption>();
		foreach (InventoryItemRecord item2 in from i in state.Items
			where Valid(i) && !Cn115ItemExpiration.IsExpired(i.State, matRule!.ExpirationLocal, now, inventory.ItemsNeverExpire)
			orderby (i.Instance != selected.Instance) ? 1 : 0, i.Address.Slot
			select i)
		{
			uint num3 = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(6)), num2);
			if (num3 != 0)
			{
				list.Add(new EquipmentMaterialConsumption(item2, num3));
				num2 -= num3;
			}
			if (num2 == 0)
			{
				break;
			}
		}
		if (num2 != 0)
		{
			throw new InvalidDataException("Insufficient authored sealing material");
		}
		return list.ToArray();
		bool Valid(InventoryItemRecord row)
		{
			if (row.Address.Space == 0 && row.Address.Slot >= 2 && row.Item == item && row.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) == item && row.Sockets.Length == 0 && row.Auxiliary.Length == 0)
			{
				byte[] fusion = row.Fusion;
				return fusion == null || fusion.Length <= 0;
			}
			return false;
		}
	}

	public SealingPlan PrepareSealing(CharacterRecord character, WeiyangCraftCn115.Sealing request, PvfWeiyangSealingCatalog sealing, byte[] resolvedCore, InventoryCraftState? snapshot = null)
	{
		InventoryCraftState inventoryCraftState = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
		bool flag = inventoryCraftState.Account != character.AccountId || inventoryCraftState.Character != character.Id;
		if (!flag)
		{
			int slot = request.Slot;
			bool flag2 = ((slot < 0 || slot >= 200) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid owned sealing snapshot or source slot");
		}
		InventoryItemRecord inventoryItemRecord = inventoryCraftState.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(47, (short)request.Slot));
		if ((object)inventoryItemRecord == null || inventoryItemRecord.Item != request.Item || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || inventoryItemRecord.State[13] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord.State) || inventoryItemRecord.State[109] != 0)
		{
			throw new InvalidDataException("Unequipped unsealed source identity is invalid or locked");
		}
		JsonElement[] sourceAttach = PvfUpgradeTicket.Values(content.FindEquipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing source odd metadata"), "[attach type]");
		if (sourceAttach.Length != 1 || sourceAttach[0].GetString() != "[sealing]")
		{
			throw new InvalidDataException("Sealing source is not a PVF sealing item");
		}
		(bool, string) tuple = Describe(inventoryItemRecord.Item);
		if (tuple.Item1 != inventoryItemRecord.Address.Slot < 100 || resolvedCore.Length != 212 || resolvedCore[13] != 1)
		{
			throw new InvalidDataException("Invalid resolved sealing kind or full core");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(resolvedCore.AsSpan(2));
		(bool, string) tuple2 = Describe(num);
		(bool, string) tuple3 = tuple;
		if (tuple2.Item1 != tuple3.Item1 || tuple2.Item2 != tuple3.Item2 || !inventory.OddMounts(inventoryItemRecord.Item).Order().SequenceEqual(inventory.OddMounts(num).Order()))
		{
			throw new InvalidDataException("Sealing changes authored rarity or mounting type");
		}
		JsonElement[] array = PvfUpgradeTicket.Values(content.FindEquipment(num), "[attach type]");
		if (array.Length != 1 || array[0].GetString() != "[sealing]")
		{
			throw new InvalidDataException("Sealing target is not a PVF sealing item");
		}
		byte[] array2 = inventoryItemRecord.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), num);
		array2[13] = 1;
		BinaryPrimitives.WriteInt16LittleEndian(array2, inventoryItemRecord.Address.Slot);
		if (!((ReadOnlySpan<byte>)array2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)resolvedCore))
		{
			throw new InvalidDataException("Sealing conversion alters unrelated instance fields");
		}
		PvfWeiyangSealingCatalog.Cost cost = sealing.Quote(inventoryItemRecord.State, tuple.Item1);
		return new SealingPlan(character.AccountId, character.Id, WeiyangCraftCn115.BuildSealing(request), inventoryItemRecord, SelectedMaterials(inventoryCraftState, request.MaterialSlot, cost.Item, cost.Count), inventoryCraftState.Gold, array2, WeiyangCraftCn115.BuildResult(new WeiyangCraftCn115.Result(0, inventoryItemRecord.Address.Slot)), new InventoryCraftRevision(inventoryItemRecord.Instance, inventoryCraftState.Revisions[inventoryItemRecord.Instance]));
	}

	public InventoryUseResult? CommitSealing(CharacterRecord character, string key, SealingPlan plan)
	{
		if (plan.Account != character.AccountId || plan.Character != character.Id)
		{
			throw new InvalidDataException("Foreign sealing plan");
		}
		return store.EnhanceOnce(character.AccountId, character.Id, key, plan.Identity, plan.Source, plan.Replacement, plan.Materials, plan.ExpectedGold, 0u, Array.Empty<EquipmentSharedConsumption>(), plan.Response, BinaryPrimitives.ReadUInt32LittleEndian(plan.Replacement.AsSpan(2)), null, null, null, null, null, null, null, null, null, null, returnDestroyedFusion: false, null, null, null, new _003C_003Ez__ReadOnlySingleElementList<InventoryCraftRevision>(plan.Revision));
	}

	public CompassCompoundPlan PrepareCompassCompound(CharacterRecord character, WeiyangCraftCn115.CompassCompound request, PvfWeiyangCatalog catalog, CashShopDelivery resolved, uint resolvedGoldCost, InventoryCraftState? snapshot = null)
	{
		InventoryCraftState state = snapshot ?? store.ReadCraftState(character.AccountId, character.Id);
		if (state.Account != character.AccountId || state.Character != character.Id)
		{
			throw new InvalidDataException("Foreign compass compound snapshot");
		}
		InventoryItemRecord[] array = new WeiyangCraftCn115.CompassInput[4] { request.First, request.Second, request.Third, request.Fourth }.Select((WeiyangCraftCn115.CompassInput input) =>
		{
			int slot = input.Slot;
			if ((slot < 0 || slot >= 100) ? true : false)
			{
				throw new InvalidDataException("Invalid compass compound slot");
			}
			InventoryItemRecord inventoryItemRecord = state.Items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(48, (short)input.Slot));
			if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == input.Item && inventoryItemRecord.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == inventoryItemRecord.Item && inventoryItemRecord.State[109] == 0 && !Cn110InventorySortLocks.Locked(inventoryItemRecord.State) && catalog.Routes.ContainsKey(checked((int)inventoryItemRecord.Item)))
			{
				PvfContentRecord pvfContentRecord2 = content.FindStackable(inventoryItemRecord.Item);
				if ((object)pvfContentRecord2 != null && !(PvfStackableInventoryRules.Read(pvfContentRecord2).Type != "[compass]"))
				{
					return inventoryItemRecord;
				}
			}
			throw new InvalidDataException("Owned current compass compound source is absent");
		}).ToArray();
		if (array.Select((InventoryItemRecord i) => i.Instance).Distinct().Count() != 4)
		{
			throw new InvalidDataException("Compass compound requires four distinct instances");
		}
		catalog.ValidateCompassCompoundOutput(array.Select((InventoryItemRecord i) => i.Item).ToArray(), resolved.Item);
		var accountGold = Cn110SpecialDungeonTransitions.SplitGold(state, resolvedGoldCost, out uint carried);
        if (resolved.Instance == 0L && resolved.Address.Space == 48 && array.Any((InventoryItemRecord i) => i.Address == resolved.Address) && resolved.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(resolved.State.AsSpan(2)) == resolved.Item && catalog.Routes.ContainsKey(checked((int)resolved.Item)))
		{
			PvfContentRecord pvfContentRecord = content.FindStackable(resolved.Item);
			if ((object)pvfContentRecord != null && !(PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[compass]") && resolved.Sockets.Length == 0 && resolved.Auxiliary.Length == 0)
			{
				byte[] fusion = resolved.Fusion;
				if (fusion == null || fusion.Length <= 0)
				{
					CashShopDelivery cashShopDelivery = resolved with
					{
						State = resolved.State.ToArray(),
						Sockets = Array.Empty<byte>(),
						Auxiliary = Array.Empty<byte>()
					};
					BinaryPrimitives.WriteInt16LittleEndian(cashShopDelivery.State, cashShopDelivery.Address.Slot);
					return new CompassCompoundPlan(character.AccountId, character.Id, WeiyangCraftCn115.BuildCompassCompound(request), array, state.Gold, carried, cashShopDelivery, WeiyangCraftCn115.BuildResult(new WeiyangCraftCn115.Result(0, cashShopDelivery.Address.Slot)), array.Select((InventoryItemRecord i) => new InventoryCraftRevision(i.Instance, state.Revisions[i.Instance])).ToArray()) { AccountGold = accountGold };
				}
			}
		}
		throw new InvalidDataException("Resolved compass outcome/cost/destination is invalid");
	}

	public InventoryUseResult? CommitCompassCompound(CharacterRecord character, string key, CompassCompoundPlan plan)
	{
		if (plan.Account != character.AccountId || plan.Character != character.Id)
		{
			throw new InvalidDataException("Foreign compass compound plan");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		byte[] identity = plan.Identity;
		InventoryItemRecord target = plan.Sources[0];
		EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
		uint expectedGold = plan.ExpectedGold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		byte[] response = plan.Response;
		IReadOnlyList<EquipmentReplacement> replacements = (from i in plan.Sources.Skip(1)
			select new EquipmentReplacement(i, null)).ToArray();
		IReadOnlyList<CashShopDelivery> deliveries = new _003C_003Ez__ReadOnlySingleElementList<CashShopDelivery>(plan.Output);
		IReadOnlyList<InventoryCraftRevision> revisions = plan.Revisions;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, target, null, materials, expectedGold, goldCost, shared, response, null, null, deliveries, replacements, null, null, null, null, null, null, plan.AccountGold, returnDestroyedFusion: false, null, null, null, revisions);
	}
}
