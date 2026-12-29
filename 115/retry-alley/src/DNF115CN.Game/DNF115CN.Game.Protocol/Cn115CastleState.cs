using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115CastleState
{
	public static byte[] Build(CastleRun run, PvfCastleCatalog rules, DateTimeOffset now)
	{
		DestroyedCastleCn115.Snapshot snapshot = DestroyedCastleCn115.Defaults();
		DestroyedCastleCn115.Snapshot snapshot2 = snapshot;
		int state;
		switch (run.State)
		{
		case CastleRun.RunState.Countdown:
			state = 1;
			break;
		case CastleRun.RunState.Fighting:
		case CastleRun.RunState.Suspended:
			state = 2;
			break;
		case CastleRun.RunState.Succeeded:
			state = 3;
			break;
		case CastleRun.RunState.Result:
			state = 4;
			break;
		default:
			state = 5;
			break;
		}
		snapshot = snapshot with { State = state };
		DestroyedCastleCn115.Snapshot snapshot3 = snapshot;
		int result;
		if (run.State == CastleRun.RunState.Abandoned)
		{
			result = 2;
		}
		else
		{
			CastleRun.RunState state2 = run.State;
			bool flag = (uint)(state2 - 3) <= 2u;
			result = (flag ? 1 : 0);
		}
		snapshot = snapshot with { Result = result };
		DateTimeOffset? startedAt = run.StartedAt;
		int elapsedSeconds;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			elapsedSeconds = (int)Math.Clamp(((run.FinishedAt ?? now) - valueOrDefault).TotalSeconds, 0.0, rules.TimeLimit);
		}
		else
		{
			elapsedSeconds = 0;
		}
		snapshot = snapshot with { ElapsedSeconds = elapsedSeconds };
		startedAt = run.ReentryAt;
		snapshot = snapshot with { RetryDeadline = (startedAt.HasValue ? checked((int)startedAt.GetValueOrDefault().ToUnixTimeSeconds()) : 0) };
		snapshot = snapshot with { BossFlags = NamedFlags(run, rules) };
		return DestroyedCastleCn115.State(snapshot);
	}

	private static byte[] NamedFlags(CastleRun run, PvfCastleCatalog rules)
	{
		byte[] array = new byte[5];
		PvfCastleCatalog.Cell[] cleared = run.Exploration.Cleared;
		string[] names = new string[4] { "gold clown", "becky", "calbary", "golgota" };
		int i;
		for (i = 0; i < names.Length; i++)
		{
			array[i] = (cleared.Contains(rules.NamedMonsters.Single((PvfCastleCatalog.Named n) => n.Name == names[i]).Cell) ? ((byte)1) : ((byte)0));
		}
		return array;
	}

	public static byte[] Grid(CastleRun run)
	{
		return DestroyedCastleCn115.Rows(0, run.Exploration.Tiles.Select((CastleExploration.Tile t) => checked(new DestroyedCastleCn115.Cell(t.Attribute, t.Steps, (byte)t.Cell.X, (byte)t.Cell.Y, t.Revealed, t.Complete))).ToArray());
	}

	public static byte[] Effects(CastleRun run, PvfCastleCatalog rules)
	{
		CastleExploration.Checkpoint board = run.Exploration;
		checked
		{
			List<DestroyedCastleCn115.Cell> list = board.Effects.Select((CastleExploration.Effect e) => new DestroyedCastleCn115.Cell(e.Attribute, e.Remaining, (byte)e.Source.X, (byte)e.Source.Y, Revealed: true, Complete: false)).ToList();
			if (board.Cleared.Contains(board.Position))
			{
				int num = board.Ground.SingleOrDefault((CastleExploration.Ground g) => g.Cell == board.Position)?.Attribute ?? 0;
				CastleExploration.Tile tile = board.Tiles.SingleOrDefault((CastleExploration.Tile t) => t.Cell == board.Position);
				if ((object)tile != null && rules.Attributes.GetValueOrDefault(tile.Attribute)?.Type == "named")
				{
					num = tile.Attribute;
				}
				if (num != 0)
				{
					list.Add(new DestroyedCastleCn115.Cell(num, rules.Attributes[num].Steps, (byte)board.Position.X, (byte)board.Position.Y, Revealed: true, Complete: false));
				}
			}
			return DestroyedCastleCn115.Rows(3, list);
		}
	}
}
