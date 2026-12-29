using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record TownChatEffect(ushort OpCode, uint ItemId, int Parameter);

public sealed class Cn115SoleEquipment(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfSoleEquipmentCatalog catalog, Func<int, int, int>? random = null)
{
	private static readonly Dictionary<uint, string> TownChatEffects = new Dictionary<uint, string>
	{
		[100354181u] = "膜拜",
		[100391142u] = "万千气象",
		[100346156u] = "黑雨将至",
		[100323675u] = "照临世间"
	};

	private readonly Dictionary<(long Character, uint Item), long> chatEffectCooldown = new();
	private PvfStringTable? _chatConditionStrings;

	public Cn115Storage? PrecisionStorage(CharacterRecord character) => inventory.EquipmentVault is { } vault &&
		(options.ArmoryUseVaultMaterials || options.PermitSelectedVaultMaterials && vault.Enabled(character)) ? vault.Storage : null;

	public TownChatEffect? TryTriggerTownChatEffect(CharacterRecord character, string text)
	{
		string trimmed = text.Trim();
		if (!TownChatEffects.ContainsValue(trimmed)) return null;
		var worn = store.List(character.AccountId, character.Id).Where(i => i.Address.Space == 3)
			.ToDictionary(i => i.Address.Slot);
		foreach (var item in worn.Values)
		{
			if (!TownChatEffects.TryGetValue(item.Item, out var phrase) || phrase != trimmed ||
				item.State.Length != 212 || item.State[13] != 0 ||
				Cn115ItemExpiration.IsExpired(item.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire) ||
				BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
				catalog.Find(item.Item) is not { } rule || SoleEquipmentCn115.Quality(item.State) < rule.Maximum ||
				!MeetsTownChatEffectConditions(character, item.Item, worn)) continue;
			var key = (character.Id, item.Item);
			long now = Environment.TickCount64;
			lock (chatEffectCooldown)
			{
				if (chatEffectCooldown.TryGetValue(key, out long last) && now - last < 600_000) return null;
				if (chatEffectCooldown.Count >= 1024)
					foreach (var expired in chatEffectCooldown.Where(x => now - x.Value >= 600_000).Select(x => x.Key).ToArray())
						chatEffectCooldown.Remove(expired);
				chatEffectCooldown[key] = now;
			}
			return BuildTownChatEffect(item.Item);
		}
		return null;
	}

