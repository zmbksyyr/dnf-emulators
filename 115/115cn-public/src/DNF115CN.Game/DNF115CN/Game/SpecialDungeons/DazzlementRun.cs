using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class DazzlementRun
{
	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Succeeded,
		Complete,
		Abandoned
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, int DisconnectSeconds, string Period, int Before, int Dungeon, uint Seed, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? LoadedAt, DateTimeOffset? CompletedAt, DateTimeOffset? DisconnectedAt, bool RoomLoaded, bool Dead, int LifeGeneration, ushort LifeX, ushort LifeY, bool Claimed, PvfDazzlementCatalog.Reward[] Rewards, SemiraidEncounter.Checkpoint Encounter)
	{
		public bool DailyEntryWaived { get; set; }
        public Cn115DazzlementGmRewards? GmRewards { get; set; }
	}

	private readonly PvfDazzlementCatalog rules;

	private PvfDazzlementCatalog.Reward[] rewards = Array.Empty<PvfDazzlementCatalog.Reward>();

	private Cn115DazzlementGmRewards? gmRewards;

	public Cn115DazzlementGmRewards? GmRewards => gmRewards?.Copy(rules, Dungeon);

	public bool DailyEntryWaived { get; internal set; }
    public string Period { get; }

	public int Dungeon { get; }

	public bool RoomLoaded { get; private set; }

	public Guid Id { get; private set; } = Guid.NewGuid();

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public int DisconnectSeconds { get; }

	public int Before { get; }

	public int Floor => Before + 1;

	public uint Seed { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? LoadedAt { get; private set; }

	public DateTimeOffset? CompletedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public bool Claimed { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 4) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public PvfDazzlementCatalog.Reward[] Rewards => rewards.ToArray();

	public SemiraidEncounter Encounter { get; private set; }

	public uint ElapsedMilliseconds
	{
		get
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (loadedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = loadedAt.GetValueOrDefault();
				loadedAt = CompletedAt;
				if (loadedAt.HasValue)
				{
					DateTimeOffset valueOrDefault2 = loadedAt.GetValueOrDefault();
					return checked((uint)Math.Clamp((valueOrDefault2 - valueOrDefault).TotalMilliseconds, 0.0, 4294967295.0));
				}
			}
			return 0u;
		}
	}

	public void FreezeGm(DungeonDropProfile? profile)
	{
		if (State != RunState.Ready)
		{
			throw Bad("GM policy already started");
		}
		gmRewards = Cn115DazzlementGmRewards.Capture(rules, Dungeon, profile);
	}

	public DazzlementStash.Roll DrawRewards()
	{
		return DazzlementStash.Draw(rules, Dungeon, Seed, gmRewards);
	}

	public DazzlementRun(PvfDazzlementCatalog rules, PvfLegacyRaidScene scene, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, int disconnectSeconds, string period, int before, int dungeon, uint seed)
	{
		this.rules = rules;
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		DisconnectSeconds = disconnectSeconds;
		Period = period;
		Before = before;
		Dungeon = dungeon;
		Seed = seed;
		Encounter = new SemiraidEncounter(scene, requireClear: true, 0);
		new DazzlementStash(rules, owner, period);
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || town.Area == 255 || disconnectSeconds <= 0 || !rules.Variants.TryGetValue(dungeon, out PvfDazzlementCatalog.Variant value) || dungeon != Encounter.Dungeon || before < 0 || before >= rules.MaxLayer || !scene.Profile.Rooms.Select((QuestAdventureRoom r) => checked((int)r.Map.MapId)).SequenceEqual(value.Maps) || scene.Profile.ClearMap != value.Maps[^1] || scene.Profile.Rooms.Any((QuestAdventureRoom r) => r.Layers.Length != 0))
		{
			throw Bad("entry/scene");
		}
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && Owner == owner && Connection == connection && connection > 0)
		{
			return !DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool Fighting(long connection, long attempt)
	{
		if (State == RunState.Fighting && !Dead && Attempt == attempt)
		{
			return Owns(Owner, connection);
		}
		return false;
	}

	public bool Start(long connection, DateTimeOffset now)
	{
		if (State != RunState.Ready || !Owns(Owner, connection))
		{
			return false;
		}
		StartedAt = now;
		Attempt = 1L;
		State = RunState.Fighting;
		return true;
	}

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Owner.Character || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = first + num;
		return true;
	}

	public bool Load(long connection, long attempt, DateTimeOffset now)
	{
		if (State == RunState.Fighting && Attempt == attempt && Owns(Owner, connection))
		{
			DateTimeOffset value = now;
			DateTimeOffset? startedAt = StartedAt;
			if (!(value < startedAt))
			{
				startedAt = LoadedAt;
				value = startedAt.GetValueOrDefault();
				if (!startedAt.HasValue)
				{
					value = now;
					DateTimeOffset? loadedAt = value;
					LoadedAt = loadedAt;
				}
				RoomLoaded = true;
				return true;
			}
		}
		return false;
	}

	public bool Kill(long connection, long attempt, int slot, uint monster, DateTimeOffset now)
	{
		if (Fighting(connection, attempt) && RoomLoaded)
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (loadedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = loadedAt.GetValueOrDefault();
				if (!(now < valueOrDefault) && Encounter.Kill(Encounter.Room, -1, slot, monster))
				{
					if (Encounter.Cleared && Encounter.Current.Map.MapId == Encounter.Scene.Profile.ClearMap)
					{
						CompletedAt = now;
						rewards = DrawRewards().Items;
						State = RunState.Succeeded;
					}
					return true;
				}
			}
		}
		return false;
	}

	public bool Move(long connection, long attempt, int x, int y)
	{
		if (!Fighting(connection, attempt) || !RoomLoaded || !Encounter.Move(x, y, nextLayer: false))
		{
			return false;
		}
		Attempt++;
		RoomLoaded = false;
		return true;
	}

	public bool Claim()
	{
		if (State != RunState.Succeeded || Claimed)
		{
			return false;
		}
		Claimed = true;
		return true;
	}

	public bool Exit(long connection)
	{
		if (State != RunState.Succeeded || !Claimed || !Owns(Owner, connection))
		{
			return false;
		}
		State = RunState.Complete;
		return true;
	}

	public bool Abandon(long connection)
	{
		bool flag = !Owns(Owner, connection);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool Die(long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(connection, attempt) || !RoomLoaded || generation != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = generation;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long attempt, int generation)
	{
		if (State != RunState.Fighting || !RoomLoaded || !Owns(Owner, connection) || Attempt != attempt || !Dead || LifeGeneration != generation || Encounter.Current.CanRebirth != true)
		{
			return false;
		}
		Dead = false;
		return true;
	}

	public bool Disconnect(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection))
		{
			return false;
		}
		Connection = 0L;
		DisconnectedAt = now;
		if (State == RunState.Fighting)
		{
			State = RunState.Suspended;
		}
		return true;
	}

	public bool Reconnect(SpecialDungeonOwner owner, long connection, DateTimeOffset now)
	{
		if (Closed || owner != Owner || connection <= 0 || (Connection != 0L && Connection != connection) || (State != RunState.Succeeded && Expire(now)))
		{
			return false;
		}
		if (DisconnectedAt.HasValue && StartedAt.HasValue)
		{
			Attempt++;
			RoomLoaded = false;
		}
		Connection = connection;
		DisconnectedAt = null;
		if (State == RunState.Suspended)
		{
			State = RunState.Fighting;
		}
		return true;
	}

	public bool Expire(DateTimeOffset now)
	{
		if (Closed)
		{
			return false;
		}
		DateTimeOffset? disconnectedAt = DisconnectedAt;
		if (!disconnectedAt.HasValue || now < disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds))
		{
			return false;
		}
		if (State == RunState.Succeeded)
		{
			if (!Claimed)
			{
				return false;
			}
			State = RunState.Complete;
			return true;
		}
		State = RunState.Abandoned;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, DisconnectSeconds, Period, Before, Dungeon, Seed, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, State, StartedAt, LoadedAt, CompletedAt, DisconnectedAt, RoomLoaded, Dead, LifeGeneration, LifeX, LifeY, Claimed, Rewards, Encounter.Capture())
		{
			DailyEntryWaived = DailyEntryWaived,
            GmRewards = GmRewards
		};
	}

	public static DazzlementRun Restore(PvfDazzlementCatalog rules, PvfLegacyRaidScene scene, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		DazzlementRun dazzlementRun = new DazzlementRun(rules, scene, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.DisconnectSeconds, saved.Period, saved.Before, saved.Dungeon, saved.Seed);
		if (!saved.Encounter.RequireClear || JsonSerializer.Serialize(scene) != JsonSerializer.Serialize(saved.Encounter.Scene))
		{
			throw Bad("authored scene changed");
		}
		dazzlementRun.DailyEntryWaived = saved.DailyEntryWaived;
        dazzlementRun.gmRewards = saved.GmRewards?.Copy(rules, dazzlementRun.Dungeon);
		dazzlementRun.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 1u;
		bool flag2 = flag;
		int num = scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		flag = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || saved.Connection < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || saved.Attempt < 0 || saved.StartedAt.HasValue != saved.Attempt > 0 || flag2 != saved.CompletedAt.HasValue || flag2 != (dazzlementRun.Encounter.Cleared && dazzlementRun.Encounter.Current.Map.MapId == scene.Profile.ClearMap) || (saved.State == RunState.Ready && (saved.StartedAt.HasValue || saved.Encounter.Deaths.Length != 0 || saved.Dead));
		if (!flag)
		{
			state = saved.State;
			bool flag3 = (uint)(state - 1) <= 1u;
			flag = flag3 && !saved.StartedAt.HasValue;
		}
		DateTimeOffset? loadedAt;
		if (!flag)
		{
			loadedAt = saved.LoadedAt;
			if (!loadedAt.HasValue)
			{
				goto IL_029c;
			}
			DateTimeOffset valueOrDefault = loadedAt.GetValueOrDefault();
			if (saved.StartedAt.HasValue)
			{
				DateTimeOffset value = valueOrDefault;
				loadedAt = saved.StartedAt;
				if (!(value < loadedAt))
				{
					goto IL_029c;
				}
			}
		}
		goto IL_0427;
		IL_0300:
		if ((saved.Encounter.Deaths.Length == 0 || saved.LoadedAt.HasValue) && (!saved.RoomLoaded || saved.LoadedAt.HasValue) && saved.ActorAttempt >= 0 && saved.ActorAttempt <= saved.Attempt && (saved.ActorAttempt != 0L || (saved.ActorStart == 0 && saved.ActorNext == 0)) && (saved.ActorAttempt <= 0 || (saved.ActorStart > saved.Owner.Character && (saved.ActorAttempt != saved.Attempt || saved.ActorNext == saved.ActorStart + num) && saved.ActorNext <= 65536)) && saved.LifeGeneration >= 0 && (!saved.Dead || saved.LifeGeneration != 0) && (!saved.Claimed || flag2) && (saved.State != RunState.Complete || saved.Claimed) && saved.Rewards.SequenceEqual(flag2 ? dazzlementRun.DrawRewards().Items : Array.Empty<PvfDazzlementCatalog.Reward>()))
		{
			dazzlementRun.Id = saved.Id;
			dazzlementRun.Connection = saved.Connection;
			dazzlementRun.Attempt = saved.Attempt;
			dazzlementRun.ActorAttempt = saved.ActorAttempt;
			dazzlementRun.ActorStart = saved.ActorStart;
			dazzlementRun.ActorNext = saved.ActorNext;
			dazzlementRun.State = saved.State;
			dazzlementRun.StartedAt = saved.StartedAt;
			dazzlementRun.LoadedAt = saved.LoadedAt;
			dazzlementRun.CompletedAt = saved.CompletedAt;
			dazzlementRun.DisconnectedAt = saved.DisconnectedAt;
			dazzlementRun.RoomLoaded = saved.RoomLoaded;
			dazzlementRun.Dead = saved.Dead;
			dazzlementRun.LifeGeneration = saved.LifeGeneration;
			dazzlementRun.LifeX = saved.LifeX;
			dazzlementRun.LifeY = saved.LifeY;
			dazzlementRun.Claimed = saved.Claimed;
			dazzlementRun.rewards = saved.Rewards.ToArray();
			if (disconnect && !dazzlementRun.Closed && dazzlementRun.Connection > 0)
			{
				dazzlementRun.Disconnect(dazzlementRun.Connection, now);
			}
			return dazzlementRun;
		}
		goto IL_0427;
		IL_029c:
		loadedAt = saved.CompletedAt;
		if (!loadedAt.HasValue)
		{
			goto IL_0300;
		}
		DateTimeOffset valueOrDefault2 = loadedAt.GetValueOrDefault();
		if (saved.LoadedAt.HasValue)
		{
			DateTimeOffset value = valueOrDefault2;
			loadedAt = saved.LoadedAt;
			if (!(value < loadedAt) && !saved.Dead)
			{
				goto IL_0300;
			}
		}
		goto IL_0427;
		IL_0427:
		throw Bad("checkpoint");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Dazzlement run " + reason);
	}
}
