using System;
using System.Collections.Generic;

namespace PvfLib;

public class EnemyRewardItemEntry
{
	public int EnemyCode { get; set; }

	public int EnemyType { get; set; }

	public int DungeonId { get; set; }

	public int Difficulty { get; set; }

	public int ItemId { get; set; }

	public int Count { get; set; }

	public int DropRate { get; set; }

	public int MaxStack { get; set; }

	public static List<EnemyRewardItemEntry> ParseList(string data)
	{
		List<EnemyRewardItemEntry> list = new List<EnemyRewardItemEntry>();
		if (string.IsNullOrWhiteSpace(data))
		{
			return list;
		}
		string[] array = data.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i + 7 < array.Length; i += 8)
		{
			if (int.TryParse(array[i], out var result) && int.TryParse(array[i + 1], out var result2) && int.TryParse(array[i + 2], out var result3) && int.TryParse(array[i + 3], out var result4) && int.TryParse(array[i + 4], out var result5) && int.TryParse(array[i + 5], out var result6) && int.TryParse(array[i + 6], out var result7) && int.TryParse(array[i + 7], out var result8))
			{
				list.Add(new EnemyRewardItemEntry
				{
					EnemyCode = result,
					EnemyType = result2,
					DungeonId = result3,
					Difficulty = result4,
					ItemId = result5,
					Count = result6,
					DropRate = result7,
					MaxStack = result8
				});
			}
		}
		return list;
	}
}
