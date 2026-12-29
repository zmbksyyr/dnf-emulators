using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class WatcherRun
{
	public sealed record Checkpoint(Guid Id, Character Owner, ReturnTown Town, byte Server, byte Channel, int Maze, uint Seed, int DisconnectSeconds, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? ClearedAt, DateTimeOffset? DisconnectedAt, bool Dead, int LifeGeneration, int Revives, ushort LifeX, ushort LifeY, uint MonsterExperience, uint BossExperience, uint? ClearGold, bool Claimed, WatcherEncounter.Checkpoint Battle, GroundDrop[] Ground, SemiraidEncounter.Death[] RolledDeaths, uint DropNext, int RewardTier = 0)
	{
		public Cn115WatcherGmRewards? GmRewards { get; set; }
	}

	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Cleared,
		Complete,
		Abandoned
	}

	public sealed record Character(long Account, long Id);

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record GroundDrop(uint Key, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfWatcherCatalog catalog;

	private readonly List<GroundDrop> ground = new List<GroundDrop>();

	private readonly HashSet<SemiraidEncounter.Death> rolledDeaths = new HashSet<SemiraidEncounter.Death>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => catalog.Fingerprint;

	public Character Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public uint Seed { get; }

	public int RewardTier { get; }

	public Cn115WatcherGmRewards? GmRewards { get; }

	public int Maze { get; }

	public int DisconnectSeconds { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public RunState State { get; private set; }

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

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public int Revives { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public uint MonsterExperience { get; private set; }

	public uint BossExperience { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? ClearedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public uint? ClearGold { get; private set; }

	public bool Claimed { get; private set; }

	public WatcherEncounter Battle { get; private set; }

	public SemiraidEncounter Encounter => Battle.Encounter;

	public PvfWatcherCatalog.Variant Variant => catalog.Variants[Encounter.Dungeon];

	public uint DropNext { get; private set; } = 1u;

	public IReadOnlyList<GroundDrop> GroundDrops => ground.Select(Copy).ToArray();

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, Maze, Seed, DisconnectSeconds, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, State, StartedAt, ClearedAt, DisconnectedAt, Dead, LifeGeneration, Revives, LifeX, LifeY, MonsterExperience, BossExperience, ClearGold, Claimed, Battle.Capture(), GroundDrops.ToArray(), (from d in rolledDeaths
			orderby d.Room, d.Layer, d.Slot
			select d).ToArray(), DropNext, RewardTier)
		{
			GmRewards = GmRewards?.Copy()
		};
	}

	public static WatcherRun Restore(PvfWatcherCatalog catalog, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		WatcherRun watcherRun = new WatcherRun(catalog, saved.Battle.BaseScene, saved.Maze, saved.Seed, saved.Battle.Intruder, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.DisconnectSeconds, saved.RewardTier, saved.GmRewards)
		{
			Battle = WatcherEncounter.Restore(catalog, saved.Battle)
		};
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 1u;
		bool flag2 = flag;
		int num = watcherRun.Encounter.Scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		flag = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || saved.Connection < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || saved.Attempt < 0 || saved.StartedAt.HasValue != saved.Attempt > 0 || flag2 != watcherRun.Encounter.Defeated || flag2 != saved.ClearedAt.HasValue || (flag2 && (!saved.StartedAt.HasValue || saved.ClearedAt < saved.StartedAt)) || (saved.State == RunState.Ready && saved.StartedAt.HasValue);
		if (!flag)
		{
			state = saved.State;
			bool flag3 = (uint)(state - 1) <= 1u;
			flag = flag3 && !saved.StartedAt.HasValue;
		}
		if (flag || saved.ActorAttempt < 0 || saved.ActorAttempt > saved.Attempt || (saved.ActorAttempt == 0L && (saved.ActorStart != 0 || saved.ActorNext != 0)) || (saved.ActorAttempt > 0 && (saved.ActorStart <= saved.Owner.Id || saved.ActorNext != saved.ActorStart + num || saved.ActorNext > 65536)) || saved.LifeGeneration < 0 || saved.Revives < 0 || saved.Revives > saved.LifeGeneration || (saved.Dead && saved.Revives >= saved.LifeGeneration) || (!flag2 && (saved.ClearGold.HasValue || saved.Claimed)) || (saved.Claimed && !saved.ClearGold.HasValue) || (flag2 && watcherRun.Variant.DisableClearReward && (saved.ClearGold != 0 || !saved.Claimed)) || (saved.State == RunState.Complete && !saved.Claimed) || (saved.Attempt == 0L && (watcherRun.Encounter.Room != 0 || watcherRun.Encounter.Deaths.Count != 0 || watcherRun.Encounter.Layer != -1 || saved.LifeGeneration != 0 || saved.Battle.Spawned)))
		{
			throw Bad("checkpoint");
		}
		watcherRun.Id = saved.Id;
		watcherRun.Connection = saved.Connection;
		watcherRun.Attempt = saved.Attempt;
		watcherRun.ActorAttempt = saved.ActorAttempt;
		watcherRun.ActorStart = saved.ActorStart;
		watcherRun.ActorNext = saved.ActorNext;
		watcherRun.State = saved.State;
		watcherRun.StartedAt = saved.StartedAt;
		watcherRun.ClearedAt = saved.ClearedAt;
		watcherRun.DisconnectedAt = saved.DisconnectedAt;
		watcherRun.Dead = saved.Dead;
		watcherRun.LifeGeneration = saved.LifeGeneration;
		watcherRun.Revives = saved.Revives;
		watcherRun.LifeX = saved.LifeX;
		watcherRun.LifeY = saved.LifeY;
		watcherRun.MonsterExperience = saved.MonsterExperience;
		watcherRun.BossExperience = saved.BossExperience;
		watcherRun.ClearGold = saved.ClearGold;
		watcherRun.Claimed = saved.Claimed;
		watcherRun.ValidateGround(saved.Ground, saved.RolledDeaths, saved.DropNext);
		watcherRun.ground.AddRange(saved.Ground.Select(Copy));
		watcherRun.rolledDeaths.UnionWith(saved.RolledDeaths);
		watcherRun.DropNext = saved.DropNext;
		if (disconnect && !watcherRun.Closed && watcherRun.Connection > 0)
		{
			watcherRun.Disconnect(watcherRun.Connection, now);
		}
		return watcherRun;
	}

	public WatcherRun(PvfWatcherCatalog catalog, PvfLegacyRaidScene scene, int maze, uint seed, int? intruder, Character owner, long connection, ReturnTown town, byte server, byte channel, int disconnectSeconds, int? rewardTier = null, Cn115WatcherGmRewards? gmRewards = null)
	{
		this.catalog = catalog;
		Owner = owner;
		Town = town;
		Server = server;
		Channel = channel;
		Maze = maze;
		Seed = seed;
		Connection = connection;
		DisconnectSeconds = disconnectSeconds;
		Battle = new WatcherEncounter(catalog, scene, intruder);
		bool flag = catalog.GuaranteedMaps.Contains(checked((int)scene.Profile.ClearMap));
		GmRewards = gmRewards?.Copy();
		RewardTier = rewardTier ?? GmRewards?.Tier(seed) ?? (flag ? 4 : 0);
		bool flag2 = owner.Account < 0;
		if (!flag2)
		{
			long id = owner.Id;
			flag2 = ((id <= 0 || id > 65535) ? true : false);
		}
		bool flag3 = flag2 || connection <= 0 || town.Town == 0 || town.Area == 255 || maze < 0 || maze >= Math.Max(1, Variant.MazeWeights.Length) || disconnectSeconds <= 0;
		if (!flag3)
		{
			int rewardTier2 = RewardTier;
			flag3 = (rewardTier2 != 0 && rewardTier2 != 4 && rewardTier2 != 7) || 1 == 0;
		}
		if (flag3 || (!Variant.Paid && (RewardTier != 0 || (object)GmRewards != null)) || (flag && RewardTier == 0 && (object)GmRewards == null) || ((object)GmRewards != null && RewardTier != GmRewards.Tier(seed)))
		{
			throw Bad("entry");
		}
	}

	public bool Owns(Character owner, long connection)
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
		int num = Encounter.Scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Owner.Id || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = first + num;
		return true;
	}

	public bool SpawnIntruder(long connection, long attempt)
	{
		if (Fighting(connection, attempt))
		{
			return Battle.MarkSpawned();
		}
		return false;
	}

	public SemiraidEncounter.Death[] Kill(long connection, long attempt, int room, int layer, int slot, uint monster, DateTimeOffset now)
	{
		if (!Fighting(connection, attempt))
		{
			return Array.Empty<SemiraidEncounter.Death>();
		}
		SemiraidEncounter.Death[] array = Battle.Kill(room, layer, slot, monster);
		if (array.Length != 0 && Encounter.Defeated)
		{
			State = RunState.Cleared;
			ClearedAt = now;
			if (Variant.DisableClearReward)
			{
				ClearGold = 0u;
				Claimed = true;
			}
		}
		return array;
	}

	public bool Move(long connection, long attempt, int x, int y, bool layer, bool allowUncleared = false)
	{
		if (Fighting(connection, attempt))
		{
			return Encounter.Move(x, y, layer, allowUncleared);
		}
		return false;
	}

	public bool Die(long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(connection, attempt) || generation != LifeGeneration + 1)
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
		if (State != RunState.Fighting || !Owns(Owner, connection) || Attempt != attempt || !Dead || generation != LifeGeneration || Encounter.Current.CanRebirth == false)
		{
			return false;
		}
		Dead = false;
		Revives++;
		return true;
	}

	public void AddExperience(uint amount, bool boss)
	{
		RunState state = State;
		if ((state != RunState.Fighting && state != RunState.Cleared) || 1 == 0)
		{
			throw Bad("experience state");
		}
		checked
		{
			if (boss)
			{
				BossExperience += amount;
			}
			else
			{
				MonsterExperience += amount;
			}
		}
	}

	public void FreezeGold(uint gold)
	{
		if (State != RunState.Cleared || ClearGold.HasValue || Variant.DisableClearReward)
		{
			throw Bad("clear reward");
		}
		ClearGold = gold;
	}

	public bool Claim()
	{
		if (State != RunState.Cleared || !ClearGold.HasValue || Claimed)
		{
			return false;
		}
		Claimed = true;
		return true;
	}

	public bool Exit(long connection)
	{
		if (State != RunState.Cleared || !Claimed || !Owns(Owner, connection))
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
			Attempt++;
		}
		return true;
	}

	public bool Reconnect(Character owner, long connection, DateTimeOffset now)
	{
		if (State != RunState.Cleared)
		{
			Advance(now);
		}
		if (Closed || owner != Owner || connection <= 0 || (Connection != 0L && Connection != connection))
		{
			return false;
		}
		if (State == RunState.Cleared && DisconnectedAt.HasValue)
		{
			Attempt++;
		}
		Connection = connection;
		DisconnectedAt = null;
		return true;
	}

	public bool Resume(long connection)
	{
		if (State != RunState.Suspended || !Owns(Owner, connection))
		{
			return false;
		}
		State = RunState.Fighting;
		Attempt++;
		return true;
	}

	public void Advance(DateTimeOffset now)
	{
		if (!Closed)
		{
			DateTimeOffset? disconnectedAt = DisconnectedAt;
			if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds))
			{
				if (State != RunState.Cleared)
				{
					State = RunState.Abandoned;
				}
				else if (Claimed)
				{
					State = RunState.Complete;
				}
			}
		}
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Watcher run " + reason);
	}

	private static T Copy<T>(T value)
	{
		return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value));
	}

	public bool LootRolled(int room, int layer, int slot)
	{
		return rolledDeaths.Contains(new SemiraidEncounter.Death(room, layer, slot));
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		SemiraidEncounter.Death death = new SemiraidEncounter.Death(room, layer, slot);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
		if (!flag || Encounter.Scene.Profile.DisableDrop || room != Encounter.Room || layer != Encounter.Layer || !Encounter.Deaths.Contains(death) || rolledDeaths.Contains(death) || drops.Any((GroundDrop d) => d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || d.Key < DropNext))
		{
			throw Bad("ground death");
		}
		uint num = ((drops.Count == 0) ? DropNext : checked(drops.Max((GroundDrop d) => d.Key) + 1));
		ValidateGround(ground.Concat(drops).ToArray(), rolledDeaths.Append(death).ToArray(), num);
		ground.AddRange(drops.Select(Copy));
		rolledDeaths.Add(death);
		DropNext = num;
	}

	public bool PickGround(long connection, long attempt, uint key, short slot)
	{
		bool flag = !Owns(Owner, connection) || Attempt != attempt;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
			flag = !flag2;
		}
		if (flag || Dead || slot < 0)
		{
			return false;
		}
		int num = ground.FindIndex((GroundDrop d) => d.Key == key && d.Room == Encounter.Room && d.Layer == Encounter.Layer && !d.PickedSlot.HasValue);
		if (num < 0)
		{
			return false;
		}
		ground[num] = ground[num] with
		{
			PickedSlot = slot
		};
		return true;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops, IReadOnlyList<SemiraidEncounter.Death> rolled, uint next)
	{
		if (next == 0 || drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || rolled.Distinct().Count() != rolled.Count || ((drops.Count > 0 || rolled.Count > 0) && (Encounter == null || Encounter.Scene.Profile.DisableDrop)) || rolled.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d)) || drops.Any((GroundDrop d) =>
		{
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && d.Key < next && rolled.Contains(new SemiraidEncounter.Death(d.Room, d.Layer, d.MonsterSlot)) && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
				{
					if (BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) == 0)
					{
						return BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(6)) == 0;
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw Bad("ground checkpoint");
		}
	}

	private static GroundDrop Copy(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}
}
