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

public sealed class CastleRun
{
	public sealed record Checkpoint(int Version, Guid Id, string RulesHash, PvfCastleProfile Profile, long Leader, RunState State, DateTimeOffset ReadyAt, DateTimeOffset? StartedAt, DateTimeOffset? Deadline, DateTimeOffset? FinishedAt, DateTimeOffset? ReentryAt, long Attempt, int Retreats, Member[] Members, Death[] Deaths, CastleExploration.Checkpoint Exploration, long[] MovieFinished, long[] Participants, long[] Acknowledgements, byte[] RewardDraw, byte[] FrozenReward)
	{
		public RecruitmentState? Recruitment { get; init; }

		public GroundDrop[] Ground { get; init; } = Array.Empty<GroundDrop>();
	}

	public enum RunState
	{
		Countdown,
		Fighting,
		Suspended,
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

	public sealed record Death(PvfCastleCatalog.Cell Cell, int Slot);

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

	public sealed record GroundDrop(long Character, uint Key, PvfCastleCatalog.Cell Cell, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfCastleCatalog rules;

	private readonly PvfCastleProfile profile;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<Death> deaths = new HashSet<Death>();

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private byte[] frozenReward = Array.Empty<byte>();

	private CastleExploration exploration;

	private RecruitmentState? recruitment;

	private readonly List<GroundDrop> groundDrops = new List<GroundDrop>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash { get; }

	public long Leader { get; private set; }

	public byte Difficulty => profile.Profile.Difficulty;

	public RunState State { get; private set; }

	public DateTimeOffset ReadyAt { get; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? Deadline { get; private set; }

	public DateTimeOffset? FinishedAt { get; private set; }

	public DateTimeOffset? ReentryAt { get; private set; }

	public long Attempt { get; private set; }

	public int Retreats { get; private set; }

	public PvfCastleCatalog.Cell Position => exploration.Position;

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
			if ((uint)(state - 5) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public PvfCastleProfile Profile => CopyProfile(profile);

	public CastleExploration.Checkpoint Exploration => exploration.Capture();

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

	public IReadOnlyList<GroundDrop> GroundDrops => groundDrops.Select(CopyGround).ToArray();

	public Checkpoint Capture()
	{
		return new Checkpoint(1, Id, RulesHash, Profile, Leader, State, ReadyAt, StartedAt, Deadline, FinishedAt, ReentryAt, Attempt, Retreats, Members.ToArray(), (from d in deaths
			orderby d.Cell.Y, d.Cell.X, d.Slot
			select d).ToArray(), Exploration, movieFinished.Order().ToArray(), participants.Order().ToArray(), acknowledgements.Order().ToArray(), RewardDraw, FrozenReward)
		{
			Recruitment = Recruitment,
			Ground = GroundDrops.ToArray()
		};
	}

	public static CastleRun Restore(PvfCastleCatalog rules, Checkpoint s, DateTimeOffset now, bool disconnect = true)
	{
		ValidateRoster(s.Leader, s.Members);
		CastleExploration board = CastleExploration.Restore(rules, s.Exploration);
		CastleRun run = new CastleRun(rules, s.Profile, s.Leader, s.Members.Select((Member m, int i) => new Member(m.Account, m.Character, i + 1, m.Seat)).ToArray(), s.ReadyAt.AddSeconds(-rules.StartSeconds), board);
		RunState state = s.State;
		bool flag = (uint)(state - 3) <= 2u;
		bool flag2 = flag;
		state = s.State;
		flag = (uint)(state - 4) <= 1u;
		bool flag3 = flag;
		if (s.Version != 1 || s.Id == Guid.Empty || s.RulesHash != run.RulesHash || !Enum.IsDefined(s.State) || s.Attempt < 0 || s.Retreats < 0 || !s.StartedAt.HasValue != !s.Deadline.HasValue || !s.StartedAt.HasValue != (s.Attempt == 0))
		{
			goto IL_02c0;
		}
		DateTimeOffset? startedAt = s.StartedAt;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			if (valueOrDefault < s.ReadyAt || s.Deadline != valueOrDefault.AddSeconds(rules.TimeLimit))
			{
				goto IL_02c0;
			}
		}
		int num = ((s.State == RunState.Countdown && (s.StartedAt.HasValue || run.Position != rules.Start || s.Deaths.Length != 0 || s.Exploration.Cleared.Length != 0)) ? 1 : 0);
		goto IL_02c1;
		IL_02c0:
		num = 1;
		goto IL_02c1;
		IL_02c1:
		flag = (byte)num != 0;
		if (!flag)
		{
			state = s.State;
			bool flag4 = ((state == RunState.Countdown || state == RunState.Abandoned) ? true : false);
			flag = !flag4 && !s.StartedAt.HasValue;
		}
		bool flag5 = flag || flag2 != s.FinishedAt.HasValue || (flag2 && (s.FinishedAt < s.StartedAt || s.FinishedAt >= s.Deadline || run.Position != rules.Boss));
		if (!flag5)
		{
			bool flag4 = s.ReentryAt.HasValue;
			if (flag4)
			{
				bool flag6 = s.Retreats == 0;
				if (!flag6)
				{
					state = s.State;
					bool flag7 = ((state == RunState.Suspended || state == RunState.Abandoned) ? true : false);
					flag6 = !flag7;
				}
				flag4 = flag6;
			}
			flag5 = flag4;
		}
		if (flag5 || flag3 != (s.FrozenReward.Length != 0) || (s.RewardDraw.Length != 0 && !flag2) || (flag3 && s.RewardDraw.Length == 0) || s.Deaths.Distinct().Count() != s.Deaths.Length || (s.Deaths.Length != 0 && s.Attempt == 0L) || s.Deaths.Any((Death d) => !rules.Maps.Any((PvfCastleCatalog.MapCell m) => m.Cell == d.Cell) || d.Slot < 0 || d.Slot >= run.Room(d.Cell).Map.Records.Length) || new long[3][] { s.MovieFinished, s.Participants, s.Acknowledgements }.Any((long[] ids) => ids.Distinct().Count() != ids.Length || ids.Any((long id) => !s.Members.Any((Member m) => m.Character == id))) || s.Participants.Length != 0 != flag2 || (s.Acknowledgements.Length != 0 && !flag3) || (s.MovieFinished.Length != 0 && !flag2) || s.Exploration.Held.Any((CastleExploration.Held h) => !s.Members.Any((Member m) => m.Character == h.Character)))
		{
			throw Bad("checkpoint progression");
		}
		RecruitmentState recruitmentState = s.Recruitment;
		flag5 = (object)recruitmentState != null;
		if (flag5)
		{
			byte capacity = recruitmentState.Options.Capacity;
			flag = ((capacity < 1 || capacity > 4) ? true : false);
			flag5 = flag || recruitmentState.Options.Capacity < s.Members.Length || recruitmentState.Options.SlotFilters.Length != 8 || recruitmentState.Options.NativeByte5 != run.Difficulty || recruitmentState.Options.Info != rules.Dungeon;
		}
		if (flag5)
		{
			throw Bad("recruitment");
		}
		run.deaths.UnionWith(s.Deaths);
		if (s.Exploration.Cleared.Any((PvfCastleCatalog.Cell c) => !run.RoomClear(c)) || flag2 != s.Deaths.Any((Death d) => d.Cell == rules.Boss && s.Profile.ClearMonsters.Contains(run.ActorMonster(d.Cell, d.Slot))))
		{
			throw Bad("checkpoint clear evidence");
		}
		run.ValidateGround(s.Ground);
		run.groundDrops.AddRange(s.Ground.Select(CopyGround));
		run.Id = s.Id;
		run.State = s.State;
		run.StartedAt = s.StartedAt;
		run.Deadline = s.Deadline;
		run.FinishedAt = s.FinishedAt;
		run.ReentryAt = s.ReentryAt;
		run.Attempt = s.Attempt;
		run.Retreats = s.Retreats;
		run.recruitment = s.Recruitment?.Copy();
		Member[] array = s.Members;
		foreach (Member member in array)
		{
			run.members[member.Character] = member;
		}
		run.movieFinished.UnionWith(s.MovieFinished);
		run.participants.UnionWith(s.Participants);
		run.acknowledgements.UnionWith(s.Acknowledgements);
		run.rewardDraw = s.RewardDraw.ToArray();
		run.frozenReward = s.FrozenReward.ToArray();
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

	public CastleRun(PvfCastleCatalog rules, PvfCastleProfile profile, long leader, IReadOnlyList<Member> roster, DateTimeOffset now, Random random)
		: this(rules, profile, leader, roster, now, new CastleExploration(rules, random))
	{
	}

	private CastleRun(PvfCastleCatalog rules, PvfCastleProfile source, long leader, IReadOnlyList<Member> roster, DateTimeOffset now, CastleExploration board)
	{
		this.rules = rules;
		profile = CopyProfile(source);
		exploration = board;
		ValidateRoster(leader, roster);
		if (roster.Any((Member m) => m.DisconnectedAt.HasValue || m.Expired || m.Dead || m.LifeGeneration != 0))
		{
			throw Bad("new roster has progression");
		}
		ValidateProfile();
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
		Leader = leader;
		ReadyAt = now.AddSeconds(rules.StartSeconds);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { rules.Fingerprint, profile }))).ToLowerInvariant();
	}

