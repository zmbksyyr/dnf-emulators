using System.Collections.Immutable;
using System.IO;

namespace Serve100.Game;

public static class LocalAdventureGroupRules
{
	public static LocalAdventureGroupSummary Summarize(int totalPoint, ImmutableArray<int> thresholds, ImmutableArray<int> manageOptions)
	{
		if (totalPoint < 0)
		{
			throw new InvalidDataException("Adventure group point is negative");
		}
		int num = 0;
		foreach (int item in thresholds)
		{
			if (item <= 0)
			{
				throw new InvalidDataException("Adventure group threshold must be positive");
			}
			if (totalPoint < item)
			{
				break;
			}
			num++;
		}
		if (num > 255)
		{
			throw new InvalidDataException("Adventure group level exceeds its bound");
		}
		int manageOption = 0;
		if (num >= 1 && num <= manageOptions.Length)
		{
			manageOption = manageOptions[num - 1];
		}
		return new LocalAdventureGroupSummary(totalPoint, num, manageOption);
	}
}
