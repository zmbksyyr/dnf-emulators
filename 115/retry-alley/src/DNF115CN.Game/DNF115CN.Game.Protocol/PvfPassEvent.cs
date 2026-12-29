using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record PvfPassEvent(int Event, string Edition, DateTimeOffset SeasonStart, DateTimeOffset SeasonEnd, PvfPassEvent.Mission[] Missions, int[] DailyMissions, int[] RepeatMissions, int[] SeasonMissions, int[] WeeklyCaps, int[] LevelExp, PvfPassEvent.Reward[] Rewards, uint Certificate, string Title, string FreeMailTitle, string PaidMailTitle)
{
	public sealed record Mission(int Id, int Goal, int Exp, int Type, string Title, bool Weekly, uint Item = 0, int[]? Targets = null);

	public sealed record Reward(int Level, int Tier, uint Item, uint Count);

	public int MaximumLevel => LevelExp.Length;

	public long MaximumExp => LevelExp.Take(MaximumLevel - 1).Sum((Func<int, long>)((int e) => e));

	public const int DailySlots = 4;

	public const int RepeatSlots = 8;

	public Mission? Find(int id)
	{
		return Missions.FirstOrDefault((Mission m) => m.Id == id);
	}

	public Reward? RewardFor(int level, int tier)
	{
		return Rewards.FirstOrDefault((Reward r) => r.Level == level && r.Tier == tier);
	}

	public int DayIndex(DateTimeOffset now)
	{
		if (!(now < SeasonStart) && !(now >= SeasonEnd))
		{
			return (int)((now - SeasonStart).Ticks / 864000000000L);
		}
		return -1;
	}

	public int[] DailyFor(int day)
	{
		if (day >= 0 && (day + 1) * 4 <= DailyMissions.Length)
		{
			return (from id in DailyMissions.AsSpan(day * 4, 4).ToArray()
				where id != 0
				select id).ToArray();
		}
		return Array.Empty<int>();
	}

	public int[] RepeatFor(int week)
	{
		if (week >= 0 && (week + 1) * 8 <= RepeatMissions.Length)
		{
			return (from id in RepeatMissions.AsSpan(week * 8, 8).ToArray()
				where id != 0
				select id).ToArray();
		}
		return Array.Empty<int>();
	}

	public int CapFor(int week)
	{
		if (WeeklyCaps.Length != 0)
		{
			return WeeklyCaps[Math.Clamp(week, 0, WeeklyCaps.Length - 1)];
		}
		return int.MaxValue;
	}

	public (int Level, long Exp) LevelOf(long total)
	{
		int i;
		for (i = 1; i < MaximumLevel && LevelExp[i - 1] > 0 && total >= LevelExp[i - 1]; i++)
		{
			total -= LevelExp[i - 1];
		}
		return (Level: i, Exp: (i == MaximumLevel) ? 0 : total);
	}
}
