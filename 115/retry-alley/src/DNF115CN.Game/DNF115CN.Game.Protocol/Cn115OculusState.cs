using System;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115OculusState
{
	public static byte[] Grid(OculusRun run)
	{
		return OculusCn115.GridInfo(run.Board.Encounters.Select((OculusBoard.Encounter e) => checked(new OculusCn115.Cell((byte)e.Cell.X, (byte)e.Cell.Y, e.Type, e.Monster, run.Board.Cleared.Contains(e.Cell)))).ToArray());
	}

	public static byte[] State(OculusRun run, DateTimeOffset now, bool resultPresented = false)
	{
		uint num;
		switch (run.State)
		{
		case OculusRun.RunState.Ready:
			num = 0u;
			break;
		case OculusRun.RunState.Countdown:
			num = 1u;
			break;
		case OculusRun.RunState.Fighting:
		case OculusRun.RunState.Suspended:
			num = 2u;
			break;
		case OculusRun.RunState.Succeeded:
			num = 3u;
			break;
		case OculusRun.RunState.Result:
			num = (resultPresented ? 5u : 3u);
			break;
		default:
			num = 5u;
			break;
		}
		uint state = num;
		uint reason = ((run.State == OculusRun.RunState.Abandoned) ? 2u : (run.SucceededAt.HasValue ? 1u : 0u));
		DateTimeOffset? startedAt = run.StartedAt;
		int num2;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			num2 = (int)(uint)Math.Clamp(((run.SucceededAt ?? now) - valueOrDefault).TotalMilliseconds, 0.0, 4294967295.0);
		}
		else
		{
			num2 = 0;
		}
		uint milliseconds = (uint)num2;
		return checked(OculusCn115.StateInfo(state, reason, run.Prayer(now), (byte)run.CoinLimit, (byte)run.CoinsUsed, milliseconds));
	}

	public static byte[] Counts(PvfOculusCatalog catalog, SqliteSpecialDungeonStore counters, SpecialDungeonOwner owner, OculusRunStore.Period period, byte[] nativeAdditionalCounters, byte guideImage, DungeonAccessSettings? access = null)
	{
		int[] array = new int[8];
		int[] array2 = new int[8];
		foreach (PvfOculusCatalog.Mode value in catalog.Modes.Values)
		{
			array[value.Id] = ((value.DailyLimit >= 0 && ((object)access == null || !access.IgnoreDailyEntryLimits)) ? Math.Min(127, counters.Usage(owner.Account, owner.Character, "oculus", period.Day, "daily", value.CounterDungeon)) : 0);
			array2[value.Id] = ((value.WeeklyLimit >= 0 && ((object)access == null || !access.IgnoreWeeklyEntryLimits)) ? Math.Min(127, counters.Usage(owner.Account, owner.Character, "oculus", period.Week, "weekly", value.CounterDungeon)) : 0);
		}
		return OculusCn115.EntranceInfo(array, array2, nativeAdditionalCounters, guideImage);
	}
}
