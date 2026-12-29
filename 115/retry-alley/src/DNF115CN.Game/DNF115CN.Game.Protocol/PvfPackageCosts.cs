using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfPackageCosts
{
	public static (uint Item, uint Count)[] Read(PvfContentRecord source, uint amount)
	{
		if (amount == 0)
		{
			throw new InvalidDataException("Empty package opening");
		}
		if (!source.Sections.TryGetProperty("[booster material]", out var value))
		{
			return Array.Empty<(uint, uint)>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].GetArrayLength() == 0 || value[0].GetArrayLength() % 2 != 0)
		{
			throw new InvalidDataException("Invalid package opening materials");
		}
		JsonElement jsonElement = value[0];
		Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
		for (int i = 0; i < jsonElement.GetArrayLength(); i += 2)
		{
			bool flag = !jsonElement[i].TryGetUInt32(out var value2);
			if (!flag)
			{
				bool flag2 = ((value2 == 0 || value2 == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag || value2 == source.Id || !jsonElement[i + 1].TryGetUInt32(out var value3) || value3 == 0)
			{
				throw new InvalidDataException("Invalid package opening material");
			}
			dictionary[value2] = checked(dictionary.GetValueOrDefault(value2) + value3 * amount);
		}
		return dictionary.Select((KeyValuePair<uint, uint> c) => (Key: c.Key, Value: c.Value)).ToArray();
	}
}
