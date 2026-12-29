using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class GraveRun
{
	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Finished,
		Complete,
		Abandoned
	}

	public enum EndReason
	{
		None,
		Cleared,
		Dead,
		Timeout,
		Retreat,
		Disconnected
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Award(int Item, int Count);

	public sealed record Floor(int Number, DateTimeOffset At, bool Committed, Award[] Granted);

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, string Period, string Policy, uint Seed, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, int Stage, RunState State, EndReason End, DateTimeOffset? StartedAt, DateTimeOffset? LoadedAt, DateTimeOffset? StageLoadedAt, DateTimeOffset? CompletedAt, DateTimeOffset? DisconnectedAt, bool RoomLoaded, bool Dead, int LifeGeneration, ushort LifeX, ushort LifeY, bool ResultCommitted, Award?[] RankGrants, Floor[] Floors, SemiraidEncounter.Checkpoint Encounter)
	{
		public Cn115GmMaterialRules? GmMaterials { get; init; }
	}

	private readonly PvfGraveCatalog rules;

	private readonly Cn115GraveOptions options;

	private readonly Func<int, bool, PvfLegacyRaidScene> scenes;

	private readonly bool[] bonus;

	private readonly List<Floor> floors = new List<Floor>();

	private Award?[] ranks = Array.Empty<Award>();

	private Cn115GmMaterialRules? gmMaterials;

	public Guid Id { get; private set; } = Guid.NewGuid();

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public string Period { get; }

	public string Policy { get; }

	public uint Seed { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public int Stage { get; private set; }

	public int Cleared => floors.Count;

	public bool Bonus => bonus[Stage];

	public RunState State { get; private set; }

	public EndReason End { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? LoadedAt { get; private set; }

	public DateTimeOffset? StageLoadedAt { get; private set; }

	public DateTimeOffset? CompletedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public bool RoomLoaded { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public bool ResultCommitted { get; private set; }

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

	public Floor[] Floors => floors.Select((Floor f) => f with
	{
		Granted = f.Granted.ToArray()
	}).ToArray();

	public Award?[] RankGrants => ranks.ToArray();

	public SemiraidEncounter Encounter { get; private set; }

	public bool PendingFloor
	{
		get
		{
			Floor floor = floors.LastOrDefault();
			if ((object)floor != null)
			{
				return !floor.Committed;
			}
			return false;
		}
	}

	public void FreezeGmMaterials(DungeonDropProfile? profile)
	{
		if (State != RunState.Ready)
		{
			throw Bad("material policy already started");
		}
		gmMaterials = Cn115GmMaterialRules.Capture(profile);
		Cn115GmMaterialRules? cn115GmMaterialRules = gmMaterials;
		if ((object)cn115GmMaterialRules != null && cn115GmMaterialRules.Rules.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 3)
		{
			throw Bad("clear result capacity");
		}
	}

	public GraveRun(PvfGraveCatalog rules, Cn115GraveOptions options, Func<int, bool, PvfLegacyRaidScene> scenes, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, string period, uint seed)
	{
		options.Validate();
		this.rules = rules;
		this.options = JsonSerializer.Deserialize<Cn115GraveOptions>(JsonSerializer.Serialize(options));
		this.scenes = scenes;
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		Period = period;
		Seed = seed;
		Policy = JsonSerializer.Serialize(this.options);
		bonus = options.BonusStages(rules, seed);
		Encounter = new SemiraidEncounter(scenes(0, arg2: false), requireClear: true, 0);
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || town.Area == 255 || !DateOnly.TryParseExact(period, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || result.DayOfWeek != DayOfWeek.Thursday || Encounter.Dungeon != rules.Dungeon || Encounter.Current.Map.MapId != rules.StageCell(0).Map || Encounter.Current.Map.Records.Length != 0)
		{
			throw Bad("entry");
		}
	}

	public static string Week(DateTimeOffset now)
	{
		return DazzlementStash.Week(now);
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && owner == Owner && connection > 0 && connection == Connection)
		{
			return !DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool Fighting(long connection, long attempt)
	{
		if (State == RunState.Fighting && !Dead && Owns(Owner, connection))
		{
			return Attempt == attempt;
		}
		return false;
	}

	public bool Start(long connection, DateTimeOffset now)
	{
		if (State != RunState.Ready || !Owns(Owner, connection) || Week(now) != Period)
		{
			return false;
		}
		StartedAt = now;
		State = RunState.Fighting;
		Attempt = 1L;
		return true;
	}

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Finished) ? true : false);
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
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Finished) ? true : false);
		if (flag && Owns(Owner, connection) && attempt == Attempt)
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
				if (Stage > 0)
				{
					startedAt = StageLoadedAt;
					value = startedAt.GetValueOrDefault();
					if (!startedAt.HasValue)
					{
						value = now;
						DateTimeOffset? loadedAt = value;
						StageLoadedAt = loadedAt;
					}
				}
				return true;
			}
		}
		return false;
	}

	public bool Move(long connection, long attempt, int x, int y, DateTimeOffset now)
	{
		PvfGraveCatalog.Cell cell = rules.StageCell(Stage);
		if (Fighting(connection, attempt) && RoomLoaded && Stage == Cleared && !PendingFloor && Stage != rules.MaxStage && x == 0 && y == cell.Y - 1)
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (!(now < loadedAt))
			{
				Stage++;
				Attempt++;
				RoomLoaded = false;
				StageLoadedAt = null;
				Encounter = new SemiraidEncounter(scenes(Stage, Bonus), requireClear: true, 0);
				return true;
			}
		}
		return false;
	}

	public bool Kill(long connection, long attempt, int slot, uint monster, DateTimeOffset now)
	{
		if (Fighting(connection, attempt) && RoomLoaded && Stage != 0 && Stage == Cleared + 1)
		{
			DateTimeOffset? stageLoadedAt = StageLoadedAt;
			if (stageLoadedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = stageLoadedAt.GetValueOrDefault();
				if (!(now < valueOrDefault) && !(now >= valueOrDefault.AddSeconds(rules.Seconds)) && Encounter.Kill(0, -1, slot, monster))
				{
					if (!Encounter.Cleared)
					{
						throw Bad("dynamic stage has more than one hostile");
					}
					floors.Add(new Floor(Stage, now, Committed: false, Array.Empty<Award>()));
					if (Stage == rules.MaxStage)
					{
						Finish(EndReason.Cleared, now);
					}
					return true;
				}
			}
		}
		return false;
	}

	public Award[] DrawFloor(int stage)
	{
		if (stage < 1 || stage > rules.MaxStage)
		{
			throw Bad("reward floor");
		}
		Cn115GmMaterialRules cn115GmMaterialRules = gmMaterials;
		if ((object)cn115GmMaterialRules != null)
		{
			return (from r in cn115GmMaterialRules.Roll(Seed, "grave-floor:" + stage)
				select checked(new Award((int)r.Item, (int)r.Count))).ToArray();
		}
		List<Award> list = new List<Award> { Choose(rules.FloorCoins[stage], Cn115GraveOptions.Random(Seed, "floor:" + stage)) };
		if (bonus[stage])
		{
			list.Add(Choose(rules.BonusCoins, Cn115GraveOptions.Random(Seed, "bonus-coins:" + stage)));
			int? bonusItemScale = options.BonusItemScale;
			if (bonusItemScale.HasValue)
			{
				int valueOrDefault = bonusItemScale.GetValueOrDefault();
				Random random = Cn115GraveOptions.Random(Seed, "bonus-item:" + stage);
				if (random.Next(valueOrDefault) < rules.BonusItemProbability)
				{
					list.Add(new Award(rules.BonusItems[random.Next(rules.BonusItems.Length)], 1));
				}
			}
		}
		return (from r in list
			group r by r.Item into g
			select new Award(g.Key, g.Sum((Award r) => r.Count))).ToArray();
	}

	public Award DrawRank(int stage)
	{
		return Choose(rules.RankCoins[stage], Cn115GraveOptions.Random(Seed, "rank:" + stage));
	}

	private static Award Choose(PvfGraveCatalog.Reward[] pool, Random random)
	{
		int num = random.Next(pool.Sum((PvfGraveCatalog.Reward r) => r.Weight));
		foreach (PvfGraveCatalog.Reward reward in pool)
		{
			num -= reward.Weight;
			if (num < 0)
			{
				return new Award(reward.Item, reward.Count);
			}
		}
		throw Bad("weighted reward");
	}

	private static bool Subset(Award[] actual, Award[] maximum)
	{
		if (actual.Select((Award r) => r.Item).Distinct().Count() == actual.Length)
		{
			return actual.All((Award r) => r.Count > 0 && maximum.Any((Award m) => m.Item == r.Item && r.Count <= m.Count));
		}
		return false;
	}

	public bool CommitFloor(Award[] actual)
	{
		if (!PendingFloor || !Subset(actual, DrawFloor(Cleared)))
		{
			return false;
		}
		List<Floor> list = floors;
		int index = list.Count - 1;
		List<Floor> list2 = floors;
		list[index] = list2[list2.Count - 1]with
		{
			Committed = true,
			Granted = actual.ToArray()
		};
		return true;
	}

	public bool Finish(long connection, DateTimeOffset now)
	{
		bool flag = !Owns(Owner, connection);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || state == RunState.Finished) ? true : false);
			flag = !flag2;
		}
		if (!flag && !PendingFloor)
		{
			DateTimeOffset? startedAt = StartedAt;
			if (!(now < startedAt))
			{
				if (State == RunState.Fighting)
				{
					Finish(EndReason.Retreat, now);
				}
				return true;
			}
		}
		return false;
	}

	private void Finish(EndReason reason, DateTimeOffset now)
	{
		State = RunState.Finished;
		End = reason;
		CompletedAt = now;
	}

	public bool CommitResult(Award?[] actual)
	{
		int[] keys = rules.RankCoins.Keys.Order().ToArray();
		if (State != RunState.Finished || ResultCommitted || PendingFloor || actual.Length != keys.Length || actual.Where((Award r, int i) => (object)r != null && (keys[i] > Cleared || !Subset(new Award[1] { r }, new Award[1] { DrawRank(keys[i]) }))).Any())
		{
			return false;
		}
		ranks = actual.ToArray();
		ResultCommitted = true;
		return true;
	}

	public bool Exit(long connection)
	{
		if (!Owns(Owner, connection) || State != RunState.Finished || !ResultCommitted || PendingFloor)
		{
			return false;
		}
		State = RunState.Complete;
		return true;
	}

	public bool Abandon(long connection)
	{
		if (!Owns(Owner, connection) || State != RunState.Ready)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool Die(long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(connection, attempt) || !RoomLoaded || Stage == 0 || Stage == Cleared || generation != 1 || LifeGeneration != 0)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = generation;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Settle(DateTimeOffset now)
	{
		DateTimeOffset? disconnectedAt;
		if (State == RunState.Ready)
		{
			if (!(Week(now) != Period))
			{
				disconnectedAt = DisconnectedAt;
				if (!disconnectedAt.HasValue || !(now >= disconnectedAt.GetValueOrDefault().AddSeconds(options.DisconnectSeconds)))
				{
					goto IL_0057;
				}
			}
			State = RunState.Abandoned;
			return true;
		}
		goto IL_0057;
		IL_0057:
		RunState state = State;
		if ((uint)(state - 1) > 1u)
		{
			return false;
		}
		if (Dead)
		{
			Finish(EndReason.Dead, now);
			return true;
		}
		if (Stage > Cleared)
		{
			disconnectedAt = StageLoadedAt;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
				if (now >= valueOrDefault.AddSeconds(rules.Seconds))
				{
					Finish(EndReason.Timeout, valueOrDefault.AddSeconds(rules.Seconds));
					return true;
				}
			}
		}
		disconnectedAt = DisconnectedAt;
		if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(options.DisconnectSeconds))
		{
			Finish(EndReason.Disconnected, now);
			return true;
		}
		return false;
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
		if (Closed || owner != Owner || connection <= 0 || (Connection != 0L && Connection != connection))
		{
			return false;
		}
		Settle(now);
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

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, Period, Policy, Seed, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, Stage, State, End, StartedAt, LoadedAt, StageLoadedAt, CompletedAt, DisconnectedAt, RoomLoaded, Dead, LifeGeneration, LifeX, LifeY, ResultCommitted, RankGrants, Floors, Encounter.Capture())
		{
			GmMaterials = gmMaterials?.Copy()
		};
	}

	public static GraveRun Restore(PvfGraveCatalog rules, Cn115GraveOptions options, Func<int, bool, PvfLegacyRaidScene> scenes, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		GraveRun run = new GraveRun(rules, options, scenes, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.Period, saved.Seed);
		run.gmMaterials = saved.GmMaterials?.Copy();
		Cn115GmMaterialRules? cn115GmMaterialRules = run.gmMaterials;
		if ((object)cn115GmMaterialRules != null && cn115GmMaterialRules.Rules.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 3)
		{
			throw Bad("clear result capacity");
		}
		if (saved.Stage < 0 || saved.Stage > rules.MaxStage || saved.Policy != run.Policy)
		{
			throw Bad("stage/policy");
		}
		PvfLegacyRaidScene pvfLegacyRaidScene = scenes(saved.Stage, run.bonus[saved.Stage]);
		if (!saved.Encounter.RequireClear || saved.Encounter.Room != 0 || saved.Encounter.Layers.Count != 0 || JsonSerializer.Serialize(pvfLegacyRaidScene) != JsonSerializer.Serialize(saved.Encounter.Scene))
		{
			throw Bad("scene");
		}
		run.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 1u;
		bool flag2 = flag;
		int num = pvfLegacyRaidScene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num2;
		DateTimeOffset? startedAt;
		if (!(saved.Id == Guid.Empty) && Enum.IsDefined(saved.State) && Enum.IsDefined(saved.End) && flag2 == (saved.End != EndReason.None) && flag2 == saved.CompletedAt.HasValue && saved.Connection >= 0 && saved.Connection == 0 == saved.DisconnectedAt.HasValue && saved.Attempt >= 0 && saved.StartedAt.HasValue == saved.Attempt > 0)
		{
			startedAt = saved.StartedAt;
			if (startedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
				num2 = ((Week(valueOrDefault) != saved.Period) ? 1 : 0);
			}
			else
			{
				num2 = 0;
			}
		}
		else
		{
			num2 = 1;
		}
		flag = (byte)num2 != 0;
		if (!flag)
		{
			state = saved.State;
			bool flag3 = ((state == RunState.Ready || state == RunState.Abandoned) ? true : false);
			flag = flag3 && (saved.StartedAt.HasValue || saved.Stage != 0);
		}
		bool flag4 = flag;
		if (!flag4)
		{
			state = saved.State;
			bool flag3 = (uint)(state - 1) <= 3u;
			flag4 = flag3 && !saved.StartedAt.HasValue;
		}
		if (!flag4 && (saved.State != RunState.Suspended || saved.Connection == 0L) && (!saved.RoomLoaded || (saved.Connection != 0L && saved.LoadedAt.HasValue)))
		{
			startedAt = saved.LoadedAt;
			if (!startedAt.HasValue)
			{
				goto IL_04b2;
			}
			DateTimeOffset valueOrDefault2 = startedAt.GetValueOrDefault();
			if (saved.StartedAt.HasValue)
			{
				DateTimeOffset value = valueOrDefault2;
				startedAt = saved.StartedAt;
				if (!(value < startedAt))
				{
					goto IL_04b2;
				}
			}
		}
		goto IL_085c;
		IL_0592:
		if (saved.Stage >= saved.Floors.Length && saved.Stage <= saved.Floors.Length + 1 && saved.Stage == saved.Floors.Length == run.Encounter.Cleared && !saved.Encounter.Deaths.Any((SemiraidEncounter.Death d) => d.Room != 0 || d.Layer != -1 || d.Slot != 0) && !saved.Floors.Where(delegate(Floor f, int i)
		{
			if (f.Number == i + 1)
			{
				DateTimeOffset at = f.At;
				DateTimeOffset? startedAt2 = saved.StartedAt;
				if (!(at < startedAt2) && (i <= 0 || !(f.At < saved.Floors[i - 1].At)) && (f.Committed || (i == saved.Floors.Length - 1 && f.Granted.Length == 0)))
				{
					if (f.Committed)
					{
						return !Subset(f.Granted, run.DrawFloor(f.Number));
					}
					return false;
				}
			}
			return true;
		}).Any() && (saved.Floors.Length == 0 || saved.Stage != saved.Floors.Length || saved.StageLoadedAt.HasValue))
		{
			Floor floor = saved.Floors.LastOrDefault();
			if (((object)floor == null || floor.Committed || saved.Stage == saved.Floors.Length) && saved.ActorAttempt >= 0 && saved.ActorAttempt <= saved.Attempt && (saved.ActorAttempt != 0L || (saved.ActorStart == 0 && saved.ActorNext == 0)) && (saved.ActorAttempt <= 0 || (saved.ActorStart > saved.Owner.Character && saved.ActorNext == saved.ActorStart + num && saved.ActorNext <= 65536)) && saved.LifeGeneration == (saved.Dead ? 1 : 0) && (!saved.Dead || (saved.StageLoadedAt.HasValue && saved.Stage != saved.Floors.Length)) && (saved.End != EndReason.Cleared || saved.Floors.Length == rules.MaxStage) && (!saved.ResultCommitted || flag2) && (saved.State != RunState.Complete || saved.ResultCommitted) && (saved.ResultCommitted || saved.RankGrants.Length == 0))
			{
				run.Id = saved.Id;
				run.Connection = saved.Connection;
				run.Attempt = saved.Attempt;
				run.ActorAttempt = saved.ActorAttempt;
				run.ActorStart = saved.ActorStart;
				run.ActorNext = saved.ActorNext;
				run.Stage = saved.Stage;
				run.State = saved.State;
				run.End = saved.End;
				run.StartedAt = saved.StartedAt;
				run.LoadedAt = saved.LoadedAt;
				run.StageLoadedAt = saved.StageLoadedAt;
				run.CompletedAt = saved.CompletedAt;
				run.DisconnectedAt = saved.DisconnectedAt;
				run.RoomLoaded = saved.RoomLoaded;
				run.Dead = saved.Dead;
				run.LifeGeneration = saved.LifeGeneration;
				run.LifeX = saved.LifeX;
				run.LifeY = saved.LifeY;
				run.floors.AddRange(saved.Floors.Select((Floor f) => f with
				{
					Granted = f.Granted.ToArray()
				}));
				if (saved.ResultCommitted && !run.CommitResult(saved.RankGrants))
				{
					run.State = RunState.Finished;
					if (!run.CommitResult(saved.RankGrants))
					{
						throw Bad("result grants");
					}
					run.State = saved.State;
				}
				if (disconnect && !run.Closed && run.Connection > 0)
				{
					run.Disconnect(run.Connection, now);
				}
				return run;
			}
		}
		goto IL_085c;
		IL_085c:
		throw Bad("checkpoint");
		IL_04b2:
		startedAt = saved.StageLoadedAt;
		if (!startedAt.HasValue)
		{
			goto IL_052a;
		}
		DateTimeOffset valueOrDefault3 = startedAt.GetValueOrDefault();
		if (saved.Stage != 0 && saved.LoadedAt.HasValue)
		{
			DateTimeOffset value = valueOrDefault3;
			startedAt = saved.LoadedAt;
			if (!(value < startedAt))
			{
				goto IL_052a;
			}
		}
		goto IL_085c;
		IL_052a:
		startedAt = saved.CompletedAt;
		if (!startedAt.HasValue)
		{
			goto IL_0592;
		}
		DateTimeOffset valueOrDefault4 = startedAt.GetValueOrDefault();
		if (saved.StartedAt.HasValue)
		{
			DateTimeOffset value = valueOrDefault4;
			startedAt = saved.StartedAt;
			if (!(value < startedAt))
			{
				goto IL_0592;
			}
		}
		goto IL_085c;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Grave run " + reason);
	}
}
