using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNpcShopCatalog
{
	public sealed record Offer(uint Item, uint Amount, IReadOnlyDictionary<uint, uint>? Materials, uint PurchaseLimitItem = 0u);

	private readonly Dictionary<uint, (uint Npc, HashSet<uint> Items)> shops = new Dictionary<uint, (uint, HashSet<uint>)>();

	private readonly Dictionary<uint, byte> expertJobLevelRequirements = new Dictionary<uint, byte>();

	private readonly Dictionary<uint, Dictionary<uint, uint>> raidMerchantRows = new Dictionary<uint, Dictionary<uint, uint>>();

	private readonly HashSet<uint> preyMerchantNpcs = new HashSet<uint>();

	private readonly Dictionary<uint, Dictionary<uint, Offer>> materialOffers = new Dictionary<uint, Dictionary<uint, Offer>>();

	public bool IsPreyMerchant(uint npc)
	{
		return preyMerchantNpcs.Contains(npc);
	}

	public byte RequiredExpertJobLevel(uint shop, uint npc)
	{
		return shops.TryGetValue(shop, out (uint Npc, HashSet<uint> Items) parsed) && parsed.Npc == npc
			&& expertJobLevelRequirements.TryGetValue(shop, out byte required) ? required : (byte)0;
	}

	public PvfNpcShopCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	private readonly Dictionary<uint, int> raidShopChannels = new();

	public PvfNpcShopCatalog(JsonElement source) : this(source, null)
	{
	}

	public PvfNpcShopCatalog(JsonElement source, PvfAdditionalRaidShopCatalog? additionalRaids)
	{
		JsonElement property = source.GetProperty("scripts");
		JsonElement property2 = property.GetProperty("list/itemshop.lst").GetProperty("tokens");
		for (int i = 0; i + 1 < property2.GetArrayLength(); i += 2)
		{
			uint uInt = property2[i][1].GetUInt32();
			string text = property2[i + 1][1].GetString().Replace('\\', '/').ToLowerInvariant();
			if (!property.TryGetProperty(text, out var value))
			{
				continue;
			}
			JsonElement property3 = value.GetProperty("tokens");
			if (additionalRaids?.ReadShop(uInt, property3) is { } raid)
			{
				if (shops.TryAdd(uInt, (raid.Npc, raid.Rows.Values.Select(offer => offer.Item).ToHashSet())))
				{
					raidShopChannels.Add(uInt, raid.Channel);
					materialOffers.Add(uInt, raid.Rows);
				}
				continue;
			}
			uint num = 0u;
			HashSet<uint> hashSet = new HashSet<uint>();
			bool flag = true;
			bool expertShop = false;
			string? shopType = null;
			string? expertUseCategory = null;
			bool expertJobNonFilter = false;
			bool insideUseToggle = false;
			int expertJobLevelCount = 0;
			byte requiredExpertJobLevel = 0;
			HashSet<string> hashSet2 = new HashSet<string>
			{
				"[NPC]", "[npc role name]", "[type]", "[sell info]", "[/sell info]", "[tab]", "[/tab]", "[sell item list]", "[/sell item list]", "[item]", "[/item]",
				"[index]", "[message]", "[ignore verification of the area]", "[show account common inventory item on itemshop]", "[do not parsing for route usage file db]", "[/show account common inventory item on itemshop]", "[show inventory item on itemshop]", "[/show inventory item on itemshop]", "[purchase amount]", "[need material]",
				"[/need material]", "[replace purchase limit]", "[category entry]", "[/category entry]", "[id]", "[use category]",
				"[show inventory item on tab]", "[/show inventory item on tab]", "[use toggle]", "[/use toggle]", "[expert job level]",
				"[rock image tooltip]", "[/rock image tooltip]", "[banner img]", "[/banner img]", "[tab name]", "[/tab name]", "[appear random town npc shop]"
			};
			for (int j = 0; j < property3.GetArrayLength(); j++)
			{
				if (property3[j][0].GetInt32() != 3)
				{
					continue;
				}
				string text2 = property3[j][1].GetString();
				if (!hashSet2.Contains(text2))
				{
					flag = false;
				}
				if (text2 == "[use category]")
				{
					string useCategory = j + 1 < property3.GetArrayLength() && property3[j + 1][0].GetInt32() == 6
						? property3[j + 1][1].GetString() ?? "" : "";
					if (useCategory == "expert job") expertUseCategory = useCategory;
					else if (useCategory == "expert job non filter") expertJobNonFilter = true;
					else if (useCategory != "basic job") flag = false;
				}
				if (j + 1 >= property3.GetArrayLength())
				{
					continue;
				}
				if (text2 == "[use toggle]")
				{
					if (insideUseToggle) flag = false;
					insideUseToggle = true;
				}
				else if (text2 == "[/use toggle]")
				{
					if (!insideUseToggle) flag = false;
					insideUseToggle = false;
				}
				if (text2 == "[expert job level]")
				{
					if (!insideUseToggle || property3[j + 1][0].GetInt32() != 0
						|| !property3[j + 1][1].TryGetUInt32(out uint level) || level == 0 || level > byte.MaxValue)
					{
						flag = false;
					}
					else
					{
						expertJobLevelCount++;
						requiredExpertJobLevel = checked((byte)level);
					}
				}
				if (text2 == "[NPC]")
				{
					num = property3[j + 1][1].GetUInt32();
				}
				if (text2 == "[index]")
				{
					hashSet.Add(property3[j + 1][1].GetUInt32());
				}
				bool flag2 = text2 == "[type]";
				if (flag2)
				{
					shopType = property3[j + 1][1].GetString();
					expertShop = shopType == "[expert shop]";
					bool flag3;
					switch (shopType)
					{
					case "[weapon shop]":
					case "[armor shop]":
					case "[stackable shop]":
					case "[accessory shop]":
					case "[etc shop]":
					case "[expert shop]":
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					flag2 = !flag3;
				}
				if (flag2)
				{
					flag = false;
				}
			}
			if (insideUseToggle || (expertShop && (expertUseCategory != "expert job" || expertJobLevelCount != 1 || expertJobNonFilter))
				|| (expertJobNonFilter && (expertShop || expertUseCategory != null || expertJobLevelCount != 0))
				|| (!expertShop && expertUseCategory != null && shopType != "[etc shop]")
				|| (!expertShop && expertJobLevelCount != 0)
				|| !flag || num == 0 || hashSet.Count == 0 || !ReadMaterialOffers(uInt, property3))
			{
				continue;
			}
			if (!shops.TryAdd(uInt, (num, hashSet)))
			{
				continue;
			}
			// Plain shops already admitted by the generic parser share the same
			// authored channel restriction as the additional raid shop rows.
			if (additionalRaids?.ChannelFor(uInt, num) is int raidChannel)
				raidShopChannels.Add(uInt, raidChannel);
			if (expertShop) expertJobLevelRequirements[uInt] = requiredExpertJobLevel;
			if ((!(text == "itemshop/fiendwar_secret_kr.shp") && !(text == "itemshop/prey_merchant.shp")) || 1 == 0)
			{
				continue;
			}
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			for (int k = 0; k + 3 < property3.GetArrayLength(); k++)
			{
				if (property3[k][0].GetInt32() == 3 && property3[k][1].GetString() == "[item]" && property3[k + 2][0].GetInt32() == 3 && property3[k + 2][1].GetString() == "[index]")
				{
					dictionary.Add(property3[k + 1][1].GetUInt32(), property3[k + 3][1].GetUInt32());
				}
			}
			raidMerchantRows.Add(uInt, dictionary);
			if (text == "itemshop/prey_merchant.shp")
			{
				preyMerchantNpcs.Add(num);
			}
		}
	}

	public bool Offers(uint shop, uint npc, uint item)
	{
		if (shops.TryGetValue(shop, out (uint, HashSet<uint>) value) && value.Item1 == npc)
		{
			return value.Item2.Contains(item);
		}
		return false;
	}

	public static uint Scalar(PvfContentRecord item, string tag, uint fallback = 0u)
	{
		if (!item.Sections.TryGetProperty(tag, out var value))
		{
			return fallback;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || !value[0][0].TryGetUInt32(out var value2))
		{
			throw new InvalidDataException($"Invalid {tag} for {item.Id}");
		}
		return value2;
	}

	public static uint SaleValue(PvfContentRecord source)
	{
		return FindSaleValue(source).GetValueOrDefault();
	}

	public static uint? FindSaleValue(PvfContentRecord source)
	{
		uint? result = FindRootScalar(source, "[value]");
		if (!result.HasValue)
		{
			if (!source.Sections.TryGetProperty("[stackable type]", out var _))
			{
				return null;
			}
			return FindRootScalar(source, "[price]");
		}
		return result;
	}

	private static uint? FindRootScalar(PvfContentRecord source, string name)
	{
		uint[] array = FindRootIntegers(source, name);
		if (array == null)
		{
			return null;
		}
		if (array.Length != 1)
		{
			throw new InvalidDataException("Invalid root " + name);
		}
		return array[0];
	}

	internal static uint[]? FindRootIntegers(PvfContentRecord source, string name)
	{
		if (source.Tokens.ValueKind != JsonValueKind.Array || source.Tokens.GetArrayLength() == 0)
		{
			if (!source.Sections.TryGetProperty(name, out var value))
			{
				return null;
			}
			if (value.GetArrayLength() != 1)
			{
				throw new InvalidDataException("Ambiguous root " + name);
			}
			return ReadIntegers(value[0].EnumerateArray());
		}
		JsonElement[] array = source.Tokens.EnumerateArray().ToArray();
		HashSet<string> hashSet = (from t in array
			where t[0].GetInt32() == 3 && t[1].GetString().StartsWith("[/", StringComparison.Ordinal)
			select "[" + t[1].GetString().Substring(2)).ToHashSet();
		Stack<string> stack = new Stack<string>();
		uint[] array2 = null;
		for (int num = 0; num < array.Length; num++)
		{
			if (array[num][0].GetInt32() != 3)
			{
				continue;
			}
			string text = array[num][1].GetString();
			if (text.StartsWith("[/", StringComparison.Ordinal))
			{
				if (!stack.TryPop(out var result) || result != "[" + text.Substring(2))
				{
					throw new InvalidDataException("Malformed PVF equipment block");
				}
				continue;
			}
			if (text == name && stack.Count == 0)
			{
				if (array2 != null)
				{
					throw new InvalidDataException("Repeated root " + name);
				}
				int num2;
				for (num2 = num + 1; num2 < array.Length && array[num2][0].GetInt32() != 3; num2++)
				{
				}
				JsonElement[] subArray = array[(num + 1)..num2];
				if (subArray.Any((JsonElement t) => t[0].GetInt32() != 0))
				{
					throw new InvalidDataException("Invalid root " + name);
				}
				array2 = ReadIntegers(subArray.Select((JsonElement t) => t[1]));
			}
			if (hashSet.Contains(text))
			{
				stack.Push(text);
			}
		}
		if (stack.Count != 0)
		{
			throw new InvalidDataException("Unclosed PVF equipment block");
		}
		return array2;
		static uint[] ReadIntegers(IEnumerable<JsonElement> fields)
		{
			return fields.Select(delegate(JsonElement field)
			{
				if (field.ValueKind != JsonValueKind.Number || !field.TryGetUInt32(out var value2))
				{
					throw new InvalidDataException("Invalid root purchase integer");
				}
				return value2;
			}).ToArray();
		}
	}

	public static uint Price(PvfContentRecord item, bool purchaseLimitHandled = false)
	{
		if (item.Sections.EnumerateObject().Any(delegate(JsonProperty p)
		{
			bool flag = p.Name.Contains("buy limit", StringComparison.Ordinal) || (p.Name.Contains("purchase limit", StringComparison.Ordinal) && (!purchaseLimitHandled || !(p.Name == "[purchase limit]")));
			if (!flag)
			{
				string name = p.Name;
				bool flag2 = ((name == "[need material]" || name == "[purchase material]") ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new InvalidDataException("Offer requires a material or purchase-limit transaction");
		}
		return FindRootScalar(item, "[price]") ?? FindSaleValue(item) ?? throw new InvalidDataException("Missing gold price and root value");
	}

	public Offer? PurchaseOffer(uint shop, uint npc, uint item, uint row, byte mode = 7)
		=> PurchaseOffer(shop, npc, item, row, mode, null);

	public Offer? PurchaseOffer(uint shop, uint npc, uint item, uint row, byte mode, int? channelType)
	{
		if (raidShopChannels.TryGetValue(shop, out int required) && (mode != 7 || channelType != required)) return null;
		bool flag = ((mode == 7 || mode == 18) ? true : false);
		if (!flag || (mode == 18 && (!raidMerchantRows.TryGetValue(shop, out Dictionary<uint, uint> value) || value.GetValueOrDefault(row) != item)))
		{
			return null;
		}
		if (!Offers(shop, npc, item))
		{
			return null;
		}
		if (!materialOffers.TryGetValue(shop, out Dictionary<uint, Offer> value2))
		{
			return new Offer(item, 1u, null);
		}
		if (!value2.TryGetValue(row, out var value3) || value3.Item != item)
		{
			return null;
		}
		return value3;
	}

	private bool ReadMaterialOffers(uint shop, JsonElement tokens)
	{
		JsonElement[] array = tokens.EnumerateArray().ToArray();
		int needMaterialCount = array.Count((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[need material]");
		int purchaseAmountCount = array.Count((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[purchase amount]");
		int replacementLimitCount = array.Count((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[replace purchase limit]");
		if (needMaterialCount == 0 && purchaseAmountCount == 0 && replacementLimitCount == 0)
		{
			return true;
		}
		Dictionary<uint, Offer> dictionary = new Dictionary<uint, Offer>();
		int parsedNeedMaterialCount = 0;
		int parsedPurchaseAmountCount = 0;
		int parsedReplacementLimitCount = 0;
		for (int num2 = 0; num2 < array.Length; num2++)
		{
			if (array[num2][0].GetInt32() != 3 || array[num2][1].GetString() != "[item]")
			{
				continue;
			}
			if (++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var row))
			{
				return false;
			}
			uint item = 0u;
			uint amount = 1u;
			uint replacementLimitItem = 0u;
			Dictionary<uint, uint>? materials = null;
			bool hasIndex = false;
			bool hasAmount = false;
			bool hasReplacementLimit = false;
			bool hasMaterials = false;
			bool closed = false;
			while (++num2 < array.Length)
			{
				if (array[num2][0].GetInt32() != 3)
				{
					return false;
				}
				string text = array[num2][1].GetString();
				if (text == "[/item]")
				{
					closed = true;
					break;
				}
				if (text == "[index]" || text == "[purchase amount]" || text == "[replace purchase limit]")
				{
					if (++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var value2) || value2 == 0)
					{
						return false;
					}
					if (text == "[index]")
					{
						if (hasIndex) return false;
						item = value2;
						hasIndex = true;
					}
					else if (text == "[purchase amount]")
					{
						if (hasAmount || value2 > 9999) return false;
						amount = value2;
						hasAmount = true;
						parsedPurchaseAmountCount++;
					}
					else
					{
						if (hasReplacementLimit) return false;
						replacementLimitItem = value2;
						hasReplacementLimit = true;
						parsedReplacementLimitCount++;
					}
					continue;
				}
				if (text == "[need material]")
				{
					if (hasMaterials) return false;
					materials = new Dictionary<uint, uint>();
					hasMaterials = true;
					parsedNeedMaterialCount++;
					while (++num2 < array.Length && array[num2][0].GetInt32() != 3)
					{
						if (array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var material) || material == 0 || material == uint.MaxValue)
						{
							return false;
						}
						if (++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var cost) || cost == 0 || !materials.TryAdd(material, cost))
						{
							return false;
						}
					}
					if (num2 < array.Length && array[num2][0].GetInt32() == 3 && array[num2][1].GetString() == "[/need material]" && materials.Count != 0)
					{
						continue;
					}
					return false;
				}
				return false;
			}
			if (!closed || !hasIndex || (materials != null && materials.ContainsKey(item)) || !dictionary.TryAdd(row, new Offer(item, amount, materials, replacementLimitItem)))
			{
				return false;
			}
		}
		if (dictionary.Count == 0 || parsedNeedMaterialCount != needMaterialCount || parsedPurchaseAmountCount != purchaseAmountCount || parsedReplacementLimitCount != replacementLimitCount)
		{
			return false;
		}
		materialOffers.Add(shop, dictionary);
		return true;
	}
}
