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
	private readonly byte[] trailer = Convert.FromHexString(options.DefaultSkinTrailerHex);

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	private DateTimeOffset AuthorizationNow(CharacterRecord character) =>
		inventory.IsolatedFixtureUtc?.Invoke(character.AccountId, character.Id) ?? Clock.GetUtcNow();

	private static readonly HashSet<string> SkinMetadata = new HashSet<string>
	{
		"[action type]", "[action target]", "[action expiration info]", "[action usable place]", "[icon marks]", "[item category]", "[value]", "[string data]", "[damage font info]", "[index]",
		"[expiration info]", "[need material]", "[purchase limit]", "[bidding start price]", "[mileage item version]", "[impossible contents]", "[overlap skin storage check]", "[check already own]", "[booster selection is check same stackable item in inventory]", "[hide booster info]"
	};

	private uint[] Categories
	{
		get
		{
			if (catalog.SupportsCutscenes)
			{
				return new uint[] { 0u, 1u, 2u, 3u, 4u, 6u, 7u, 8u };
			}
			return new uint[] { 0u, 2u, 3u, 4u, 6u, 7u, 8u };
		}
	}

	public SkinStorageCn115.Selection Select(CharacterRecord character, ReadOnlySpan<byte> plain)
		=> Select(character, plain, CancellationToken.None, null);

	public SkinStorageCn115.Selection Select(CharacterRecord character, ReadOnlySpan<byte> plain, CancellationToken ct, Func<bool>? canSelect)
	{
		EnsureCurrent("Skin selection changed before validation");
		SkinStorageCn115.Selection r = SkinStorageCn115.Parse(plain);
		int count = SkinStorageCn115.Width(r.Category);
		if (r.Context != 0 || r.Ids.Skip(count).Any(i => i != 0)
			|| r.Ids.Take(count).Where((id, i) => !catalog.Fits(id, r.Category, i)).Any()
			|| (r.Category == 0 && r.Ids.Skip(3).Where(id => id != 0).Distinct().Count() != r.Ids.Skip(3).Count(id => id != 0)))
		{
			throw new InvalidDataException("Skin selection family or extent mismatch");
		}
		uint[] ids = r.Ids.Take(count).ToArray();
		HashSet<uint> defaults = catalog.Defaults(r.Category).ToHashSet();
		EnsureCurrentForPersistence();
		if (!store.Select(character.AccountId, character.Id, r.Category, ids, defaults, ensureCurrentSelection: EnsureCurrentForPersistence))
		{
			throw new InvalidDataException("Selected skin is not owned by this character/account");
		}
		return r;

		void EnsureCurrentForPersistence() => EnsureCurrent("Skin selection changed before persistence");

		void EnsureCurrent(string message)
		{
			ct.ThrowIfCancellationRequested();
			if (canSelect?.Invoke() == false) throw new OperationCanceledException(message);
		}
	}

	// [SERVER_POLICY] Maintenance is not a term. Keep the five existing timed cosmetics
	// and these exact permanent second-awakening grants on the PVF group 110 cooldown.
	private bool HasMaintainedGrant(PvfContentRecord item, PvfConsumableRules.Rule rule, SkinUnlock grant)
	{
		if (catalog.LocalCalendar == null || rule.CooldownGroup != 110 || rule.CooldownMilliseconds != 1000) return false;
		bool permanent = !grant.AccountWide && grant.ExpiresAt == 0 && grant.AdditionalSkins is not { Length: > 0 }
			&& catalog.Fits(grant.Skin, 1, 0) && (item.Id, grant.Skin) is
			(490716547, 430000270u) or (490716545, 430000271u) or (490716546, 430000272u) or
			(490717569, 430000288u) or (490717570, 430000289u) or (490718293, 430000296u) or
			(490718294, 430000297u) or (490718292, 430000298u) or (490718299, 430000302u) or
			(490718300, 430000303u) or (490718298, 430000304u) or (490718719, 430000323u) or
			(490718720, 430000324u) or (490718721, 430000325u) or (490718722, 430000326u) or
			(490718723, 430000327u) or (490719387, 430000335u) or (490719386, 430000336u) or
			(490719822, 430000341u) or (490719823, 430000342u) or (490720028, 430000350u) or
			(490720029, 430000351u) or (490720030, 430000352u) or (490720031, 430000353u) or
			(490720032, 430000354u);
		if (!permanent && item.Id is not (>= 490014812 and <= 490014815 or 490705488)) return false;
		bool Exact(string tag, params int[] expected)
		{
			var fields = PvfUpgradeTicket.Values(item, tag);
			return fields.Length == expected.Length && fields.Select((v, i) =>
				v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out int n) && n == expected[i]).All(ok => ok);
		}
		return Exact("[effect maintenance]", 1, 1, 1, 0) && Exact("[cooltime maintenance]", 1, 1, 1);
	}

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
		=> Use(character, key, identity, null);

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity, Action? ensureCurrentSelection)
	{
		ensureCurrentSelection?.Invoke();
		EtcItemCn115.Request r = EtcItemCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			ensureCurrentSelection?.Invoke();
			return inventoryUseResult;
		}
		if ((r.Action != 169 && r.Action != 198) || r.SourceSpace != 0)
		{
			throw new InvalidDataException("Unsupported skin registration source");
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned skin consumable");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing skin item PVF");
		ensureCurrentSelection?.Invoke();
		DateTimeOffset utcNow = AuthorizationNow(character);
		ensureCurrentSelection?.Invoke();
		SkinUnlock skinUnlock = catalog.Unlock(pvfContentRecord, utcNow);
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		bool sourcePeriod = false;
		if (!inventory.ItemsNeverExpire && catalog.LocalCalendar?.SkinSourceDays(inventoryItemRecord.Item) is int expected)
		{
			var period = PvfUpgradeTicket.Values(pvfContentRecord, "[usable period]");
			if (period.Length != 1 || !period[0].TryGetInt32(out int days) || days != expected
				|| inventoryItemRecord.State.Length != 212
				|| BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(Cn115ItemExpiration.Offset)) is 0 or uint.MaxValue)
				throw new InvalidDataException("Timed skin ticket lacks an independent instance deadline");
			sourcePeriod = true;
		}
		bool maintained = HasMaintainedGrant(pvfContentRecord, rule, skinUnlock);
		if (rule.UnhandledSections.Any(s => !SkinMetadata.Contains(s) && !(sourcePeriod && s == "[usable period]")
			&& !(maintained && s is "[effect maintenance]" or "[cooltime maintenance]")) || rule.Type != "[waste]" || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || inventoryItemRecord.State.Length != 212 || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Skin consumable eligibility failed");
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
			object key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{inventoryItemRecord.Item}";
			}
			obj = new InventoryUseCooldown((string)key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + rule.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		if (maintained && cooldown != null)
			cooldown = cooldown with { CurrentUnixMilliseconds = () => AuthorizationNow(character).ToUnixTimeMilliseconds() };
		void BeforeCommit()
		{
			ensureCurrentSelection?.Invoke();
			DateTimeOffset commitNow = AuthorizationNow(character);
			ensureCurrentSelection?.Invoke();
			if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, commitNow, inventory.ItemsNeverExpire))
				throw new InvalidDataException("Skin consumable expired before commit");
			if (skinUnlock.ExpiresAt != 0 && skinUnlock.ExpiresAt < commitNow.ToUnixTimeSeconds())
				throw new InvalidDataException("Skin authorization expired before commit");
		}
		BeforeCommit();
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), null, cooldown, null, 0L, null, null, null, null, skinUnlock, null, null, null, null, null, null, null, null, null, null, null, 0, ensureCurrentSelection: BeforeCommit) ?? throw new InvalidDataException("Skin is already owned, on cooldown or source changed; no item consumed");
	}

	// Use the same category, slot and live ownership rules as the selection snapshot.
	// Category 8 permits an explicit zero. An absent selection uses the PVF default.
	public uint TeleportCosmetic(CharacterRecord character)
		=> ResolveSelection(character, 8, store.Read(character.AccountId, character.Id))[0];

	private uint[] ResolveSelection(CharacterRecord character, uint category, SkinOwnership owned)
	{
		uint[] defaults = catalog.Defaults(category);
		uint[] selected = store.Selected(character.AccountId, character.Id, category) ?? defaults;
		if (selected.Length != defaults.Length) selected = defaults;
		return selected.Select((id, slot) => (!catalog.Fits(id, category, slot)
			|| (id != 0 && !catalog.IsDefault(id) && !owned.Character.Contains(id) && !owned.Account.Contains(id)))
			? (category == 1 ? 0u : defaults[slot]) : id).ToArray();
	}

	public Task SendSnapshotAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> SendSnapshotAsync(connection, character, ct, null);

	public async Task SendSnapshotAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool>? canSend)
	{
		ct.ThrowIfCancellationRequested();
		if (canSend?.Invoke() == false) return;
		SkinOwnership owned = store.Read(character.AccountId, character.Id);
		byte[] array = ((!catalog.SupportsCutscenes) ? new byte[] { 0, 2, 3, 4, 7, 8 } : new byte[] { 0, 1, 2, 3, 4, 7, 8 });
		foreach (byte page in array)
		{
			uint[] second = page switch
			{
				0 => catalog.Defaults(0).Where(id => id != 0).ToArray(),
				1 => catalog.Cutscenes.Where((uint id) => id != 0).ToArray(), 
				2 => new uint[2] { catalog.NormalFont, catalog.CumulativeFont },
				8 => new uint[] { catalog.Teleport },
				_ => Array.Empty<uint>(),
			};
			uint[] character2 = owned.Character.Where((uint id) => catalog.Page(id) == page).Concat(second).Distinct()
				.Order()
				.ToArray();
			uint[] account = owned.Account.Where((uint id) => catalog.Page(id) == page).Order().ToArray();
			SkinStorageCn115.OwnershipEntry[] characterEntries = character2.Select(id =>
				new SkinStorageCn115.OwnershipEntry(id, checked((uint)owned.CharacterExpirations.GetValueOrDefault(id)))).ToArray();
			SkinStorageCn115.OwnershipEntry[] accountEntries = account.Select(id =>
				new SkinStorageCn115.OwnershipEntry(id, checked((uint)owned.AccountExpirations.GetValueOrDefault(id)))).ToArray();
			ct.ThrowIfCancellationRequested();
			if (canSend?.Invoke() == false) return;
			await SendAsync(connection, 0, 1545, SkinStorageCn115.Owned(page, characterEntries, accountEntries, trailer), ct);
			ct.ThrowIfCancellationRequested();
			if (canSend?.Invoke() == false) return;
		}
		uint[] categories = Categories;
		foreach (uint category in categories)
		{
			uint[] ids = ResolveSelection(character, category, owned);
			ct.ThrowIfCancellationRequested();
			if (canSend?.Invoke() == false) return;
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(category, ids, trailer), ct);
			ct.ThrowIfCancellationRequested();
			if (canSend?.Invoke() == false) return;
		}
	}

	public Task SendSelectionAsync(GameConnectionState connection, SkinStorageCn115.Selection selection, CancellationToken ct)
		=> SendSelectionAsync(connection, selection, connection.Cn115KeyMaterial, ct, null);

	public async Task SendSelectionAsync(GameConnectionState connection, SkinStorageCn115.Selection selection, byte[] key, CancellationToken ct, Func<bool>? canSend)
	{
		ct.ThrowIfCancellationRequested();
		if (canSend?.Invoke() == false) return;
		byte[] selected = SkinStorageCn115.Selected(selection.Category, selection.Ids.Take(SkinStorageCn115.Width(selection.Category)).ToArray(), trailer);
		ct.ThrowIfCancellationRequested();
		if (canSend?.Invoke() == false) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1546, Cn115PacketCipher.Transform(key, 1546, selected, encrypt: true)), "CN115 persisted skin storage", ct);
		ct.ThrowIfCancellationRequested();
		if (canSend?.Invoke() == false) return;
		byte[] acknowledged = SkinStorageCn115.Acknowledge(selection, trailer);
		ct.ThrowIfCancellationRequested();
		if (canSend?.Invoke() == false) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 1565, Cn115PacketCipher.Transform(key, 1565, acknowledged, encrypt: true)), "CN115 persisted skin storage", ct);
	}

	private static Task SendAsync(GameConnectionState connection, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, op, body, encrypt: true)), "CN115 persisted skin storage", ct);
	}
}

