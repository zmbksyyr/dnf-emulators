using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAvatarAbilityCatalog
{
	private readonly Dictionary<int, HashSet<byte>> cases = new Dictionary<int, HashSet<byte>>();

	private readonly Dictionary<(int Case, byte Option), string> skillJobs = new Dictionary<(int, byte), string>();

	public PvfAvatarAbilityCatalog(JsonElement tokens)
	{
		JsonElement[] array = tokens.EnumerateArray().ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() != 3 || array[i][1].GetString() != "[ability case]")
			{
				continue;
			}
			if (++i >= array.Length || array[i][0].GetInt32() != 0)
			{
				throw new InvalidDataException("Missing avatar ability case identity");
			}
			int @int = array[i][1].GetInt32();
			HashSet<byte> hashSet = new HashSet<byte>();
			if (!cases.TryAdd(@int, hashSet))
			{
				throw new InvalidDataException("Duplicate avatar ability case");
			}
			int num;
			for (i++; i < array.Length && array[i][0].GetInt32() != 3; i += num)
			{
				if (array[i][0].GetInt32() != 0 || !array[i][1].TryGetByte(out var value) || i + 3 >= array.Length || array[i + 1][0].GetInt32() != 6 || array[i + 2][0].GetInt32() != 6)
				{
					throw new InvalidDataException("Invalid avatar ability option");
				}
				bool flag = array[i + 1][1].GetString() == "[SKILL_LEVEL]";
				num = (flag ? 5 : 4);
				if (i + num > array.Length || array[i + 3][1].ValueKind != JsonValueKind.Number || (flag && array[i + 4][1].ValueKind != JsonValueKind.Number) || !hashSet.Add(value))
				{
					throw new InvalidDataException("Invalid avatar ability values");
				}
				if (flag)
				{
					skillJobs.Add((@int, value), array[i + 2][1].GetString());
				}
			}
			if (i >= array.Length || array[i][1].GetString() != "[/ability case]")
			{
				throw new InvalidDataException("Unterminated avatar ability case");
			}
		}
	}

	internal bool IsFixed(int identity) => cases.TryGetValue(identity, out var options) && options.Count == 0;

	public bool Allows(int identity, byte option, string? job = null)
	{
		if (cases.TryGetValue(identity, out HashSet<byte> value) && value.Contains(option))
		{
			if (job != null && skillJobs.TryGetValue((identity, option), out string value2) && !(value2 == "[all]"))
			{
				return value2 == job;
			}
			return true;
		}
		return false;
	}
}
