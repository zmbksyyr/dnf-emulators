using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanPreOptions
{
	public int NamedGrowth { get; set; } = 50;

	public int HarmonyGrowth { get; set; } = 100;

	public int MaximumGrowth { get; set; } = 200;

	public int VoteSeconds { get; set; } = 20;

	public int ResetDay { get; set; } = 4;

	public string RotationEpoch { get; set; } = "2026-10-01";

	public string Source { get; set; } = "2026-10-03 用户授权本地测试规则：成长50/协调后100/上限200；本地周四周轮换，以2026-10-01为首周；投票20秒，超时不通过。非官方规则。";

	public void Validate()
	{
		bool flag = NamedGrowth < 0 || HarmonyGrowth < 0;
		if (!flag)
		{
			int maximumGrowth = MaximumGrowth;
			bool flag2 = ((maximumGrowth < 1 || maximumGrowth > 200) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || VoteSeconds <= 0;
		if (!flag3)
		{
			int maximumGrowth = ResetDay;
			bool flag2 = ((maximumGrowth < 0 || maximumGrowth > 6) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || !DateOnly.TryParseExact(RotationEpoch, "yyyy-MM-dd", out var result) || result.DayOfWeek != (DayOfWeek)ResetDay || string.IsNullOrWhiteSpace(Source))
		{
			throw new InvalidDataException("Invalid local Asrahan Pre policy");
		}
	}

	public AsrahanPreRun.GrowthPolicy Growth()
	{
		Validate();
		return new AsrahanPreRun.GrowthPolicy(NamedGrowth, HarmonyGrowth, MaximumGrowth, Source);
	}

	public string Week(DateTimeOffset now, Cn115FatigueOptions clock)
	{
		Validate();
		int utcOffsetMinutes = clock.UtcOffsetMinutes;
		bool flag = ((utcOffsetMinutes < -840 || utcOffsetMinutes > 840) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int resetHour = clock.ResetHour;
			bool flag3 = ((resetHour < 0 || resetHour > 23) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid local Asrahan clock");
		}
		DateTime date = now.ToOffset(TimeSpan.FromMinutes(clock.UtcOffsetMinutes)).AddHours(-clock.ResetHour).Date;
		return date.AddDays(-((int)(date.DayOfWeek - ResetDay + 7) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public AsrahanPrePlan Plan(PvfAsrahanPreCatalog rules, int mode, string week, Random random)
	{
		Validate();
		DateOnly dateOnly = DateOnly.ParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture);
		if (dateOnly.DayOfWeek != (DayOfWeek)ResetDay)
		{
			throw new InvalidDataException("Asrahan week is not a reset boundary");
		}
		int num = (dateOnly.DayNumber - DateOnly.ParseExact(RotationEpoch, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber) / 7;
		string weather = rules.WeeklyOrder[(num % rules.WeeklyOrder.Length + rules.WeeklyOrder.Length) % rules.WeeklyOrder.Length];
		int final = rules.Bosses.Values.Single((PvfAsrahanPreCatalog.Boss b) => b.Weather == weather).Id;
		int[] array = rules.Bosses.Keys.Where((int b) => b != final).Order().ToArray();
		random.Shuffle(array);
		int[] array2 = new int[4] { 1, 2, 3, 4 };
		random.Shuffle(array2);
		int[] array3 = rules.Beasts.Keys.Order().ToArray();
		random.Shuffle(array3);
		int[] array4 = new int[5];
		int[] array5 = new int[5];
		int num2 = 0;
		for (int num3 = 0; num3 < array4.Length; num3++)
		{
			if (rules.BossPositions[num3] == rules.Final)
			{
				array4[num3] = final;
				continue;
			}
			array4[num3] = array[num2];
			array5[num3] = array2[num2++];
		}
		return new AsrahanPrePlan(rules, mode, final, array4, array5, array3[..3]);
	}
}
