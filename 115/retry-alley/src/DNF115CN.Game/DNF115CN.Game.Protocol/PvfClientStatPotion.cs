using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfClientStatPotion
{
	private static readonly HashSet<string> Tags = new HashSet<string> { "[stat change]", "[stat change duration]", "[appendage group]", "[effect maintenance]", "[expert type]", "[inventory quick slot auto use]", "[use effect explain]", "[use action packet]" };

	public static bool Handles(string tag)
	{
		return Tags.Contains(tag);
	}

	public static bool Validate(PvfContentRecord item)
	{
		if (!item.Sections.TryGetProperty("[stat change]", out var _))
		{
			return false;
		}
		JsonElement[] array = Values("[stat change]");
		JsonElement[] array2 = Values("[stat change duration]");
		if (array.Length == 0 || array.Length % 3 != 0 || array2.Length != 2 || array2[0].ValueKind != JsonValueKind.Number || !array2[0].TryGetInt32(out var value2) || value2 <= 0 || array2[1].ValueKind != JsonValueKind.String || array2[1].GetString() != "myself")
		{
			throw new InvalidDataException("Unsupported stat potion duration/target");
		}
		bool flag3;
		foreach (JsonElement[] item2 in array.Chunk(3))
		{
			bool flag = item2[0].ValueKind != JsonValueKind.String;
			if (!flag)
			{
				string text = item2[0].GetString();
				bool flag2 = ((text == "+" || text == "%") ? true : false);
				flag = !flag2;
			}
			flag3 = flag || item2[1].ValueKind != JsonValueKind.Number || !item2[1].TryGetInt32(out var value3) || value3 < 0 || item2[2].ValueKind != JsonValueKind.String;
			if (!flag3)
			{
				bool flag2;
				switch (item2[2].GetString())
				{
				case "jump power":
				case "move speed":
				case "physical attack bonus":
				case "magical attack bonus":
				case "attack speed":
				case "cast speed":
				case "physical attack":
				case "magical attack":
				case "physical critical hit":
                case "magical critical hit":
                case "all activestatus resistance":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag3 = !flag2;
			}
			if (flag3)
			{
				throw new InvalidDataException("Unsupported stat potion effect");
			}
		}
		JsonElement[] array3 = Values("[appendage group]");
		JsonElement[] array4 = Values("[effect maintenance]");
		JsonElement[] array5 = Values("[expert type]");
		JsonElement[] array6 = Values("[use effect explain]");
		JsonElement[] array7 = Values("[use action packet]");
		if (array7.Length != 0 && (array7.Length != 1 || array7[0].ValueKind != JsonValueKind.Number || !array7[0].TryGetInt32(out var value4) || value4 != 1))
		{
			throw new InvalidDataException("Unsupported stat potion action packet");
		}
		flag3 = (array3.Length != 0 && (array3.Length != 1 || array3[0].ValueKind != JsonValueKind.Number || !array3[0].TryGetInt32(out var value5) || value5 < 0)) || (array4.Length != 0 && (array4.Length != 4 || array4.Any(delegate(JsonElement v)
		{
			int value7 = default(int);
			bool flag5 = v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out value7);
			if (!flag5)
			{
				bool flag6 = ((value7 < 0 || value7 > 1) ? true : false);
				flag5 = flag6;
			}
			return flag5;
		}))) || (array5.Length != 0 && (array5.Length != 1 || array5[0].ValueKind != JsonValueKind.String || array5[0].GetString() != "[alchemist]"));
		if (!flag3)
		{
			bool flag = array6.Length != 0;
			if (flag)
			{
				int value6 = default(int);
				bool flag2 = array6.Length != 1 || array6[0].ValueKind != JsonValueKind.Number || !array6[0].TryGetInt32(out value6);
				if (!flag2)
				{
					bool flag4 = ((value6 < 0 || value6 > 1) ? true : false);
					flag2 = flag4;
				}
				flag = flag2;
			}
			flag3 = flag;
		}
		if (flag3 || Values("[inventory quick slot auto use]").Length != 0)
		{
			throw new InvalidDataException("Unsupported stat potion lifecycle metadata");
		}
		return true;
		JsonElement[] Values(string tag)
		{
			if (!item.Sections.TryGetProperty(tag, out var value7))
			{
				return Array.Empty<JsonElement>();
			}
			if (value7.ValueKind != JsonValueKind.Array || value7.GetArrayLength() != 1 || value7[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous stat potion " + tag);
			}
			return value7[0].EnumerateArray().ToArray();
		}
	}
}

