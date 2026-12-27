using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CashShopCatalog
{
	public sealed record Product(uint Commodity, uint Item, uint Count, int Cash, long Gold, string Section, bool SinglePurchaseOnly, bool CashOnly, bool PointsOnly, int[]? Restriction, JsonElement[] Raw);

	public sealed record ExtraProductEntry(uint Commodity, uint Item, uint Count, int Cash, long Gold, string Section, string Note);

	public const string ExtraProductsEnvVar = "DFO_SHOP_EXTRA";

	private static readonly HashSet<string> Standard = new HashSet<string>(StringComparer.Ordinal)
	{
		"avatar", "coin", "item", "item etc", "item second", "extend", "avatar cube", "item event second category", "item event", "item event third category",
		"item mod or ext", "avatar dye", "material", "recoveryitem", "premium", "selectable character premium", "privilege service", "creature", "community item", "visual",
		"charac premium package", "package related"
	};

	private static readonly HashSet<string> Packages = new HashSet<string>(StringComparer.Ordinal) { "community package", "regular package", "package", "season package", "package pass" };

	private readonly Dictionary<uint, Product> products = new Dictionary<uint, Product>();

	private readonly List<ExtraProductEntry> extraProducts = new List<ExtraProductEntry>();

	public IReadOnlyCollection<Product> Products => products.Values;

	public IReadOnlyList<ExtraProductEntry> ExtraProducts => extraProducts;

	public int ExtraProductsLoaded => extraProducts.Count;

	public string? ExtraProductsSource { get; private set; }

	public IReadOnlySet<uint> AmbiguousCommodities { get; }

	public IReadOnlyDictionary<string, JsonElement[]> OtherSections { get; }

	public string SourceSha256 { get; }

	public string BonusSourceSha256 { get; }

	public PvfCashShopBonusCatalog Bonuses { get; }

	public PvfShopPurchaseGiftCatalog? PurchaseGifts { get; }

	public PvfPremiumCatalog? Premiums { get; }

	public PvfPremiumEffects? PremiumEffects { get; }

	public PvfDevilContractCatalog? DevilContracts { get; }

	public PvfAvatarAbilityCatalog? AvatarAbilities { get; }

	public PvfPersonalStorageCatalog? PersonalStorage { get; }

	public Cn115CashShopCatalog(string path)
		: this(PvfCatalogInput.Read(path), null)
	{
	}

	public Cn115CashShopCatalog(JsonElement source)
		: this(source, null)
	{
	}

	public Cn115CashShopCatalog(JsonElement source, string? extraProductsPath)
	{
		if (!source.GetProperty("scripts").TryGetProperty("etc/chn_cerashop_multibonus.etc", out var value))
		{
			throw new InvalidDataException("Missing 115CN shop bonus script");
		}
		BonusSourceSha256 = value.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Missing shop bonus source hash");
		Bonuses = new PvfCashShopBonusCatalog(value.GetProperty("tokens"));
		if (source.GetProperty("scripts").TryGetProperty("event/chn_event/chn_buycountgiftsecond.evt", out var value2))
		{
			PurchaseGifts = new PvfShopPurchaseGiftCatalog(value2);
		}
		if (source.GetProperty("scripts").TryGetProperty("skill/abilitydatas.dat", out var value3))
		{
			AvatarAbilities = new PvfAvatarAbilityCatalog(value3.GetProperty("tokens"));
		}
		if (source.GetProperty("scripts").TryGetProperty("etc/premiumlist_new.etc", out var value4))
		{
			Premiums = new PvfPremiumCatalog(value4.GetProperty("tokens"));
			PremiumEffects = new PvfPremiumEffects(value4.GetProperty("tokens"));
		}
		if (source.GetProperty("scripts").TryGetProperty("etc/chn_characpremium.etc", out var value5))
		{
			DevilContracts = new PvfDevilContractCatalog(value5);
		}
		JsonElement property = source.GetProperty("scripts").GetProperty("etc/(r)cerashop.etc");
		SourceSha256 = property.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Missing shop source hash");
		Dictionary<string, List<JsonElement>> sections = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
		string text = null;
		string key;
		foreach (JsonElement item in property.GetProperty("tokens").EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				string text2 = item[1].GetString() ?? throw new InvalidDataException("Invalid shop section");
				object obj;
				if (!text2.StartsWith("[/", StringComparison.Ordinal))
				{
					key = text2;
					obj = key.Substring(1, key.Length - 1 - 1);
				}
				else
				{
					obj = null;
				}
				text = (string)obj;
				if (text != null && !sections.ContainsKey(text))
				{
					sections.Add(text, new List<JsonElement>());
				}
			}
			else if (text != null)
			{
				sections[text].Add(item[1].Clone());
			}
		}
		HashSet<uint> hashSet = Ids("not stackable buy");
		HashSet<uint> hashSet2 = Ids("buy only cera");
		HashSet<uint> hashSet3 = Ids("buy only cera point");
		Dictionary<uint, int[]> dictionary = new Dictionary<uint, int[]>();
		if (sections.TryGetValue("buy restrict item", out List<JsonElement> value6))
		{
			if (value6.Count % 5 != 0)
			{
				throw new InvalidDataException("Invalid shop restriction rows");
			}
			for (int i = 0; i < value6.Count; i += 5)
			{
				int[] array = (from v in value6.Skip(i).Take(5)
					select v.GetInt32()).ToArray();
				if (array[1] <= 0 || !dictionary.TryAdd((uint)array[1], array))
				{
					throw new InvalidDataException("Ambiguous shop restriction");
				}
			}
		}
		HashSet<uint> hashSet4 = new HashSet<uint>();
		Dictionary<string, JsonElement[]> dictionary2 = new Dictionary<string, JsonElement[]>(StringComparer.Ordinal);
		foreach (KeyValuePair<string, List<JsonElement>> item2 in sections)
		{
			item2.Deconstruct(out key, out var value7);
			string text3 = key;
			List<JsonElement> list = value7;
			bool flag = Packages.Contains(text3);
			if (!flag && !Standard.Contains(text3))
			{
				dictionary2.Add(text3, list.ToArray());
				continue;
			}
			bool flag2 = text3 == "visual";
			bool flag3 = text3 == "selectable character premium";
			bool flag4 = text3 == "charac premium package";
			int num = (flag ? 11 : (flag2 ? 8 : 9));
			if (list.Count % num != 0)
			{
				throw new InvalidDataException("Invalid " + text3 + " product width");
			}
			for (int num2 = 0; num2 < list.Count; num2 += num)
			{
				JsonElement[] array2 = list.Skip(num2).Take(num).ToArray();
				long @int = array2[0].GetInt64();
				long int2 = array2[1].GetInt64();
				if (@int <= 0 || int2 <= 0)
				{
					continue;
				}
				checked
				{
					uint num3 = (uint)@int;
					if (products.ContainsKey(num3) || hashSet4.Contains(num3))
					{
						products.Remove(num3);
						hashSet4.Add(num3);
						continue;
					}
					long num4 = (((flag | flag2 | flag3 | flag4) || text3 == "avatar") ? 1 : array2[2].GetInt64());
					long int3 = array2[flag ? 2 : ((flag2 | flag3 | flag4) ? 4 : 3)].GetInt64();
					long int4 = array2[flag4 ? 2 : (flag ? 4 : 5)].GetInt64();
					if (num4 > 0 && int3 >= 0 && int4 >= 0 && int4 <= int.MaxValue && int3 <= uint.MaxValue)
					{
						products.Add(num3, new Product(num3, (uint)int2, (uint)num4, unchecked((int)int4), int3, text3, hashSet.Contains(num3), hashSet2.Contains(num3), hashSet3.Contains(num3), dictionary.GetValueOrDefault(num3), array2));
					}
				}
			}
		}
		AmbiguousCommodities = hashSet4;
		OtherSections = dictionary2;
		LoadExtraProducts(extraProductsPath);
		if (source.GetProperty("scripts").TryGetProperty("etc/(r)cerashop_devtest.etc", out var value8))
		{
			PersonalStorage = new PvfPersonalStorageCatalog(value8, Products);
		}
		HashSet<uint> Ids(string name)
		{
			if (!sections.TryGetValue(name, out List<JsonElement> value9))
			{
				return new HashSet<uint>();
			}
			return value9.Select((JsonElement v) => v.GetUInt32()).ToHashSet();
		}
	}

	private void LoadExtraProducts(string? explicitPath)
	{
		string? path = ResolveExtraProductsPath(explicitPath);
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			return;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
			if (!doc.RootElement.TryGetProperty("products", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
			{
				return;
			}
			int loaded = 0;
			foreach (JsonElement item in array.EnumerateArray())
			{
				if (!item.TryGetProperty("commodity", out JsonElement cEl) || !cEl.TryGetUInt32(out uint commodity) || commodity == 0)
				{
					continue;
				}
				if (!item.TryGetProperty("item", out JsonElement iEl) || !iEl.TryGetUInt32(out uint itemId) || itemId == 0)
				{
					continue;
				}
				if (products.ContainsKey(commodity) || AmbiguousCommodities.Contains(commodity))
				{
					continue;
				}
				uint count = item.TryGetProperty("count", out JsonElement cntEl) && cntEl.TryGetUInt32(out uint parsedCount) && parsedCount > 0 ? parsedCount : 1u;
				int cash = item.TryGetProperty("cash", out JsonElement cashEl) && cashEl.TryGetInt32(out int parsedCash) && parsedCash >= 0 ? parsedCash : 0;
				long gold = item.TryGetProperty("gold", out JsonElement goldEl) && goldEl.TryGetInt64(out long parsedGold) && parsedGold >= 0 ? parsedGold : 0L;
				// Match Cn115ShopPurchaseHandler checkout policy: exactly one of cash or gold must be > 0.
				if ((cash == 0 && gold == 0L) || (cash > 0 && gold > 0L))
				{
					continue;
				}
				string section = item.TryGetProperty("section", out JsonElement secEl) ? (secEl.GetString() ?? "extra") : "extra";
				string note = item.TryGetProperty("note", out JsonElement noteEl) ? (noteEl.GetString() ?? string.Empty) : string.Empty;
				products.Add(commodity, new Product(commodity, itemId, count, cash, gold, section, SinglePurchaseOnly: false, CashOnly: false, PointsOnly: false, null, Array.Empty<JsonElement>()));
				extraProducts.Add(new ExtraProductEntry(commodity, itemId, count, cash, gold, section, note));
				loaded++;
			}
			if (loaded > 0)
			{
				ExtraProductsSource = path;
				Console.Error.WriteLine($"[shop] extra products loaded: {loaded} from {path}");
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			Console.Error.WriteLine("[shop] extra products ignored: " + ex.GetType().Name + ": " + ex.Message);
		}
	}

	private static string? ResolveExtraProductsPath(string? explicitPath)
	{
		if (explicitPath != null)
		{
			string trimmed = explicitPath.Trim();
			return IsDisabledMarker(trimmed) ? null : trimmed;
		}
		string? env = Environment.GetEnvironmentVariable(ExtraProductsEnvVar);
		if (!string.IsNullOrWhiteSpace(env))
		{
			string trimmed = env.Trim();
			return IsDisabledMarker(trimmed) ? null : trimmed;
		}
		string[] candidates =
		{
			Path.Combine(AppContext.BaseDirectory, "config", "shop-extra.json"),
			Path.Combine(Directory.GetCurrentDirectory(), "config", "shop-extra.json")
		};
		foreach (string candidate in candidates)
		{
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}
		return null;
	}

	private static bool IsDisabledMarker(string value)
	{
		return value.Length == 0
			|| value.Equals("0", StringComparison.Ordinal)
			|| value.Equals("off", StringComparison.OrdinalIgnoreCase)
			|| value.Equals("none", StringComparison.OrdinalIgnoreCase)
			|| value.Equals("false", StringComparison.OrdinalIgnoreCase);
	}

	public Product? Find(uint commodity)
	{
		return products.GetValueOrDefault(commodity);
	}
}