	private TownChatEffect BuildTownChatEffect(uint itemId)
	{
		// Transparent server layout captured 2026-12-29:
		// 2653 = [u16 actor][u32 itemId][u32 weatherEffectId] for magic stone/earring;
		// 2779 = [u32 effectIndex][u16 actor] for support/ring.
		return itemId switch
		{
			100354181u => new TownChatEffect(2653, itemId, -1),
			100391142u => new TownChatEffect(2653, itemId, (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(2, 5)),
			100346156u => new TownChatEffect(2779, itemId, 0),
			100323675u => new TownChatEffect(2779, itemId, 1),
			_ => throw new InvalidDataException($"Unknown sole chatting effect item {itemId}")
		};
	}

	private bool MeetsTownChatEffectConditions(CharacterRecord character, uint itemId,
		IReadOnlyDictionary<short, InventoryItemRecord> worn)
	{
		switch (itemId)
		{
		case 100346156u:
		{
			// 黑雨将至（左槽）：装备完成净化的狄瑞吉武器或灾厄武器 + 穿戴5个部位侵蚀/启圣/圣遗物防具。
			if (!worn.TryGetValue(12, out InventoryItemRecord? weapon) || !IsPurifiedDiregieOrCalamityWeapon(weapon.Item))
			{
				return false;
			}
			for (short slot = 14; slot <= 18; slot++)
			{
				if (!worn.TryGetValue(slot, out InventoryItemRecord? armor))
				{
					return false;
				}
				if (inventory.Armory.ArmorStage(armor.Item) < 1)
				{
					return false;
				}
			}
			return true;
		}
		case 100323675u:
		{
			// 照临世间（戒指）：解锁默示之真谛第九阶段（誓约强化 9 级）+ 穿戴5个部位圣遗物防具。
			byte[]? reinforce = store.ReadOathReinforceState(character.AccountId, character.Id);
			if (reinforce == null || reinforce.Length == 0 || reinforce[0] < 9)
			{
				return false;
			}
			for (short slot = 14; slot <= 18; slot++)
			{
				if (!worn.TryGetValue(slot, out InventoryItemRecord? armor) || !Cn115HolyEquipmentCatalog.IsBaseItem(armor.Item))
				{
					return false;
				}
			}
			return true;
		}
		default:
			return true;
		}
	}

	private bool IsPurifiedDiregieOrCalamityWeapon(uint itemId)
	{
		if (itemId == 0)
		{
			return false;
		}
		try
		{
			PvfContentRecord? record = inventory.Equipment(itemId);
			if (record == null || !record.Sections.TryGetProperty("[name]", out System.Text.Json.JsonElement nameSection)
				|| nameSection.GetArrayLength() == 0 || nameSection[0].GetArrayLength() == 0)
			{
				return false;
			}
			string raw = nameSection[0][0].GetString() ?? "";
			string name = raw;
			PvfGameContent? current = PvfGameContent.Current;
			if (current != null)
			{
				_chatConditionStrings ??= new PvfStringTable(current.Documents);
				name = _chatConditionStrings.Expand(raw);
			}
			return name.StartsWith("(黑雨)", StringComparison.Ordinal)
				|| name.StartsWith("（黑雨）", StringComparison.Ordinal)
				|| name.StartsWith("灾厄之", StringComparison.Ordinal);
		}
		catch (Exception)
		{
			return false;
		}
	}

	public InventoryUseResult Execute(CharacterRecord character, ushort op, string key, byte[] identity)
	{
		if ((uint)(op - 2289) > 1u && op != 2475)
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
		IReadOnlyDictionary<uint, long>? costs = null;
		InventoryItemRecord? optionTarget = null;
		byte[]? optionReplacement = null;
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
		else if (op == 2475)
		{
			SoleEquipmentCn115.OptionRequest optionRequest = SoleEquipmentCn115.ParseOption(identity);
			optionTarget = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(optionRequest.Space, optionRequest.Slot)) ?? throw new InvalidDataException("Missing owned sole equipment");
			if (optionTarget.Item != optionRequest.Item || optionTarget.State.Length != 212 || optionTarget.State[13] != 0 ||
				optionTarget.State[109] != 0 || Cn110InventorySortLocks.Locked(optionTarget.State) ||
				Cn115ItemExpiration.IsExpired(optionTarget.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire) ||
				BinaryPrimitives.ReadUInt32LittleEndian(optionTarget.State.AsSpan(2)) != optionTarget.Item)
			{
				throw new InvalidDataException("Invalid sole option item identity");
			}
			PvfSoleEquipmentCatalog.Rule optionRule = catalog.Find(optionTarget.Item) ?? throw new InvalidDataException("Not a PVF sole equipment");
			if (optionRule.Options.Length == 0 || Array.IndexOf(optionRule.Options, optionRequest.Option) < 0)
			{
				throw new InvalidDataException("Invalid sole option selection");
			}
			if (SoleEquipmentCn115.Quality(optionTarget.State) < optionRule.Maximum)
			{
				throw new InvalidDataException("Sole option change requires maximum precision");
			}
			optionReplacement = SoleEquipmentCn115.WithOption(optionTarget.State, optionRequest.Option);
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
		Cn110ArmoryCosts.Payment? payment = null;
		Cn115EquipmentCosts.Plan plan2;
		if (op == 2475)
		{
			uint walletBefore = checked((uint)store.Gold(character.AccountId, character.Id));
			plan2 = new Cn115EquipmentCosts.Plan(walletBefore, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<(uint, uint)>());
		}
		else
		{
			IReadOnlyDictionary<uint, long> paymentCosts = costs ?? throw new InvalidDataException("Missing PVF sole payment group");
			payment = PrecisionStorage(character) is { } vault
				? new Cn110ArmoryCosts(store, delivery, options, vault).Quote(character, readOnlyList, paymentCosts, allowAccountGold: true, preferAccountVaultGold: true)
				: null;
			plan2 = payment?.Bag ?? new Cn115EquipmentCosts(store, delivery, options).Quote(character, readOnlyList, paymentCosts);
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		InventoryItemRecord target = optionTarget ?? inventoryItemRecord!;
		byte[] replacement = optionReplacement ?? array!;
		EquipmentMaterialConsumption[] materials = plan2.Materials;
		uint gold = plan2.Gold;
		uint goldCost = plan2.GoldCost;
		EquipmentSharedConsumption[] shared = plan2.Shared;
		byte[] response = SoleEquipmentCn115.Result(success: true, 0);
		IReadOnlyList<CashShopDelivery> deliveries = array2;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, target, replacement, materials, gold, goldCost, shared, response, null, null, deliveries, accountGold: plan2.AccountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Sole equipment state changed before commit");
	}

	public sealed record ResealOutcome(InventoryUseResult Use, ItemAddress TargetAddress, bool UsedVault, int Option);

	public static bool IsSoleResealRequest(ReadOnlySpan<byte> identity, out uint itemId, out int option)
	{
		itemId = 0;
		option = -1;
		if (identity.Length != 16)
		{
			return false;
		}
		byte space = identity[6];
		itemId = BinaryPrimitives.ReadUInt32LittleEndian(identity.Slice(2));
		short boxSlot = BinaryPrimitives.ReadInt16LittleEndian(identity.Slice(7));
		option = BinaryPrimitives.ReadInt32LittleEndian(identity.Slice(11));
		return space is (0 or 3) && boxSlot == 0 && (itemId == 100354181u || itemId == 100391142u) && option is (0 or 1) && identity[15] == 0;
	}

	public ResealOutcome TryReseal(CharacterRecord character, string key, byte[] identity)
	{
		if (!IsSoleResealRequest(identity, out uint itemId, out int option))
		{
			throw new InvalidDataException("Not a sole reseal C81 request");
		}
		short slot = BinaryPrimitives.ReadInt16LittleEndian(identity);
		byte space = identity[6];
		ItemAddress address = new ItemAddress(space, slot);
		if (store.FindUse(character.AccountId, character.Id, key, identity) is { } replay)
			return new ResealOutcome(replay, address, PrecisionStorage(character) != null, option);
		IReadOnlyList<InventoryItemRecord> owned = store.List(character.AccountId, character.Id);
		InventoryItemRecord target = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == address) ?? throw new InvalidDataException("Missing owned sole equipment for reseal");
		if (target.Item != itemId || target.State.Length != 212 || catalog.Find(itemId) == null || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != itemId)
		{
			throw new InvalidDataException("Invalid sole equipment identity for reseal");
		}
		if (target.State[13] != 0 || target.State[109] != 0 || target.State[19] > 4 || Cn110InventorySortLocks.Locked(target.State) ||
			Cn115ItemExpiration.IsExpired(target.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorLockedOrSealed, "Sole equipment is locked, sealed or expired");
		}
		int used = (target.State[10] >> 5) & 7;
		if (used >= 4)
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorLockedOrSealed, "Sole equipment reseal count exhausted");
		}
		byte[] replacement = (byte[])target.State.Clone();
		replacement[10] = (byte)((target.State[10] & 0x1F) | (((used + 1) & 7) << 5));
		replacement[13] = 1;

