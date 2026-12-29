using System;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115MeisterState
{
	public static byte[] Build(MeisterRun run, PvfMeisterCatalog rules, DateTimeOffset now)
	{
		int num;
		switch (run.State)
		{
		case MeisterRun.RunState.Countdown:
			num = 1;
			break;
		case MeisterRun.RunState.Fighting:
		case MeisterRun.RunState.Suspended:
			num = 2;
			break;
		case MeisterRun.RunState.PhaseMovie:
		case MeisterRun.RunState.Succeeded:
			num = 3;
			break;
		case MeisterRun.RunState.Result:
			num = 4;
			break;
		default:
			num = 5;
			break;
		}
		int state = num;
		MeisterCn115.Snapshot snapshot = MeisterCn115.Defaults()with
		{
			Phase = run.Phase,
			State = state
		};
		MeisterCn115.Snapshot snapshot2 = snapshot;
		if (run.State == MeisterRun.RunState.Abandoned)
		{
			num = 2;
		}
		else
		{
			MeisterRun.RunState state2 = run.State;
			bool flag = (uint)(state2 - 4) <= 2u;
			num = (flag ? 1 : 0);
		}
		snapshot = snapshot with { Result = num };
		snapshot = snapshot with { RemainingSeconds = run.Remaining(now) };
		snapshot = snapshot with { Part = run.ClearedPartIndex };
		DateTimeOffset? reentryAt = run.ReentryAt;
		snapshot = snapshot with { RetryDeadline = (reentryAt.HasValue ? checked((int)reentryAt.GetValueOrDefault().ToUnixTimeSeconds()) : 0) };
		snapshot = snapshot with { NamedMonsters = rules.NamedMonsters.Select((PvfMeisterCatalog.Named n) => run.ClearedNamed.Contains(n.Monster) ? n.Monster : 0).ToArray() };
		return MeisterCn115.State(snapshot);
	}
}
