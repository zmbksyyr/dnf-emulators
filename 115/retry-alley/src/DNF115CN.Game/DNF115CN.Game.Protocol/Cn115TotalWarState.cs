using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115TotalWarState
{
	public static byte[] Build(TotalWarRun run, DateTimeOffset now, Cn115TotalWarWireOptions options, bool closingScene = false)
	{
		int num;
		if (closingScene)
		{
			num = 4;
		}
		else
		{
			int num2;
			switch (run.State)
			{
			case TotalWarRun.RunState.Countdown:
				num2 = 1;
				break;
			case TotalWarRun.RunState.Fighting:
			case TotalWarRun.RunState.Suspended:
				num2 = 2;
				break;
			case TotalWarRun.RunState.Succeeded:
				num2 = 3;
				break;
			case TotalWarRun.RunState.Result:
				num2 = 5;
				break;
			default:
				num2 = 4;
				break;
			}
			num = num2;
		}
		int num3 = num;
		int substate = num3 switch
		{
			5 => 2, 
			3 => 1, 
			_ => 0, 
		};
		TotalWarRun.RunState state = run.State;
		bool flag = (uint)state <= 2u;
		int remainingSeconds = (flag ? run.Remaining(now) : 0);
		int morale = run.Battlefield.Morale;
		IReadOnlyList<TotalWarCn115.Cell> cells = run.Battlefield.Cells;
		TotalWarCn115.Region[] regions = Enumerable.Range(1, 3).Select(delegate(int i)
		{
			TotalWarBattlefield.Patrol patrol = run.Battlefield.Patrols.SingleOrDefault((TotalWarBattlefield.Patrol p) => p.Id == i);
			if ((object)patrol == null)
			{
				return new TotalWarCn115.Region((byte)i, 0, 0, 0);
			}
			DateTimeOffset? pausedAt = patrol.PausedAt;
			DateTimeOffset dateTimeOffset;
			if (pausedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = pausedAt.GetValueOrDefault();
				dateTimeOffset = patrol.Began + (now - valueOrDefault);
			}
			else
			{
				dateTimeOffset = patrol.Began;
			}
			DateTimeOffset dateTimeOffset2 = dateTimeOffset;
			return new TotalWarCn115.Region((byte)i, patrol.Direction, checked((int)dateTimeOffset2.ToUnixTimeSeconds()), patrol.Seconds);
		}).ToArray();
		checked
		{
			byte coinsUsed = (byte)run.CoinsUsed;
			byte coinLimit = (byte)run.Battlefield.CoinLimit;
			int retryStep = Math.Max(0, unchecked(run.Retreats - 1));
			DateTimeOffset? reentryAt = run.ReentryAt;
			return TotalWarCn115.State(new TotalWarCn115.Snapshot(num3, substate, remainingSeconds, morale, cells, regions, coinsUsed, coinLimit, retryStep, reentryAt.HasValue ? ((int)reentryAt.GetValueOrDefault().ToUnixTimeSeconds()) : 0, options.NativeFc, options.NativeFd, options.NativeFe, options.NativeFf));
		}
	}
}
