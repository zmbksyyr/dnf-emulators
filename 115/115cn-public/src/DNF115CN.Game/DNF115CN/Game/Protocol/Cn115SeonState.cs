using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115SeonState
{
	public static byte[] Build(SeonRun run, PvfSeonCatalog catalog, DateTimeOffset now)
	{
		int num;
		switch (run.State)
		{
		case SeonRun.RunState.Countdown:
			num = 1;
			break;
		case SeonRun.RunState.Fighting:
		case SeonRun.RunState.Suspended:
			num = 2;
			break;
		case SeonRun.RunState.Succeeded:
			num = 3;
			break;
		case SeonRun.RunState.Result:
			num = 4;
			break;
		default:
			num = 5;
			break;
		}
		int state = num;
		if (run.State == SeonRun.RunState.Abandoned)
		{
			num = 2;
		}
		else
		{
			SeonRun.RunState state2 = run.State;
			bool flag = (uint)(state2 - 3) <= 2u;
			num = (flag ? 1 : 0);
		}
		int result = num;
		DateTimeOffset? deadline = run.Deadline;
		int num2;
		if (deadline.HasValue)
		{
			DateTimeOffset valueOrDefault = deadline.GetValueOrDefault();
			num2 = (int)Math.Clamp(Math.Ceiling((valueOrDefault - (run.FinishedAt ?? now)).TotalSeconds), 0.0, catalog.Common.TimeLimit);
		}
		else
		{
			num2 = catalog.Common.TimeLimit;
		}
		int remainingSeconds = num2;
		deadline = run.ReentryAt;
		checked
		{
			int retryDeadline = (deadline.HasValue ? ((int)deadline.GetValueOrDefault().ToUnixTimeSeconds()) : 0);
			NoblesseDuskBoard.Checkpoint dusk = run.Dusk;
			if ((object)dusk != null)
			{
				return NoblesseDuskCn115.State(new NoblesseDuskCn115.Snapshot(state, result, remainingSeconds, 0, retryDeadline, dusk.Grids.Select((NoblesseDuskBoard.Grid g) => new NoblesseDuskCn115.Grid(g.Attribute, (byte)g.Cell.X, (byte)g.Cell.Y, g.Cleared)).ToArray(), dusk.Buffs));
			}
			WhiteCloudProgress.Checkpoint whiteCloud = run.WhiteCloud;
			if ((object)whiteCloud != null)
			{
				return WhiteCloudCn115.State(WhiteCloudCn115.Defaults() with
				{
					State = state,
					Result = result,
					RemainingSeconds = remainingSeconds,
					RetryDeadline = retryDeadline,
					Defeated = whiteCloud.Defeated,
					Squadrons = whiteCloud.Squadrons.Select((PvfWhiteCloudCatalog.Squadron s) => s.Monster).ToArray(),
					Gauge = whiteCloud.Gauge,
					X = (short)run.Position.X,
					Y = (short)run.Position.Y,
					Difficulty = run.Difficulty
				});
			}
			SolidarisRoute.Checkpoint checkpoint = run.Solidaris ?? throw new InvalidDataException("Missing Seon progression");
			SolidarisCn115.Buff[] array = Enumerable.Repeat(new SolidarisCn115.Buff(0, 0), 5).ToArray();
			SolidarisRoute.Buff[] buffs = checkpoint.Buffs;
			foreach (SolidarisRoute.Buff buff in buffs)
			{
				array[buff.Type] = new SolidarisCn115.Buff(buff.Level, buff.Uses);
			}
			return SolidarisCn115.State(SolidarisCn115.Defaults() with
			{
				State = state,
				Result = result,
				RemainingSeconds = remainingSeconds,
				RetryDeadline = retryDeadline,
				Stages = checkpoint.Stages.Select((SolidarisRoute.Ship[] row) => new SolidarisCn115.Stage(0, row.Select((SolidarisRoute.Ship s) => ((object)s != null) ? new SolidarisCn115.Ship((byte)s.Type, s.Cell.X, s.Cell.Y, s.Yujin, s.Cleared) : null).ToArray())).ToArray(),
				Buffs = array,
				InitialBuff = checkpoint.InitialBuff
			});
		}
	}
}