		Dictionary<uint, long> costs = new Dictionary<uint, long>
		{
			[(itemId == 100391142u) ? 10407241u : 10404807u] = 200L,
			[10404719u] = 500L,
			[10361516u] = 1L
		};
		if (option == 0)
		{
			costs[10401346u] = 10000L;
		}
		else
		{
			costs[0u] = 50000000L;
		}
		Cn110ArmoryCosts.Payment? payment = null;
		Cn115EquipmentCosts.Plan plan;
		if (PrecisionStorage(character) is { } vault)
		{
			try
			{
				payment = new Cn110ArmoryCosts(store, delivery, options, vault).Quote(character, owned, costs, allowAccountGold: true, preferAccountVaultGold: true);
			}
			catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, ex.Message);
			}
			plan = payment.Bag;
		}
		else
		{
			try
			{
				plan = new Cn115EquipmentCosts(store, delivery, options).Quote(character, owned, costs);
			}
			catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInsufficientMaterial, ex.Message);
			}
		}
		byte[] response = EquipmentQualityCn115.Success(0, 0, EquipmentQualityCn115.ResultKeepWindow);
		InventoryUseResult use = store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, replacement, plan.Materials, plan.Gold, plan.GoldCost, plan.Shared, response, accountGold: plan.AccountGold, vaultMaterials: payment?.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Sole equipment reseal state changed before commit");
		return new ResealOutcome(use, address, (payment?.Vault.Length ?? 0) > 0 || plan.AccountGold != null, option);
	}
}
