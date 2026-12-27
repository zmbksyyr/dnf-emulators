using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNpcShopCatalog
{
	public sealed record Offer(uint Item, uint Amount, IReadOnlyDictionary<uint, uint>? Materials, bool RequiresBoundMaterialItem = false, uint LimitItem = 0, uint RefundItem = 0);

	private readonly Dictionary<uint, (uint Npc, HashSet<uint> Items)> shops = new Dictionary<uint, (uint, HashSet<uint>)>();

	private readonly HashSet<uint> ignoreAreaShops = new HashSet<uint>();

	private readonly Dictionary<uint, Dictionary<uint, uint>> raidMerchantRows = new Dictionary<uint, Dictionary<uint, uint>>();

	private readonly Dictionary<uint, HashSet<uint>> restrictedShelfEntries = new();

	private readonly Dictionary<uint, HashSet<uint>> preyWaitBoundRows = new();

	private readonly Dictionary<uint, Dictionary<uint, uint>> indexedShopRows = new();

	private readonly HashSet<uint> preyMerchantNpcs = new HashSet<uint>();

	private readonly Dictionary<uint, Dictionary<uint, Offer>> materialOffers = new Dictionary<uint, Dictionary<uint, Offer>>();

	public bool IsPreyMerchant(uint npc)
	{
		return preyMerchantNpcs.Contains(npc);
	}

	public PvfNpcShopCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfNpcShopCatalog(JsonElement source)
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
			JsonElement property3 = Cn110NpcCommerce.CatalogTokens(value.GetProperty("tokens"));
			property3 = Cn110RaidShopRows.Banner(property3);
			bool restrictedShelf = Cn110RaidShopRows.RestrictedShelf(text);
			HashSet<uint> restrictedEntries = new();
			if (restrictedShelf && !Cn110RaidShopRows.Read(property3, out property3, out restrictedEntries)) continue;
			bool preyWait = text == "itemshop/prey_wait.shp";
			HashSet<uint> boundRows = new();
			if (preyWait) property3 = Cn110ItemBulk.PreyWaitTokens(property3, out boundRows);
			uint num = 0u;
			bool ignoreArea = false;
			HashSet<uint> hashSet = new HashSet<uint>();
			bool flag = true;
			HashSet<string> hashSet2 = new HashSet<string>
			{
				"[NPC]", "[type]", "[sell info]", "[/sell info]", "[tab]", "[/tab]", "[sell item list]", "[/sell item list]", "[item]", "[/item]",
				"[index]", "[message]", "[ignore verification of the area]", "[show account common inventory item on itemshop]", "[do not parsing for route usage file db]", "[/show account common inventory item on itemshop]", "[show inventory item on itemshop]", "[/show inventory item on itemshop]", "[purchase amount]", "[need material]",
				"[/need material]", "[replace purchase limit]", "[replace refund purchase item]", "[use category]", "[tab name]", "[/tab name]", "[npc role name]", "[category entry]", "[/category entry]", "[id]"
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
				if (text2 == "[use category]" && (j + 1 >= property3.GetArrayLength() || property3[j + 1][0].GetInt32() != 6 || !Cn110NpcCommerce.Category(property3[j + 1][1].GetString())))
				{
					flag = false;
				}
				if (text2 == "[ignore verification of the area]")
				{
					ignoreArea = true;
				}
				if (j + 1 >= property3.GetArrayLength())
				{
					continue;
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
					bool flag3;
					switch (property3[j + 1][1].GetString())
					{
					case "[weapon shop]":
					case "[armor shop]":
					case "[stackable shop]":
					case "[accessory shop]":
					case "[expert shop]":
                        case "[etc shop]":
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
			if (!flag || hashSet.Count == 0 || !ReadMaterialOffers(uInt, property3, num == 0 || restrictedShelf))
			{
				continue;
			}
			if (preyWait)
			{
				var exactRows = Cn110ItemBulk.ShopRows(property3, hashSet);
				if (exactRows == null || !boundRows.IsSubsetOf(exactRows.Keys)) continue;
				preyWaitBoundRows.Add(uInt, boundRows);
			}
			if (restrictedShelf) restrictedShelfEntries.Add(uInt, restrictedEntries);
			shops.Add(uInt, (num, hashSet));
			if (ignoreArea)
			{
				ignoreAreaShops.Add(uInt);
			}
			if (num != 0 && Cn110ItemBulk.ShopRows(property3, hashSet) is { } indexedRows)
				indexedShopRows.Add(uInt, indexedRows);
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
		if (shops.TryGetValue(shop, out (uint, HashSet<uint>) value) && (value.Item1 == npc || (npc == 0 && ignoreAreaShops.Contains(shop))))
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
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.Number || !value[0][0].TryGetUInt32(out var value2))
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
			return fields.Select((JsonElement field) =>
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
		if (item.Sections.EnumerateObject().Any((JsonProperty p) =>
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
	{
		bool flag = mode is 0 or 3 or 4 or 7 or 9 or 16 or 18;
		if (restrictedShelfEntries.TryGetValue(shop, out var blocked) && (blocked.Contains(item) || blocked.Contains(row))) return null;
		bool preyWait = preyWaitBoundRows.TryGetValue(shop, out var boundRows);
		if ((mode is 9 or 16 || preyWait) && (!indexedShopRows.TryGetValue(shop, out var rows) || !rows.TryGetValue(row, out uint offeredItem) || offeredItem != item)) return null;
		if (!flag || (mode == 18 && (!raidMerchantRows.TryGetValue(shop, out Dictionary<uint, uint> value) || value.GetValueOrDefault(row) != item)))
		{
			return null;
		}
		if (mode == 4 ? (!shops.TryGetValue(shop, out var overviewShop) || (overviewShop.Npc != 0 && !ignoreAreaShops.Contains(shop)) || !overviewShop.Items.Contains(item)) : !Offers(shop, npc, item))
		{
			return null;
		}
		if (!materialOffers.TryGetValue(shop, out Dictionary<uint, Offer> value2))
		{
			return new Offer(item, 1u, null, preyWait && boundRows!.Contains(row));
		}
		if (!value2.TryGetValue(row, out var value3) || value3.Item != item || value3.RefundItem != 0)
		{
			return null;
		}
		return preyWait && boundRows!.Contains(row) ? value3 with { RequiresBoundMaterialItem = true } : value3;
	}

	private bool ReadMaterialOffers(uint shop, JsonElement tokens, bool overview = false)
	{
		JsonElement[] array = tokens.EnumerateArray().ToArray();
		int replacementCount = array.Count(t => t[0].GetInt32() == 3 && t[1].GetString() == "[replace purchase limit]");
		int refundCount = array.Count(t => t[0].GetInt32() == 3 && t[1].GetString() == "[replace refund purchase item]");
		if (!overview && replacementCount == 0 && refundCount == 0 && !array.Any((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[need material]"))
		{
			return !array.Any((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[purchase amount]");
		}
		Dictionary<uint, Offer> dictionary = new Dictionary<uint, Offer>();
		int num = 0;
		uint value3 = default;
		for (int num2 = 0; num2 < array.Length; num2++)
		{
			if (array[num2][0].GetInt32() != 3 || array[num2][1].GetString() != "[item]")
			{
				continue;
			}
			if (++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var value))
			{
				return false;
			}
			uint num3 = 0u;
			uint num4 = 1u;
			uint limitItem = 0;
			uint refundItem = 0;
			Dictionary<uint, uint> dictionary2 = null;
			HashSet<string> hashSet = new HashSet<string>();
			while (++num2 < array.Length && (array[num2][0].GetInt32() != 3 || !(array[num2][1].GetString() == "[/item]")))
			{
				if (array[num2][0].GetInt32() != 3)
				{
					return false;
				}
				string text = array[num2][1].GetString();
				if (!hashSet.Add(text))
				{
					return false;
				}
				if (text is "[index]" or "[purchase amount]" or "[replace purchase limit]" or "[replace refund purchase item]")
				{
					if (++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var value2) || value2 == 0)
					{
						return false;
					}
					if (text == "[index]")
					{
						num3 = value2;
					}
					else if (text == "[replace purchase limit]")
					{
						if (value2 == uint.MaxValue) return false;
						limitItem = value2;
						replacementCount--;
					}
					else if (text == "[replace refund purchase item]")
					{
						if (value2 == uint.MaxValue) return false;
						refundItem = value2;
						refundCount--;
					}
					else
					{
						num4 = value2;
					}
					continue;
				}
				if (text == "[need material]")
				{
					dictionary2 = new Dictionary<uint, uint>();
					num++;
					while (++num2 < array.Length && array[num2][0].GetInt32() != 3)
					{
						bool flag = array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out value3);
						if (!flag)
						{
							bool flag2 = ((value3 == 0 || value3 == uint.MaxValue) ? true : false);
							flag = flag2;
						}
						if (flag || ++num2 >= array.Length || array[num2][0].GetInt32() != 0 || !array[num2][1].TryGetUInt32(out var value4) || value4 == 0 || !dictionary2.TryAdd(value3, value4))
						{
							return false;
						}
					}
					if (num2 < array.Length && !(array[num2][1].GetString() != "[/need material]") && dictionary2.Count != 0)
					{
						continue;
					}
					return false;
				}
				return false;
			}
			if (num2 >= array.Length || num3 == 0 || num4 > 9999 || (dictionary2 != null && dictionary2.ContainsKey(num3)) || !dictionary.TryAdd(value, new Offer(num3, num4, dictionary2, LimitItem: limitItem, RefundItem: refundItem)))
			{
				return false;
			}
		}
		if (dictionary.Count == 0 || replacementCount != 0 || refundCount != 0 || num != array.Count((JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[need material]"))
		{
			return false;
		}
		materialOffers.Add(shop, dictionary);
		return true;
	}
}
