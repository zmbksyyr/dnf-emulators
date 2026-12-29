using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record PvfHoneyTimeScript(string Edition, bool AutoGet, PvfHoneyTimeScript.Tier[][] Daily, uint[] DailyLimitSeconds, PvfHoneyTimeScript.Tier[] Period)
{
	public sealed record Tier(int Index, ActivityRewardItem Item, uint DurationMilliseconds);

	public static int Unlocked(IReadOnlyList<Tier> tiers, uint seconds)
	{
		ulong num = (ulong)seconds * 1000uL;
		int num2 = 0;
		foreach (Tier tier in tiers)
		{
			if (num < tier.DurationMilliseconds)
			{
				break;
			}
			num -= tier.DurationMilliseconds;
			num2++;
		}
		return num2;
	}
}
