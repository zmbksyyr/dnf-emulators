using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SemiraidRun
{
	public enum RunState
	{
		Ready,
		Running,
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

	public sealed record Checkpoint(Guid Id, string RulesHash, int Mode, long Leader, RunState State, Member[] Members, SemiraidBoard.Checkpoint Board, DateTimeOffset? StartedAt, DateTimeOffset? Deadline, DateTimeOffset? ReturnAt, DateTimeOffset? SucceededAt, long[] Participants, long[] MovieFinished, long[] Acknowledged, byte[] RewardDraw, byte[] RewardPlan)
	{
		public LegionRun.RecruitmentState? Recruitment { get; init; }

		public SemiraidEncounter.Checkpoint? Encounter { get; init; }

		public GroundDrop[] Ground { get; init; } = Array.Empty<GroundDrop>();
	}

	public sealed record GroundDrop(long Character, uint Key, long Attempt, int Dungeon, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfSemiraidCatalog catalog;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	private readonly HashSet<long> acknowledged = new HashSet<long>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private byte[] rewardPlan = Array.Empty<byte>();

	private LegionRun.RecruitmentState? recruitment;

	private readonly List<GroundDrop> groundDrops = new List<GroundDrop>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => catalog.Fingerprint;

	public PvfSemiraidCatalog.Family Family => catalog.Kind;

	public PvfSemiraidCatalog.Mode Mode { get; }

	public SemiraidBoard Board { get; private set; }

	public SemiraidEncounter? Encounter { get; private set; }

	public long Leader { get; private set; }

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

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? Deadline { get; private set; }

	public DateTimeOffset? ReturnAt { get; private set; }

	public DateTimeOffset? SucceededAt { get; private set; }

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlySet<long> Participants => participants.ToHashSet();

	public IReadOnlySet<long> Acknowledged => acknowledged.ToHashSet();

	public byte[] RewardDraw => rewardDraw.ToArray();

	public byte[] RewardPlan => rewardPlan.ToArray();

	public LegionRun.RecruitmentState? Recruitment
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

	public SemiraidRun(PvfSemiraidCatalog catalog, int mode, long leader, IReadOnlyList<Member> roster, Random random)
	{
		this.catalog = catalog;
		Mode = catalog.Modes[mode];
		Leader = leader;
		int capacity = ((catalog.Kind == PvfSemiraidCatalog.Family.Exile) ? Mode.PartyMemberCount : 4);
		if (roster.Count < 1 || roster.Count > capacity || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.Seat >= capacity || m.DisconnectedAt.HasValue || m.Expired) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count)
		{
			throw Bad("roster");
		}
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
		Board = new SemiraidBoard(catalog, mode, random);
	}

	private bool Online(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && !value.Expired && !value.DisconnectedAt.HasValue)
		{
			return value.Connection > 0;
		}
		return false;
	}

	public bool Owns(long account, long actor, long connection)
	{
		if (Online(actor) && members[actor].Account == account)
		{
			return members[actor].Connection == connection;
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

	public bool Start(long actor, DateTimeOffset now)
	{
		if (actor != Leader || State != RunState.Ready || !AllOnline())
		{
			return false;
		}
		StartedAt = now;
		Deadline = now.AddSeconds(Mode.Seconds);
		State = RunState.Running;
		return true;
	}

	public bool Enter(long actor, int dungeon, DateTimeOffset now)
	{
		Advance(now);
		if (actor != Leader || State != RunState.Running || !AllOnline() || ReturnAt > now || !Board.Enter(dungeon))
		{
			return false;
		}
		ReturnAt = null;
		Encounter = null;
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			members[member.Character] = member with
			{
				Dead = false
			};
		}
		return true;
	}

	private SemiraidEncounter.IndividualSeat IndividualOwner(Guid runId, PvfLegacyRaidScene scene)
	{
		bool final = Family == PvfSemiraidCatalog.Family.EvildomWar &&
			Mode.Dungeons.Any(d => d.Type == 1 && d.Id == scene.Profile.Id);
		if (!scene.IndividualMovement && !final)
			return null;
		// [SERVER_POLICY] The guide stores one independent cursor; a shared/multi-member run cannot borrow it.
		if (!final || !scene.IndividualMovement || Mode.PartyMemberCount != 1 || members.Count != 1 ||
			!members.TryGetValue(Leader, out Member member) || member.Character != Leader)
			throw Bad("individual roster");
		return new SemiraidEncounter.IndividualSeat(runId, member.Account, member.Character, Mode.Id, checked((int)scene.Profile.Id));
	}

	public bool Enter(long actor, int dungeon, PvfLegacyRaidScene scene, DateTimeOffset now)
	{
		SemiraidEncounter semiraidEncounter = SemiraidEncounter.ForRun(scene, IndividualOwner(Id, scene));
		if (semiraidEncounter.Dungeon != Board.Resolve(dungeon) || !Enter(actor, dungeon, now))
		{
			return false;
		}
		Encounter = semiraidEncounter;
		return true;
	}

	public bool Kill(long actor, long connection, long attempt, int room, int layer, int slot, uint monster, IReadOnlyCollection<long> actors, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Running || !Board.ActiveDungeon.HasValue || Board.Attempt != attempt || Encounter == null || !Online(actor) || members[actor].Connection != connection || members[actor].Dead || !actors.Contains(actor) || actors.Distinct().Count() != actors.Count || actors.Any((long a) => !Online(a)) || !Encounter.Kill(room, layer, slot, monster))
		{
			return false;
		}
		if (Encounter.Defeated && !Clear(actor, connection, Encounter.Dungeon, attempt, actors, now))
		{
			throw Bad("earned clear");
		}
		return true;
	}

	public bool Move(long actor, long connection, long attempt, int x, int y, bool nextLayer, DateTimeOffset now)
	{
		Advance(now);
		if (State == RunState.Running && Board.ActiveDungeon.HasValue && Board.Attempt == attempt && actor == Leader && Online(actor) && members[actor].Connection == connection && members.Values.Any((Member m) => Online(m.Character) && !m.Dead))
		{
			return Encounter?.Move(x, y, nextLayer) ?? false;
		}
		return false;
	}

	public bool Die(long actor, long connection, long attempt, int generation, ushort x, ushort y, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Running || !Board.ActiveDungeon.HasValue || Board.Attempt != attempt || !Online(actor) || members[actor].Connection != connection || members[actor].Dead || generation != members[actor].LifeGeneration + 1)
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

	public bool Revive(long actor, long connection, long attempt, int generation, DateTimeOffset now)
	{
		Advance(now);
		if (State == RunState.Running && Board.ActiveDungeon.HasValue && Board.Attempt == attempt && Online(actor) && members[actor].Connection == connection && members[actor].Dead && members[actor].LifeGeneration == generation)
		{
			SemiraidEncounter? encounter = Encounter;
			if (encounter == null || encounter.Current.CanRebirth != false)
			{
				members[actor] = members[actor]with
				{
					Dead = false
				};
				return true;
			}
		}
		return false;
	}

	public bool Clear(long actor, long connection, int dungeon, long attempt, IReadOnlyCollection<long> actors, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Running || !Online(actor) || members[actor].Connection != connection || !actors.Contains(actor) || actors.Count == 0 || actors.Distinct().Count() != actors.Count || actors.Any((long a) => !Online(a)) || (Encounter != null && (Encounter.Dungeon != dungeon || !Encounter.Defeated)) || !Board.Clear(dungeon, attempt))
		{
			return false;
		}
		participants.UnionWith(actors);
		ReturnAt = now.AddSeconds(catalog.ReturnSeconds);
		if (Board.Complete)
		{
			SucceededAt = now;
			State = RunState.Succeeded;
		}
		return true;
	}

	public bool Retreat(long actor, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Running || actor != Leader || !Online(actor) || !Board.Retreat(attempt))
		{
			return false;
		}
		ReturnAt = now.AddSeconds(catalog.ReturnSeconds);
		Encounter = null;
		return true;
	}

	public bool Disconnect(long actor, long connection, DateTimeOffset now)
	{
		if (Closed || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		members[actor] = members[actor]with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		return true;
	}

	public bool Reconnect(long account, long actor, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (Closed || connection <= 0 || !members.TryGetValue(actor, out Member value) || value.Account != account || value.Expired || (!value.DisconnectedAt.HasValue && value.Connection != connection) || members.Values.Any((Member n) => n.Character != actor && n.Connection == connection))
		{
			return false;
		}
		members[actor] = value with
		{
			Connection = connection,
			DisconnectedAt = null
		};
		return true;
	}

	public void Advance(DateTimeOffset now)
	{
		if (Closed)
		{
			return;
		}
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			if (!member.Expired)
			{
				DateTimeOffset? disconnectedAt = member.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(catalog.DisconnectSeconds))
				{
					members[member.Character] = member with
					{
						Connection = 0L,
						Expired = true
					};
				}
			}
		}
		if (members[Leader].Expired)
		{
			Member member2 = members.Values.FirstOrDefault((Member m) => !m.Expired);
			if ((object)member2 != null)
			{
				Leader = member2.Character;
			}
		}
		RunState state = State;
		bool flag = (uint)state <= 1u;
		if (flag && (members.Values.All((Member m) => m.Expired) || Deadline <= now))
		{
			if (Board.ActiveDungeon.HasValue)
			{
				Board.Retreat(Board.Attempt);
			}
			Encounter = null;
			State = RunState.Abandoned;
		}
		if (State == RunState.Result && members.Values.All((Member m) => m.Expired || acknowledged.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
	}

	public void FreezeDraw(byte[] draw)
	{
		if (State != RunState.Succeeded || draw.Length == 0)
		{
			throw Bad("reward draw timing");
		}
		if (rewardDraw.Length != 0 && !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)draw))
		{
			throw Bad("reward reroll");
		}
		rewardDraw = draw.ToArray();
	}

	public void CommitReward(byte[] plan)
	{
		if (State != RunState.Succeeded || rewardDraw.Length == 0 || plan.Length == 0)
		{
			throw Bad("reward commitment");
		}
		rewardPlan = plan.ToArray();
		State = RunState.Result;
	}

	public bool FinishMovie(long actor, long connection)
	{
		RunState state = State;
		bool flag = (uint)(state - 2) <= 1u;
		if (!flag || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		movieFinished.Add(actor);
		return true;
	}

	public bool MovieReady(long actor, DateTimeOffset now)
	{
		RunState state = State;
		if ((uint)(state - 3) <= 1u)
		{
			if (!movieFinished.Contains(actor))
			{
				DateTimeOffset? succeededAt = SucceededAt;
				if (!succeededAt.HasValue)
				{
					return false;
				}
				return succeededAt.GetValueOrDefault().AddSeconds(catalog.MovieSeconds) <= now;
			}
			return true;
		}
		return false;
	}

	public bool Acknowledge(long actor, long connection, DateTimeOffset now)
	{
		if (State != RunState.Result || !Online(actor) || members[actor].Connection != connection || !MovieReady(actor, now))
		{
			return false;
		}
		acknowledged.Add(actor);
		Advance(now);
		return true;
	}

	public bool Abandon(long actor)
	{
		RunState state = State;
		bool flag = (uint)state <= 1u;
		if (!flag || actor != Leader || !Online(actor))
		{
			return false;
		}
		if (Board.ActiveDungeon.HasValue)
		{
			Board.Retreat(Board.Attempt);
		}
		Encounter = null;
		State = RunState.Abandoned;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Mode.Id, Leader, State, Members.ToArray(), Board.Capture(), StartedAt, Deadline, ReturnAt, SucceededAt, participants.Order().ToArray(), movieFinished.Order().ToArray(), acknowledged.Order().ToArray(), RewardDraw, RewardPlan)
		{
			Recruitment = Recruitment,
			Encounter = Encounter?.Capture(),
			Ground = GroundDrops.ToArray()
		};
	}

	public static SemiraidRun Restore(PvfSemiraidCatalog catalog, Checkpoint s, DateTimeOffset now, bool disconnect = true)
	{
		Member[] roster = s.Members.Select((Member m, int i) => m with
		{
			Connection = i + 1,
			DisconnectedAt = null,
			Expired = false
		}).ToArray();
		SemiraidRun run = new SemiraidRun(catalog, s.Mode, s.Leader, roster, new Random(0));
		if (s.Id == Guid.Empty || s.RulesHash != catalog.Fingerprint || !Enum.IsDefined(s.State) || s.Board.Mode != s.Mode || s.Members.Any((Member m) => m.Connection < 0 || m.Connection == 0 != m.DisconnectedAt.HasValue || (m.Expired && m.Connection != 0L) || m.LifeGeneration < 0 || (m.Dead && m.LifeGeneration == 0)) || (from m in s.Members
			where m.Connection > 0
			select m.Connection).Distinct().Count() != s.Members.Count((Member m) => m.Connection > 0) || !s.StartedAt.HasValue != !s.Deadline.HasValue)
		{
			goto IL_025a;
		}
		DateTimeOffset? startedAt = s.StartedAt;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			if (s.Deadline != valueOrDefault.AddSeconds(run.Mode.Seconds))
			{
				goto IL_025a;
			}
		}
		int num = ((s.State == RunState.Ready && s.StartedAt.HasValue) ? 1 : 0);
		goto IL_025b;
		IL_0478:
		RunState state = s.State;
		bool flag = (uint)(state - 2) <= 2u;
		bool flag2 = flag;
		state = s.State;
		flag = (uint)(state - 3) <= 1u;
		bool flag3 = flag;
		if (flag2 != run.Board.Complete || flag2 != s.SucceededAt.HasValue || (flag2 && (s.Participants.Length == 0 || s.SucceededAt < s.StartedAt || s.SucceededAt >= s.Deadline)) || (!flag2 && (s.RewardDraw.Length != 0 || s.RewardPlan.Length != 0 || s.MovieFinished.Length != 0)) || flag3 != (s.RewardPlan.Length != 0) || (flag3 && s.RewardDraw.Length == 0) || (!flag3 && s.Acknowledged.Length != 0) || (s.State == RunState.Complete && s.Members.Any((Member m) => !m.Expired && !s.Acknowledged.Contains(m.Character))))
		{
			throw Bad("result checkpoint");
		}
		run.Id = s.Id;
		run.State = s.State;
		run.StartedAt = s.StartedAt;
		run.Deadline = s.Deadline;
		run.ReturnAt = s.ReturnAt;
		run.SucceededAt = s.SucceededAt;
		run.recruitment = s.Recruitment?.Copy();
		run.members.Clear();
		Member[] array = s.Members;
		foreach (Member member in array)
		{
			run.members.Add(member.Character, member);
		}
		run.participants.UnionWith(s.Participants);
		run.movieFinished.UnionWith(s.MovieFinished);
		run.acknowledged.UnionWith(s.Acknowledged);
		run.rewardDraw = s.RewardDraw.ToArray();
		run.rewardPlan = s.RewardPlan.ToArray();
		run.ValidateGround(s.Ground);
		run.groundDrops.AddRange(s.Ground.Select(CopyGround));
		if (disconnect && !run.Closed)
		{
			array = run.members.Values.ToArray();
			foreach (Member member2 in array)
			{
				if (!member2.Expired)
				{
					run.members[member2.Character] = member2 with
					{
						Connection = 0L,
						DisconnectedAt = (member2.DisconnectedAt ?? now)
					};
				}
			}
			if (run.Board.ActiveDungeon.HasValue)
			{
				run.Board.Retreat(run.Board.Attempt);
				run.Encounter = null;
			}
		}
		return run;
		IL_046d:
		throw Bad("encounter ownership");
		IL_025b:
		flag = (byte)num != 0;
		if (!flag)
		{
			state = s.State;
			bool flag4 = ((state == RunState.Ready || state == RunState.Abandoned) ? true : false);
			flag = !flag4 && !s.StartedAt.HasValue;
		}
		if (flag || (s.State == RunState.Ready && s.Board.Attempt != 0L) || (s.State != RunState.Running && s.Board.ActiveDungeon.HasValue) || (s.ReturnAt.HasValue && s.Board.Attempt == 0L) || new long[3][] { s.Participants, s.MovieFinished, s.Acknowledged }.Any((long[] a) => a.Distinct().Count() != a.Length || a.Any((long m) => !run.members.ContainsKey(m))))
		{
			throw Bad("checkpoint");
		}
		run.Board = SemiraidBoard.Restore(catalog, s.Board);
		bool num3;
		if ((object)s.Encounter != null)
		{
			run.Encounter = SemiraidEncounter.RestoreForRun(s.Encounter, run.IndividualOwner(s.Id, s.Encounter.Scene));
			if (s.Board.Attempt != 0L && catalog.Dungeons.Contains(run.Encounter.Dungeon))
			{
				int? activeDungeon = s.Board.ActiveDungeon;
				if (activeDungeon.HasValue)
				{
					int valueOrDefault2 = activeDungeon.GetValueOrDefault();
					if (run.Encounter.Dungeon == valueOrDefault2)
					{
						num3 = run.Encounter.Defeated;
						goto IL_046b;
					}
				}
				else if (run.Encounter.Defeated)
				{
					num3 = !run.Board.Nodes().Any((SemiraidBoard.Node n) => n.State == 2 && run.Board.Resolve(n.Dungeon) == run.Encounter.Dungeon);
					goto IL_046b;
				}
			}
			goto IL_046d;
		}
		goto IL_0478;
		IL_025a:
		num = 1;
		goto IL_025b;
		IL_046b:
		if (num3)
		{
			goto IL_046d;
		}
		goto IL_0478;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid semi-raid " + reason);
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		RunState state = State;
		bool flag = (uint)(state - 1) <= 1u;
		if (!flag || Encounter == null || Encounter.Scene.Profile.DisableDrop || !Encounter.Deaths.Contains(new SemiraidEncounter.Death(room, layer, slot)) || groundDrops.Any((GroundDrop d) => d.Attempt == Board.Attempt && d.Room == room && d.Layer == layer && d.MonsterSlot == slot) || drops.Any((GroundDrop d) => d.Attempt != Board.Attempt || d.Dungeon != Encounter.Dungeon || d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || !Online(d.Character)))
		{
			throw Bad("loot death/ownership");
		}
		ValidateGround(groundDrops.Concat(drops).ToArray());
		groundDrops.AddRange(drops.Select(CopyGround));
	}

	public bool PickGround(long actor, long connection, long attempt, uint key, short slot, DateTimeOffset now)
	{
		Advance(now);
		RunState state = State;
		bool flag = (uint)(state - 1) <= 1u;
		if (!flag || rewardDraw.Length != 0 || Encounter == null || Board.Attempt != attempt || !Online(actor) || members[actor].Connection != connection || members[actor].Dead || slot < 0)
		{
			return false;
		}
		int num = groundDrops.FindIndex((GroundDrop d) => d.Character == actor && d.Key == key && d.Attempt == attempt && d.Dungeon == Encounter.Dungeon && d.Room == Encounter.Room && d.Layer == Encounter.Layer && !d.PickedSlot.HasValue);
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
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && members.ContainsKey(d.Character) && d.Attempt > 0 && d.Attempt <= Board.Attempt && (Mode.Dungeons.Any((PvfSemiraidCatalog.Dungeon n) => n.Id == d.Dungeon) || d.Dungeon == Mode.HiddenDungeon) && d.Room >= 0 && d.Layer >= -1 && d.MonsterSlot >= 0 && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue && (BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(6)) != 0))
				{
					if (d.Attempt == Board.Attempt)
					{
						SemiraidEncounter encounter = Encounter;
						if (encounter != null)
						{
							if (encounter.Dungeon == d.Dungeon && !encounter.Scene.Profile.DisableDrop)
							{
								return !encounter.Deaths.Contains(new SemiraidEncounter.Death(d.Room, d.Layer, d.MonsterSlot));
							}
							return true;
						}
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw Bad("ground loot checkpoint");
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
