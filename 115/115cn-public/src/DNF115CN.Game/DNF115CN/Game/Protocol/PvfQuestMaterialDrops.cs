using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public static class PvfQuestMaterialDrops
{
	public static QuestMaterialDrop[] Read(JsonElement sections)
	{
		if (!sections.TryGetProperty("[monster reward item]", out var value))
		{
			return Array.Empty<QuestMaterialDrop>();
		}
		List<QuestMaterialDrop> list = new List<QuestMaterialDrop>();
		foreach (JsonElement item in value.EnumerateArray())
		{
			JsonElement[] array = item.EnumerateArray().ToArray();
			if (array.Length % 7 != 0 || array.Any((JsonElement v) => !v.TryGetInt32(out var _)))
			{
				return Array.Empty<QuestMaterialDrop>();
			}
			for (int num = 0; num < array.Length; num += 7)
			{
				int[] array2 = (from x in array.Skip(num).Take(7)
					select x.GetInt32()).ToArray();
				bool flag = array2[0] <= 0 || array2[1] < -1 || array2[2] < -1 || array2[3] <= 0 || array2[4] <= 0;
				if (!flag)
				{
					int num2 = array2[5];
					bool flag2 = ((num2 < 0 || num2 > 100) ? true : false);
					flag = flag2;
				}
				if (flag || array2[6] <= 0)
				{
					return Array.Empty<QuestMaterialDrop>();
				}
				list.Add(new QuestMaterialDrop(array2[0], array2[1], array2[2], (uint)array2[3], (uint)array2[4], array2[5], (uint)array2[6]));
			}
		}
		return list.Distinct().ToArray();
	}

	public static bool Matches(QuestMaterialDrop rule, PvfQuestObjectives.Run run, int monster)
	{
		if (rule.Monster == monster && (rule.Dungeon == -1 || rule.Dungeon == run.Dungeon))
		{
			if (rule.Difficulty != -1)
			{
				return rule.Difficulty == run.Difficulty;
			}
			return true;
		}
		return false;
	}
}