	private static PvfCastleProfile CopyProfile(PvfCastleProfile source)
	{
		return JsonSerializer.Deserialize<PvfCastleProfile>(JsonSerializer.SerializeToUtf8Bytes(source));
	}

	private void ValidateProfile()
	{
		if (profile.Profile.Id != rules.Dungeon || !rules.Difficulties.Contains(Difficulty) || profile.Start != rules.Start || profile.Boss != rules.Boss || profile.Profile.Rooms.Length != rules.Maps.Count || profile.Profile.Rooms.Select(Cell).Distinct().Count() != rules.Maps.Count || profile.Profile.Rooms.Any(delegate(QuestAdventureRoom r)
		{
			if (r.Layers.Length == 0)
			{
				PvfCastleCatalog.MapCell mapCell = rules.Maps.SingleOrDefault((PvfCastleCatalog.MapCell m) => m.Cell == Cell(r));
				if ((object)mapCell != null && mapCell.Choices.Contains(checked((int)r.Map.MapId)) && mapCell.Doors == r.Doors)
				{
					if (rules.RewardCells.Contains(Cell(r)))
					{
						if (r.Map.Records.Length == 1)
						{
							return Monster(r.Map.Records[0]) != rules.RewardMonster;
						}
						return true;
					}
					return false;
				}
			}
			return true;
		}) || profile.ClearMonsters.Length == 0 || profile.ClearMonsters.Distinct().Count() != profile.ClearMonsters.Length || profile.ClearMonsters.Any((uint m) => !Room(rules.Boss).Map.Records.Any((byte[] r) => Monster(r) == m)))
		{
			throw Bad("sampled room profile");
		}
	}

