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

	private static readonly HashSet<string> SkinMetadata = new HashSet<string>
	{
		"[action type]", "[action target]", "[action expiration info]", "[action usable place]", "[icon marks]", "[item category]", "[value]", "[string data]", "[damage font info]", "[index]",
		"[expiration info]", "[need material]", "[purchase limit]", "[bidding start price]", "[mileage item version]", "[overlap skin storage check]", "[check already own]", "[booster selection is check same stackable item in inventory]", "[hide booster info]"
	};

	private uint[] Categories
	{
		get
		{
			if (catalog.SupportsCutscenes)
			{
				return new uint[4] { 0u, 1u, 2u, 6u };
			}
			return new uint[3] { 0u, 2u, 6u };
		}
	}

	public SkinStorageCn115.Selection Select(CharacterRecord character, ReadOnlySpan<byte> plain)
	{
		SkinStorageCn115.Selection r = SkinStorageCn115.Parse(plain);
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
		if (r.Action != 169 || r.SourceSpace != 0)
		{
			throw new InvalidDataException("Unsupported skin registration source");
		}
		InventoryItemRecord inventoryItemRecord = items.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.SourceSlot)) ?? throw new InvalidDataException("Missing owned skin consumable");
		PvfContentRecord pvfContentRecord = stackables.FindStackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing skin item PVF");
		SkinUnlock skinUnlock = catalog.Unlock(pvfContentRecord);
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		if (rule.UnhandledSections.Any((string s) => !SkinMetadata.Contains(s)) || rule.Type != "[waste]" || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || inventoryItemRecord.State.Length != 212 || character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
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
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(r, 0), null, cooldown, null, 0L, null, null, null, null, skinUnlock, null, null, null, null, null, null, null, null, null, null, null, 0) ?? throw new InvalidDataException("Skin is already owned, on cooldown or source changed; no item consumed");
	}

	public async Task SendSnapshotAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		SkinOwnership owned = store.Read(character.AccountId, character.Id);
		byte[] array = ((!catalog.SupportsCutscenes) ? new byte[2] { 0, 2 } : new byte[3] { 0, 1, 2 });
		foreach (byte page in array)
		{
			uint[] second = page switch
			{
				0 => catalog.Frames,
				1 => catalog.Cutscenes.Where((uint id) => id != 0).ToArray(),
				_ => new uint[2] { catalog.NormalFont, catalog.CumulativeFont },
			};
			uint[] character2 = owned.Character.Where((uint id) => catalog.Page(id) == page).Concat(second).Distinct()
				.Order()
				.ToArray();
			uint[] account = owned.Account.Where((uint id) => catalog.Page(id) == page).Order().ToArray();
			await SendAsync(connection, 0, 1545, SkinStorageCn115.Owned(page, character2, account, trailer), ct);
		}
		uint[] categories = Categories;
		foreach (uint category in categories)
		{
			uint[] defaults = catalog.Defaults(category);
			uint[] array2 = store.Selected(character.AccountId, character.Id, category) ?? defaults;
			if (array2.Length != defaults.Length)
			{
				array2 = defaults;
			}
			uint[] ids = array2.Select((uint id, int num) => (!catalog.Fits(id, category, num) || (!catalog.IsDefault(id) && !owned.Character.Contains(id) && !owned.Account.Contains(id))) ? ((category != 1) ? defaults[num] : 0u) : id).ToArray();
			await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(category, ids, trailer), ct);
		}
	}

	public async Task SendSelectionAsync(GameConnectionState connection, SkinStorageCn115.Selection selection, CancellationToken ct)
	{
		await SendAsync(connection, 0, 1546, SkinStorageCn115.Selected(selection.Category, selection.Ids.Take(SkinStorageCn115.Width(selection.Category)).ToArray(), trailer), ct);
		await SendAsync(connection, 1, 1565, SkinStorageCn115.Acknowledge(selection, trailer), ct);
	}

	private static Task SendAsync(GameConnectionState connection, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, op, body, encrypt: true)), "CN115 persisted skin storage", ct);
	}
}
