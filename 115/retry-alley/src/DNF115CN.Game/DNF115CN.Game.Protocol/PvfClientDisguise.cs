using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfClientDisguise
{
	public sealed record Rule(uint Monster, int Seconds);

	public static bool Handles(string tag)
	{
		switch (tag)
		{
		case "[string data]":
		case "[int data]":
		case "[disguise appendage]":
			return true;
		default:
			return false;
		}
	}

	public static Rule? Read(PvfContentRecord source)
	{
		if (PvfStackableInventoryRules.Read(source).Type != "[disguise]")
		{
			return null;
		}
		JsonElement[] array = Values("[string data]");
		JsonElement[] array2 = Values("[int data]");
		JsonElement[] array3 = Values("[disguise appendage]");
		uint value = default(uint);
		bool flag = array.Length != 1 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "monster" || array2.Length != 2 || array2[0].ValueKind != JsonValueKind.Number || !array2[0].TryGetUInt32(out value);
		if (!flag)
		{
			bool flag2 = ((value == 0 || value == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || array2[1].ValueKind != JsonValueKind.Number || !array2[1].TryGetInt32(out var value2) || value2 <= 0 || value2 > 2147483 || array3.Length != 3 || array3[0].ValueKind != JsonValueKind.String || array3[0].GetString() != "village moving speed" || array3[1].ValueKind != JsonValueKind.String || array3[1].GetString() != "%" || array3[2].ValueKind != JsonValueKind.Number || !array3[2].TryGetInt32(out var value3) || value3 < 0)
		{
			throw new InvalidDataException("Unverified disguise effect");
		}
		return new Rule(value, value2);
		JsonElement[] Values(string tag)
		{
			if (!source.Sections.TryGetProperty(tag, out var value4))
			{
				return Array.Empty<JsonElement>();
			}
			if (value4.ValueKind != JsonValueKind.Array || value4.GetArrayLength() != 1 || value4[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous disguise metadata");
			}
			return value4[0].EnumerateArray().ToArray();
		}
	}
}
