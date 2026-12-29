using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfRandomBoxTable(PvfBoosterTable.Group Reward, IReadOnlyList<(uint Item, uint Count)> Costs, ushort? Event)
{
	public static PvfRandomBoxTable Read(PvfContentRecord source)
	{
		if (PvfStackableInventoryRules.Read(source).Type != "[random upgradable legacy]")
		{
			throw new InvalidDataException("Not a random upgradable legacy item");
		}
		JsonElement sections = source.Sections;
		if (!sections.TryGetProperty("[RANDOMBOX]", out var _) || !sections.TryGetProperty("[int data]", out var value2) || value2.GetArrayLength() != 1)
		{
			throw new InvalidDataException("A C27 result requires one RANDOMBOX reward group");
		}
		int[] array = (from x in value2[0].EnumerateArray()
			select x.GetInt32()).ToArray();
		if (array.Length < 7 || (array.Length - 3) % 4 != 0)
		{
			throw new InvalidDataException("Malformed RANDOMBOX candidates");
		}
		List<PvfBoosterTable.Candidate> list = new List<PvfBoosterTable.Candidate>();
		for (int num = 3; num < array.Length; num += 4)
		{
			if (array[num] <= 0 || array[num + 1] < 0 || array[num + 2] <= 0)
			{
				throw new InvalidDataException("Invalid RANDOMBOX candidate");
			}
			if (array[num + 1] > 0)
			{
				list.Add(new PvfBoosterTable.Candidate((uint)array[num], array[num + 1], (uint)array[num + 2]));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Empty RANDOMBOX pool");
		}
		list.Sum((PvfBoosterTable.Candidate c) => c.Weight);
		List<(uint, uint)> list2 = new List<(uint, uint)>();
		if (sections.TryGetProperty("[sealing removal item]", out var value3))
		{
			if (value3.GetArrayLength() != 1)
			{
				throw new InvalidDataException("Ambiguous sealing materials");
			}
			int[] array2 = (from x in value3[0].EnumerateArray()
				select x.GetInt32()).ToArray();
			if (array2.Length == 0 || array2[0] < 1 || array2.Length != checked(1 + array2[0] * 2))
			{
				throw new InvalidDataException("Malformed sealing materials");
			}
			for (int num2 = 1; num2 < array2.Length; num2 += 2)
			{
				if (array2[num2] == 201 && array2[num2 + 1] == 0 && array2.Length == 5 &&
					array2[3] == source.Id && array2[4] == 1 && num2 == 1 &&
					sections.TryGetProperty("[action type]", out var actions) && actions.GetArrayLength() == 1 &&
					actions[0].GetArrayLength() >= 1 && actions[0][0].ValueKind == JsonValueKind.String &&
					actions[0][0].GetString() == "[randombox Nokey]")
					continue;
				if (array2[num2] <= 0 || array2[num2 + 1] <= 0)
				{
					throw new InvalidDataException("Invalid sealing material");
				}
				list2.Add(((uint)array2[num2], (uint)array2[num2 + 1]));
			}
		}
		checked
		{
			if (!list2.Any(((uint Item, uint Count) c) => c.Item == source.Id))
			{
				list2.Add(((uint)source.Id, 1u));
			}
			(uint, uint)[] array3 = list2.GroupBy(((uint Item, uint Count) c) => c.Item).Select((IGrouping<uint, (uint Item, uint Count)> g) => (Key: g.Key, (uint)g.Sum(((uint Item, uint Count) c) => c.Count))).ToArray();
			if (array3.Single(((uint Key, uint) c) => c.Key == source.Id).Item2 != 1)
			{
				throw new InvalidDataException("C27 consumes one source item");
			}
			ushort? num3 = null;
			if (sections.TryGetProperty("[usable event]", out var value4))
			{
				if (value4.GetArrayLength() != 1 || value4[0].GetArrayLength() != 1)
				{
					throw new InvalidDataException("Ambiguous usable event");
				}
				num3 = (ushort)value4[0][0].GetInt32();
			}
			return new PvfRandomBoxTable(new PvfBoosterTable.Group(1, list.ToArray()), array3, num3);
		}
	}
}
