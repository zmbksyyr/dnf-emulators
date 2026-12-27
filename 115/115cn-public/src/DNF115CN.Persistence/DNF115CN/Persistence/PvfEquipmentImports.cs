using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Persistence;

public static class PvfEquipmentImports
{
	private static readonly string[] Fields = new string[13]
	{
		"[equipment type]", "[rarity]", "[durability]", "[minimum level]", "[usable job]", "[grade]", "[sub type]", "[correction equipped level]", "[part set index]", "[attach type]",
		"[cannot store]", "[cannot put in cargo]", "[impossible contents]"
	};

	public static PvfContentRecord Resolve(PvfContentRecord item, Func<string, PvfContentRecord?> read)
	{
		return Follow(item, read, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0) ?? item;
	}

	private static PvfContentRecord? Follow(PvfContentRecord item, Func<string, PvfContentRecord?> read, HashSet<string> visited, int depth)
	{
		if (depth >= 16 || !visited.Add(item.Path.Replace('\\', '/')))
		{
			return null;
		}
		if (!item.Sections.TryGetProperty("[import script]", out var value))
		{
			return item;
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.String)
		{
			return null;
		}
		string text = value[0][0].GetString().Replace('\\', '/').ToLowerInvariant();
		if (text.Split('/').Any((string p) => (p == ".." || p == ".") ? true : false) || text.Contains(':'))
		{
			return null;
		}
		PvfContentRecord pvfContentRecord = read(text);
		if ((object)pvfContentRecord != null)
		{
			PvfContentRecord pvfContentRecord2 = Follow(pvfContentRecord, read, visited, depth + 1);
			if ((object)pvfContentRecord2 != null)
			{
				Dictionary<string, JsonElement> dictionary = item.Sections.EnumerateObject().ToDictionary((JsonProperty p) => p.Name, (JsonProperty p) => p.Value);
				string[] fields = Fields;
				foreach (string text2 in fields)
				{
					if (!dictionary.ContainsKey(text2) && pvfContentRecord2.Sections.TryGetProperty(text2, out var value2))
					{
						dictionary.Add(text2, value2);
					}
				}
				return item with
				{
					Sections = JsonSerializer.SerializeToElement(dictionary)
				};
			}
		}
		return null;
	}
}
