using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSoleEquipmentCatalog
{
	public sealed record Rule(uint Item, byte Maximum, IReadOnlyDictionary<int, IReadOnlyDictionary<uint, long>> QualityCosts, IReadOnlyDictionary<int, IReadOnlyDictionary<uint, long>> CreateCosts, uint[] Fame, uint[] Options);

	public const string Path = "etc/115lvability/soleequipmentsystem.cos";

	private readonly Dictionary<uint, Rule> items = new Dictionary<uint, Rule>();

	public IReadOnlyCollection<uint> Items => items.Keys;

	public Rule? Find(uint item)
	{
		return items.GetValueOrDefault(item);
	}

	public PvfSoleEquipmentCatalog(JsonElement root)
	{
		foreach (JsonElement item in from n in Child(root, "infos").GetProperty("children").EnumerateArray()
			where Name(n) == "info"
			select n)
		{
			uint uInt = Child(item, "item index").GetProperty("values")[0].GetUInt32();
			byte b = Child(item, "max quality").GetProperty("values")[0].GetByte();
			JsonElement ability = Child(item, "quality ability").GetProperty("values");
			if (uInt == 0 || b == 0 || ability.GetArrayLength() != (b + 1) * 2)
			{
				throw new InvalidDataException("Malformed PVF sole precision table");
			}
			uint[] fame = (from i in Enumerable.Range(0, b + 1)
				select ability[i * 2 + 1].GetUInt32()).ToArray();
			items.Add(uInt, new Rule(uInt, b, Costs(item, "quality need materials"), Costs(item, "create need materials"), fame, Options(item)));
		}
		if (items.Count == 0)
		{
			throw new InvalidDataException("Missing PVF sole equipment rules");
		}
	}

	private static string? Name(JsonElement node)
	{
		return node.GetProperty("name").GetString();
	}

	private static JsonElement Child(JsonElement node, string name)
	{
		return ((node.ValueKind == JsonValueKind.Array) ? node : node.GetProperty("children")).EnumerateArray().Single((JsonElement n) => Name(n) == name);
	}

	private static uint[] Options(JsonElement info)
	{
		JsonElement children = info.GetProperty("children");
		JsonElement selectable = default(JsonElement);
		bool found = false;
		foreach (JsonElement n in children.EnumerateArray())
		{
			if (Name(n) == "selectable option info")
			{
				selectable = n;
				found = true;
				break;
			}
		}
		if (!found)
		{
			return Array.Empty<uint>();
		}
		JsonElement list = Child(selectable, "option list").GetProperty("values");
		int length = list.GetArrayLength();
		if (length == 0 || length % 5 != 0)
		{
			throw new InvalidDataException("Malformed PVF sole option list");
		}
		uint[] options = new uint[length / 5];
		for (int i = 0; i < options.Length; i++)
		{
			JsonElement id = list[i * 5];
			if (id.ValueKind != JsonValueKind.Number)
			{
				throw new InvalidDataException("Malformed PVF sole option id");
			}
			options[i] = id.GetUInt32();
			if (options[i] == 0)
			{
				throw new InvalidDataException("Empty PVF sole option id");
			}
		}
		return options;
	}

	private static IReadOnlyDictionary<int, IReadOnlyDictionary<uint, long>> Costs(JsonElement info, string name)
	{
		Dictionary<int, IReadOnlyDictionary<uint, long>> dictionary = new Dictionary<int, IReadOnlyDictionary<uint, long>>();
		foreach (JsonElement item in from n in Child(info, name).GetProperty("children").EnumerateArray()
			where Name(n) == "group"
			select n)
		{
			JsonElement property = item.GetProperty("values");
			if (property.GetArrayLength() < 3 || property.GetArrayLength() % 2 != 1)
			{
				throw new InvalidDataException("Malformed PVF sole payment group");
			}
			Dictionary<uint, long> dictionary2 = new Dictionary<uint, long>();
			for (int num = 1; num < property.GetArrayLength(); num += 2)
			{
				uint uInt = property[num].GetUInt32();
				uint uInt2 = property[num + 1].GetUInt32();
				if (uInt2 == 0)
				{
					throw new InvalidDataException("Empty PVF sole payment");
				}
				dictionary2[uInt] = checked(dictionary2.GetValueOrDefault(uInt) + uInt2);
			}
			dictionary.Add(property[0].GetInt32(), dictionary2);
		}
		return dictionary;
	}
}
