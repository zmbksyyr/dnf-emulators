using System;

namespace Serve100.Game;

public static class LocalAdventureCapsules
{
	public static LocalAdventureCapsuleGrant Plan(LocalAdventureCapsuleRules rules, long charge)
	{
		if (charge <= 0 || rules.NeedMinimumExperience == 0L || rules.MaximumCount == 0)
		{
			return default;
		}
		ulong val = checked(rules.MaximumExperience * rules.MaximumCount);
		ulong num = Math.Min((ulong)charge, val);
		uint num2 = (uint)Math.Min(((num >= rules.MaximumExperience) ? rules.MaximumExperience : num) / rules.NeedMinimumExperience, rules.MaximumCount);
		if (num2 == 0)
		{
			return default;
		}
		ulong consumed;
		ulong award;
		checked
		{
			consumed = num2 * rules.NeedMinimumExperience;
			award = num2 * rules.GiveExperience;
		}
		return new LocalAdventureCapsuleGrant(num2, (long)consumed, award);
	}

	public static ulong DisplayAward(LocalAdventureCapsuleRules rules, long charge)
	{
		if (charge <= 0 || rules.NeedMinimumExperience == 0L || rules.MaximumCount == 0)
		{
			return 0uL;
		}
		ulong val = checked(rules.MaximumExperience * rules.MaximumCount);
		ulong num = Math.Min(Math.Min((ulong)charge, val) / rules.NeedMinimumExperience, rules.MaximumCount);
		if (num == 0L)
		{
			return 0uL;
		}
		return checked(num * rules.GiveExperience);
	}
}
