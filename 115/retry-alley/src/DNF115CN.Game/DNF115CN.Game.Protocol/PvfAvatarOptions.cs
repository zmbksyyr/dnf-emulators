using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAvatarOptions
{
	public static bool Allows(PvfContentRecord source, byte option, PvfAvatarAbilityCatalog? shared = null, string? job = null)
	{
		if (source.Sections.TryGetProperty("[ability case index]", out var value))
		{
			if (shared == null)
			{
				throw new InvalidDataException("Avatar ability case requires its shared PVF definition");
			}
			if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1)
			{
				throw new InvalidDataException("Invalid avatar ability case reference");
			}
			return shared.Allows(value[0][0].GetInt32(), option, job);
		}
		if (!source.Sections.TryGetProperty("[avatar select ability]", out var value2))
		{
			return option == 0;
		}
		HashSet<byte> hashSet = new HashSet<byte>();
		foreach (JsonElement item in value2.EnumerateArray())
		{
			JsonElement[] array = item.EnumerateArray().ToArray();
			int num;
			for (int i = 0; i < array.Length; i += num)
			{
				if (i + 4 > array.Length || array[i].ValueKind != JsonValueKind.Number || !array[i].TryGetByte(out var value3) || array[i + 1].ValueKind != JsonValueKind.String || array[i + 2].ValueKind != JsonValueKind.String)
				{
					throw new InvalidDataException("Invalid avatar ability entry");
				}
				num = ((array[i + 1].GetString() == "[SKILL_LEVEL]") ? 5 : 4);
				if (i + num > array.Length || array.Skip(i + 3).Take(num - 3).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
				{
					throw new InvalidDataException("Invalid avatar ability values");
				}
				if (job == null || num != 5 || array[i + 2].GetString() == "[all]" || array[i + 2].GetString() == job)
				{
					hashSet.Add(value3);
				}
			}
		}
		return hashSet.Contains(option);
	}
}
