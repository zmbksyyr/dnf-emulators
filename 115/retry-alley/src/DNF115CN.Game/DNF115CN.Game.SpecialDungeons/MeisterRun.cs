using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class MeisterRun
{
	public sealed record Checkpoint(int Version, Guid Id, string RulesHash, long Leader, byte Difficulty, int Phase, RunState State, DateTimeOffset ReadyAt, DateTimeOffset? StartedAt, DateTimeOffset? Deadline, DateTimeOffset? FinishedAt, DateTimeOffset? MovieAt, DateTimeOffset? ReentryAt, long Attempt, int Retreats, int? ClearedPart, bool SkippedFirstPhase, PvfMeisterCatalog.Cell Position, Member[] Members, Death[] Deaths, long[] MovieStarted, long[] MovieFinished, long[] Participants, long[] Acknowledgements, byte[] RewardDraw, byte[] FrozenReward)
	{
		public GroundDrop[] Ground { get; init; } = Array.Empty<GroundDrop>();

		public RecruitmentState? Recruitment { get; init; }
	}

	public sealed record RecruitmentState(byte Server, byte Channel, PartyCn115.CreateRequest Options)
	{
		public RecruitmentState Copy()
		{
			return this with
			{
				Options = Options with
				{
					Title = Options.Title.ToArray(),
					SlotFilters = Options.SlotFilters.ToArray()
				}
			};
		}
	}

	public enum RunState
	{
		Countdown,
		Fighting,
		Suspended,
		PhaseMovie,
		Succeeded,
		Result,
		Complete,
		Abandoned
	}

	public sealed record Member(long Account, long Character, long Connection, byte Seat)
	{
		public DateTimeOffset? DisconnectedAt { get; init; }

		public bool Expired { get; init; }

		public bool Dead { get; init; }

		public int LifeGeneration { get; init; }

		public ushort X { get; init; }

		public ushort Y { get; init; }
	}

	public sealed record Death(int Phase, PvfMeisterCatalog.Cell Cell, int Slot);

	public sealed record GroundDrop(long Character, uint Key, int Phase, PvfMeisterCatalog.Cell Cell, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private RecruitmentState? recruitment;

	private readonly PvfMeisterCatalog rules;

	private readonly PvfMeisterPhaseProfile[] phases;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<Death> deaths = new HashSet<Death>();

	private readonly HashSet<long> movieStarted = new HashSet<long>();

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private byte[] frozenReward = Array.Empty<byte>();

	private readonly List<GroundDrop> groundDrops = new List<GroundDrop>();

	public RecruitmentState? Recruitment
	{
		get
		{
			return recruitment?.Copy();
		}
		init
		{
			recruitment = value?.Copy();
		}
	}

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash { get; }

	public long Leader { get; private set; }

	public byte Difficulty { get; }

	public int Phase { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset ReadyAt { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? Deadline { get; private set; }

	public DateTimeOffset? FinishedAt { get; private set; }

	public DateTimeOffset? MovieAt { get; private set; }

	public DateTimeOffset? ReentryAt { get; private set; }

	public long Attempt { get; private set; }

	public int Retreats { get; private set; }

	public int? ClearedPart { get; private set; }

	public bool SkippedFirstPhase { get; private set; }

	public int ClearedPartIndex
	{
		get
		{
			int? clearedPart = ClearedPart;
			if (clearedPart.HasValue)
			{
				int valueOrDefault = clearedPart.GetValueOrDefault();
				return rules.Parts.ToList().IndexOf(valueOrDefault);
			}
			return rules.Parts.Count;
		}
	}

	public PvfMeisterCatalog.Cell Position { get; private set; }

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlySet<Death> Deaths => deaths.ToHashSet();

	public IReadOnlySet<long> Participants => participants.ToHashSet();

	public byte[] RewardDraw => rewardDraw.ToArray();

	public byte[] FrozenReward => frozenReward.ToArray();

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

	public IReadOnlySet<int> ClearedNamed => (from n in rules.NamedMonsters
		where Room(1, n.Cell)?.Map.Records.Select((byte[] a, int i) => (a: a, i: i)).Any(((byte[] a, int i) p) => Monster(p.a) == n.Monster && deaths.Contains(new Death(1, n.Cell, p.i))) ?? false
		select n.Monster).ToHashSet();

	public IReadOnlyList<GroundDrop> GroundDrops => groundDrops.Select(CopyGround).ToArray();

	public Checkpoint Capture()
	{
		return new Checkpoint(1, Id, RulesHash, Leader, Difficulty, Phase, State, ReadyAt, StartedAt, Deadline, FinishedAt, MovieAt, ReentryAt, Attempt, Retreats, ClearedPart, SkippedFirstPhase, Position, Members.ToArray(), (from d in deaths
			orderby d.Phase, d.Cell.Y, d.Cell.X, d.Slot
			select d).ToArray(), movieStarted.Order().ToArray(), movieFinished.Order().ToArray(), participants.Order().ToArray(), acknowledgements.Order().ToArray(), RewardDraw, FrozenReward)
		{
			Ground = GroundDrops.ToArray(),
			Recruitment = Recruitment
		};
	}

	public static MeisterRun Restore(PvfMeisterCatalog rules, PvfMeisterPhaseProfile[] phases, Checkpoint s, DateTimeOffset now, bool disconnect = true)
	{
		ValidateRoster(s.Leader, s.Members);
		MeisterRun run = new MeisterRun(rules, phases, s.Difficulty, s.Leader, s.Members.Select((Member m, int i) => new Member(m.Account, m.Character, i + 1, m.Seat)).ToArray(), s.ReadyAt.AddSeconds(-rules.StartSeconds));
		RecruitmentState group = s.Recruitment;
		bool flag = (object)group != null;
		bool flag2;
		if (flag)
		{
			byte capacity = group.Options.Capacity;
			flag2 = ((capacity < 1 || capacity > 4) ? true : false);
			flag = flag2 || group.Options.Capacity < s.Members.Length || group.Options.SlotFilters.Length != 8 || group.Options.NativeByte5 != s.Difficulty || !rules.Phases.Any((PvfMeisterCatalog.Phase p) => p.Dungeon == group.Options.Info);
		}
		if (flag)
		{
			throw Bad("recruitment does not match owned laboratory");
		}
		run.recruitment = s.Recruitment?.Copy();
		RunState state = s.State;
		flag = (uint)(state - 4) <= 2u;
		bool flag3 = flag;
		state = s.State;
		flag = (uint)(state - 5) <= 1u;
		bool flag4 = flag;
		if (s.Version != 1 || s.Id == Guid.Empty || s.RulesHash != run.RulesHash || !Enum.IsDefined(s.State) || s.Phase < 0 || s.Phase >= phases.Length || s.Attempt < 0 || s.Retreats < 0 || (object)run.Room(s.Phase, s.Position) == null || !s.StartedAt.HasValue != !s.Deadline.HasValue || !s.StartedAt.HasValue != (s.Attempt == 0))
		{
			goto IL_03c3;
		}
		DateTimeOffset? startedAt = s.StartedAt;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			if (valueOrDefault < s.ReadyAt || s.Deadline != valueOrDefault.AddSeconds(rules.TimeLimit))
			{
				goto IL_03c3;
			}
		}
		int num = ((s.State == RunState.Countdown && (s.StartedAt.HasValue || s.Phase != 0 || s.Position != phases[0].Start)) ? 1 : 0);
		goto IL_03c4;
		IL_08d2:
		throw Bad("checkpoint progression");
		IL_0738:
		if (flag4 != (s.FrozenReward.Length != 0) || (s.RewardDraw.Length != 0 && !flag3) || (flag4 && s.RewardDraw.Length == 0) || s.Deaths.Distinct().Count() != s.Deaths.Length || (s.Deaths.Length != 0 && s.Attempt == 0L) || s.Deaths.Any(delegate(Death d)
		{
			if (d.Phase >= 0 && d.Phase <= s.Phase)
			{
				QuestAdventureRoom questAdventureRoom = run.Room(d.Phase, d.Cell);
				if ((object)questAdventureRoom != null && d.Slot >= 0)
				{
					return d.Slot >= questAdventureRoom.Map.Records.Length;
				}
			}
			return true;
		}) || (s.SkippedFirstPhase && s.Deaths.Any((Death d) => d.Phase == 0)) || new long[4][] { s.MovieStarted, s.MovieFinished, s.Participants, s.Acknowledgements }.Any((long[] ids) => ids.Distinct().Count() != ids.Length || ids.Any((long id) => !s.Members.Any((Member m) => m.Character == id))) || s.MovieFinished.Any((long id) => !s.MovieStarted.Contains(id)) || (s.MovieStarted.Length != 0 && !s.MovieAt.HasValue) || s.Participants.Length != 0 != flag3 || (s.Acknowledgements.Length != 0 && !flag4))
		{
			goto IL_08d2;
		}
		int? clearedPart = s.ClearedPart;
		if (clearedPart.HasValue)
		{
			int valueOrDefault2 = clearedPart.GetValueOrDefault();
			if (!TargetKilled(0, checked((uint)valueOrDefault2)))
			{
				goto IL_095f;
			}
		}
		if (flag3 == phases[1].ClearMonsters.Any((uint m) => TargetKilled(1, m)) && (s.ClearedPart.HasValue || !phases[0].ClearMonsters.Any((uint m) => TargetKilled(0, m))))
		{
			run.Id = s.Id;
			run.State = s.State;
			run.Phase = s.Phase;
			run.StartedAt = s.StartedAt;
			run.Deadline = s.Deadline;
			run.FinishedAt = s.FinishedAt;
			run.MovieAt = s.MovieAt;
			run.ReentryAt = s.ReentryAt;
			run.Attempt = s.Attempt;
			run.Retreats = s.Retreats;
			run.ClearedPart = s.ClearedPart;
			run.SkippedFirstPhase = s.SkippedFirstPhase;
			run.Position = s.Position;
			Member[] array = s.Members;
			foreach (Member member in array)
			{
				run.members[member.Character] = member;
			}
			run.deaths.UnionWith(s.Deaths);
			run.movieStarted.UnionWith(s.MovieStarted);
			run.movieFinished.UnionWith(s.MovieFinished);
			run.participants.UnionWith(s.Participants);
			run.acknowledgements.UnionWith(s.Acknowledgements);
			run.rewardDraw = s.RewardDraw.ToArray();
			run.frozenReward = s.FrozenReward.ToArray();
			run.ValidateGround(s.Ground);
			run.groundDrops.AddRange(s.Ground.Select(CopyGround));
			if (disconnect && !run.Closed)
			{
				KeyValuePair<long, Member>[] array2 = run.members.ToArray();
				for (int num2 = 0; num2 < array2.Length; num2++)
				{
					KeyValuePair<long, Member> keyValuePair = array2[num2];
					var (key, member3) = keyValuePair;
					if (!member3.Expired)
					{
						run.members[key] = member3 with
						{
							Connection = 0L,
							DisconnectedAt = (member3.DisconnectedAt ?? now)
						};
					}
				}
				if (run.State == RunState.Fighting)
				{
					run.State = RunState.Suspended;
				}
			}
			return run;
		}
		goto IL_095f;
		IL_03c4:
		flag = (byte)num != 0;
		if (!flag)
		{
			state = s.State;
			bool flag5 = ((state == RunState.Countdown || state == RunState.Abandoned) ? true : false);
			flag = !flag5 && !s.StartedAt.HasValue;
		}
		flag2 = flag || (s.Phase == 0 && s.SkippedFirstPhase) || (s.ClearedPart.HasValue && !rules.Parts.Contains(s.ClearedPart.Value)) || (s.SkippedFirstPhase && s.ClearedPart.HasValue) || (s.Phase == 1 && !s.SkippedFirstPhase && !s.ClearedPart.HasValue) || (s.State == RunState.PhaseMovie && (s.Phase != 0 || !s.ClearedPart.HasValue));
		if (!flag2)
		{
			state = s.State;
			bool flag5 = (uint)(state - 3) <= 3u;
			flag2 = flag5 && !s.MovieAt.HasValue;
		}
		bool flag6 = flag2;
		if (!flag6)
		{
			bool flag5 = s.MovieAt.HasValue;
			if (flag5)
			{
				bool flag7 = s.MovieAt < s.StartedAt || s.MovieAt >= s.Deadline;
				if (!flag7)
				{
					state = s.State;
					bool flag8 = (uint)(state - 3) <= 4u;
					flag7 = !flag8;
				}
				flag5 = flag7;
			}
			flag6 = flag5;
		}
		bool flag9 = flag6;
		if (!flag9)
		{
			bool flag5 = s.ReentryAt.HasValue;
			if (flag5)
			{
				bool flag7 = s.Retreats == 0;
				if (!flag7)
				{
					state = s.State;
					bool flag8 = ((state == RunState.Suspended || state == RunState.Abandoned) ? true : false);
					flag7 = !flag8;
				}
				flag5 = flag7;
			}
			flag9 = flag5;
		}
		if (!flag9 && flag3 == s.FinishedAt.HasValue)
		{
			if (!flag3)
			{
				goto IL_0738;
			}
			if (s.Phase == 1)
			{
				startedAt = s.FinishedAt;
				DateTimeOffset? movieAt = s.MovieAt;
				if (startedAt.HasValue == movieAt.HasValue && (!startedAt.HasValue || !(startedAt.GetValueOrDefault() != movieAt.GetValueOrDefault())) && !(s.Position != phases[1].Boss))
				{
					goto IL_0738;
				}
			}
		}
		goto IL_08d2;
		IL_095f:
		throw Bad("checkpoint clear evidence");
		IL_03c3:
		num = 1;
		goto IL_03c4;
		bool TargetKilled(int phase, uint target)
		{
			return s.Deaths.Any((Death d) => d.Phase == phase && d.Cell == phases[phase].Boss && Monster(run.Room(phase, d.Cell).Map.Records[d.Slot]) == target);
		}
	}

	public bool HasAcknowledged(long character)
	{
		return acknowledgements.Contains(character);
	}

	public MeisterRun(PvfMeisterCatalog rules, PvfMeisterPhaseProfile[] phases, byte difficulty, long leader, IReadOnlyList<Member> roster, DateTimeOffset now)
	{
		this.rules = rules;
		this.phases = CopyPhases(phases);
		Difficulty = difficulty;
		ValidatePhases();
		ValidateRoster(leader, roster);
		if (roster.Any((Member m) => m.DisconnectedAt.HasValue || m.Expired || m.Dead || m.LifeGeneration != 0))
		{
			throw Bad("new roster has progression");
		}
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { rules.Fingerprint, this.phases }))).ToLowerInvariant();
		Leader = leader;
		Position = phases[0].Start;
		ReadyAt = now.AddSeconds(rules.StartSeconds);
	}

	private static PvfMeisterPhaseProfile[] CopyPhases(PvfMeisterPhaseProfile[] value)
	{
		return JsonSerializer.Deserialize<PvfMeisterPhaseProfile[]>(JsonSerializer.SerializeToUtf8Bytes(value));
	}

	private void ValidatePhases()
	{
		if (phases.Length != rules.Phases.Count)
		{
			throw Bad("missing phase scenes");
		}
		for (int i = 0; i < phases.Length; i++)
		{
			PvfMeisterPhaseProfile p = phases[i];
			QuestAdventureRoom[] rooms = p.Profile.Rooms;
			if (p.Phase != i || p.Profile.Id != rules.Phases[i].Dungeon || p.Profile.Difficulty != Difficulty || !rules.Phases[i].Difficulties.Contains(Difficulty) || rooms.Length == 0 || rooms.Any((QuestAdventureRoom r) => r.Layers.Length != 0) || rooms.Select(Cell).Distinct().Count() != rooms.Length || !rooms.Any((QuestAdventureRoom r) => Cell(r) == p.Start) || !rooms.Any((QuestAdventureRoom r) => Cell(r) == p.Boss) || p.ClearMonsters.Length == 0 || p.ClearMonsters.Distinct().Count() != p.ClearMonsters.Length || (i == 0 && !p.ClearMonsters.Select((uint m) => checked((int)m)).ToHashSet().SetEquals(rules.Parts)) || p.ClearMonsters.Any((uint m) => !rooms.Single((QuestAdventureRoom r) => Cell(r) == p.Boss).Map.Records.Any((byte[] a) => Monster(a) == m)))
			{
				throw Bad("phase scene mismatch");
			}
		}
	}

	private static PvfMeisterCatalog.Cell Cell(QuestAdventureRoom r)
	{
		return new PvfMeisterCatalog.Cell(r.Map.Prefix[0], r.Map.Prefix[1]);
	}

	private static uint Monster(byte[] row)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
	}

	private QuestAdventureRoom? Room(int phase, PvfMeisterCatalog.Cell cell)
	{
		return phases[phase].Profile.Rooms.SingleOrDefault((QuestAdventureRoom r) => Cell(r) == cell);
	}

	private bool Online(long id)
	{
		if (members.TryGetValue(id, out Member value) && !value.Expired && value.Connection > 0)
		{
			return !value.DisconnectedAt.HasValue;
		}
		return false;
	}

	public bool Owns(long account, long character, long connection)
	{
		if (Online(character) && members[character].Account == account)
		{
			return members[character].Connection == connection;
		}
		return false;
	}

	private bool Live(long actor, long attempt, DateTimeOffset now)
	{
		if (State == RunState.Fighting && Attempt == attempt)
		{
			DateTimeOffset? deadline = Deadline;
			if (deadline.HasValue && deadline.GetValueOrDefault() > now && Online(actor))
			{
				return !members[actor].Dead;
			}
		}
		return false;
	}

	public int Remaining(DateTimeOffset now)
	{
		DateTimeOffset? deadline = Deadline;
		if (deadline.HasValue)
		{
			DateTimeOffset valueOrDefault = deadline.GetValueOrDefault();
			return (int)Math.Clamp(Math.Ceiling((valueOrDefault - now).TotalSeconds), 0.0, rules.TimeLimit);
		}
		return 0;
	}

	public bool Start(long actor, DateTimeOffset now)
	{
		if (actor != Leader || State != RunState.Countdown || now < ReadyAt || !AllOnline())
		{
			return false;
		}
		StartedAt = now;
		Deadline = now.AddSeconds(rules.TimeLimit);
		State = RunState.Fighting;
		Attempt++;
		return true;
	}

	private bool AllOnline()
	{
		if (members.Values.Any((Member m) => !m.Expired))
		{
			return members.Values.Where((Member m) => !m.Expired).All((Member m) => Online(m.Character));
		}
		return false;
	}

	public bool ActorAlive(int phase, PvfMeisterCatalog.Cell cell, int slot)
	{
		if (phase >= 0 && phase < phases.Length)
		{
			QuestAdventureRoom questAdventureRoom = Room(phase, cell);
			if ((object)questAdventureRoom != null && slot >= 0 && slot < questAdventureRoom.Map.Records.Length)
			{
				return !deaths.Contains(new Death(phase, cell, slot));
			}
		}
		return false;
	}

	public bool RoomClear(PvfMeisterCatalog.Cell cell)
	{
		QuestAdventureRoom room = Room(Phase, cell);
		if ((object)room != null)
		{
			return room.Map.Records.Select((byte[] a, int slot) => (a: a, slot: slot)).All(((byte[] a, int slot) p) => room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(p.a.AsSpan(6))) || !ActorAlive(Phase, cell, p.slot));
		}
		return false;
	}

	public bool Move(long actor, long attempt, PvfMeisterCatalog.Cell cell, DateTimeOffset now, bool allowUncleared = false)
	{
		if (actor == Leader && Live(actor, attempt, now) && (RoomClear(Position) || allowUncleared) && CanEnterCell(cell))
		{
			QuestAdventureRoom questAdventureRoom = Room(Phase, Position);
			if ((object)questAdventureRoom != null)
			{
				QuestAdventureRoom questAdventureRoom2 = Room(Phase, cell);
				if ((object)questAdventureRoom2 != null)
				{
					int num = cell.X - Position.X;
					int num2 = cell.Y - Position.Y;
					(int, int) tuple;
					switch (num)
					{
					case 1:
						if (num2 != 0)
						{
							goto default;
						}
						tuple = (1, 4);
						break;
					case -1:
						if (num2 != 0)
						{
							goto default;
						}
						tuple = (4, 1);
						break;
					case 0:
						if (num2 != -1)
						{
							if (num2 != 1)
							{
								goto default;
							}
							tuple = (8, 2);
							break;
						}
						tuple = (2, 8);
						break;
					default:
						tuple = (0, 0);
						break;
					}
					var (num3, num4) = tuple;
					if (num3 == 0 || (questAdventureRoom.Doors & num3) == 0 || (questAdventureRoom2.Doors & num4) == 0)
					{
						return false;
					}
					Position = cell;
					return true;
				}
			}
		}
		return false;
	}

	public bool CanEnterCell(PvfMeisterCatalog.Cell cell)
	{
		if ((object)Room(Phase, cell) != null)
		{
			if (Phase == 1)
			{
				PvfMeisterCatalog.Elevator elevator = rules.Elevators.SingleOrDefault((PvfMeisterCatalog.Elevator e) => e.Cell == cell);
				if ((object)elevator != null)
				{
					return elevator.Condition == ClearedPartIndex;
				}
			}
			return true;
		}
		return false;
	}

	public bool Warp(long actor, long attempt, PvfMeisterCatalog.Cell cell, DateTimeOffset now)
	{
		if (actor == Leader && Live(actor, attempt, now) && Phase == 1 && RoomClear(Position) && CanEnterCell(Position) && CanEnterCell(cell) && rules.Elevators.Any((PvfMeisterCatalog.Elevator e) => e.Cell == Position))
		{
			QuestAdventureRoom questAdventureRoom = Room(Phase, Position);
			if ((object)questAdventureRoom != null && questAdventureRoom.WarpTargets.Any((int[] w) => w.Length == 2 && w[0] == cell.X && w[1] == cell.Y))
			{
				Position = cell;
				return true;
			}
		}
		return false;
	}

	public bool Kill(long actor, long attempt, PvfMeisterCatalog.Cell cell, int slot, uint monster, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || cell != Position || !ActorAlive(Phase, cell, slot) || Monster(Room(Phase, cell).Map.Records[slot]) != monster)
		{
			return false;
		}
		deaths.Add(new Death(Phase, cell, slot));
		if (cell == phases[Phase].Boss && phases[Phase].ClearMonsters.Contains(monster))
		{
			movieStarted.Clear();
			movieFinished.Clear();
			MovieAt = now;
			if (Phase == 0)
			{
				ClearedPart = checked((int)monster);
				State = RunState.PhaseMovie;
			}
			else
			{
				foreach (Member item in members.Values.Where((Member m) => Online(m.Character)))
				{
					participants.Add(item.Character);
				}
				State = RunState.Succeeded;
				FinishedAt = now;
			}
		}
		return true;
	}

	public bool MovieEdge(long actor, long attempt, bool finished, DateTimeOffset now)
	{
		bool flag = Attempt != attempt || !Online(actor);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = !flag2;
		}
		if (flag || MovieAt > now)
		{
			return false;
		}
		if (!finished)
		{
			return movieStarted.Add(actor);
		}
		if (movieStarted.Contains(actor))
		{
			return movieFinished.Add(actor);
		}
		return false;
	}

	private bool MovieReady(DateTimeOffset now)
	{
		DateTimeOffset? movieAt = MovieAt;
		if (movieAt.HasValue)
		{
			DateTimeOffset valueOrDefault = movieAt.GetValueOrDefault();
			if (now >= valueOrDefault)
			{
				if (!(now >= valueOrDefault.AddSeconds(rules.MovieSeconds[Phase])))
				{
					return members.Values.Where((Member m) => !m.Expired).All((Member m) => movieFinished.Contains(m.Character));
				}
				return true;
			}
		}
		return false;
	}

	public bool AdvancePhase(DateTimeOffset now)
	{
		if (State != RunState.PhaseMovie || Deadline <= now || !MovieReady(now))
		{
			return false;
		}
		EnterSecondPhase();
		return true;
	}

	public bool SkipFirstPhase(long actor, long attempt, DateTimeOffset now)
	{
		if (actor != Leader || !Live(actor, attempt, now) || !AllOnline() || Phase != 0 || ClearedPart.HasValue || Position != phases[0].Start || deaths.Count != 0)
		{
			return false;
		}
		SkippedFirstPhase = true;
		EnterSecondPhase();
		return true;
	}

	private void EnterSecondPhase()
	{
		Phase = 1;
		Position = phases[1].Start;
		MovieAt = null;
		movieStarted.Clear();
		movieFinished.Clear();
		Attempt++;
		State = RunState.Fighting;
		ResetLife();
	}

	public bool Retreat(long actor, long attempt, DateTimeOffset now)
	{
		if (actor != Leader || !Live(actor, attempt, now))
		{
			return false;
		}
		ReentryAt = now.AddSeconds(rules.RetrySeconds[Math.Min(Retreats++, rules.RetrySeconds.Count - 1)]);
		State = RunState.Suspended;
		ResetLife();
		return true;
	}

	public bool Resume(long actor, DateTimeOffset now)
	{
		if (actor != Leader || !AllOnline() || State != RunState.Suspended || ReentryAt > now || Deadline <= now)
		{
			return false;
		}
		if (Phase == 0)
		{
			Position = phases[0].Start;
			deaths.Clear();
		}
		ReentryAt = null;
		State = RunState.Fighting;
		Attempt++;
		ResetLife();
		return true;
	}

	private void ResetLife()
	{
		KeyValuePair<long, Member>[] array = members.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<long, Member> keyValuePair = array[i];
			var (key, member2) = keyValuePair;
			members[key] = member2 with
			{
				Dead = false
			};
		}
	}

	public bool Die(long actor, long attempt, int generation, DateTimeOffset now, ushort x = 0, ushort y = 0)
	{
		if (!Live(actor, attempt, now) || generation != members[actor].LifeGeneration + 1)
		{
			return false;
		}
		members[actor] = members[actor]with
		{
			Dead = true,
			LifeGeneration = generation,
			X = x,
			Y = y
		};
		return true;
	}

	public bool Revive(long actor, long attempt, int generation, DateTimeOffset now)
	{
		if (State != RunState.Fighting || Attempt != attempt || Deadline <= now || !Online(actor) || !members[actor].Dead || members[actor].LifeGeneration != generation)
		{
			return false;
		}
		members[actor] = members[actor]with
		{
			Dead = false
		};
		return true;
	}

	public bool Disconnect(long account, long character, long connection, DateTimeOffset now)
	{
		if (Closed || !Owns(account, character, connection))
		{
			return false;
		}
		members[character] = members[character]with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		return true;
	}

	public bool Reconnect(long account, long character, long connection, DateTimeOffset now)
	{
		if (!Closed && connection > 0 && members.TryGetValue(character, out Member value) && !value.Expired && value.Account == account)
		{
			DateTimeOffset? disconnectedAt = value.DisconnectedAt;
			if (disconnectedAt.HasValue && !(now >= disconnectedAt.GetValueOrDefault().AddSeconds(rules.DisconnectSeconds)) && !members.Values.Any((Member p) => p.Character != character && p.Connection == connection))
			{
				members[character] = value with
				{
					Connection = connection,
					DisconnectedAt = null
				};
				return true;
			}
		}
		return false;
	}

	public bool Tick(DateTimeOffset now)
	{
		if (Closed)
		{
			return false;
		}
		bool result = false;
		KeyValuePair<long, Member>[] array = members.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<long, Member> keyValuePair = array[i];
			var (key, member2) = keyValuePair;
			if (!member2.Expired)
			{
				DateTimeOffset? disconnectedAt = member2.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(rules.DisconnectSeconds))
				{
					members[key] = member2 with
					{
						Expired = true,
						Connection = 0L
					};
					result = true;
				}
			}
		}
		if (members[Leader].Expired && members.Values.Any((Member m) => !m.Expired))
		{
			Leader = members.Values.First((Member m) => !m.Expired).Character;
			result = true;
		}
		if (State == RunState.Countdown && members.Values.Any((Member m) => m.Expired))
		{
			State = RunState.Abandoned;
			return true;
		}
		RunState state = State;
		bool flag = (uint)state <= 3u;
		if (flag && (members.Values.All((Member m) => m.Expired) || Deadline <= now))
		{
			State = RunState.Abandoned;
			result = true;
		}
		if (State == RunState.Result && members.Values.Where((Member m) => !m.Expired).All((Member m) => acknowledgements.Contains(m.Character)))
		{
			State = RunState.Complete;
			result = true;
		}
		return result;
	}

	public bool Abandon(long actor)
	{
		bool flag = actor != Leader || !Online(actor);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Countdown || state == RunState.Suspended) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool LeaveCamp(long actor, DateTimeOffset now)
	{
		bool flag = !Online(actor);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Countdown || state == RunState.Suspended || state == RunState.Result) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		bool num = State == RunState.Countdown;
		members[actor] = members[actor]with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true
		};
		Tick(now);
		if (num)
		{
			State = RunState.Abandoned;
		}
		return true;
	}

	public bool ResultReady(DateTimeOffset now)
	{
		if (State == RunState.Succeeded)
		{
			return MovieReady(now);
		}
		return false;
	}

	public bool FreezeDraw(byte[] draw)
	{
		if (State != RunState.Succeeded || draw.Length == 0)
		{
			return false;
		}
		if (rewardDraw.Length != 0)
		{
			return ((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)draw);
		}
		rewardDraw = draw.ToArray();
		return true;
	}

	public bool CommitReward(byte[] value, DateTimeOffset now)
	{
		if (!ResultReady(now) || rewardDraw.Length == 0 || value.Length == 0)
		{
			return false;
		}
		frozenReward = value.ToArray();
		State = RunState.Result;
		return true;
	}

	public bool Acknowledge(long actor)
	{
		if (State != RunState.Result || !Online(actor) || !acknowledgements.Add(actor))
		{
			return false;
		}
		if (members.Values.Where((Member m) => !m.Expired).All((Member m) => acknowledgements.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
		return true;
	}

	private static void ValidateRoster(long leader, IReadOnlyList<Member> roster)
	{
		int count = roster.Count;
		bool flag = ((count < 1 || count > 4) ? true : false);
		if (flag || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account <= 0 || m.Character <= 0 || m.Connection < 0 || m.Seat > 3 || m.LifeGeneration < 0 || (m.Dead && m.LifeGeneration == 0) || (m.Expired && m.Connection != 0L) || !m.DisconnectedAt.HasValue != m.Connection > 0) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count || (from m in roster
			where m.Connection > 0
			group m by m.Connection).Any((IGrouping<long, Member> g) => g.Count() != 1))
		{
			throw Bad("roster ownership");
		}
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Invalid laboratory run: " + message);
	}

	public void AddGroundDrops(PvfMeisterCatalog.Cell cell, int slot, IReadOnlyList<GroundDrop> drops)
	{
		if (phases[Phase].Profile.DisableDrop || !deaths.Contains(new Death(Phase, cell, slot)) || drops.Any((GroundDrop d) => d.Phase != Phase || d.Cell != cell || d.MonsterSlot != slot || d.PickedSlot.HasValue) || groundDrops.Any((GroundDrop d) => d.Phase == Phase && d.Cell == cell && d.MonsterSlot == slot))
		{
			throw Bad("loot does not belong to an eligible new scene death");
		}
		ValidateGround(groundDrops.Concat(drops).ToArray());
		groundDrops.AddRange(drops.Select(CopyGround));
	}

	public bool PickGround(long character, long attempt, uint key, short slot, DateTimeOffset now)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Attempt != attempt || !Online(character) || members[character].Dead || (State == RunState.Fighting && Deadline <= now) || rewardDraw.Length != 0 || slot < 0)
		{
			return false;
		}
		int num = groundDrops.FindIndex((GroundDrop d) => d.Key == key && d.Character == character && d.Phase == Phase && d.Cell == Position && !d.PickedSlot.HasValue);
		if (num < 0)
		{
			return false;
		}
		groundDrops[num] = groundDrops[num]with
		{
			PickedSlot = slot
		};
		return true;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops)
	{
		if (drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || drops.Any(delegate(GroundDrop d)
		{
			if (d.Key != 0 && members.ContainsKey(d.Character) && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && deaths.Contains(new Death(d.Phase, d.Cell, d.MonsterSlot)) && !phases[d.Phase].Profile.DisableDrop && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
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
			throw Bad("ground loot");
		}
	}

	private static GroundDrop CopyGround(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}
}
