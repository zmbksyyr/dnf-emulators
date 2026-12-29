using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class AsrahanPreRun
{
	public sealed record Award(long Character, uint Recipe, int NativeFlag, Cn115ContentRewards.Draw[] Items);

	public sealed record Checkpoint(Guid Id, AsrahanPrePlan.Checkpoint Plan, GrowthPolicy? Growth, string Week, uint Seed, long Leader, RunState State, RunState? SuspendedState, long Attempt, Member[] Members, SemiraidEncounter.Checkpoint Encounter, DateTimeOffset? ReadyAt, DateTimeOffset? AdmittedAt, DateTimeOffset? Deadline, DateTimeOffset? SucceededAt, DateTimeOffset? ReturnAt, bool Published, int Beast, int GrowthAmount, int Retreats, int[] Defeated, long[] Eligible, Award[] Rewards, long[] Claims, long[] Exited)
	{
		public GroundDrop[] Ground { get; set; } = Array.Empty<GroundDrop>();

		public SemiraidEncounter.Death[] Rolled { get; set; } = Array.Empty<SemiraidEncounter.Death>();

		public EntryContext? Entry { get; set; }

		public VoteState? Vote { get; set; }

		public bool Refunded { get; set; }

		public long ActorAttempt { get; set; }

		public int ActorStart { get; set; }

		public int ActorNext { get; set; }

		public int[] CollectedOrbs { get; set; } = Array.Empty<int>();

		public Dictionary<long, int> HeldOrbs { get; set; } = new Dictionary<long, int>();
	}

	public enum RunState
	{
		Ready,
		Countdown,
		Selecting,
		Fighting,
		Retreated,
		Suspended,
		Succeeded,
		Complete,
		Abandoned
	}

	public sealed partial record Member(long Account, long Character, long Connection, byte Seat)
	{
		public DateTimeOffset? DisconnectedAt { get; set; }

		public bool Expired { get; set; }

		public bool Loaded { get; set; }

		public bool Dead { get; set; }

		public bool AutomaticRevive { get; set; }

		public int LifeGeneration { get; set; }

		public int Coins { get; set; }

		public int PotionsUsed { get; set; }

		public ushort X { get; set; }

		public ushort Y { get; set; }
	}

	public sealed record GrowthPolicy(int Named, int Harmony, int Maximum, string Source);

	public sealed record ReturnTown(long Character, uint Town, uint Area, ushort X, ushort Y);

	public sealed record EntryContext(byte Server, byte Channel, PartyCn115.CreateRequest Party, ReturnTown[] Returns);

	public sealed record GroundDrop(long Character, uint Key, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	public enum VoteResult
	{
		Pending,
		Accepted,
		Rejected,
		Expired,
		Cancelled
	}

	public sealed record VoteMember(long Account, long Character, long Connection, byte Seat, byte Choice);

	public sealed record VoteState(Guid Id, long Attempt, RunState Phase, int Kind, DateTimeOffset Deadline, VoteResult Result, VoteMember[] Members);

	private Award[] awards = Array.Empty<Award>();

	private readonly PvfAsrahanPreCatalog rules;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<int> defeated = new HashSet<int>();

	private readonly HashSet<int> memories = new HashSet<int>();

	private readonly List<int> defeatOrder = new List<int>();

	private readonly HashSet<long> eligible = new HashSet<long>();

	private readonly HashSet<long> claimed = new HashSet<long>();

	private readonly HashSet<long> exited = new HashSet<long>();

	private EntryContext? entry;

	private readonly List<GroundDrop> ground = new List<GroundDrop>();

	private readonly HashSet<SemiraidEncounter.Death> rolledDeaths = new HashSet<SemiraidEncounter.Death>();

	private VoteState? vote;

	private readonly HashSet<int> collectedOrbs = new HashSet<int>();

	private readonly Dictionary<long, int> heldOrbs = new Dictionary<long, int>();

	public Award[] FrozenRewards => Copy(awards);

	public bool RewardsFrozen => awards.Length != 0;

	public Guid Id { get; private set; } = Guid.NewGuid();

	public AsrahanPrePlan Plan { get; }

	public GrowthPolicy? Growth { get; }

	public string EntryWeek { get; }

	public uint Seed { get; }

	public long Leader { get; private set; }

	public RunState State { get; private set; }

	public RunState? SuspendedState { get; private set; }

	public long Attempt { get; private set; }

	public DateTimeOffset? ReadyAt { get; private set; }

	public DateTimeOffset? AdmittedAt { get; private set; }

	public DateTimeOffset? Deadline { get; private set; }

	public DateTimeOffset? SucceededAt { get; private set; }

	public DateTimeOffset? ReturnAt { get; private set; }

	public bool Published { get; private set; }

	public bool Refunded { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public int SelectedBeast { get; private set; }

	public int BeastProgress { get; private set; }

	public int Retreats { get; private set; }

	public int UsedCoins => members.Values.Sum((Member m) => m.Coins);

	public int CoinLimit => rules.CoinLimit + (memories.Contains(3) ? rules.BirthMemoryCoins : 0);

	public bool FinalUnlocked => memories.Contains(4);

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 7) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public SemiraidEncounter Encounter { get; private set; }

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlySet<int> Defeated => defeated.ToHashSet();

	public IReadOnlySet<int> Memories => memories.ToHashSet();

	public IReadOnlySet<long> Eligible => eligible.ToHashSet();

	public IReadOnlySet<long> Claims => claimed.ToHashSet();

	public IReadOnlySet<long> Exited => exited.ToHashSet();

	public EntryContext? Entry
	{
		get
		{
			if ((object)entry != null)
			{
				return Copy(entry);
			}
			return null;
		}
		init
		{
			entry = (((object)value == null) ? null : Copy(value));
		}
	}

	public IReadOnlyList<GroundDrop> GroundDrops => ground.Select(Copy).ToArray();

	public VoteState? Vote
	{
		get
		{
			if ((object)vote != null)
			{
				return Copy(vote);
			}
			return null;
		}
	}

	public void FreezeRewards(Award[] rewards)
	{
		if (State != RunState.Succeeded || RewardsFrozen)
		{
			throw Bad("reward freeze timing");
		}
		ValidateRewards(rewards);
		awards = Copy(rewards);
	}

	private void ValidateRewards(Award[] rewards)
	{
		if (rewards.Length != members.Count || !rewards.Select((Award r) => r.Character).ToHashSet().SetEquals(members.Keys) || rewards.Any((Award r) =>
		{
			if (!eligible.Contains(r.Character))
			{
				if (r.Recipe == 0 && r.NativeFlag == 0)
				{
					return r.Items.Length != 0;
				}
				return true;
			}
			return r.Items.Length == 0 || !rules.Rewards.Roots.Any((PvfDungeonSpecialRewardCatalog.Root root) => root.Recipe == r.Recipe && root.Kind == 0 && root.Difficulty == Plan.Mode && root.Subselector == 1 && root.NativeFlag == r.NativeFlag && root.Weight > 0);
		}))
		{
			throw Bad("reward eligibility/root");
		}
		for (int num = 0; num < rewards.Length; num++)
		{
			Cn115ContentRewards.Validate(rewards[num].Items);
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Plan.Capture(), Growth, EntryWeek, Seed, Leader, State, SuspendedState, Attempt, Members.ToArray(), Encounter.Capture(), ReadyAt, AdmittedAt, Deadline, SucceededAt, ReturnAt, Published, SelectedBeast, BeastProgress, Retreats, defeatOrder.ToArray(), eligible.Order().ToArray(), FrozenRewards, claimed.Order().ToArray(), exited.Order().ToArray())
		{
			Ground = GroundDrops.ToArray(),
			Rolled = (from d in rolledDeaths
				orderby d.Room, d.Layer, d.Slot
				select d).ToArray(),
			Entry = Entry,
			Vote = Vote,
			Refunded = Refunded,
			ActorAttempt = ActorAttempt,
			ActorStart = ActorStart,
			ActorNext = ActorNext,
			CollectedOrbs = collectedOrbs.Order().ToArray(),
			HeldOrbs = new Dictionary<long, int>(heldOrbs)
		};
	}

	public static AsrahanPreRun Restore(PvfAsrahanPreCatalog rules, PvfLegacyRaidScene scene, Checkpoint s, DateTimeOffset now, bool disconnect = true)
	{
		AsrahanPrePlan asrahanPrePlan = AsrahanPrePlan.Restore(rules, s.Plan);
		Member[] roster = s.Members.Select((Member m, int i) => new Member(m.Account, m.Character, i + 1, m.Seat)).ToArray();
		AsrahanPreRun run = new AsrahanPreRun(rules, asrahanPrePlan, scene, s.Leader, roster, s.Week, s.Seed, s.Growth)
		{
			Entry = s.Entry
		};
		run.ValidateEntry();
		bool flag = s.Id == Guid.Empty || !Enum.IsDefined(s.State) || s.Attempt < 0 || s.Retreats < 0 || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(scene).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(s.Encounter.Scene));
		bool flag2;
		bool flag3;
		bool flag4;
		if (!flag)
		{
			RunState? suspendedState = s.SuspendedState;
			RunState valueOrDefault = default;
			int num;
			if (suspendedState.HasValue)
			{
				valueOrDefault = suspendedState.GetValueOrDefault();
				num = 1;
			}
			else
			{
				num = 0;
			}
			flag2 = (byte)num != 0;
			if (flag2)
			{
				flag3 = s.State != RunState.Suspended || !Enum.IsDefined(valueOrDefault);
				if (!flag3)
				{
					flag4 = (uint)(valueOrDefault - 5) <= 3u;
					flag3 = flag4;
				}
				flag2 = flag3;
			}
			flag = flag2;
		}
		if (flag || (s.State == RunState.Suspended && !s.SuspendedState.HasValue) || s.Members.Any((Member m) => m.Connection < 0 || (m.VoluntaryDeparture && !m.Expired) || m.Connection == 0 != m.DisconnectedAt.HasValue || (m.Expired && m.Connection != 0L) || (m.Loaded && (m.Connection == 0L || m.Expired || !s.Published)) || m.LifeGeneration < 0 || m.PotionsUsed < 0 || m.Coins < 0 || m.Coins > m.LifeGeneration || (m.Dead && m.LifeGeneration == 0) || (m.AutomaticRevive && (m.Dead || m.LifeGeneration == 0 || m.Coins >= m.LifeGeneration))) || (from m in s.Members
			where m.Connection != 0
			select m.Connection).Distinct().Count() != s.Members.Count((Member m) => m.Connection != 0) || new long[3][] { s.Eligible, s.Claims, s.Exited }.Any((long[] list) => list.Distinct().Count() != list.Length || list.Any((long m) => !run.members.ContainsKey(m))) || s.Defeated.Length != s.Defeated.Distinct().Count() || s.Defeated.Any((int b) => !rules.Bosses.ContainsKey(b)))
		{
			throw Bad("checkpoint identities");
		}
		run.Encounter = SemiraidEncounter.Restore(s.Encounter);
		HashSet<int> hashSet = new HashSet<int>();
		foreach (AsrahanPrePlan.Encounter encounter in asrahanPrePlan.Encounters)
		{
			int num2 = Array.FindIndex(scene.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == encounter.Map);
			byte[][] records = scene.Profile.Rooms[num2].Map.Records;
			if (records.Length != 1 || BinaryPrimitives.ReadUInt32LittleEndian(records[0].AsSpan(8)) != encounter.Monster)
			{
				throw Bad("checkpoint boss scene");
			}
			if (run.Encounter.Deaths.Contains(new SemiraidEncounter.Death(num2, -1, 0)))
			{
				hashSet.Add(encounter.Boss);
			}
		}
		if (!hashSet.SetEquals(s.Defeated))
		{
			throw Bad("checkpoint boss deaths");
		}
		int num3 = 0;
		int[] array = s.Defeated;
		RunState state;
		checked
		{
			foreach (int id in array)
			{
				AsrahanPrePlan.Encounter encounter2 = asrahanPrePlan.Encounters.Single((AsrahanPrePlan.Encounter e) => e.Boss == id);
				if (encounter2.Final)
				{
					if (id != s.Defeated[^1] || !run.memories.Contains(4))
					{
						throw Bad("checkpoint final prerequisites");
					}
					continue;
				}
				GrowthPolicy growth = s.Growth;
				if ((object)growth != null)
				{
					num3 = (int)Math.Min(growth.Maximum, unchecked((long)num3) + unchecked((long)(run.memories.Contains(2) ? growth.Harmony : growth.Named)));
				}
				run.memories.Add(encounter2.Memory);
			}
			state = s.State;
		}
		flag = (uint)(state - 6) <= 1u;
		bool flag5 = flag;
		bool hasValue = s.AdmittedAt.HasValue;
		RunState runState = s.SuspendedState ?? s.State;
		flag = flag5 != s.SucceededAt.HasValue || flag5 != run.Encounter.Defeated || flag5 != (s.Eligible.Length != 0) || (flag5 && (!s.AdmittedAt.HasValue || s.SucceededAt < s.AdmittedAt || s.SucceededAt >= s.Deadline || !s.Published)) || hasValue != s.Deadline.HasValue || (hasValue && s.Deadline != s.AdmittedAt.Value.AddSeconds(rules.Times.Clear));
		if (!flag)
		{
			bool flag6 = (uint)runState <= 1u;
			flag = flag6 & hasValue;
		}
		flag2 = flag;
		if (!flag2)
		{
			bool flag6 = (uint)(runState - 2) <= 2u;
			flag2 = flag6 && !hasValue;
		}
		flag3 = flag2 || (runState == RunState.Ready && s.ReadyAt.HasValue) || (runState == RunState.Countdown && !s.ReadyAt.HasValue) || (hasValue && (!s.ReadyAt.HasValue || s.AdmittedAt < s.ReadyAt)) || (flag5 && !s.Eligible.ToHashSet().SetEquals(from m in s.Members
			where !m.Expired
			select m.Character));
		if (!flag3)
		{
			bool flag6 = (uint)runState <= 2u;
			flag3 = flag6 && (s.Published || s.Beast != 0);
		}
		flag4 = flag3 || (s.State == RunState.Suspended && s.Members.Any((Member m) => m.Loaded)) || (s.Beast != 0 && (!hasValue || !asrahanPrePlan.OfferedBeasts.Contains(s.Beast)));
		if (!flag4)
		{
			bool flag6 = (uint)(runState - 3) <= 1u;
			flag4 = flag6 && s.Beast == 0;
		}
		bool flag7 = flag4 || (s.Published && s.Beast == 0) || (s.Defeated.Length != 0 && !s.Published) || (!s.Published && (s.Encounter.Deaths.Length != 0 || s.Encounter.Room != 0 || s.Members.Any((Member m) => m.LifeGeneration != 0))) || s.GrowthAmount != num3 || s.Members.Sum((Member m) => m.Coins) > run.CoinLimit;
		if (!flag7)
		{
			bool flag6 = s.ReturnAt.HasValue;
			if (flag6)
			{
				bool flag8 = ((runState == RunState.Retreated || runState == RunState.Abandoned) ? true : false);
				flag6 = !flag8 || s.Retreats == 0;
			}
			flag7 = flag6;
		}
		if (flag7 || (runState == RunState.Retreated && !s.ReturnAt.HasValue) || (!flag5 && (s.Rewards.Length != 0 || s.Claims.Length != 0 || s.Exited.Length != 0)) || (s.Rewards.Length == 0 && s.Claims.Length != 0) || s.Claims.Any((long m) => !s.Eligible.Contains(m)) || s.Exited.Any((long m) => !s.Claims.Contains(m)) || (s.State == RunState.Complete && s.Members.Any((Member m) => !m.Expired && !s.Exited.Contains(m.Character))))
		{
			throw Bad("checkpoint progression");
		}
		run.members.Clear();
		Member[] array2 = s.Members;
		foreach (Member member in array2)
		{
			run.members.Add(member.Character, member);
		}
		run.Id = s.Id;
		run.State = s.State;
		run.SuspendedState = s.SuspendedState;
		run.Attempt = s.Attempt;
		if ((s.Refunded && (s.State != RunState.Abandoned || !s.AdmittedAt.HasValue || s.Published)) || s.ActorAttempt < 0 || s.ActorAttempt > s.Attempt || (s.ActorAttempt == 0L && (s.ActorStart != 0 || s.ActorNext != 0)) || (s.ActorAttempt > 0 && (s.ActorStart <= run.Members.Max((Member m) => m.Character) || s.ActorNext > 65536 || s.ActorNext != s.ActorStart + scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length))) || (s.Members.Any((Member m) => m.Loaded) && s.ActorAttempt != s.Attempt) || (s.Published && s.ActorAttempt == 0L))
		{
			throw Bad("actor/refund checkpoint");
		}
		run.Refunded = s.Refunded;
		run.ActorAttempt = s.ActorAttempt;
		run.ActorStart = s.ActorStart;
		run.ActorNext = s.ActorNext;
		run.ReadyAt = s.ReadyAt;
		run.AdmittedAt = s.AdmittedAt;
		run.Deadline = s.Deadline;
		run.SucceededAt = s.SucceededAt;
		run.ReturnAt = s.ReturnAt;
		run.Published = s.Published;
		run.SelectedBeast = s.Beast;
		run.BeastProgress = s.GrowthAmount;
		run.Retreats = s.Retreats;
		run.defeated.UnionWith(s.Defeated);
		run.defeatOrder.AddRange(s.Defeated);
		run.eligible.UnionWith(s.Eligible);
		run.RestoreOrbs(s.CollectedOrbs, s.HeldOrbs);
		run.ValidateGround(s.Ground, s.Rolled);
		run.ground.AddRange(s.Ground.Select(Copy));
		run.rolledDeaths.UnionWith(s.Rolled);
		if (s.Rewards.Length != 0)
		{
			run.ValidateRewards(s.Rewards);
		}
		run.awards = Copy(s.Rewards);
		run.claimed.UnionWith(s.Claims);
		run.exited.UnionWith(s.Exited);
		run.RestoreVote(s.Vote);
		if (disconnect && !run.Closed)
		{
			array2 = run.members.Values.ToArray();
			foreach (Member member2 in array2)
			{
				if (!member2.Expired && !run.exited.Contains(member2.Character))
				{
					run.members[member2.Character] = member2 with
					{
						Connection = 0L,
						DisconnectedAt = (member2.DisconnectedAt ?? now),
						Loaded = false
					};
				}
			}
			state = run.State;
			if ((uint)(state - 5) > 1u)
			{
				run.SuspendedState = run.State;
				run.State = RunState.Suspended;
				run.Attempt++;
			}
			else if (run.State == RunState.Succeeded)
			{
				run.Attempt++;
			}
			run.ClearLoads();
			run.AdvanceVote(now);
		}
		return run;
	}

	private static T Copy<T>(T value)
	{
		return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value));
	}

	public AsrahanPreRun(PvfAsrahanPreCatalog rules, AsrahanPrePlan plan, PvfLegacyRaidScene scene, long leader, IReadOnlyList<Member> roster, string week, uint seed, GrowthPolicy? growth = null)
	{
		this.rules = rules;
		Plan = AsrahanPrePlan.Restore(rules, plan.Capture());
		Growth = growth;
		Leader = leader;
		EntryWeek = week;
		Seed = seed;
		bool flag = !DateOnly.TryParseExact(week, "yyyy-MM-dd", out var _) || roster.Count < 1 || roster.Count > rules.Members || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.Seat >= rules.Members || m.Dead || m.Expired || m.Loaded || m.DisconnectedAt.HasValue || m.LifeGeneration != 0 || m.Coins != 0 || m.PotionsUsed != 0) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count || scene.Profile.Id != rules.Dungeon || scene.Profile.Difficulty != plan.Mode || scene.Profile.Rooms.Length != plan.Maps.Count || scene.Profile.Rooms.Any((QuestAdventureRoom r) => !plan.Maps.TryGetValue(new PvfAsrahanPreCatalog.Position(r.Map.Prefix[0], r.Map.Prefix[1]), out var value) || r.Map.MapId != value) || scene.Profile.HuntMonster != plan.Encounters.Single((AsrahanPrePlan.Encounter e) => e.Final).Monster;
		if (!flag)
		{
			bool flag2 = (object)growth != null;
			if (flag2)
			{
				bool flag3 = growth.Named < 0 || growth.Harmony < 0;
				if (!flag3)
				{
					int maximum = growth.Maximum;
					flag3 = ((maximum < 1 || maximum > 200) ? true : false);
				}
				flag2 = flag3 || string.IsNullOrWhiteSpace(growth.Source);
			}
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("roster/scene/policy");
		}
		Encounter = new SemiraidEncounter(scene, requireClear: false, 0);
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
	}

	private bool Online(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && value.Connection > 0 && !value.DisconnectedAt.HasValue && !value.Expired)
		{
			return !exited.Contains(actor);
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

	private bool AllLoaded()
	{
		if (AllOnline())
		{
			return members.Values.Where((Member m) => !m.Expired).All((Member m) => m.Loaded);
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

	private bool Live(long actor, long connection, long attempt, DateTimeOffset now)
	{
		if (State == RunState.Fighting && AdmittedAt <= now)
		{
			DateTimeOffset? deadline = Deadline;
			DateTimeOffset dateTimeOffset = now;
			if (deadline.HasValue && deadline.GetValueOrDefault() > dateTimeOffset && Attempt == attempt && Online(actor))
			{
				return members[actor].Connection == connection;
			}
		}
		return false;
	}

	private void ClearLoads()
	{
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			members[member.Character] = member with
			{
				Loaded = false
			};
		}
		VoteState voteState = vote;
		bool flag;
		if ((object)voteState != null)
		{
			VoteResult result = voteState.Result;
			if ((uint)result <= 1u)
			{
				flag = true;
				goto IL_0060;
			}
		}
		flag = false;
		goto IL_0060;
		IL_0060:
		if (flag)
		{
			vote = voteState with
			{
				Result = VoteResult.Cancelled
			};
		}
	}

	public bool Begin(long actor, DateTimeOffset now)
	{
		if (State != RunState.Ready || actor != Leader || !AllOnline())
		{
			return false;
		}
		ReadyAt = now.AddSeconds(rules.Times.Start);
		State = RunState.Countdown;
		return true;
	}

	public bool Admit(long actor, DateTimeOffset now)
	{
		if (State != RunState.Countdown || actor != Leader || !AllOnline() || !ReadyAt.HasValue || ReadyAt > now)
		{
			return false;
		}
		AdmittedAt = now;
		Deadline = now.AddSeconds(rules.Times.Clear);
		State = RunState.Selecting;
		return true;
	}

	public bool Select(long actor, long connection, int beast, DateTimeOffset now)
	{
		if (State != RunState.Selecting || actor != Leader || !Online(actor) || members[actor].Connection != connection || !AllOnline() || AdmittedAt > now || Deadline <= now || !Plan.OfferedBeasts.Contains(beast))
		{
			return false;
		}
		SelectedBeast = beast;
		Attempt++;
		State = RunState.Fighting;
		ClearLoads();
		return true;
	}

	public bool Publish(long attempt)
	{
		if (State != RunState.Fighting || Attempt != attempt || ActorAttempt != attempt || !AllOnline())
		{
			return false;
		}
		Published = true;
		return true;
	}

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Members.Max((Member m) => m.Character) || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = checked(first + num);
		return true;
	}

	public bool Load(long actor, long connection, long attempt, DateTimeOffset now)
	{
		if (!Live(actor, connection, attempt, now) || !Published || ActorAttempt != attempt)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Loaded = true
		};
		return true;
	}

	public bool Kill(long actor, long connection, long attempt, int room, int slot, uint monster, DateTimeOffset now)
	{
		if (!Live(actor, connection, attempt, now) || !AllLoaded())
		{
			return false;
		}
		AsrahanPrePlan.Encounter encounter = Plan.Encounters.SingleOrDefault((AsrahanPrePlan.Encounter e) => e.Map == Encounter.Current.Map.MapId);
		if (((object)encounter != null && encounter.Final && !FinalUnlocked) || !Encounter.Kill(room, -1, slot, monster))
		{
			return false;
		}
		if ((object)encounter == null || encounter.Monster != monster)
		{
			return true;
		}
		if (!defeated.Add(encounter.Boss))
		{
			throw Bad("duplicate logical boss death");
		}
		defeatOrder.Add(encounter.Boss);
		checked
		{
			if (encounter.Final)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				AdvanceVote(now);
				eligible.UnionWith(from m in members.Values
					where !m.Expired
					select m.Character);
			}
			else
			{
				GrowthPolicy growth = Growth;
				if ((object)growth != null)
				{
					BeastProgress = (int)Math.Min(growth.Maximum, unchecked((long)BeastProgress) + unchecked((long)(memories.Contains(2) ? growth.Harmony : growth.Named)));
				}
				memories.Add(encounter.Memory);
				if (rules.ReviveMonsters.Contains((int)monster))
				{
					Member[] array = members.Values.Where((Member m) => !m.Expired && m.Dead).ToArray();
					foreach (Member member in array)
					{
						members[member.Character] = member with
						{
							Dead = false,
							AutomaticRevive = true
						};
					}
				}
			}
			return true;
		}
	}

	public bool Move(long actor, long connection, long attempt, int x, int y, DateTimeOffset now)
	{
		if (!Live(actor, connection, attempt, now) || actor != Leader || !AllLoaded() || !members.Values.Any((Member m) => Online(m.Character) && !m.Dead) || (new PvfAsrahanPreCatalog.Position(x, y) == rules.Final && !FinalUnlocked) || !Encounter.Move(x, y, nextLayer: false))
		{
			return false;
		}
		Attempt++;
		ClearLoads();
		return true;
	}

	public bool Die(long actor, long connection, long attempt, int generation, ushort x, ushort y, DateTimeOffset now)
	{
		if (!Live(actor, connection, attempt, now) || !members[actor].Loaded || members[actor].Dead || generation != members[actor].LifeGeneration + 1)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Dead = true,
			AutomaticRevive = false,
			LifeGeneration = generation,
			X = x,
			Y = y
		};
		return true;
	}

	public bool Revive(long actor, long connection, long attempt, int generation, DateTimeOffset now)
	{
		if (!Live(actor, connection, attempt, now) || !members[actor].Loaded || !members[actor].Dead || generation != members[actor].LifeGeneration || UsedCoins >= CoinLimit)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Dead = false,
			AutomaticRevive = false,
			Coins = checked(members[actor].Coins + 1)
		};
		return true;
	}

	public bool UsePotion(long actor, long connection, long attempt, int maximum, DateTimeOffset now)
	{
		if (maximum <= 0 || !Live(actor, connection, attempt, now) || !members[actor].Loaded || members[actor].Dead || members[actor].PotionsUsed >= maximum)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			PotionsUsed = checked(members[actor].PotionsUsed + 1)
		};
		return true;
	}

	public bool Retreat(long actor, long connection, DateTimeOffset now)
	{
		if (!Live(actor, connection, Attempt, now) || actor != Leader || !AllLoaded())
		{
			return false;
		}
		ReturnAt = now.AddSeconds(rules.Times.Retry[Math.Min(Retreats, rules.Times.Retry.Length - 1)]);
		Retreats++;
		Attempt++;
		State = RunState.Retreated;
		ClearLoads();
		return true;
	}

	public bool Reenter(long actor, DateTimeOffset now)
	{
		if (State != RunState.Retreated || actor != Leader || !AllOnline() || ReturnAt > now || Deadline <= now)
		{
			return false;
		}
		SemiraidEncounter.Checkpoint checkpoint = Encounter.Capture();
		Encounter = SemiraidEncounter.Restore(checkpoint with
		{
			Room = 0
		});
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			members[member.Character] = member with
			{
				Dead = false,
				AutomaticRevive = false,
				Loaded = false,
				PotionsUsed = 0
			};
		}
		ReturnAt = null;
		Attempt++;
		State = RunState.Fighting;
		return true;
	}

	public bool Disconnect(long actor, long connection, DateTimeOffset now)
	{
		if (Closed || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Loaded = false
		};
		if (State != RunState.Suspended && State != RunState.Succeeded)
		{
			SuspendedState = State;
			State = RunState.Suspended;
			Attempt++;
			ClearLoads();
		}
		AdvanceVote(now);
		return true;
	}

	public bool Reconnect(long account, long actor, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (Closed || connection <= 0 || !members.TryGetValue(actor, out Member value) || value.Account != account || value.Expired || exited.Contains(actor) || (value.Connection != 0L && value.Connection != connection) || members.Values.Any((Member v) => v.Character != actor && v.Connection == connection))
		{
			return false;
		}
		members[actor] = value with
		{
			Connection = connection,
			DisconnectedAt = null,
			Loaded = false
		};
		return true;
	}

	public bool Resume(long actor, DateTimeOffset now)
	{
		Advance(now);
		if (State == RunState.Suspended)
		{
			RunState? suspendedState = SuspendedState;
			if (suspendedState.HasValue)
			{
				RunState valueOrDefault = suspendedState.GetValueOrDefault();
				if (actor == Leader && AllOnline())
				{
					State = valueOrDefault;
					SuspendedState = null;
					Attempt++;
					ClearLoads();
					return true;
				}
			}
		}
		return false;
	}

	public void Advance(DateTimeOffset now)
	{
		AdvanceVote(now);
		if (Closed || State == RunState.Succeeded)
		{
			return;
		}
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			if (!member.Expired)
			{
				DateTimeOffset? disconnectedAt = member.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(rules.Times.Disconnect))
				{
					members[member.Character] = member with
					{
						Expired = true
					};
				}
			}
		}
		if (members.Values.All((Member m) => m.Expired) || Deadline <= now)
		{
			State = RunState.Abandoned;
			SuspendedState = null;
			ClearLoads();
		}
		else if (members[Leader].Expired)
		{
			Leader = Members.First((Member m) => !m.Expired).Character;
		}
	}

	public bool Abandon(long actor)
	{
		if (actor != Leader || !Online(actor) || Closed || State == RunState.Succeeded)
		{
			return false;
		}
		State = RunState.Abandoned;
		SuspendedState = null;
		ClearLoads();
		VoteState voteState = vote;
		bool flag;
		if ((object)voteState != null)
		{
			VoteResult result = voteState.Result;
			if ((uint)result <= 1u)
			{
				flag = true;
				goto IL_005c;
			}
		}
		flag = false;
		goto IL_005c;
		IL_005c:
		if (flag)
		{
			vote = voteState with
			{
				Result = VoteResult.Cancelled
			};
		}
		return true;
	}

	public bool CancelRecruitment(long actor, long connection)
	{
		RunState state = State;
		bool flag = (uint)state <= 1u;
		if (!flag || AdmittedAt.HasValue || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		State = RunState.Abandoned;
		SuspendedState = null;
		ClearLoads();
		return true;
	}

	public bool Claim(long actor)
	{
		if (State == RunState.Succeeded && RewardsFrozen && eligible.Contains(actor))
		{
			return claimed.Add(actor);
		}
		return false;
	}

	internal void RecordUnpublishedRefund()
	{
		if (State != RunState.Abandoned || !AdmittedAt.HasValue || Published || Refunded)
		{
			throw Bad("unpublished refund");
		}
		Refunded = true;
	}

	public bool Exit(long actor)
	{
		if (State != RunState.Succeeded || !claimed.Contains(actor) || !exited.Add(actor))
		{
			return false;
		}
		if (members.Values.All((Member m) => m.Expired || exited.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
		else if (Leader == actor)
		{
			Leader = Members.First((Member m) => !m.Expired && !exited.Contains(m.Character)).Character;
		}
		return true;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Asrahan Pre run: " + detail);
	}

	private void ValidateEntry()
	{
		EntryContext e = entry;
		if ((object)e != null)
		{
			bool flag = e.Server == 0 || e.Channel == 0 || e.Party.Mode != 21 || e.Party.ModeValue != Plan.Mode;
			if (!flag)
			{
				byte capacity = e.Party.Capacity;
				bool flag2 = ((capacity < 1 || capacity > 4) ? true : false);
				flag = flag2;
			}
			if (flag || members.Count > e.Party.Capacity || members.Values.Any((Member m) => m.Seat >= e.Party.Capacity) || e.Party.SlotFilters.Length != 8 || e.Returns.Length != members.Count || !e.Returns.Select((ReturnTown r) => r.Character).ToHashSet().SetEquals(members.Keys) || e.Returns.Any((ReturnTown r) => r.Town == 0 || r.Area == 255))
			{
				throw Bad("entry channel/party/return ownership");
			}
			PartyCn115.ParseCreate(PartyCn115.EncodeCreate(e.Party));
		}
	}

	public bool LootRolled(int room, int layer, int slot)
	{
		return rolledDeaths.Contains(new SemiraidEncounter.Death(room, layer, slot));
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		SemiraidEncounter.Death death = new SemiraidEncounter.Death(room, layer, slot);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Encounter.Scene.Profile.DisableDrop || room != Encounter.Room || layer != Encounter.Layer || !Encounter.Deaths.Contains(death) || rolledDeaths.Contains(death) || drops.Any((GroundDrop d) => d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || !Online(d.Character)))
		{
			throw Bad("loot death/owner");
		}
		ValidateGround(ground.Concat(drops).ToArray(), rolledDeaths.Append(death).ToArray());
		rolledDeaths.Add(death);
		ground.AddRange(drops.Select(Copy));
	}

	public bool PickGround(long actor, long connection, long attempt, uint key, short slot)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Attempt != attempt || !Online(actor) || members[actor].Connection != connection || (members[actor].Dead && State != RunState.Succeeded) || slot < 0)
		{
			return false;
		}
		int num = ground.FindIndex((GroundDrop d) => d.Character == actor && d.Key == key && d.Room == Encounter.Room && d.Layer == Encounter.Layer && !d.PickedSlot.HasValue);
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

	private void ValidateGround(IReadOnlyList<GroundDrop> drops, IReadOnlyList<SemiraidEncounter.Death> rolled)
	{
		if (drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || rolled.Distinct().Count() != rolled.Count || rolled.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d)) || ((drops.Count > 0 || rolled.Count > 0) && Encounter.Scene.Profile.DisableDrop) || drops.Any((GroundDrop d) =>
		{
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && members.ContainsKey(d.Character) && rolled.Contains(new SemiraidEncounter.Death(d.Room, d.Layer, d.MonsterSlot)) && d.Core.Length == 212)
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

	public bool OpenVote(long actor, long connection, int kind, DateTimeOffset now, int localWaitSeconds)
	{
		bool flag = localWaitSeconds <= 0;
		bool flag2;
		if (!flag)
		{
			flag2 = (uint)kind <= 1u;
			flag = !flag2;
		}
		bool flag3 = flag || !Online(actor) || members[actor].Connection != connection || !AllOnline();
		if (!flag3)
		{
			VoteState voteState = vote;
			if ((object)voteState != null)
			{
				VoteResult result = voteState.Result;
				if ((uint)result <= 1u)
				{
					flag2 = true;
					goto IL_0087;
				}
			}
			flag2 = false;
			goto IL_0087;
		}
		goto IL_008a;
		IL_0087:
		flag3 = flag2;
		goto IL_008a;
		IL_008a:
		bool flag4 = flag3;
		if (!flag4)
		{
			flag2 = kind == 0;
			if (flag2)
			{
				bool flag5 = actor != Leader;
				if (!flag5)
				{
					RunState state = State;
					bool flag6 = ((state == RunState.Ready || state == RunState.Retreated) ? true : false);
					flag5 = !flag6;
				}
				flag2 = flag5;
			}
			flag4 = flag2;
		}
		bool flag7 = flag4;
		if (!flag7)
		{
			flag2 = kind == 1;
			if (flag2)
			{
				RunState state = State;
				bool flag5 = (uint)(state - 2) <= 2u;
				flag2 = !flag5;
			}
			flag7 = flag2;
		}
		if (flag7)
		{
			return false;
		}
		vote = new VoteState(Guid.NewGuid(), Attempt, State, kind, now.AddSeconds(localWaitSeconds), VoteResult.Pending, (from m in Members
			where !m.Expired
			select new VoteMember(m.Account, m.Character, m.Connection, m.Seat, (m.Character == actor) ? ((byte)1) : ((byte)0))).ToArray());
		ResolveVote();
		return true;
	}

	public bool ChooseVote(long account, long actor, long connection, int kind, bool agree, DateTimeOffset now)
	{
		AdvanceVote(now);
		VoteState voteState = vote;
		if ((object)voteState == null || voteState.Result != VoteResult.Pending || voteState.Kind != kind || voteState.Attempt != Attempt || voteState.Phase != State || !Owns(account, actor, connection) || !AllOnline())
		{
			return false;
		}
		int num = Array.FindIndex(voteState.Members, (VoteMember m) => m.Account == account && m.Character == actor && m.Connection == connection && m.Choice == 0);
		if (num < 0)
		{
			return false;
		}
		VoteMember[] array = voteState.Members.ToArray();
		array[num] = array[num] with
		{
			Choice = (byte)(agree ? 1 : 2)
		};
		vote = voteState with
		{
			Members = array
		};
		ResolveVote();
		return true;
	}

	private void ResolveVote()
	{
		VoteState voteState = vote;
		if ((object)voteState != null && voteState.Result == VoteResult.Pending)
		{
			vote = voteState with
			{
				Result = (voteState.Members.Any((VoteMember m) => m.Choice == 2) ? VoteResult.Rejected : (voteState.Members.All((VoteMember m) => m.Choice == 1) ? VoteResult.Accepted : VoteResult.Pending))
			};
		}
	}

	private void AdvanceVote(DateTimeOffset now)
	{
		VoteState voteState = vote;
		bool flag;
		if ((object)voteState != null)
		{
			VoteResult result = voteState.Result;
			if ((uint)result <= 1u)
			{
				flag = true;
				goto IL_001b;
			}
		}
		flag = false;
		goto IL_001b;
		IL_001b:
		if (flag)
		{
			if (voteState.Attempt != Attempt || voteState.Phase != State || !AllOnline() || voteState.Members.Any((VoteMember m) => !Owns(m.Account, m.Character, m.Connection)))
			{
				vote = voteState with
				{
					Result = VoteResult.Cancelled
				};
			}
			else if (voteState.Result == VoteResult.Pending && now >= voteState.Deadline)
			{
				vote = voteState with
				{
					Result = VoteResult.Expired
				};
			}
		}
	}

	public bool ApplyVote(DateTimeOffset now)
	{
		AdvanceVote(now);
		VoteState voteState = vote;
		if ((object)voteState == null || voteState.Result != VoteResult.Accepted || voteState.Attempt != Attempt || voteState.Phase != State)
		{
			return false;
		}
		bool flag;
		if (voteState.Kind == 1)
		{
			flag = Abandon(Leader);
		}
		else
		{
			flag = ((State == RunState.Ready) ? Begin(Leader, now) : Reenter(Leader, now));
		}
		if (flag)
		{
			vote = null;
		}
		return flag;
	}

	private void RestoreVote(VoteState? saved)
	{
		if ((object)saved == null)
		{
			return;
		}
		bool flag = saved.Id == Guid.Empty || saved.Attempt < 0 || saved.Attempt > Attempt;
		if (!flag)
		{
			int kind = saved.Kind;
			bool flag2 = (uint)kind <= 1u;
			flag = !flag2;
		}
		bool flag3 = flag || !Enum.IsDefined(saved.Result);
		if (!flag3)
		{
			int kind = saved.Members.Length;
			bool flag2 = ((kind < 1 || kind > 4) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3 || saved.Members.Select((VoteMember m) => m.Character).Distinct().Count() != saved.Members.Length || saved.Members.Any((VoteMember m) => m.Choice > 2 || m.Connection <= 0 || !members.TryGetValue(m.Character, out Member value) || value.Account != m.Account || value.Seat != m.Seat);
		if (!flag4)
		{
			bool flag2 = saved.Kind == 0;
			if (flag2)
			{
				RunState phase = saved.Phase;
				bool flag5 = ((phase == RunState.Ready || phase == RunState.Retreated) ? true : false);
				flag2 = !flag5;
			}
			flag4 = flag2;
		}
		bool flag6 = flag4;
		if (!flag6)
		{
			bool flag2 = saved.Kind == 1;
			if (flag2)
			{
				RunState phase = saved.Phase;
				bool flag5 = (uint)(phase - 2) <= 2u;
				flag2 = !flag5;
			}
			flag6 = flag2;
		}
		bool flag7 = flag6;
		if (!flag7)
		{
			VoteResult result = saved.Result;
			bool flag2 = (uint)result <= 1u;
			flag7 = flag2 && (saved.Attempt != Attempt || saved.Phase != State || !saved.Members.Select((VoteMember m) => m.Character).ToHashSet().SetEquals(from m in members.Values
				where !m.Expired
				select m.Character) || saved.Members.Any((VoteMember m) => !Owns(m.Account, m.Character, m.Connection)));
		}
		if (flag7 || (saved.Result == VoteResult.Accepted && saved.Members.Any((VoteMember m) => m.Choice != 1)) || (saved.Result == VoteResult.Pending && (saved.Members.Any((VoteMember m) => m.Choice == 2) || saved.Members.All((VoteMember m) => m.Choice == 1))) || (saved.Result == VoteResult.Rejected && saved.Members.All((VoteMember m) => m.Choice != 2)))
		{
			throw Bad("vote checkpoint");
		}
		vote = Copy(saved);
	}

	public static int WeatherId(string weather)
	{
		return weather switch
		{
			"Sunny" => 0, 
			"Wind" => 1, 
			"Rain" => 2, 
			"Snow" => 3, 
			"Lightning" => 4, 
			_ => throw Bad("weather literal"), 
		};
	}

	public int Weather(long actor)
	{
		if (!heldOrbs.TryGetValue(actor, out var value))
		{
			return 5;
		}
		return WeatherId(rules.Bosses[value].Weather);
	}

	public bool UseWeather(long actor, long connection, long attempt, int action, DateTimeOffset now, out int weather)
	{
		weather = 5;
		if (!Live(actor, connection, attempt, now) || !AllLoaded() || members[actor].Dead)
		{
			return false;
		}
		switch (action)
		{
		case 0:
			return true;
		case 2:
		{
			if (heldOrbs.Remove(actor, out var value))
			{
				weather = WeatherId(rules.Bosses[value].Weather);
				return true;
			}
			break;
		}
		}
		if (action != 1 || heldOrbs.ContainsKey(actor))
		{
			return false;
		}
		AsrahanPrePlan.Encounter encounter = Plan.Encounters.SingleOrDefault((AsrahanPrePlan.Encounter e) => e.Map == Encounter.Current.Map.MapId);
		if ((object)encounter == null || encounter.Final || !defeated.Contains(encounter.Boss) || !collectedOrbs.Add(encounter.Boss))
		{
			return false;
		}
		heldOrbs.Add(actor, encounter.Boss);
		weather = WeatherId(rules.Bosses[encounter.Boss].Weather);
		return true;
	}

	private void RestoreOrbs(IReadOnlyList<int> collected, IReadOnlyDictionary<long, int> held)
	{
		if (collected.Count != collected.Distinct().Count() || collected.Any((int b) => !defeated.Contains(b) || b == Plan.FinalBoss) || held.Values.Distinct().Count() != held.Count || held.Any((KeyValuePair<long, int> p) => !members.ContainsKey(p.Key) || !collected.Contains(p.Value)))
		{
			throw Bad("orb checkpoint");
		}
		collectedOrbs.UnionWith(collected);
		foreach (KeyValuePair<long, int> item in held)
		{
			heldOrbs.Add(item.Key, item.Value);
		}
	}
}
