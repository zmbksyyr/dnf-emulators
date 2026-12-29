using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class GriefRun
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

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, int DisconnectSeconds, int Before, uint Seed, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? LoadedAt, DateTimeOffset? CompletedAt, DateTimeOffset? DisconnectedAt, bool Dead, int LifeGeneration, ushort LifeX, ushort LifeY, bool Claimed, PvfGriefCatalog.Reward[] Rewards, SemiraidEncounter.Checkpoint Encounter)
	{
		public bool RoomLoaded { get; set; }

		public Cn115GmMaterialRules? GmMaterials { get; set; }

		public DungeonAccessSettings? GmAccess { get; set; }
	}

	private readonly PvfGriefCatalog rules;

	private PvfGriefCatalog.Reward[] rewards = Array.Empty<PvfGriefCatalog.Reward>();

	private Cn115GmMaterialRules? gmMaterials;

	public DungeonAccessSettings Access { get; private set; } = new DungeonAccessSettings();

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

	public bool RoomLoaded { get; private set; }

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

	public PvfGriefCatalog.Reward[] Rewards => rewards.ToArray();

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

	public void FreezeGm(DungeonDropProfile? profile, DungeonAccessSettings access)
	{
		if (State != RunState.Ready)
		{
			throw Bad("GM policy already started");
		}
		gmMaterials = Cn115GmMaterialRules.Capture(profile);
		Access = access;
	}

	public GriefRun(PvfGriefCatalog rules, PvfLegacyRaidScene scene, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, int disconnectSeconds, int before, uint seed)
	{
		this.rules = rules;
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		DisconnectSeconds = disconnectSeconds;
		Before = before;
		Seed = seed;
		Encounter = new SemiraidEncounter(scene, requireClear: false, 0);
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || town.Area == 255 || disconnectSeconds <= 0 || !rules.Floors.TryGetValue(Floor, out PvfGriefCatalog.Floor value) || value.Dungeon != Encounter.Dungeon || scene.Profile.Rooms.Length != 1 || scene.Profile.ClearMap != value.Map || Encounter.Current.Layers.Length != 0 || !Encounter.Current.Map.Records.Any((byte[] r) => r[13] == 8 && !Encounter.Current.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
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
		int num = Encounter.Current.Map.Records.Length;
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
		if (State == RunState.Fighting && Owns(Owner, connection) && Attempt == attempt)
		{
			DateTimeOffset value = now;
			DateTimeOffset? startedAt = StartedAt;
			if (!(value < startedAt))
			{
				RoomLoaded = true;
				startedAt = LoadedAt;
				value = startedAt.GetValueOrDefault();
				if (!startedAt.HasValue)
				{
					value = now;
					DateTimeOffset? loadedAt = value;
					LoadedAt = loadedAt;
				}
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
				if (!(now < valueOrDefault) && Encounter.Kill(0, -1, slot, monster))
				{
					if (Encounter.Cleared)
					{
						CompletedAt = now;
						rewards = DrawRewards();
						State = RunState.Succeeded;
					}
					return true;
				}
			}
		}
		return false;
	}

	public static PvfGriefCatalog.Reward[] Draw(PvfGriefCatalog rules, int floor, uint seed)
	{
		Random random = new Random((int)seed);
		List<PvfGriefCatalog.Reward> list = new List<PvfGriefCatalog.Reward>();
		foreach (IGrouping<int, PvfGriefCatalog.Reward> item in from r in rules.Rewards[rules.Floors[floor].RewardTable]
			group r by r.Slot into g
			orderby g.Key
			select g)
		{
			int num = random.Next(10000);
			foreach (PvfGriefCatalog.Reward item2 in item)
			{
				num -= item2.Weight;
				if (num < 0)
				{
					list.Add(item2);
					break;
				}
			}
		}
		return list.ToArray();
	}

	private PvfGriefCatalog.Reward[] DrawRewards()
	{
		if ((object)gmMaterials != null)
		{
			return gmMaterials.Roll(Seed, "grief-floor:" + Floor).Select((PvfContentRewardRecipe.Selection r, int i) => new PvfGriefCatalog.Reward(i + 1, checked((int)r.Item), 10000, checked((int)r.Count))).ToArray();
		}
		return Draw(rules, Floor, Seed);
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

	public bool Disconnect(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection))
		{
			return false;
		}
		Connection = 0L;
		DisconnectedAt = now;
		RoomLoaded = false;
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
		}
		Connection = connection;
		DisconnectedAt = null;
		RoomLoaded = false;
		if (State == RunState.Suspended)
		{
			State = RunState.Fighting;
		}
		return true;
	}

	public bool Expire(DateTimeOffset now)
	{
		if (!Closed)
		{
			DateTimeOffset? disconnectedAt = DisconnectedAt;
			if (disconnectedAt.HasValue && !(now < disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds)))
			{
				if (State != RunState.Succeeded)
				{
					State = RunState.Abandoned;
					return true;
				}
				if (Claimed)
				{
					State = RunState.Complete;
					return true;
				}
			}
		}
		return false;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, DisconnectSeconds, Before, Seed, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, State, StartedAt, LoadedAt, CompletedAt, DisconnectedAt, Dead, LifeGeneration, LifeX, LifeY, Claimed, Rewards, Encounter.Capture())
		{
			RoomLoaded = RoomLoaded,
			GmMaterials = gmMaterials?.Copy(),
			GmAccess = Access
		};
	}

	public static GriefRun Restore(PvfGriefCatalog rules, PvfLegacyRaidScene scene, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		GriefRun griefRun = new GriefRun(rules, scene, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.DisconnectSeconds, saved.Before, saved.Seed);
		griefRun.gmMaterials = saved.GmMaterials?.Copy();
		griefRun.Access = saved.GmAccess ?? new DungeonAccessSettings();
		if (JsonSerializer.Serialize(scene) != JsonSerializer.Serialize(saved.Encounter.Scene))
		{
			throw Bad("authored scene changed");
		}
		griefRun.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 1u;
		bool flag2 = flag;
		int num = griefRun.Encounter.Current.Map.Records.Length;
		flag = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || saved.Connection < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || saved.Attempt < 0 || saved.StartedAt.HasValue != saved.Attempt > 0 || flag2 != saved.CompletedAt.HasValue || flag2 != griefRun.Encounter.Cleared || (saved.State == RunState.Ready && (saved.StartedAt.HasValue || saved.Encounter.Deaths.Length != 0 || saved.Dead));
		if (!flag)
		{
			state = saved.State;
			bool flag3 = (uint)(state - 1) <= 1u;
			flag = flag3 && !saved.StartedAt.HasValue;
		}
		if (!flag)
		{
			DateTimeOffset? loadedAt = saved.LoadedAt;
			if (!loadedAt.HasValue)
			{
				goto IL_0251;
			}
			DateTimeOffset valueOrDefault = loadedAt.GetValueOrDefault();
			if (saved.StartedAt.HasValue)
			{
				DateTimeOffset value = valueOrDefault;
				loadedAt = saved.StartedAt;
				if (!(value < loadedAt))
				{
					goto IL_0251;
				}
			}
		}
		goto IL_03e5;
		IL_0251:
		if ((!saved.RoomLoaded || (saved.LoadedAt.HasValue && saved.Connection != 0L)) && (!saved.Dead || saved.LoadedAt.HasValue))
		{
			DateTimeOffset? loadedAt = saved.CompletedAt;
			if (!loadedAt.HasValue)
			{
				goto IL_02f8;
			}
			DateTimeOffset valueOrDefault2 = loadedAt.GetValueOrDefault();
			if (saved.LoadedAt.HasValue)
			{
				DateTimeOffset value = valueOrDefault2;
				loadedAt = saved.LoadedAt;
				if (!(value < loadedAt) && !saved.Dead)
				{
					goto IL_02f8;
				}
			}
		}
		goto IL_03e5;
		IL_03e5:
		throw Bad("checkpoint");
		IL_02f8:
		if ((saved.Encounter.Deaths.Length == 0 || saved.LoadedAt.HasValue) && saved.ActorAttempt >= 0 && saved.ActorAttempt <= saved.Attempt && (saved.ActorAttempt != 0L || (saved.ActorStart == 0 && saved.ActorNext == 0)) && (saved.ActorAttempt <= 0 || (saved.ActorStart > saved.Owner.Character && saved.ActorNext == saved.ActorStart + num && saved.ActorNext <= 65536)) && saved.LifeGeneration == (saved.Dead ? 1 : 0) && (!saved.Claimed || flag2) && (saved.State != RunState.Complete || saved.Claimed) && saved.Rewards.SequenceEqual(flag2 ? griefRun.DrawRewards() : Array.Empty<PvfGriefCatalog.Reward>()))
		{
			griefRun.Id = saved.Id;
			griefRun.Connection = saved.Connection;
			griefRun.Attempt = saved.Attempt;
			griefRun.ActorAttempt = saved.ActorAttempt;
			griefRun.ActorStart = saved.ActorStart;
			griefRun.ActorNext = saved.ActorNext;
			griefRun.State = saved.State;
			griefRun.StartedAt = saved.StartedAt;
			griefRun.LoadedAt = saved.LoadedAt;
			griefRun.RoomLoaded = saved.RoomLoaded;
			griefRun.CompletedAt = saved.CompletedAt;
			griefRun.DisconnectedAt = saved.DisconnectedAt;
			griefRun.Dead = saved.Dead;
			griefRun.LifeGeneration = saved.LifeGeneration;
			griefRun.LifeX = saved.LifeX;
			griefRun.LifeY = saved.LifeY;
			griefRun.Claimed = saved.Claimed;
			griefRun.rewards = saved.Rewards.ToArray();
			if (disconnect && !griefRun.Closed && griefRun.Connection > 0)
			{
				griefRun.Disconnect(griefRun.Connection, now);
			}
			return griefRun;
		}
		goto IL_03e5;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Grief run " + reason);
	}
}
