using System;
using System.Collections.Generic;

namespace PvfLib;

public class MonsterRewardItemEntry
{
	public int MonsterCode { get; set; }

	public int DungeonId { get; set; }

	public int Difficulty { get; set; }

	public int ItemId { get; set; }

	public int Count { get; set; }

	public int DropRate { get; set; }

	public int MaxStack { get; set; }

	public static List<MonsterRewardItemEntry> ParseList(string data)
	{
		List<MonsterRewardItemEntry> list = new List<MonsterRewardItemEntry>();
		if (string.IsNullOrWhiteSpace(data))
		{
			return list;
		}
		string[] array = data.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i + 6 < array.Length; i += 7)
		{
			if (int.TryParse(array[i], out var result) && int.TryParse(array[i + 1], out var result2) && int.TryParse(array[i + 2], out var result3) && int.TryParse(array[i + 3], out var result4) && int.TryParse(array[i + 4], out var result5) && int.TryParse(array[i + 5], out var result6) && int.TryParse(array[i + 6], out var result7))
			{
				list.Add(new MonsterRewardItemEntry
				{
					MonsterCode = result,
					DungeonId = result2,
					Difficulty = result3,
					ItemId = result4,
					Count = result5,
					DropRate = result6,
					MaxStack = result7
				});
			}
		}
		return list;
	}
}
