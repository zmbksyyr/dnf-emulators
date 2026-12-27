using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAvatarOptions
{
	internal static bool HasNoSelection(PvfContentRecord source, PvfAvatarAbilityCatalog? shared)
	{
		if (source.Sections.TryGetProperty("[ability case index]", out var cases))
		{
			if (shared == null || cases.ValueKind != JsonValueKind.Array || cases.GetArrayLength() == 0)
				return false;
			JsonElement last = cases[cases.GetArrayLength() - 1];
			return last.ValueKind == JsonValueKind.Array && last.GetArrayLength() == 1 &&
				last[0].TryGetInt32(out var identity) && shared.IsFixed(identity);
		}
		return !source.Sections.TryGetProperty("[avatar select ability]", out var rows) ||
			rows.EnumerateArray().All(row => row.GetArrayLength() == 0);
	}

	public static bool Allows(PvfContentRecord source, byte option, PvfAvatarAbilityCatalog? shared = null, string? job = null)
	{
		if (source.Sections.TryGetProperty("[ability case index]", out var value))
		{
			if (shared == null)
			{
				throw new InvalidDataException("Avatar ability case requires its shared PVF definition");
			}
			if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
			{
				throw new InvalidDataException("Invalid avatar ability case reference");
			}
			JsonElement last = value[value.GetArrayLength() - 1];
			if (last.ValueKind != JsonValueKind.Array || last.GetArrayLength() != 1)
			{
				throw new InvalidDataException("Invalid avatar ability case reference");
			}
			int id = last[0].GetInt32();
			return shared.Allows(id, option, job) || (option == 0 && shared.IsFixed(id));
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
				if (i + 4 > array.Length)
				{
					if (hashSet.Count > 0)
					{
						break;
					}
					throw new InvalidDataException("Invalid avatar ability entry");
				}
				if (array[i].ValueKind != JsonValueKind.Number || !array[i].TryGetByte(out var value3) || array[i + 1].ValueKind != JsonValueKind.String || array[i + 2].ValueKind != JsonValueKind.String)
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
		return hashSet.Contains(option) || (option == 0 && HasNoSelection(source, shared));
	}
}
