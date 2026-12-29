using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfEnchantmentRules
{
	public sealed record Tier(byte Index, IReadOnlyDictionary<string, JsonElement[]> Attributes);

	public sealed record Card(uint Item, string[] EquipmentTypes, IReadOnlyList<Tier> Tiers);

	public static Card ReadCard(PvfContentRecord source)
	{
		string[] array = (from v in Values(source.Sections, "[string data]")
			where v.ValueKind == JsonValueKind.String
			select v.GetString() into v
			where v.StartsWith('[') && v.EndsWith(']')
			select v).ToArray();
		bool flag = array.Length == 0;
		if (!flag)
		{
			long id = source.Id;
			bool flag2 = ((id <= 0 || id >= uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Missing enchantment targets");
		}
		List<Tier> list = new List<Tier>();
		Dictionary<string, JsonElement[]> dictionary = null;
		byte? b = null;
		bool flag3 = false;
		JsonElement tokens = source.Tokens;
		for (int num = 0; num < tokens.GetArrayLength(); num++)
		{
			if (tokens[num][0].GetInt32() != 3)
			{
				continue;
			}
			string text = tokens[num][1].GetString();
			if (text == "[enchant table]")
			{
				flag3 = true;
			}
			else if (text == "[/enchant table]")
			{
				flag3 = false;
			}
			else
			{
				if (!flag3)
				{
					continue;
				}
				if (text == "[enchant index]")
				{
					if (dictionary != null || num + 1 >= tokens.GetArrayLength())
					{
						throw new InvalidDataException("Nested enchantment tier");
					}
					b = tokens[++num][1].GetByte();
					dictionary = new Dictionary<string, JsonElement[]>();
				}
				else if (text == "[/enchant index]")
				{
					if (dictionary == null || !b.HasValue)
					{
						throw new InvalidDataException("Unmatched enchantment tier");
					}
					list.Add(new Tier(b.Value, dictionary));
					dictionary = null;
					b = null;
				}
				else if (!text.StartsWith("[/", StringComparison.Ordinal))
				{
					if (dictionary == null)
					{
						throw new InvalidDataException("Enchantment attribute outside tier");
					}
					List<JsonElement> list2 = new List<JsonElement>();
					while (num + 1 < tokens.GetArrayLength() && tokens[num + 1][0].GetInt32() != 3)
					{
						list2.Add(tokens[++num][1].Clone());
					}
					if (!dictionary.TryAdd(text, list2.ToArray()))
					{
						throw new InvalidDataException("Repeated enchantment attribute");
					}
				}
			}
		}
		if (flag3 || dictionary != null || list.Count == 0 || list.Select((Tier t) => t.Index).Distinct().Count() != list.Count)
		{
			throw new InvalidDataException("Invalid enchantment tier table");
		}
		return new Card((uint)source.Id, array, list.OrderBy((Tier t) => t.Index).ToArray());
	}

	public static bool Allows(PvfContentRecord bead, Card card, PvfContentRecord target)
	{
		JsonElement[] array = Values(target.Sections, "[equipment type]");
		if (array.Length == 0 || !card.EquipmentTypes.Contains<string>(array[0].GetString()))
		{
			return false;
		}
		JsonElement[] array2 = Values(bead.Sections, "[bead limited usable item]");
		if (array2.Length != 0 && !array2.Any((JsonElement id) => id.GetInt64() == target.Id))
		{
			return false;
		}
		JsonElement[] array3 = Values(bead.Sections, "[check usable itemlevel]");
		if (array3.Length != 0)
		{
			if (array3.Length != 2)
			{
				throw new InvalidDataException("Invalid enchantment level limits");
			}
			int @int = Values(target.Sections, "[minimum level]").Single().GetInt32();
			if (@int < array3[0].GetInt32() || @int > array3[1].GetInt32())
			{
				return false;
			}
		}
		return true;
	}

	internal static JsonElement[] Values(JsonElement sections, string tag)
	{
		if (!sections.TryGetProperty(tag, out var groups))
		{
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups[0].ValueKind != JsonValueKind.Array || groups.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, groups[0])))
		{
			throw new InvalidDataException("Ambiguous enhancement section " + tag);
		}
		return groups[0].EnumerateArray().ToArray();
	}
}
