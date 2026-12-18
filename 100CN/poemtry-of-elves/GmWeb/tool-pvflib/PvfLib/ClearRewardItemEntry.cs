using System;
using System.Collections.Generic;

namespace PvfLib;

public class ClearRewardItemEntry
{
	public int DungeonId { get; set; }

	public int Difficulty { get; set; }

	public int ItemId { get; set; }

	public int Count { get; set; }

	public int DropRate { get; set; }

	public int MaxStack { get; set; }

	public static List<ClearRewardItemEntry> ParseList(string data)
	{
		List<ClearRewardItemEntry> list = new List<ClearRewardItemEntry>();
		if (string.IsNullOrWhiteSpace(data))
		{
			return list;
		}
		string[] array = data.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i + 5 < array.Length; i += 6)
		{
			if (int.TryParse(array[i], out var result) && int.TryParse(array[i + 1], out var result2) && int.TryParse(array[i + 2], out var result3) && int.TryParse(array[i + 3], out var result4) && int.TryParse(array[i + 4], out var result5) && int.TryParse(array[i + 5], out var result6))
			{
				list.Add(new ClearRewardItemEntry
				{
					DungeonId = result,
					Difficulty = result2,
					ItemId = result3,
					Count = result4,
					DropRate = result5,
					MaxStack = result6
				});
			}
		}
		return list;
	}
}
