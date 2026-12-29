using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115IspinsState
{
	public static byte[] Build(LegionRun run, bool finalMovie = false, bool phaseClear = false)
	{
		if (run.Content != "Ispins")
		{
			throw new InvalidDataException("Ispins projection requires its own content");
		}
		LegionRun.Checkpoint checkpoint = run.Capture();
		bool flag = run.State == LegionRun.RunState.Countdown;
		bool flag2 = run.SelectedId >= 0;
		if (finalMovie && (run.State != LegionRun.RunState.Result || run.Phase != checkpoint.Order.Length - 1))
		{
			throw new InvalidDataException("Legion movie requires the committed final stage");
		}
		int num;
		int num2;
		if (phaseClear)
		{
			num = 2;
		}
		else
		{
			if (finalMovie)
			{
				num2 = 3;
			}
			else
			{
				int num3;
				switch (run.State)
				{
				case LegionRun.RunState.Countdown:
					num3 = 1;
					break;
				case LegionRun.RunState.Waiting:
				case LegionRun.RunState.Selecting:
					num3 = 6;
					break;
				case LegionRun.RunState.Abandoned:
					num3 = 0;
					break;
				case LegionRun.RunState.Result:
				case LegionRun.RunState.Complete:
					num3 = 5;
					break;
				default:
					num3 = 2;
					break;
				}
				num2 = num3;
			}
			num = num2;
		}
		int num4 = num;
		IspinsStateCn115.Stage[] stages = (flag ? Enumerable.Repeat(new IspinsStateCn115.Stage(-1, -1), 4).ToArray() : checkpoint.Order.Select((int i, int phase) => new IspinsStateCn115.Stage(i, run.Clears.Any((LegionRun.ClearedStage s) => s.Index == i) ? 1 : ((phase != run.Phase) ? 2 : 0))).ToArray());
		IspinsStateCn115.Operation[] operations = (flag ? Enumerable.Repeat(new IspinsStateCn115.Operation(0, 0, 0, 0, 0), 3).ToArray() : run.Offers.Select((LegionRun.Offer o) =>
		{
			bool flag5 = o.Value != Math.Truncate(o.Value);
			if (!flag5)
			{
				int pool = o.Pool;
				bool flag6 = ((pool < 0 || pool > 2) ? true : false);
				flag5 = flag6;
			}
			if (flag5)
			{
				throw new InvalidDataException("Ispins operation cannot be represented in its native card record");
			}
			return checked(new IspinsStateCn115.Operation((short)o.Id, (short)o.Value, (short)(o.Pool + 1), 0, 0));
		}).ToArray());
		bool flag3 = flag2;
		if (flag3)
		{
			LegionRun.RunState state = run.State;
			bool flag4 = (uint)(state - 7) <= 1u;
			flag3 = !flag4;
		}
		byte selectedSlot = (flag3 ? checked((byte)Array.FindIndex(checkpoint.Offers, (LegionRun.Offer o) => o.Id == run.SelectedId)) : byte.MaxValue);
		num = num4;
		if (phaseClear)
		{
			num2 = 3;
		}
		else
		{
			flag3 = finalMovie;
			if (!flag3)
			{
				LegionRun.RunState state = run.State;
				bool flag4 = (uint)(state - 7) <= 1u;
				flag3 = flag4;
			}
			num2 = (flag3 ? 1 : 0);
		}
		// Client FUN_145726c60 reads N2255 offset +0..1 as used dungeon retries and formats
		// remaining retries as (maxRetries - (short)NativePrefix) / maxRetries.
		ushort retryCount = (flag ? ushort.MaxValue : checked((ushort)run.Retries));
		return IspinsStateCn115.Encode(new IspinsStateCn115.State(retryCount, selectedSlot, num, num2, flag ? (-1) : run.Phase, 1, stages, operations, 0, 0, checked((ushort)run.Reselections)));
	}
}
