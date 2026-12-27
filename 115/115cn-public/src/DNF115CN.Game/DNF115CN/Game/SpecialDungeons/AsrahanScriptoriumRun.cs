using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanScriptoriumRun
{
	public enum RunState
	{
		Ready,
		Fighting,
		Key,
		Choosing,
		Moving,
		Claimable,
		Complete,
		Cancelled
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Checkpoint(Guid Id, string RulesHash, string Policy, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, string Period, uint Seed, long Connection, long Generation, bool Loaded, int LastSequence, int Floor, RunState State, DateTimeOffset? StartedAt, bool Dead, int LifeGeneration, int Revives, ushort LifeX, ushort LifeY, int Delivered, AsrahanScriptoriumWaves.Checkpoint[] Battles, AsrahanScriptoriumLedger.Checkpoint Ledger, bool ExitRequested = false);

	private readonly PvfAsrahanScriptoriumCatalog rules;

	private readonly Cn115AsrahanScriptoriumOptions options;

	private readonly AsrahanScriptoriumWaves[] battles;

	private AsrahanScriptoriumLedger ledger;

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => rules.Fingerprint;

	public string Policy { get; }

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public string Period { get; }

	public uint Seed { get; }

	public long Connection { get; private set; }

	public long Generation { get; private set; }

	public bool Loaded { get; private set; }

	public int LastSequence { get; private set; }

	public int Floor { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public int Revives { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public int Delivered { get; private set; }

	public bool ExitRequested { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 6) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public AsrahanScriptoriumWaves Encounter => AsrahanScriptoriumWaves.Restore(rules, battles[Floor].Capture());

	public AsrahanScriptoriumLedger.Checkpoint Rewards => ledger.Capture();

	public AsrahanScriptoriumLedger.Row[] Retained => ledger.Retained;

	public AsrahanScriptoriumLedger.Gate? Gate => ledger.Gates.SingleOrDefault((AsrahanScriptoriumLedger.Gate g) => g.Floor == Floor);

	public bool AllFloorsCleared
	{
		get
		{
			if (Floor == rules.Floors.Length - 1)
			{
				return battles[Floor].Complete;
			}
			return false;
		}
	}

	public AsrahanScriptoriumRun(PvfAsrahanScriptoriumCatalog rules, Cn115AsrahanScriptoriumOptions options, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, string period, uint seed)
	{
		this.rules = rules;
		this.options = JsonSerializer.Deserialize<Cn115AsrahanScriptoriumOptions>(JsonSerializer.Serialize(options));
		Policy = this.options.Fingerprint();
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		Period = period;
		Seed = seed;
		if (owner.Account < 0 || owner.Character <= 0 || connection <= 0 || !DateOnly.TryParseExact(period, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || result.DayOfWeek != DayOfWeek.Thursday)
		{
			throw Bad("owner/week");
		}
		battles = (from p in this.options.Plan(rules, seed)
			select new AsrahanScriptoriumWaves(rules, p.Floor, p.RareKind, p.Dreamy)).ToArray();
		ledger = new AsrahanScriptoriumLedger(rules, seed);
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (owner == Owner && connection > 0)
		{
			return connection == Connection;
		}
		return false;
	}

	private bool Active(long connection, long generation)
	{
		if (Connection == connection && connection > 0 && Generation == generation && Loaded)
		{
			return !Closed;
		}
		return false;
	}

	public bool Start(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection) || State != RunState.Ready || Cn115AsrahanScriptoriumOptions.Week(now) != Period)
		{
			return false;
		}
		StartedAt = now;
		Generation++;
		State = RunState.Fighting;
		return true;
	}

	public bool CancelReady()
	{
		if (State != RunState.Ready)
		{
			return false;
		}
		State = RunState.Cancelled;
		return true;
	}

	public bool Load(long connection, long generation, int firstSequence)
	{
		if (!Owns(Owner, connection) || generation != Generation || Loaded || State == RunState.Ready || Closed || firstSequence <= LastSequence || firstSequence <= Owner.Character || firstSequence > 65535)
		{
			return false;
		}
		AsrahanScriptoriumWaves asrahanScriptoriumWaves = battles[Floor];
		if (asrahanScriptoriumWaves.Alive.Length != 0)
		{
			if (!asrahanScriptoriumWaves.Rebind(firstSequence))
			{
				return false;
			}
			LastSequence = asrahanScriptoriumWaves.LastSequence;
		}
		Loaded = true;
		return true;
	}

	public AsrahanScriptoriumWaves.Actor[]? Activate(long connection, long generation, int firstSequence)
	{
		if (!Active(connection, generation) || State != RunState.Fighting || Dead || firstSequence <= LastSequence || firstSequence <= Owner.Character)
		{
			return null;
		}
		AsrahanScriptoriumWaves.Actor[]? array = battles[Floor].Activate(firstSequence);
		if (array != null)
		{
			LastSequence = battles[Floor].LastSequence;
		}
		return array;
	}

	public bool Kill(long connection, long generation, ushort sequence, int monster, Func<AsrahanScriptoriumWaves, AsrahanScriptoriumWaves.Actor, Cn115ContentRewards.Draw[]> draw)
	{
		if (!Active(connection, generation) || State != RunState.Fighting || Dead)
		{
			return false;
		}
		AsrahanScriptoriumWaves encounter = Encounter;
		AsrahanScriptoriumWaves.Actor actor = encounter.Kill(sequence, monster);
		if ((object)actor == null)
		{
			return false;
		}
		Cn115ContentRewards.Draw[] rewards = draw(encounter, actor);
		AsrahanScriptoriumLedger asrahanScriptoriumLedger = AsrahanScriptoriumLedger.Restore(rules, ledger.Capture());
		if (!asrahanScriptoriumLedger.Append(encounter, actor, rewards))
		{
			throw Bad("death reward identity");
		}
		battles[Floor] = encounter;
		ledger = asrahanScriptoriumLedger;
		if (encounter.Complete)
		{
			State = (AllFloorsCleared ? RunState.Claimable : RunState.Key);
		}
		return true;
	}

	public bool Open(long connection, long generation)
	{
		if (!Active(connection, generation) || State != RunState.Key || Dead)
		{
			return false;
		}
		AsrahanScriptoriumLedger.Gate gate = ledger.Open(battles[Floor], options);
		if ((object)gate == null)
		{
			return false;
		}
		State = (gate.Intact ? RunState.Moving : RunState.Choosing);
		return true;
	}

	public bool Exclude(long connection, long generation, IReadOnlyList<int> choices)
	{
		if (!Active(connection, generation) || State != RunState.Choosing || !ledger.Exclude(Floor, choices))
		{
			return false;
		}
		State = RunState.Moving;
		return true;
	}

	public bool Move(long connection, long generation, int nextFloor)
	{
		if (!Active(connection, generation) || State != RunState.Moving || !ledger.Resolved(Floor) || nextFloor != Floor + 1 || nextFloor >= battles.Length || Dead)
		{
			return false;
		}
		Floor = nextFloor;
		Generation++;
		Loaded = false;
		State = RunState.Fighting;
		return true;
	}

	public bool Leave(long connection, long generation)
	{
		bool flag = !Active(connection, generation) || ledger.Pending;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Ready || state == RunState.Choosing || state == RunState.Claimable) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Claimable;
		ExitRequested = true;
		return true;
	}

	public bool RequestExit(long connection, long generation)
	{
		if (!Active(connection, generation) || State != RunState.Claimable)
		{
			return false;
		}
		ExitRequested = true;
		return true;
	}

	public bool Die(long connection, long generation, int lifeGeneration, ushort x, ushort y)
	{
		if (!Active(connection, generation) || State != RunState.Fighting || Dead || lifeGeneration != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = lifeGeneration;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long generation, int lifeGeneration)
	{
		if (!Active(connection, generation) || State != RunState.Fighting || !Dead || lifeGeneration != LifeGeneration)
		{
			return false;
		}
		Dead = false;
		Revives++;
		return true;
	}

	public bool Disconnect(long connection)
	{
		if (!Owns(Owner, connection) || Closed)
		{
			return false;
		}
		Connection = 0L;
		Loaded = false;
		Generation++;
		return true;
	}

	public bool Reconnect(SpecialDungeonOwner owner, long connection)
	{
		if (owner != Owner || connection <= 0 || Closed || (Connection != 0L && Connection != connection))
		{
			return false;
		}
		if (Connection == 0L)
		{
			Connection = connection;
			Generation++;
			Loaded = false;
		}
		return true;
	}

	public Cn115ContentRewards.Draw[] NextDelivery()
	{
		if (State != RunState.Claimable)
		{
			return Array.Empty<Cn115ContentRewards.Draw>();
		}
		return (from r in ledger.Retained.Skip(Delivered).Take(64)
			select r.Reward).ToArray();
	}

	public bool CommitDelivery(int before, int count)
	{
		int num = NextDelivery().Length;
		if (State != RunState.Claimable || before != Delivered || count < 0 || count > num || (num > 0 && count == 0))
		{
			return false;
		}
		Delivered += count;
		if (Delivered == ledger.Retained.Length)
		{
			State = RunState.Complete;
		}
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Policy, Owner, Town, Server, Channel, Period, Seed, Connection, Generation, Loaded, LastSequence, Floor, State, StartedAt, Dead, LifeGeneration, Revives, LifeX, LifeY, Delivered, battles.Select((AsrahanScriptoriumWaves b) => b.Capture()).ToArray(), ledger.Capture(), ExitRequested);
	}

	public static AsrahanScriptoriumRun Restore(PvfAsrahanScriptoriumCatalog rules, Cn115AsrahanScriptoriumOptions options, Checkpoint saved, bool cold)
	{
		AsrahanScriptoriumRun run = new AsrahanScriptoriumRun(rules, options, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.Period, saved.Seed);
		bool flag = saved.Id == Guid.Empty || saved.RulesHash != rules.Fingerprint || saved.Policy != run.Policy || !Enum.IsDefined(saved.State) || saved.Connection < 0 || saved.Generation < 0 || saved.LastSequence < 0 || saved.LastSequence > 65535 || saved.Floor < 0 || saved.Floor >= rules.Floors.Length || saved.Battles.Length != rules.Floors.Length;
		bool flag2;
		if (!flag)
		{
			bool hasValue = saved.StartedAt.HasValue;
			RunState state = saved.State;
			flag2 = ((state == RunState.Ready || state == RunState.Cancelled) ? true : false);
			flag = hasValue != !flag2;
		}
		int num;
		if (!flag)
		{
			DateTimeOffset? startedAt = saved.StartedAt;
			if (startedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
				if (Cn115AsrahanScriptoriumOptions.Week(valueOrDefault) != saved.Period)
				{
					goto IL_01aa;
				}
			}
			if ((!saved.Loaded || (saved.Connection != 0L && saved.Generation != 0L)) && saved.LifeGeneration >= 0 && saved.Revives >= 0 && saved.Revives <= saved.LifeGeneration)
			{
				num = ((saved.Dead && saved.LifeGeneration == 0) ? 1 : 0);
				goto IL_01ab;
			}
		}
		goto IL_01aa;
		IL_01ab:
		bool flag3 = (byte)num != 0;
		if (!flag3)
		{
			flag2 = saved.ExitRequested;
			if (flag2)
			{
				RunState state = saved.State;
				bool hasValue = (uint)(state - 5) <= 1u;
				flag2 = !hasValue;
			}
			flag3 = flag2;
		}
		if (flag3)
		{
			throw Bad("checkpoint state");
		}
		for (int i = 0; i < run.battles.Length; i++)
		{
			AsrahanScriptoriumWaves asrahanScriptoriumWaves = run.battles[i];
			AsrahanScriptoriumWaves asrahanScriptoriumWaves2 = AsrahanScriptoriumWaves.Restore(rules, saved.Battles[i]);
			if (asrahanScriptoriumWaves2.Floor != i || asrahanScriptoriumWaves2.RareKind != asrahanScriptoriumWaves.RareKind || asrahanScriptoriumWaves2.Dreamy != asrahanScriptoriumWaves.Dreamy || (i < saved.Floor && !asrahanScriptoriumWaves2.Complete) || (i > saved.Floor && asrahanScriptoriumWaves2.NextWave != 0))
			{
				throw Bad("checkpoint plan");
			}
			run.battles[i] = asrahanScriptoriumWaves2;
		}
		run.ledger = AsrahanScriptoriumLedger.Restore(rules, saved.Ledger);
		HashSet<AsrahanScriptoriumLedger.Source> hashSet = run.battles.SelectMany((AsrahanScriptoriumWaves b) => from a in b.History
			where a.Dead
			select new AsrahanScriptoriumLedger.Source(b.Floor, a.Wave, a.Slot)).ToHashSet();
		flag3 = saved.Ledger.Seed != saved.Seed || !hashSet.SetEquals(run.ledger.Deaths) || saved.LastSequence != run.battles.Max((AsrahanScriptoriumWaves b) => b.LastSequence) || saved.Delivered < 0 || saved.Delivered > run.ledger.Retained.Length;
		if (!flag3)
		{
			bool hasValue = saved.Delivered > 0;
			if (hasValue)
			{
				RunState state = saved.State;
				bool flag4 = (uint)(state - 5) <= 1u;
				hasValue = !flag4;
			}
			flag3 = hasValue;
		}
		flag = flag3 || (saved.State == RunState.Complete && saved.Delivered != run.ledger.Retained.Length);
		if (!flag)
		{
			RunState state = saved.State;
			bool hasValue = (uint)(state - 2) <= 2u;
			flag = hasValue && !run.battles[saved.Floor].Complete;
		}
		flag2 = flag || (saved.State == RunState.Fighting && run.battles[saved.Floor].Complete) || run.ledger.Pending != (saved.State == RunState.Choosing) || Enumerable.Range(0, saved.Floor).Any((int f) => !run.ledger.Resolved(f)) || (saved.State == RunState.Moving && !run.ledger.Resolved(saved.Floor)) || (from a in run.battles.SelectMany((AsrahanScriptoriumWaves b) => b.History)
			select a.Sequence).Distinct().Count() != run.battles.Sum((AsrahanScriptoriumWaves b) => b.History.Length);
		if (!flag2)
		{
			RunState state = saved.State;
			bool hasValue = ((state == RunState.Ready || state == RunState.Cancelled) ? true : false);
			flag2 = hasValue && (saved.Floor != 0 || hashSet.Count != 0 || saved.LastSequence != 0 || saved.Loaded);
		}
		if (flag2)
		{
			throw Bad("checkpoint progress");
		}
		run.Id = saved.Id;
		run.Connection = saved.Connection;
		run.Generation = saved.Generation;
		run.Loaded = saved.Loaded;
		run.LastSequence = saved.LastSequence;
		run.Floor = saved.Floor;
		run.State = saved.State;
		run.StartedAt = saved.StartedAt;
		run.Dead = saved.Dead;
		run.LifeGeneration = saved.LifeGeneration;
		run.Revives = saved.Revives;
		run.LifeX = saved.LifeX;
		run.LifeY = saved.LifeY;
		run.Delivered = saved.Delivered;
		run.ExitRequested = saved.ExitRequested;
		if (cold && !run.Closed && run.Connection != 0L)
		{
			run.Disconnect(run.Connection);
		}
		return run;
		IL_01aa:
		num = 1;
		goto IL_01ab;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Scriptorium run " + detail);
	}
}
