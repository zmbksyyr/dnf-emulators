using System;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115BlackPurgatoryState
{
	public static byte[] State(BlackPurgatoryRun run, DateTimeOffset now, uint nativeValue, bool resultPresented = false)
	{
		byte b;
		switch (run.State)
		{
		case BlackPurgatoryRun.RunState.Ready:
		case BlackPurgatoryRun.RunState.Countdown:
			b = 1;
			break;
		case BlackPurgatoryRun.RunState.Fighting:
		case BlackPurgatoryRun.RunState.Suspended:
			b = 2;
			break;
		case BlackPurgatoryRun.RunState.Succeeded:
			b = 3;
			break;
		case BlackPurgatoryRun.RunState.Result:
			b = (byte)(resultPresented ? 5 : 3);
			break;
		default:
			b = 5;
			break;
		}
		byte state = b;
		byte reason = ((run.State == BlackPurgatoryRun.RunState.Abandoned) ? ((byte)2) : (run.SucceededAt.HasValue ? ((byte)1) : ((byte)0)));
		DateTimeOffset? readyAt = run.ReadyAt;
		int num;
		if (readyAt.HasValue)
		{
			DateTimeOffset valueOrDefault = readyAt.GetValueOrDefault();
			num = (int)Math.Clamp(((run.SucceededAt ?? now) - valueOrDefault).TotalSeconds, 0.0, 2147483647.0);
		}
		else
		{
			num = 0;
		}
		int elapsedSeconds = num;
		readyAt = run.SucceededAt;
		int num2;
		if (readyAt.HasValue)
		{
			DateTimeOffset valueOrDefault2 = readyAt.GetValueOrDefault();
			num2 = (int)(uint)Math.Clamp((valueOrDefault2 - run.ReadyAt.Value).TotalMilliseconds, 0.0, 4294967295.0);
		}
		else
		{
			num2 = 0;
		}
		uint clearMilliseconds = (uint)num2;
		int num3;
		if (run.State == BlackPurgatoryRun.RunState.Suspended)
		{
			readyAt = run.RetreatReadyAt;
			if (readyAt.HasValue)
			{
				DateTimeOffset valueOrDefault3 = readyAt.GetValueOrDefault();
				if (now < valueOrDefault3)
				{
					num3 = (int)checked((uint)valueOrDefault3.ToUnixTimeSeconds());
					goto IL_0150;
				}
			}
		}
		num3 = 0;
		goto IL_0150;
		IL_0150:
		uint retreatMarker = (uint)num3;
		return BlackPurgatoryCn115.Snapshot(state, reason, nativeValue, elapsedSeconds, run.Encounter.Stage, run.Encounter.Upgrade, run.Encounter.Buff, run.CoinLimit, run.CoinsUsed, clearMilliseconds, checked((byte)run.Retreats), retreatMarker);
	}

	public static byte[] Placements(BlackPurgatoryRun run)
	{
		return BlackPurgatoryCn115.Placement(run.Mode.Mazes[run.Encounter.Layout.Maze].SelectedApcMaps.ToDictionary((int m) => m, (int _) => run.Mode.SelectedApcs.Single()), run.Encounter.Layout.FixedApcs);
	}

	public static byte[] Invasions(BlackPurgatoryRun run)
	{
		return BlackPurgatoryCn115.InvasionFlags((from i in Enumerable.Range(0, 5)
			select i == run.Encounter.Layout.Invasion).ToArray());
	}

	public static byte[] Apcs(BlackPurgatoryRun run)
	{
		PvfBlackPurgatoryCatalog.Apc apc = run.Encounter.Apc;
		return BlackPurgatoryCn115.Obtained(0u, 0, ((object)apc != null) ? (from m in run.Members
			where !m.Expired
			select checked(new BlackPurgatoryCn115.MemberApc((ushort)m.Character, (uint)apc.Rescue, m.ApcUsed, apc.Uses))).ToArray() : Array.Empty<BlackPurgatoryCn115.MemberApc>());
	}

	public static byte[][] Entrance(PvfBlackPurgatoryCatalog catalog, SqliteSpecialDungeonStore counters, SpecialDungeonOwner owner, BlackPurgatoryRunStore.Period period, DungeonAccessSettings? access = null)
	{
		return Enumerable.Select(catalog.Modes.Values.OrderBy((PvfBlackPurgatoryCatalog.Mode m) => m.Id), checked(delegate(PvfBlackPurgatoryCatalog.Mode m)
		{
			uint dungeon = (uint)m.Dungeon;
			DungeonAccessSettings? dungeonAccessSettings = access;
			byte daily = (((object)dungeonAccessSettings != null && dungeonAccessSettings.IgnoreDailyEntryLimits) ? ((byte)catalog.Entry.Daily) : Remaining(counters, owner, period.Day, "daily", catalog.Entry.Daily, m.CounterDungeon));
			DungeonAccessSettings? dungeonAccessSettings2 = access;
			return BlackPurgatoryCn115.EntranceRemaining(dungeon, daily, ((object)dungeonAccessSettings2 != null && dungeonAccessSettings2.IgnoreWeeklyEntryLimits) ? ((byte)catalog.Entry.Weekly) : Remaining(counters, owner, period.Week, "weekly", catalog.Entry.Weekly, m.CounterDungeon));
		})).ToArray();
	}

	private static byte Remaining(SqliteSpecialDungeonStore counters, SpecialDungeonOwner owner, string period, string counter, int limit, int dungeon)
	{
		return checked((byte)Math.Max(0, limit - counters.Usage(owner.Account, owner.Character, "black-purgatory", period, counter, dungeon)));
	}
}
