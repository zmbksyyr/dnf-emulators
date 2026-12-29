using System;

namespace DNF115CN.Game.Protocol;

public sealed record DungeonAccessSettings(bool IgnoreDailyEntryLimits = false, bool IgnoreRewardLimits = false, bool FreeEntryMaterials = false, bool IgnoreWeeklyEntryLimits = false, bool InfiniteFatigue = false, bool IgnoreOdysseyMonthlyCreationLimits = false, bool IgnoreItemPeriodLimits = false)
{
	public int DailyLimit(int native, int refunded = 0)
	{
		return Maximum(native, refunded, IgnoreDailyEntryLimits);
	}

	public int WeeklyLimit(int native, int refunded = 0)
	{
		return Maximum(native, refunded, IgnoreWeeklyEntryLimits);
	}

	public int RewardLimit(int native, int refunded = 0)
	{
		return Maximum(native, refunded, IgnoreRewardLimits);
	}

	private static int Maximum(int native, int refunded, bool waived)
	{
		checked
		{
			if (native >= 0)
			{
				if (!waived)
				{
					return (int)Math.Min(2147483647L, unchecked((long)native) + unchecked((long)refunded));
				}
				return int.MaxValue;
			}
			return native;
		}
	}
}
