using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanScriptoriumWaves
{
	public sealed record Actor(int Wave, int Slot, ushort Sequence, int Monster, bool Dead);

	public sealed record Checkpoint(string RulesHash, int Floor, int RareKind, bool Dreamy, int NextWave, int LastSequence, Actor[] Actors);

	private readonly PvfAsrahanScriptoriumCatalog rules;

	private readonly int[][] waves;

	private readonly List<Actor> actors = new List<Actor>();

	public int Floor { get; }

	public int RareKind { get; }

	public bool Dreamy { get; }

	public int Map => rules.Floors[Floor].Map;

	public int NextWave { get; private set; }

	public int LastSequence { get; private set; }

	public int WaveCount => waves.Length;

	public bool Complete
	{
		get
		{
			if (NextWave == waves.Length)
			{
				return actors.All((Actor a) => a.Dead);
			}
			return false;
		}
	}

	public Actor[] Alive => actors.Where((Actor a) => !a.Dead).ToArray();

	public Actor[] History => actors.ToArray();

	public int DreamyMonster
	{
		get
		{
			if (Dreamy)
			{
				if (RareKind != 0)
				{
					return rules.DreamyWithoutReward;
				}
				return rules.DreamyBoss;
			}
			return 0;
		}
	}

	public bool HasSpecialActors
	{
		get
		{
			if (!Dreamy)
			{
				return RareKind != 0;
			}
			return true;
		}
	}

	public bool SpecialEntered
	{
		get
		{
			if (HasSpecialActors)
			{
				return NextWave > rules.Floors[Floor].Waves.Length;
			}
			return false;
		}
	}

	public int NativeRareKind
	{
		get
		{
			if (!SpecialEntered)
			{
				return 0;
			}
			return RareKind;
		}
	}

	public bool SpecialCompleted
	{
		get
		{
			if (SpecialEntered)
			{
				return Complete;
			}
			return false;
		}
	}

	public AsrahanScriptoriumWaves(PvfAsrahanScriptoriumCatalog rules, int floor, int rareKind, bool dreamy)
	{
		this.rules = rules;
		bool flag = (uint)floor >= rules.Floors.Length;
		if (!flag)
		{
			flag = ((rareKind < 0 || rareKind > 2) ? true : false);
		}
		if (flag)
		{
			throw Bad("floor/event");
		}
		Floor = floor;
		RareKind = rareKind;
		Dreamy = dreamy;
		PvfAsrahanScriptoriumCatalog.Floor floor2 = rules.Floors[floor];
		if ((dreamy && floor2.DreamyRaw == 0) || (rareKind == 1 && floor2.NamedRaw == 0) || (rareKind == 2 && floor2.BossRaw == 0))
		{
			throw Bad("disabled authored event");
		}
		List<int[]> list = floor2.Waves.Select((PvfAsrahanScriptoriumCatalog.Spawn[] w) => w.SelectMany((PvfAsrahanScriptoriumCatalog.Spawn s) => Enumerable.Repeat(s.Monster, s.Count)).ToArray()).ToList();
		if (dreamy)
		{
			list.Add(new int[1] { DreamyMonster });
		}
		PvfAsrahanScriptoriumCatalog.Spawn[] array = rareKind switch
		{
			2 => rules.BossWave, 
			1 => rules.NamedWave, 
			_ => Array.Empty<PvfAsrahanScriptoriumCatalog.Spawn>(), 
		};
		foreach (PvfAsrahanScriptoriumCatalog.Spawn spawn in array)
		{
			list.Add(Enumerable.Repeat(spawn.Monster, spawn.Count).ToArray());
		}
		if (list.Any(delegate(int[] r)
		{
			int num2 = r.Length;
			return (num2 < 1 || num2 > 255) ? true : false;
		}))
		{
			throw Bad("wave size");
		}
		waves = list.ToArray();
	}

	public Actor[]? Activate(int firstSequence)
	{
		if (actors.Any((Actor a) => !a.Dead) || NextWave >= waves.Length || firstSequence <= LastSequence || firstSequence < 1 || firstSequence > 65535 - waves[NextWave].Length + 1)
		{
			return null;
		}
		Actor[] array = waves[NextWave].Select((int monster, int slot) => new Actor(NextWave, slot, checked((ushort)(firstSequence + slot)), monster, Dead: false)).ToArray();
		actors.AddRange(array);
		LastSequence = array[^1].Sequence;
		NextWave++;
		return array;
	}

	public Actor? Kill(ushort sequence, int monster)
	{
		int num = actors.FindIndex((Actor a) => a.Sequence == sequence && a.Monster == monster && !a.Dead);
		if (num < 0 || actors[num].Wave != NextWave - 1)
		{
			return null;
		}
		Actor actor = actors[num]with
		{
			Dead = true
		};
		actors[num] = actor;
		return actor;
	}

	public bool Rebind(int firstSequence)
	{
		(Actor, int)[] array = (from p in actors.Select((Actor actor, int index) => (actor: actor, index: index))
			where !p.actor.Dead
			select p).ToArray();
		if (array.Length == 0 || firstSequence <= LastSequence || firstSequence > 65535 - array.Length + 1)
		{
			return false;
		}
		for (int num = 0; num < array.Length; num++)
		{
			actors[array[num].Item2] = array[num].Item1 with
			{
				Sequence = checked((ushort)(firstSequence + num))
			};
		}
		LastSequence = firstSequence + array.Length - 1;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(rules.Fingerprint, Floor, RareKind, Dreamy, NextWave, LastSequence, actors.ToArray());
	}

	public static AsrahanScriptoriumWaves Restore(PvfAsrahanScriptoriumCatalog rules, Checkpoint saved)
	{
		AsrahanScriptoriumWaves result = new AsrahanScriptoriumWaves(rules, saved.Floor, saved.RareKind, saved.Dreamy);
		bool flag = saved.RulesHash != rules.Fingerprint || saved.NextWave < 0 || saved.NextWave > result.waves.Length;
		if (!flag)
		{
			int lastSequence = saved.LastSequence;
			bool flag2 = ((lastSequence < 0 || lastSequence > 65535) ? true : false);
			flag = flag2;
		}
		if (flag || saved.Actors.Length != result.waves.Take(saved.NextWave).Sum((int[] w) => w.Length) || saved.Actors.Select((Actor a) => (Wave: a.Wave, Slot: a.Slot)).Distinct().Count() != saved.Actors.Length || saved.Actors.Select((Actor a) => a.Sequence).Distinct().Count() != saved.Actors.Length || saved.Actors.Any((Actor a) => a.Wave < 0 || a.Wave >= saved.NextWave || a.Slot < 0 || a.Slot >= result.waves[a.Wave].Length || result.waves[a.Wave][a.Slot] != a.Monster || a.Sequence == 0 || a.Sequence > saved.LastSequence || (a.Wave != saved.NextWave - 1 && !a.Dead)) || saved.LastSequence != ((IEnumerable<Actor>)saved.Actors).Select((Func<Actor, int>)((Actor a) => a.Sequence)).DefaultIfEmpty(0).Max())
		{
			throw Bad("checkpoint wave/identity");
		}
		result.NextWave = saved.NextWave;
		result.LastSequence = saved.LastSequence;
		result.actors.AddRange(from a in saved.Actors
			orderby a.Wave, a.Slot
			select a);
		return result;
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid Scriptorium waves " + field);
	}
}