	public static PvfCastleCatalog.Cell Cell(QuestAdventureRoom room)
	{
		return new PvfCastleCatalog.Cell(room.Map.Prefix[0], room.Map.Prefix[1]);
	}

	private static uint Monster(byte[] row)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
	}

	private QuestAdventureRoom Room(PvfCastleCatalog.Cell cell)
	{
		return profile.Profile.Rooms.Single((QuestAdventureRoom r) => Cell(r) == cell);
	}

	private bool Online(long character)
	{
		if (members.TryGetValue(character, out Member value) && !value.Expired && value.Connection > 0)
		{
			return !value.DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool AllOnline()
	{
		if (members.Values.Any((Member m) => !m.Expired))
		{
			return members.Values.Where((Member m) => !m.Expired).All((Member m) => Online(m.Character));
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

	public bool HasAcknowledged(long actor)
	{
		return acknowledgements.Contains(actor);
	}

	public bool ActorAlive(PvfCastleCatalog.Cell cell, int slot)
	{
		QuestAdventureRoom questAdventureRoom = profile.Profile.Rooms.SingleOrDefault((QuestAdventureRoom r) => Cell(r) == cell);
		if ((object)questAdventureRoom != null && slot >= 0 && slot < questAdventureRoom.Map.Records.Length)
		{
			return !deaths.Contains(new Death(cell, slot));
		}
		return false;
	}

	public bool RoomClear(PvfCastleCatalog.Cell cell)
	{
		return Room(cell).Map.Records.Select((byte[] a, int slot) => (a: a, slot: slot)).All(((byte[] a, int slot) p) => Room(cell).NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(p.a.AsSpan(6))) || !ActorAlive(cell, p.slot));
	}

	public uint ActorMonster(PvfCastleCatalog.Cell cell, int slot)
	{
		return Monster(Room(cell).Map.Records[slot]);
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
		PrepareEmptyRoom();
		return true;
	}

	private void PrepareEmptyRoom()
	{
		if (RoomClear(Position))
		{
			exploration.CompleteRoom();
		}
	}

	public bool Move(long actor, long attempt, PvfCastleCatalog.Cell target, DateTimeOffset now, short x = -1, short y = -1, bool allowUncleared = false)
	{
		if (actor != Leader || !Live(actor, attempt, now) || (!RoomClear(Position) && !allowUncleared) || !exploration.Move(target, x, y, allowUncleared))
		{
			return false;
		}
		PrepareEmptyRoom();
		return true;
	}

	public bool Kill(long actor, long attempt, PvfCastleCatalog.Cell cell, int slot, uint monster, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || cell != Position || !ActorAlive(cell, slot) || ActorMonster(cell, slot) != monster)
		{
			return false;
		}
		deaths.Add(new Death(cell, slot));
		if (RoomClear(cell))
		{
			exploration.CompleteRoom();
		}
		if (cell == profile.Boss && profile.ClearMonsters.Contains(monster))
		{
			foreach (Member item in members.Values.Where((Member m) => Online(m.Character)))
			{
				participants.Add(item.Character);
			}
			FinishedAt = now;
			State = RunState.Succeeded;
		}
		return true;
	}

	public bool PickAttribute(long actor, long attempt, int attribute, DateTimeOffset now, out int previous)
	{
		previous = 0;
		if (Live(actor, attempt, now) && RoomClear(Position))
		{
			return exploration.Pick(actor, attribute, out previous);
		}
		return false;
	}

	public bool UseAttribute(long actor, long attempt, int attribute, DateTimeOffset now)
	{
		if (Live(actor, attempt, now))
		{
			return exploration.Use(actor, attribute);
		}
		return false;
	}

	public bool Retreat(long actor, long attempt, DateTimeOffset now)
	{
		if (actor != Leader || !Online(actor) || State != RunState.Fighting || attempt != Attempt || Deadline <= now)
		{
			return false;
		}
		ReentryAt = now.AddSeconds(rules.RetrySeconds[Math.Min(Retreats++, rules.RetrySeconds.Length - 1)]);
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
		bool flag = State == RunState.Countdown && members.Values.Any((Member m) => m.Expired);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 2u;
			flag = flag2 && (members.Values.All((Member m) => m.Expired) || Deadline <= now);
		}
		if (flag)
		{
			State = RunState.Abandoned;
			return true;
		}
		if (State == RunState.Result && members.Values.Where((Member m) => !m.Expired).All((Member m) => HasAcknowledged(m.Character)))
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
			bool flag2;
			switch (State)
			{
			case RunState.Countdown:
			case RunState.Suspended:
			case RunState.Result:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		members[actor] = members[actor]with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true
		};
		Tick(now);
		return true;
	}

	public bool MovieFinished(long actor)
	{
		if (State == RunState.Succeeded && Online(actor))
		{
			return movieFinished.Add(actor);
		}
		return false;
	}

	public bool ResultReady(DateTimeOffset now)
	{
		if (State == RunState.Succeeded)
		{
			DateTimeOffset? finishedAt = FinishedAt;
			if (finishedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = finishedAt.GetValueOrDefault();
				if (now >= valueOrDefault)
				{
					if (!(now >= valueOrDefault.AddSeconds(rules.MovieSeconds)))
					{
						return members.Values.Where((Member m) => !m.Expired).All((Member m) => movieFinished.Contains(m.Character));
					}
					return true;
				}
			}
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
		return new InvalidDataException("Invalid castle run: " + message);
	}

	public void AddGroundDrops(PvfCastleCatalog.Cell cell, int slot, IReadOnlyList<GroundDrop> drops)
	{
		if (profile.Profile.DisableDrop || !deaths.Contains(new Death(cell, slot)) || drops.Any((GroundDrop d) => d.Cell != cell || d.MonsterSlot != slot || d.PickedSlot.HasValue) || groundDrops.Any((GroundDrop d) => d.Cell == cell && d.MonsterSlot == slot))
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
		int num = groundDrops.FindIndex((GroundDrop d) => d.Key == key && d.Character == character && d.Cell == Position && !d.PickedSlot.HasValue);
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
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && deaths.Contains(new Death(d.Cell, d.MonsterSlot)) && !profile.Profile.DisableDrop && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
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
