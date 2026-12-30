using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115RaidWorldProjection
{
	public sealed record SymbolSnapshot(byte[][] Bodies, string[] Unmapped);

	public static RaidWorldCn115.TimerValue[] Timers(ModernRaidPhase phase, IReadOnlyCollection<(int Kind, int Key)> previous)
	{
		ModernRaidPhase.Checkpoint state = phase.Capture();
		Dictionary<(int Kind, int Key), ModernRaidPhase.TimerState> active = state.Timers.Where((ModernRaidPhase.TimerState t) => t.State == null && !t.PausedAt.HasValue && !state.Cleared && !state.Failed).ToDictionary((ModernRaidPhase.TimerState t) => (Kind: t.Kind, Key: t.Key));
		List<RaidWorldCn115.TimerValue> list = new List<RaidWorldCn115.TimerValue>();
		foreach (var item in (from k in previous.Distinct()
			where !active.ContainsKey(k)
			select k).Order())
		{
			list.Add(new RaidWorldCn115.TimerValue(item.Kind, item.Key, 0, 0));
		}
		checked
		{
			foreach (ModernRaidPhase.TimerState item2 in from t in active.Values
				orderby t.Kind, t.Key
				select t)
			{
				int deadline = (int)unchecked(checked(item2.DueMilliseconds + 999) / 1000);
				int remaining = (int)Math.Max(0L, unchecked(checked(item2.DueMilliseconds - state.NowMilliseconds + 999) / 1000));
				list.Add(new RaidWorldCn115.TimerValue(item2.Kind, item2.Key, deadline, remaining));
			}
			return list.ToArray();
		}
	}

	public static SymbolSnapshot Symbols(PvfModernRaidCatalog.Entry raid, ModernRaidPhase phase)
	{
		RaidWorldCn115.Symbol[] array = (from p in phase.Symbols
			where raid.Symbols.Ids.ContainsKey(p.Key)
			select new RaidWorldCn115.Symbol(raid.Symbols.Ids[p.Key], p.Value) into p
			orderby p.Id
			select p).ToArray();
		List<byte[]> list = new List<byte[]>();
		list.Add(RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true));
		for (int num = 0; num < array.Length; num += 255)
		{
			list.Add(RaidWorldCn115.EncodeSymbols(array.Skip(num).Take(255).ToArray()));
		}
		return new SymbolSnapshot(list.ToArray(), phase.Symbols.Keys.Where((string k) => !raid.Symbols.Ids.ContainsKey(k)).Order().ToArray());
	}

	public static SymbolSnapshot Symbols(PvfRaidCatalog raid, RaidPhase phase)
	{
		List<RaidWorldCn115.Symbol> list = (from p in phase.Symbols
			where raid.Symbols.ContainsKey(p.Key)
			select new RaidWorldCn115.Symbol(raid.Symbols[p.Key], p.Value)).ToList();
		if (raid.IsPrey)
		{
			RaidRules.PreyPhaseRules prey = phase.Rules.Prey;
			if ((object)prey != null)
			{
				list.RemoveAll((RaidWorldCn115.Symbol p) => p.Id == 209);
				list.Add(new RaidWorldCn115.Symbol(209, prey.MaximumShipHp));
			}
		}
		List<byte[]> list2 = new List<byte[]> { RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true) };
		foreach (RaidWorldCn115.Symbol[] item in list.OrderBy((RaidWorldCn115.Symbol p) => p.Id).Chunk(255))
		{
			list2.Add(RaidWorldCn115.EncodeSymbols(item));
		}
		return new SymbolSnapshot(list2.ToArray(), phase.Symbols.Keys.Where((string k) => !raid.Symbols.ContainsKey(k)).Order().ToArray());
	}

	public static RaidWorldCn115.TimerValue[] Timers(RaidPhase phase, IReadOnlyCollection<(int Kind, int Key)> previous)
	{
		Dictionary<(int Kind, int Key), RaidPhase.TimerView> active = phase.VisibleTimers.Where((RaidPhase.TimerView t) => t.ReservedState == null).ToDictionary((RaidPhase.TimerView t) => (Kind: t.Kind, Key: t.Key));
		List<RaidWorldCn115.TimerValue> list = (from k in (from k in previous.Distinct()
				where !active.ContainsKey(k)
				select k).Order()
			select new RaidWorldCn115.TimerValue(k.Kind, k.Key, 0, 0)).ToList();
		long now = phase.Capture().Now;
		checked
		{
			foreach (RaidPhase.TimerView item in from t in active.Values
				orderby t.Kind, t.Key
				select t)
			{
				list.Add(new RaidWorldCn115.TimerValue(item.Kind, item.Key, (int)unchecked(checked(item.DueMilliseconds + 999) / 1000), (int)Math.Max(0L, unchecked(checked(item.DueMilliseconds - now + 999) / 1000))));
			}
			return list.ToArray();
		}
	}
}
