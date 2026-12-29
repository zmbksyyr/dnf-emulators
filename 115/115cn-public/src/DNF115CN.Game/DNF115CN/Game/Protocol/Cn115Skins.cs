using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Skins(PvfSkinCatalog catalog, SqliteSkinStore store, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options)
{
	public bool WeaponRegistration { get; init; }
	public TimeProvider Clock { get; init; } = TimeProvider.System;
	public sealed class WeaponRegistrationRefused(string message, bool alreadyOwned = false) : Exception(message)
	{
		public byte[] Response(EtcItemCn115.Request request) => alreadyOwned
			? EtcItemCn115.Result(request, consumed: 0)
			: EtcItemCn115.Result(request, 1);
	}

	private bool CanCollect(CharacterRecord character, uint id)
	{
		if (id is 0 or uint.MaxValue || catalog.Page(id).HasValue) return false;
		var rule = inventory.Rule(id);
		var job = PvfEnchantmentRules.ResolveJobToken(character.Job, inventory.JobToken(character));
		return rule?.Type == "[weapon]" && (rule.Jobs.Contains("[all]") || (job != null && rule.Jobs.Contains(job)));
	}

	internal MorphDelivery LinusDelivery(CharacterRecord character, uint weapon, PvfContentRecord product)
	{
		if (!WeaponRegistration || product.Id != 490012391) return MorphDelivery.Product;
		var attach = PvfUpgradeTicket.Values(product, "[attach type]");
		if (attach.Length != 1 || attach[0].ToString() != "[account]") return MorphDelivery.Product;
		return CanCollect(character, weapon) && catalog.Unlock(product, inventory.ItemsNeverExpire, weapon).Skin == weapon
			? MorphDelivery.Register : MorphDelivery.AccountProduct;
	}

	public uint[] WeaponPage(CharacterRecord character, SkinOwnership owned) =>
		owned.Character.Concat(owned.Account).Concat(store.SiblingSkinIds(character.AccountId, character.Id))
			.Distinct().Where(id => CanCollect(character, id)).Order().ToArray();

	public uint ActiveWeapon(CharacterRecord character)
	{
		if (!WeaponRegistration) return 0;
		uint id = store.SelectedWeapon(character.AccountId, character.Id);
		return CanCollect(character, id) ? id : 0;
	}

	public const uint RegisterAction = 198u;

	public const uint LegacyRegisterAction = 169u;

	public static bool HandlesAction(uint action)
	{
		return action is RegisterAction or LegacyRegisterAction;
	}

	private readonly byte[] trailer = Convert.FromHexString(options.DefaultSkinTrailerHex);

	private static readonly HashSet<string> SkinMetadata = new HashSet<string>
	{
		"[action type]", "[action target]", "[action expiration info]", "[action usable place]", "[icon marks]", "[item category]", "[value]", "[string data]", "[damage font info]", "[index]",
		"[expiration info]", "[need material]", "[purchase limit]", "[bidding start price]", "[mileage item version]", "[overlap skin storage check]", "[check already own]", "[booster selection is check same stackable item in inventory]", "[hide booster info]", "[effect maintenance]",
		"[cooltime maintenance]", "[medal]", "[need pvp rank grade]", "[impossible contents]", "[stat change duration]"
	};

	private byte[] Pages
	{
		get
		{
			List<byte> pages = new List<byte>(6) { 0 };
			if (catalog.SupportsCutscenes) pages.Add(1);
			pages.Add(2);
			if (catalog.SupportsEmoticons) pages.Add(3);
			if (catalog.SupportsSprays) pages.Add(7);
			if (catalog.SupportsAirshipEffects) pages.Add(8);
			return pages.ToArray();
		}
	}

	private uint[] Categories
	{
		get
		{
			List<uint> categories = new List<uint>(7) { 0u };
			if (catalog.SupportsCutscenes) categories.Add(1u);
			categories.Add(2u);
			if (catalog.SupportsEmoticons) categories.Add(3u);
			categories.Add(6u);
			if (catalog.SupportsSprays) categories.Add(7u);
			if (catalog.SupportsAirshipEffects) categories.Add(8u);
			return categories.ToArray();
		}
	}

	public SkinStorageCn115.Selection Select(CharacterRecord character, ReadOnlySpan<byte> plain)
	{
		SkinStorageCn115.Selection r = SkinStorageCn115.Parse(plain);
		if (r.Category == 0 && (r.Context == 0 || r.Context == 4) && r.Ids[0] != 0 && catalog.IsRaidPartyListFrame(r.Ids[0]) && r.Ids.Skip(1).All((uint id) => id == 0))
		{
			if (!store.UpdateRaidFrame(character.AccountId, character.Id, r.Ids[0], add: r.Context == 0, catalog.RaidPartyListFrame))
			{
				throw new InvalidDataException("Selected raid party list frame is not owned by this character/account");
			}
			return r;
		}
		if (r.Context != 0)
		{
			throw new InvalidDataException($"Unsupported skin selection context {r.Context} for category {r.Category}");
		}
		if (r.Category == 4)
		{
			uint id = r.Ids[0];
			if (!WeaponRegistration || r.Ids.Skip(1).Any(v => v != 0) || (id != 0 && !CanCollect(character,id)) ||
			    !store.SelectWeapon(character.AccountId, character.Id, id))
				throw new InvalidDataException("Weapon appearance not owned or incompatible");
			return r;
		}
		int count = SkinStorageCn115.Width(r.Category);
		if (r.Ids.Skip(count).Any((uint i) => i != 0) || r.Ids.Take(count).Where((uint id, int i) => !catalog.Fits(id, r.Category, i)).Any())
		{
			throw new InvalidDataException("Skin selection family or extent mismatch");
		}
		if (!store.Select(character.AccountId, character.Id, r.Category, r.Ids.Take(count).ToArray(), catalog.Defaults(r.Category).ToHashSet()))
		{
			throw new InvalidDataException("Selected skin is not owned by this character/account");
		}
		return r;
	}

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (!HandlesAction(r.Action) || r.SourceSpace != 0 || r.SourceSlot < 3 || r.TargetSpace != 0 || r.TargetSlot != 0)
		{
			throw new InvalidDataException("Unsupported skin registration source");
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned skin consumable");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing skin item PVF");
		uint? weapon = null;
		if (WeaponRegistration && inventoryItemRecord.Item is 10308800 or 490012391)
		{
			if (inventoryItemRecord.State.Length != 212 || Cn110InventorySortLocks.Locked(inventoryItemRecord.State) || inventoryItemRecord.State[109] != 0)
				throw new WeaponRegistrationRefused("道具已锁定或状态异常。");
			weapon = EquipmentEnhancementCn115.Read(inventoryItemRecord.State).Card;
			if (!CanCollect(character, weapon.Value))
				throw new WeaponRegistrationRefused("该外观不适用于当前职业，或来源武器无效。");
			var owned = store.Read(character.AccountId, character.Id);
			if (owned.Character.Contains(weapon.Value) || owned.Account.Contains(weapon.Value) ||
			    store.SiblingSkinIds(character.AccountId, character.Id).Contains(weapon.Value))
				throw new WeaponRegistrationRefused("已收藏该武器外观，道具未消耗。", alreadyOwned: true);
		}
		SkinUnlock skinUnlock = catalog.Unlock(pvfContentRecord, inventory.ItemsNeverExpire, weapon);
		// Preserve native mold/product validation and item consumption, share the unlock only.
		if (weapon.HasValue) skinUnlock = skinUnlock with { AccountWide = true };
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		string[] unhandled = rule.UnhandledSections.Where((string s) => !SkinMetadata.Contains(s)).ToArray();
		if (unhandled.Length != 0)
		{
			throw new InvalidDataException($"Skin consumable {inventoryItemRecord.Item} has unhandled PVF sections: {string.Join(", ", unhandled)}");
		}
		if (rule.Type != "[waste]" || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || inventoryItemRecord.Sockets.Length != 0 || inventoryItemRecord.Auxiliary.Length != 0 || (inventoryItemRecord.Fusion != null && inventoryItemRecord.Fusion.Length > 0) || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException($"Skin consumable {inventoryItemRecord.Item} eligibility failed (type={rule.Type}, minLv={rule.MinimumLevel}, charLv={character.Level}, job={inventory.JobToken(character)})");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		byte[] array = num switch
		{
			0u => throw new InvalidDataException("Empty skin consumable"), 
			1u => null, 
			_ => inventoryItemRecord.State.ToArray(), 
		};
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
		}
		object obj;
		if (rule.CooldownMilliseconds != 0)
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
			obj = new InventoryUseCooldown(key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + rule.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		var result = items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), null, cooldown, null, 0L, null, null, null, null, skinUnlock, null, null, null, null, null, null, null, null, null, null, null, 0);
		if (result == null && weapon.HasValue)
			throw new WeaponRegistrationRefused("武器外观正在冷却、已收藏或道具状态已变化，请核对后再试。");
		return result ?? throw new InvalidDataException("Skin is already owned, on cooldown or source changed; no item consumed");
	}

	private uint[] ResolveSelected(CharacterRecord character, SkinOwnership owned, uint category)
	{
		uint[] defaults = catalog.Defaults(category);
		uint[] array2 = store.Selected(character.AccountId, character.Id, category) ?? defaults;
		if (array2.Length != defaults.Length)
		{
			array2 = defaults;
		}
		bool zeroAllowed = category is 1u or 3u;
		return array2.Select((uint id, int num) => (!catalog.Fits(id, category, num) || (id != 0 && !catalog.IsDefault(id) && !owned.Character.Contains(id) && !owned.Account.Contains(id))) ? (zeroAllowed ? 0u : defaults[num]) : id).ToArray();
	}

	private uint[]? ResolveRaidFrames(CharacterRecord character, SkinOwnership owned)
	{
		if (!catalog.SupportsRaidPartyListFrames)
		{
			return null;
		}
		uint[] saved = store.SelectedRaidFrames(character.AccountId, character.Id)
			.Where((uint id) => catalog.IsRaidPartyListFrame(id) && (catalog.IsDefault(id) || owned.Character.Contains(id) || owned.Account.Contains(id)))
			.ToArray();
		return saved.Length != 0 ? saved : new uint[1] { catalog.RaidPartyListFrame!.Value };
	}

	public async Task SendSnapshotAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		SkinOwnership owned = store.Read(character.AccountId, character.Id);
		foreach (byte page in Pages)
		{
			uint[] second = page switch
			{
				0 => catalog.RaidPartyListFrame.HasValue ? catalog.Frames.Append(catalog.RaidPartyListFrame.Value).ToArray() : catalog.Frames, 
				1 => catalog.Cutscenes.Where((uint id) => id != 0).ToArray(), 
				2 => new uint[2] { catalog.NormalFont, catalog.CumulativeFont }, 
				7 => catalog.DefaultSpray.HasValue ? new uint[1] { catalog.DefaultSpray.Value } : Array.Empty<uint>(), 
				8 => catalog.DefaultAirship.HasValue ? new uint[1] { catalog.DefaultAirship.Value } : Array.Empty<uint>(), 
				_ => Array.Empty<uint>(), 
			};
			uint[] account = owned.Account.Where((uint id) => catalog.Page(id) == page).Order().ToArray();
			HashSet<uint> accountSet = account.ToHashSet();
			uint[] character2 = owned.Character.Where((uint id) => catalog.Page(id) == page && !accountSet.Contains(id)).Concat(second).Distinct()
				.Order()
				.ToArray();
			await SendAsync(connection, 0, 1545, SkinStorageCn115.Owned(page, character2, account, trailer), ct);
		}
		if (WeaponRegistration)
		{
			await SendAsync(connection, 0, 1545, SkinStorageCn115.Owned(4, WeaponPage(character, owned), Array.Empty<uint>(), trailer), ct);
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(4, [ActiveWeapon(character)], trailer), ct);
		}
		foreach (uint category in Categories)
		{
			uint[] ids = ResolveSelected(character, owned, category);
			uint[]? raidFrames = (category == 0) ? ResolveRaidFrames(character, owned) : null;
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(category, ids, trailer, raidFrames), ct);
		}
	}

	// Keep the equipped avatar in the equipment list. Apply the visual selection after the list.
	public Action<GameConnectionState, string, uint>? WeaponRestored { get; set; }

	private sealed class LoginSelection
	{
		public SemaphoreSlim Gate { get; } = new(1, 1);
		public DNF115CN.Game.Sessions.LogicalSession.IdentityStamp? Completed;
	}
	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameConnectionState, LoginSelection> loginSelections = new();

	// Confirm the saved weapon selection once per character login, before entering a dungeon.
	public async Task ApplySavedWeaponAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		var session = connection.Session;
		var stamp = session.ReadIdentity();
		if (!WeaponRegistration || stamp.Account != character.AccountId || stamp.Character != character.Id ||
		    !session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 }) return;
		var login = loginSelections.GetValue(connection, _ => new LoginSelection());
		await login.Gate.WaitAsync(ct);
		try
		{
			if (!session.Owns(stamp) || connection.QuestAdventure != null) return;
			if (login.Completed == stamp)
			{
				await RestoreWeaponAsync(connection, character, ct, "town-return");
				return;
			}
			uint id = ActiveWeapon(character);
			if (id != 0 && session.Owns(stamp))
			{
				uint[] ids = new uint[20];
				ids[0] = id;
				await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(4, [id], trailer), ct);
				if (!session.Owns(stamp) || connection.QuestAdventure != null) return;
				await SendAsync(connection, 1, 1565, SkinStorageCn115.Acknowledge(new(4, 0, ids), trailer), ct);
				WeaponRestored?.Invoke(connection, "login-apply", id);
			}
			if (session.Owns(stamp)) login.Completed = stamp;
		}
		finally { login.Gate.Release(); }
	}

	public async Task RestoreWeaponAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, string reason = "equipment")
	{
		var stamp = connection.Session.ReadIdentity();
		if (!WeaponRegistration || stamp.Account != character.AccountId || stamp.Character != character.Id ||
		    !connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 }) return;
		uint id = ActiveWeapon(character);
		if (id != 0 && connection.Session.Owns(stamp))
		{
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(4, [id], trailer), ct);
			WeaponRestored?.Invoke(connection, reason, id);
		}
	}

	public async Task SendSelectionAsync(GameConnectionState connection, CharacterRecord character, SkinStorageCn115.Selection selection, CancellationToken ct)
	{
		if (selection.Category == 4 && inventory.CanBuildAppearance)
		{
			var stamp = connection.Session.ReadIdentity();
			if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
			await connection.Sink.SendAsync(inventory.BuildAppearance(connection, character), "Weapon appearance refresh", ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		if (selection.Category == 0)
		{
			SkinOwnership owned = store.Read(character.AccountId, character.Id);
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(0u, ResolveSelected(character, owned, 0u), trailer, ResolveRaidFrames(character, owned)), ct);
		}
		else
		{
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(selection.Category, selection.Ids.Take(SkinStorageCn115.Width(selection.Category)).ToArray(), trailer), ct);
		}
		await SendAsync(connection, 1, 1565, SkinStorageCn115.Acknowledge(selection, trailer), ct);
	}

	public Task SendSelectionAsync(GameConnectionState connection, SkinStorageCn115.Selection selection, CancellationToken ct)
	{
		return Task.WhenAll(
			SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(selection.Category, selection.Ids.Take(SkinStorageCn115.Width(selection.Category)).ToArray(), trailer), ct),
			SendAsync(connection, 1, 1565, SkinStorageCn115.Acknowledge(selection, trailer), ct));
	}

	private static Task SendAsync(GameConnectionState connection, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, op, body, encrypt: true)), "CN115 persisted skin storage", ct);
	}
}
