using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CashShopCatalog
{
	public sealed record Product(uint Commodity, uint Item, uint Count, int Cash, long Gold, string Section, bool SinglePurchaseOnly, bool CashOnly, bool PointsOnly, int[]? Restriction, JsonElement[] Raw);

	private static readonly HashSet<string> Standard = new HashSet<string>(StringComparer.Ordinal)
	{
		"avatar", "coin", "item", "item etc", "item second", "extend", "avatar cube", "item event second category", "item event", "item event third category",
		"item mod or ext", "avatar dye", "material", "recoveryitem", "premium", "selectable character premium", "privilege service", "creature", "community item", "visual",
		"charac premium package"
	};

	private static readonly HashSet<string> Packages = new HashSet<string>(StringComparer.Ordinal) { "community package", "regular package", "package", "season package", "package pass" };

	private readonly Dictionary<uint, Product> products = new Dictionary<uint, Product>();

	public IReadOnlyCollection<Product> Products => products.Values;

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
		: this(PvfCatalogInput.Read(path))
	{
	}

	public Cn115CashShopCatalog(JsonElement source)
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
		LoadExtraProducts();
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

	/// <summary>
	/// 自建商城商品：从 config/shop-extra.json（或 DFO_SHOP_EXTRA 指定的路径）追加。
	/// 用途：把 PVF 里已有但商城不售的旧礼包/活动道具上架，不改 PVF。
	/// 冲突策略：commodity 已存在则跳过（永不覆盖官方条目）。
	/// </summary>
	private void LoadExtraProducts()
	{
		string path = Environment.GetEnvironmentVariable("DFO_SHOP_EXTRA") ?? Path.Combine(AppContext.BaseDirectory, "config", "shop-extra.json");
		if (!File.Exists(path)) return;
		try
		{
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
			if (!doc.RootElement.TryGetProperty("products", out JsonElement array)) return;
			int added = 0;
			foreach (JsonElement e in array.EnumerateArray())
			{
				uint commodity = e.GetProperty("commodity").GetUInt32();
				uint item = e.GetProperty("item").GetUInt32();
				if (products.ContainsKey(commodity)) continue;
				uint count = (e.TryGetProperty("count", out JsonElement c) ? c.GetUInt32() : 1u);
				int cash = (e.TryGetProperty("cash", out JsonElement ca) ? ca.GetInt32() : 0);
				long gold = (e.TryGetProperty("gold", out JsonElement g) ? g.GetInt64() : 0L);
				string section = (e.TryGetProperty("section", out JsonElement sec) ? (sec.GetString() ?? "extra") : "extra");
				products.Add(commodity, new Product(commodity, item, count, cash, gold, section, false, false, false, null, Array.Empty<JsonElement>()));
				added++;
			}
			// [SERVER_POLICY] Keep these pinned legacy alchemist items obtainable in the
            // configured local shop. Recipe manufacture and use effects have separate acceptance.
            uint[] localAlchemyItems = [2600010,2600011,2600017,2600018,2600020,2600025,2600027];
            foreach (uint item in localAlchemyItems)
            {
                if (products.Values.Any(p => p.Item == item)) continue;
                uint commodity = checked(926000000u + item - 2600000u);
                if (products.ContainsKey(commodity)) throw new InvalidDataException("Local alchemist commodity collision");
                products.Add(commodity, new Product(commodity,item,1,0,1,"单机炼金补给 [SERVER_POLICY]",false,false,false,null,Array.Empty<JsonElement>()));
                added++;
            }
            if (added > 0) Console.Error.WriteLine($"[shop] extra products loaded: {added} from {path}");
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"[shop] extra products ignored: {ex.GetType().Name}: {ex.Message}");
		}
	}

	public Product? Find(uint commodity)
	{
		return products.GetValueOrDefault(commodity);
	}
}
