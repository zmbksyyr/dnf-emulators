using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfClientUnlimitedBuff
{
	public sealed record Rule(bool QuickSlotOnly);

	private static readonly HashSet<string> Tags = new HashSet<string> { "[booster selection is check same stackable item in inventory]", "[quick slot auto use item]", "[cooltime maintenance]", "[hide stat change]", "[hide booster info]" };

	public static bool Handles(string tag)
	{
		return Tags.Contains(tag);
	}

	public static Rule? Read(PvfConsumableRules.Rule rules, PvfContentRecord item)
	{
		if (rules.Type != "[unlimited waste]" || !PvfClientStatPotion.Validate(item))
		{
			return null;
		}
		JsonElement[] array = Values("[quick slot auto use item]");
		JsonElement[] array2 = Values("[cooltime maintenance]");
		JsonElement[] array3 = Values("[hide stat change]");
		JsonElement[] array4 = Values("[hide booster info]");
		JsonElement[]? duplicateCheck = Values("[booster selection is check same stackable item in inventory]");
		int result = 0;
		int result2 = 0;
		if ((duplicateCheck != null && (duplicateCheck.Length != 1 || !Flag(duplicateCheck[0]))) || (array != null && (array.Length != 2 || !Integer(array[0], out result) || !Integer(array[1], out result2) || (result != 0 && result2 != 1))) || (array2 != null && (array2.Length != 3 || !array2.All(Flag))) || (array3 != null && array3.Length != 0) || (array4 != null && (array4.Length != 1 || !Flag(array4[0]))))
		{
			throw new InvalidDataException("Unverified unlimited item lifecycle metadata");
		}
		return new Rule(result != 0);
		static bool Flag(JsonElement value)
		{
			bool flag = Integer(value, out var result3);
			if (flag)
			{
				bool flag2 = (uint)result3 <= 1u;
				flag = flag2;
			}
			return flag;
		}
		static bool Integer(JsonElement value, out int reference)
		{
			reference = 0;
			if (value.ValueKind == JsonValueKind.Number)
			{
				return value.TryGetInt32(out reference);
			}
			return false;
		}
		JsonElement[]? Values(string tag)
		{
			if (!item.Sections.TryGetProperty(tag, out var value))
			{
				return null;
			}
			if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous unlimited item " + tag);
			}
			return value[0].EnumerateArray().ToArray();
		}
	}
}
