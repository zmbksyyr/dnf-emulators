using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class LegionRun
{
	public sealed partial record ApocalypseProgress(string RulesHash, byte Choice = byte.MaxValue, uint Role = 0u)
	{
		public uint[] MemberRoles { get; set; } = new uint[4];

		public bool[] ShortcutOpen { get; set; } = new bool[4] { true, true, true, true };

		public uint[] PhaseMarks { get; set; } = new uint[6];

		public int SelectedFlow { get; set; }

		public bool GateCamp { get; set; }

		public int ExtraHpPercent { get; set; }

		public int HpMultiplier => Cn110DungeonFlowR39.ApocalypseHpMultiplier(Math.Clamp(ExtraHpPercent, 0, 900));

		public ApocalypseProgress Copy()
		{
			return this with
			{
				MemberRoles = MemberRoles.ToArray(),
				ShortcutOpen = ShortcutOpen.ToArray(),
				PhaseMarks = PhaseMarks.ToArray()
			};
		}
	}

	public sealed record Life(int Generation, bool Dead, ushort X, ushort Y);

	public sealed record PhaseRecoveryUse(int Generation, bool RevivedDead, string SourceHash);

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

	public sealed partial record Checkpoint(int Version, Guid Id, string Content, string RulesHash, string Difficulty, long Leader, RunState State, int Phase, int[] Order, int[][] Pools, Member[] Members, Offer[] Offers, int SelectedId, int Reselections, int Retries, long Attempt, DateTimeOffset ReadyAt, DateTimeOffset? SelectionDeadline, DateTimeOffset? EnteredAt, DateTimeOffset? ClearReadyAt, uint ClearMilliseconds, ClearedStage[] Clears, long[] Participants, long[] Acknowledgements, byte[] FrozenReward, ulong RandomState)
	{
		public byte[] RewardDraw { get; set; } = Array.Empty<byte>();

		public RecruitmentState? Recruitment { get; set; }

		public Dictionary<long, Life> Lives { get; set; } = new Dictionary<long, Life>();

		public Dictionary<long, int> Potions { get; set; } = new Dictionary<long, int>();

		public int RevivesUsed { get; set; }

		public int FreeRevivesUsed { get; set; }

		public Dictionary<long, PhaseRecoveryUse> PhaseRecoveryUses { get; set; } = new Dictionary<long, PhaseRecoveryUse>();

		public VenusProgress? Venus { get; set; }

		public ApocalypseProgress? Apocalypse { get; set; }
	}

	public enum RunState
	{
		Countdown,
		Waiting,
		Selecting,
		Ready,
		Fighting,
		Defeated,
		RewardPending,
		Result,
		Complete,
		Abandoned,
		PhaseComplete
	}

	public sealed record Member(long Account, long Character, long Connection, DateTimeOffset? DisconnectedAt = null)
	{
		public byte Seat { get; set; } = byte.MaxValue;

		public bool Expired { get; set; }
	}

	public sealed record Offer(int Id, int Pool, int FixedValue, double Value);

	public sealed record ClearedStage(int Index, int Operation, long Attempt, uint Milliseconds)
	{
		public Offer? SelectedOffer { get; set; }
	}

	public sealed record VenusRelicClaim(long Character, uint Monster, byte Relic);

	public sealed record VenusProgress(string RulesHash, byte Choice = byte.MaxValue, byte Submode = 1, uint RelicMask = 0u, int? TerminalPhase = null, byte? TerminalChoice = null)
	{
		public DateTimeOffset? PreviousEnteredAt { get; set; }

		public DateTimeOffset? PreviousClearReadyAt { get; set; }

		public uint PreviousMilliseconds { get; set; }

		public long PreviousAttempt { get; set; }

		public int PreviousPhase { get; set; } = -1;

		public VenusRelicClaim[] Claims { get; set; } = Array.Empty<VenusRelicClaim>();

		public VenusProgress Copy()
		{
			return this with
			{
				Claims = Claims.ToArray()
			};
		}
	}

	private ApocalypseProgress? apocalypse;

	private readonly Dictionary<long, Life> lives = new Dictionary<long, Life>();

	private readonly Dictionary<long, int> potions = new Dictionary<long, int>();

	private readonly Dictionary<long, PhaseRecoveryUse> phaseRecoveryUses = new Dictionary<long, PhaseRecoveryUse>();

	private readonly PvfLegionCatalog.Definition rules;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly List<ClearedStage> clears = new List<ClearedStage>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly int[][] pools;

	private int[] order;

	private Offer[] offers = Array.Empty<Offer>();

	private byte[] frozenReward = Array.Empty<byte>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private ulong randomState;

	private RecruitmentState? recruitment;

	private VenusProgress? venus;

	public ApocalypseProgress? Apocalypse => apocalypse?.Copy();

	public int ApocalypseHpMultiplier => apocalypse?.HpMultiplier ?? 1;

	// 维纳斯的选择是总倍率；末世录则传入额外百分比。
	public int HpMultiplier => venus is null ? ApocalypseHpMultiplier : Math.Clamp((int)venus.Submode, 1, 10);

	public static int ParseApocalypseExtraHpPercent(PartyCn115.CreateRequest? options)
	{
		if (options == null || options.Mode != 38)
		{
			return 0;
		}
		// C12 当前客户端把 +100%…+900% 写在尾部，兼容旧字段但不叠乘。
		if (options.NativeTail is >= 100u and <= 900u && options.NativeTail % 100u == 0u)
		{
			return (int)options.NativeTail;
		}
		if (options.Extra is >= 1 and <= 9)
		{
			return options.Extra * 100;
		}
		if (options.NativeField20 is >= 100u and <= 900u && options.NativeField20 % 100u == 0u)
		{
			return (int)options.NativeField20;
		}
		if (options.NativeField20 is >= 1u and <= 9u)
		{
			return (int)options.NativeField20 * 100;
		}
		return 0;
	}

	public long[] ApocalypsePhaseClearMilliseconds
	{
		get
		{
			if ((object)apocalypse == null)
			{
				throw new InvalidDataException("Missing owned Apocalypse progress");
			}
			long[] array = new long[6];
			foreach (ClearedStage clear in clears)
			{
				array[Array.IndexOf(order, clear.Index)] = clear.Milliseconds;
			}
			if (apocalypse.PhaseMarks[Phase] != 0 && !clears.Any((ClearedStage c) => c.Index == StageIndex))
			{
				array[Phase] = ClearMilliseconds;
			}
			return array;
		}
	}

	public bool ApocalypseAwaitingGate
	{
		get
		{
			ApocalypseProgress apocalypseProgress = apocalypse;
			bool flag;
			if ((object)apocalypseProgress != null)
			{
				byte choice = apocalypseProgress.Choice;
				if ((uint)(choice - 1) <= 1u && apocalypseProgress.SelectedFlow == 0)
				{
					flag = true;
					goto IL_0025;
				}
			}
			flag = false;
			goto IL_0025;
			IL_0025:
			if (flag && Phase == 1)
			{
				return State == RunState.PhaseComplete;
			}
			return false;
		}
	}

	public int RevivesUsed { get; private set; }

	public int FreeRevivesUsed { get; private set; }

	private bool HasSinglePhaseRecovery
	{
		get
		{
			if ((object)venus == null)
			{
				return PvfLegionPhaseRecovery.SingleTag(rules, Stage);
			}
			return true;
		}
	}

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string Content => rules.Name;

	public string RulesHash => rules.RulesHash;

	public string Difficulty { get; private set; }

	public long Leader { get; private set; }

	public RunState State { get; private set; }

	public int Phase { get; private set; }

	public int StageIndex => order[Phase];

	public PvfLegionCatalog.Stage Stage => rules.Stages[StageIndex];

	public int SelectedId { get; private set; } = -1;

	public int Reselections { get; private set; }

	public int Retries { get; private set; }

	public long Attempt { get; private set; }

	public DateTimeOffset ReadyAt { get; private set; }

	public DateTimeOffset? SelectionDeadline { get; private set; }

	public DateTimeOffset? EnteredAt { get; private set; }

	public DateTimeOffset? ClearReadyAt { get; private set; }

	public uint ClearMilliseconds { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 8) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public RecruitmentState? Recruitment
	{
		get
		{
			return recruitment?.Copy();
		}
		init
		{
			recruitment = value?.Copy();
			if (apocalypse != null && recruitment != null)
			{
				int extraHp = ParseApocalypseExtraHpPercent(recruitment.Options);
				if (extraHp > 0)
				{
					apocalypse = apocalypse with { ExtraHpPercent = extraHp };
				}
			}
		}
	}

	public IReadOnlyList<Offer> Offers => Array.AsReadOnly(offers);

	public IReadOnlyList<ClearedStage> Clears => clears.AsReadOnly();

	public IReadOnlyCollection<Member> Members => members.Values.ToArray();

	public IReadOnlyCollection<Member> ActiveMembers => members.Values.Where((Member m) => !m.Expired).ToArray();

	public byte[] FrozenReward => frozenReward.ToArray();

	public byte[] RewardDraw => rewardDraw.ToArray();

	public bool IsFixedRoute => rules.OperationModes.Count == 0;

	public DateTimeOffset? DisconnectDeadline
	{
		get
		{
			int? disconnectWaitSeconds = rules.DisconnectWaitSeconds;
			if (disconnectWaitSeconds.HasValue)
			{
				int seconds = disconnectWaitSeconds.GetValueOrDefault();
				return members.Values.Where((Member m) => !m.Expired && m.DisconnectedAt.HasValue).Select((Func<Member, DateTimeOffset?>)((Member m) => m.DisconnectedAt.Value.AddSeconds(seconds))).Min();
			}
			return null;
		}
	}

	public VenusProgress? Venus => venus?.Copy();

	public int RewardPhase => venus?.TerminalPhase ?? Phase;

	public int RewardStageIndex => order[RewardPhase];

	public PvfLegionCatalog.Stage RewardStage => rules.Stages[RewardStageIndex];

	public bool IsTerminalStage
	{
		get
		{
			if ((object)venus == null)
			{
				if ((object)apocalypse == null)
				{
					return Phase == rules.LastPhase;
				}
				if ((apocalypse.Choice is <= 2 or 4))
				{
					return Phase == rules.LateRules.ApocalypseTerminalPhase(apocalypse.Choice);
				}
				return false;
			}
			return venus.TerminalPhase.HasValue;
		}
	}

	public byte VenusNativeChoice => venus?.TerminalChoice ?? venus?.Choice ?? byte.MaxValue;

	public uint[] ApocalypseMemberRoles()
	{
		uint[] array = new uint[4];
		if ((object)apocalypse == null)
		{
			return array;
		}
		if (apocalypse.MemberRoles is { Length: 4 } roles)
		{
			Array.Copy(roles, array, 4);
		}
		if (members.Count == 1 && apocalypse.Role != 0 && array.All((uint r) => r == 0))
		{
			array[members.Values.Single().Seat] = apocalypse.Role;
		}
		return array;
	}

	public uint ApocalypseMemberRole(long character)
	{
		if ((object)apocalypse == null || !members.TryGetValue(character, out Member? member) || member.Seat > 3)
		{
			return 0u;
		}
		return ApocalypseMemberRoles()[member.Seat];
	}

	private bool ApocalypseRoleSlotsValid()
	{
		if ((object)apocalypse == null || rules.LateRules == null || apocalypse.MemberRoles is not { Length: 4 } || apocalypse.Role > 2)
		{
			return false;
		}
		uint[] roles = ApocalypseMemberRoles();
		int count1 = 0;
		int count2 = 0;
		for (int seat = 0; seat < 4; seat++)
		{
			uint role = roles[seat];
			if (role > 2)
			{
				return false;
			}
			Member? occupant = members.Values.SingleOrDefault((Member m) => m.Seat == seat);
			if ((object)occupant == null)
			{
				if (role != 0)
				{
					return false;
				}
				continue;
			}
			if (role == 1)
			{
				count1++;
			}
			else if (role == 2)
			{
				count2++;
			}
		}
		if (members.Count == 1)
		{
			uint soleRole = roles[members.Values.Single().Seat];
			if (apocalypse.Role != soleRole)
			{
				return false;
			}
		}
		if (count1 > 0 && count1 > rules.LateRules.ApocalypseRoleCapacity(members.Count, 1))
		{
			return false;
		}
		if (count2 > 0 && count2 > rules.LateRules.ApocalypseRoleCapacity(members.Count, 2))
		{
			return false;
		}
		return true;
	}

	public bool HasValidApocalypseRoles(bool requireConnectedParticipants = false)
	{
		if (!ApocalypseRoleSlotsValid())
		{
			return false;
		}
		uint[] roles = ApocalypseMemberRoles();
		if (!roles.Any((uint r) => r is 1u or 2u))
		{
			return false;
		}
		if (requireConnectedParticipants)
		{
			long[] connected = participants.Where((long id) => members.TryGetValue(id, out Member? m) && !m.Expired && !m.DisconnectedAt.HasValue).ToArray();
			if (connected.Length == 0)
			{
				return false;
			}
			foreach (long id in connected)
			{
				if (roles[members[id].Seat] is not (1u or 2u))
				{
					return false;
				}
			}
		}
		return true;
	}

	public bool OpenApocalypseSelection(long actor, bool reselect, DateTimeOffset now)
	{
		if (LocalMatch) return false;
		if ((object)apocalypse == null || !IsLeader(actor) || Phase != 0 || Attempt != 0L)
		{
			return false;
		}
		if (State == RunState.Selecting)
		{
			return SelectionDeadline > now;
		}
		bool num;
		if (!reselect)
		{
			num = State != RunState.Waiting;
		}
		else
		{
			if (State != RunState.Ready)
			{
				goto IL_00a2;
			}
			if (rules.ReselectCount < 0)
			{
				goto IL_00a4;
			}
			num = Reselections >= rules.ReselectCount;
		}
		if (num)
		{
			goto IL_00a2;
		}
		goto IL_00a4;
		IL_00a2:
		return false;
		IL_00a4:
		if (reselect)
		{
			Reselections++;
		}
		SelectionDeadline = now.AddSeconds(rules.SelectionSeconds.Value);
		State = RunState.Selecting;
		return true;
	}

	public bool SelectApocalypse(long actor, byte choice, DateTimeOffset now)
	{
		if (LocalMatch) return false;
		if ((object)apocalypse != null && IsLeader(actor) && Phase == 0 && Attempt == 0L && State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now >= selectionDeadline) && choice <= 2)
			{
				PvfLateLegionCatalog.Operation operation = rules.LateRules.ApocalypseSelectedOperation(choice);
				string memberBucket = (ActiveMembers.Count == 1) ? "solo" : "party";
				if (!rules.Admissions.Any((PvfLegionCatalog.Admission a) => a.Difficulty == operation.Difficulty && a.Members == memberBucket))
				{
					return false;
				}
				apocalypse = apocalypse with
				{
					Choice = choice
				};
				Difficulty = operation.Difficulty;
				SelectionDeadline = null;
				State = RunState.Ready;
				return true;
			}
		}
		return false;
	}

	public bool ApocalypseSelectionTimeout(DateTimeOffset now)
	{
		if ((object)apocalypse != null && State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now < selectionDeadline))
			{
				apocalypse = apocalypse with
				{
					Choice = 0
				};
				Difficulty = rules.LateRules.ApocalypseSelectedOperation(0).Difficulty;
				SelectionDeadline = null;
				State = RunState.Ready;
				return true;
			}
		}
		return false;
	}

	public bool SelectApocalypseRole(long actor, uint role)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		if ((object)apocalypseProgress == null || apocalypseProgress.Choice is not (<= 2 or 4) || Phase != 0 || State != RunState.Fighting || role is not (1u or 2u))
		{
			return false;
		}
		if (!members.TryGetValue(actor, out Member? member) || member.Expired || member.DisconnectedAt.HasValue || member.Seat > 3)
		{
			return false;
		}
		uint[] roles = ApocalypseMemberRoles();
		if (roles[member.Seat] != 0)
		{
			return false;
		}
		int capacity = rules.LateRules.ApocalypseRoleCapacity(members.Count, role);
		if (capacity <= 0 || roles.Count((uint r) => r == role) >= capacity)
		{
			return false;
		}
		roles[member.Seat] = role;
		uint leaderRole = (members.TryGetValue(Leader, out Member? leaderMember) && leaderMember.Seat <= 3) ? roles[leaderMember.Seat] : 0u;
		uint legacyRole = (members.Count == 1) ? role : (leaderRole != 0 ? leaderRole : roles.FirstOrDefault((uint r) => r != 0));
		apocalypse = apocalypse with
		{
			Role = legacyRole,
			MemberRoles = roles
		};
		return true;
	}

	public bool DefeatApocalypsePrologue(long actor, long attempt, PvfLegionStageProfile authority, DateTimeOffset now, int deathAnimationMilliseconds)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		if ((object)apocalypseProgress == null || apocalypseProgress.Choice is not (<= 2 or 4) || !HasValidApocalypseRoles(requireConnectedParticipants: true) || Phase != 0 || Stage.Boss != 0 || authority.Profile.Id != Stage.Dungeon || authority.Boss == 0 || authority.Boss != authority.Profile.HuntMonster || authority.BossMap != authority.Profile.ClearMap)
		{
			return false;
		}
		return DefeatOwnedBattle(actor, attempt, now, deathAnimationMilliseconds);
	}

	public bool CompleteApocalypsePrologue(DateTimeOffset now)
	{
		if (Phase == 0)
		{
			return CompleteApocalypseIntermediate(now);
		}
		return false;
	}

	public bool AdvanceApocalypsePrologue(long actor)
	{
		if (Phase == 0)
		{
			return AdvanceApocalypseIntermediate(actor);
		}
		return false;
	}

	public bool CompleteApocalypseIntermediate(DateTimeOffset now)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		if ((object)apocalypseProgress != null && (apocalypseProgress.Choice is <= 2 or 4) && HasValidApocalypseRoles() && !IsTerminalStage && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			if (!(now < clearReadyAt))
			{
				if (Phase == 1)
				{
					RefreshApocalypseGates(now);
				}
				RecordApocalypseMark(now);
				clears.Add(new ClearedStage(StageIndex, 0, Attempt, ClearMilliseconds));
				State = RunState.PhaseComplete;
				return true;
			}
		}
		return false;
	}

	public bool AdvanceApocalypseIntermediate(long actor)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		if ((object)apocalypseProgress == null || apocalypseProgress.Choice is not (<= 2 or 4) || !HasValidApocalypseRoles() || !IsLeader(actor) || IsTerminalStage || State != RunState.PhaseComplete || ActiveMembers.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		if (ApocalypseAwaitingGate)
		{
			return false;
		}
		PvfLateLegionCatalog.Operation operation = rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice);
		if (Phase == 0)
		{
			apocalypse = apocalypse with
			{
				ShortcutOpen = (from f in PvfApocalypseGates.Board(operation, 0L)
					select f != 0).ToArray()
			};
			AdvanceResult();
			return true;
		}
		int flow = ((apocalypse.Choice is 0 or 4) ? operation.GateScheduleRows.Single()[1] : apocalypse.SelectedFlow);
		int[] array = PvfApocalypseGates.Path(operation, flow);
		int value = ((Phase == 1) ? array[0] : array[Array.IndexOf(array, Phase) + 1]);
		AdvanceResult(value);
		return true;
	}

	public bool RecordApocalypseTerminal(DateTimeOffset now)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		if ((object)apocalypseProgress != null && (apocalypseProgress.Choice is <= 2 or 4) && HasValidApocalypseRoles() && IsTerminalStage && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			if (!(now < clearReadyAt))
			{
				if (apocalypse.PhaseMarks[Phase] != 0)
				{
					return true;
				}
				RecordApocalypseMark(now);
				return true;
			}
		}
		return false;
	}

	public bool RefreshApocalypseGates(DateTimeOffset now)
	{
		ApocalypseProgress apocalypseProgress = apocalypse;
		bool flag;
		if ((object)apocalypseProgress != null)
		{
			byte choice = apocalypseProgress.Choice;
			if ((uint)(choice - 1) <= 1u)
			{
				flag = true;
				goto IL_001f;
			}
		}
		flag = false;
		goto IL_001f;
		IL_001f:
		bool flag2 = !flag || Phase != 1;
		if (!flag2)
		{
			RunState state = State;
			bool flag3 = (uint)(state - 4) <= 1u;
			flag2 = !flag3;
		}
		if (flag2)
		{
			return false;
		}
		long elapsedMilliseconds = ((State == RunState.Defeated) ? ClearMilliseconds : checked((long)(now - EnteredAt.Value).TotalMilliseconds));
		bool[] array = (from f in PvfApocalypseGates.Board(rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice), elapsedMilliseconds)
			select f != 0).ToArray();
		if (array.SequenceEqual(apocalypse.ShortcutOpen))
		{
			return false;
		}
		apocalypse = apocalypse with
		{
			ShortcutOpen = array
		};
		return true;
	}

	public bool SelectApocalypseGate(long actor, int dungeon)
	{
		if (!ApocalypseAwaitingGate || apocalypse.GateCamp || !IsLeader(actor) || ActiveMembers.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		PvfLateLegionCatalog.Operation operation = rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice);
		int[] array = PvfApocalypseGates.Board(operation, ClearMilliseconds);
		for (int num = 0; num < array.Length; num++)
		{
			if (array[num] != 0 && apocalypse.ShortcutOpen[num])
			{
				int[] array2 = PvfApocalypseGates.Path(operation, array[num]);
				if (StageAt(array2[0]).Dungeon == dungeon)
				{
					apocalypse = apocalypse with
					{
						SelectedFlow = array[num]
					};
					AdvanceResult(array2[0]);
					return true;
				}
			}
		}
		return false;
	}

	public bool ApocalypseGateCamp(long actor, bool camp, DateTimeOffset? now = null)
	{
		if (!ApocalypseAwaitingGate || !IsLeader(actor) || apocalypse.GateCamp == camp)
		{
			return false;
		}
		apocalypse = apocalypse with
		{
			GateCamp = camp,
            ReentryPending = true
		};
        if (!camp) RecordApocalypseBossEntry(now ?? DateTimeOffset.UtcNow);
		return true;
	}

	private int[] ApocalypseVisitedRoute()
	{
		byte choice = apocalypse.Choice;
		if (choice is 0 or 4 or byte.MaxValue)
		{
			return new int[4] { 0, 1, 2, 3 };
		}
		if (apocalypse.SelectedFlow == 0)
		{
			return new int[2] { 0, 1 };
		}
		int num = 0;
		int num2 = 1;
		int[] array = PvfApocalypseGates.Path(rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice), apocalypse.SelectedFlow);
		int num3 = 0;
		int[] array2 = new int[2 + array.Length];
		array2[num3] = num;
		num3++;
		array2[num3] = num2;
		num3++;
		ReadOnlySpan<int> readOnlySpan = new ReadOnlySpan<int>(array);
		readOnlySpan.CopyTo(new Span<int>(array2).Slice(num3, readOnlySpan.Length));
		num3 += readOnlySpan.Length;
		return array2;
	}

	private int[] ApocalypseExpectedClears(bool includeCurrent)
	{
		return (from p in ApocalypseVisitedRoute()
			where p < Phase || ((includeCurrent || (State == RunState.Abandoned && apocalypse.PhaseMarks[p] != 0)) && p == Phase)
			select order[p]).ToArray();
	}

	private void RecordApocalypseMark(DateTimeOffset now)
	{
		uint[] array = apocalypse.PhaseMarks.ToArray();
		array[Phase] = checked((uint)now.ToUnixTimeSeconds());
		apocalypse = apocalypse with
		{
			PhaseMarks = array
		};
	}

	private void ValidateApocalypseCheckpoint()
	{
		if (Content != "Apocalypse")
		{
			if ((object)apocalypse != null)
			{
				throw new InvalidDataException("Foreign Apocalypse progress");
			}
			return;
		}
		if (apocalypse != null && (apocalypse.FirstBossEnteredAt < apocalypse.PreviousFirstBossEnteredAt ||
            (Phase == 0 && apocalypse.FirstBossEnteredAt != 0)))
            throw new InvalidDataException("Invalid Apocalypse first-boss clock checkpoint");
		bool flag = rules.LateRules == null || (object)apocalypse == null || apocalypse.RulesHash != rules.LateRules.Fingerprint;
		byte choice;
		if (!flag)
		{
			choice = apocalypse.Choice;
			bool flag2 = ((choice <= 2 || choice == byte.MaxValue || (choice == 4 && LocalMatch && members.Count is >= 1 and <= 4)) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			flag3 = !ApocalypseRoleSlotsValid();
		}
		bool flag4 = flag3 || apocalypse.ShortcutOpen.Length != 4 || apocalypse.PhaseMarks.Length != 6 || ((Phase > 0 || State == RunState.PhaseComplete) && apocalypse.PhaseMarks[0] == 0) || apocalypse.PhaseMarks.Where((uint mark, int index) =>
		{
			bool flag10 = index > Phase;
			if (!flag10)
			{
				bool flag11 = index == Phase;
				if (flag11)
				{
					RunState state2 = State;
					bool flag12 = (uint)(state2 - 5) <= 5u;
					flag11 = !flag12;
				}
				flag10 = flag11;
			}
			return flag10;
		}).Any((uint mark) => mark != 0) || !ApocalypseVisitedRoute().Contains(Phase) || apocalypse.PhaseMarks.Where((uint mark, int index) => index < Phase && mark != 0 != ApocalypseVisitedRoute().Contains(index)).Any();
		if (!flag4)
		{
			bool flag2 = apocalypse.SelectedFlow != 0;
			if (flag2)
			{
				choice = apocalypse.Choice;
				bool flag5 = (uint)(choice - 1) <= 1u;
				flag2 = !flag5 || Phase < 2;
			}
			flag4 = flag2;
		}
		bool flag6 = flag4 || (apocalypse.GateCamp && !ApocalypseAwaitingGate);
		if (!flag6)
		{
			RunState state = State;
			bool flag2 = (((uint)(state - 6) <= 2u || state == RunState.PhaseComplete) ? true : false);
			flag6 = flag2 && apocalypse.PhaseMarks[Phase] == 0;
		}
		bool flag7 = flag6 || ((apocalypse.Choice is 0 or 4) && Phase > 3) || Difficulty != ((apocalypse.Choice == byte.MaxValue) ? "normal" : rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice).Difficulty);
		if (!flag7)
		{
			bool flag2 = apocalypse.Choice == byte.MaxValue;
			if (flag2)
			{
				bool flag5 = Phase != 0 || Attempt != 0;
				if (!flag5)
				{
					RunState state = State;
					bool flag8 = (((uint)state <= 2u || state == RunState.Abandoned) ? true : false);
					flag5 = !flag8;
				}
				flag2 = flag5;
			}
			flag7 = flag2;
		}
		bool flag9 = flag7;
		if (!flag9)
		{
			bool anyRoleAssigned = ApocalypseMemberRoles().Any((uint r) => r != 0);
			bool flag2 = anyRoleAssigned;
			if (flag2)
			{
				bool flag5 = Attempt == 0L || apocalypse.Choice == byte.MaxValue;
				if (!flag5)
				{
					RunState state = State;
					bool flag8 = (uint)state <= 2u;
					flag5 = flag8;
				}
				flag2 = flag5;
			}
			flag9 = flag2;
		}
		bool requiresAssignedRoles = Phase > 0 || State is RunState.PhaseComplete or RunState.RewardPending or RunState.Result or RunState.Complete;
		if (flag9 || (requiresAssignedRoles && !HasValidApocalypseRoles()))
		{
			throw new InvalidDataException("Incompatible Apocalypse choice or role checkpoint");
		}
		choice = apocalypse.Choice;
		flag9 = (uint)(choice - 1) <= 1u;
		if (flag9 && Phase > 1)
		{
			PvfLateLegionCatalog.Operation operation = rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice);
			ClearedStage clearedStage = clears.SingleOrDefault((ClearedStage c) => c.Index == order[1]) ?? throw new InvalidDataException("Missing first-boss gate authority");
			int[] array = PvfApocalypseGates.Board(operation, clearedStage.Milliseconds);
			if (!array.Contains(apocalypse.SelectedFlow) || !apocalypse.ShortcutOpen.SequenceEqual(array.Select((int f) => f != 0)))
			{
				throw new InvalidDataException("Apocalypse path differs from its earned gate board");
			}
		}
	}

	public PhaseRecoveryUse? PhaseRecovered(long character)
	{
		return phaseRecoveryUses.GetValueOrDefault(character);
	}

	public bool RecoverVenusPhase(long character, long attempt, string sourceHash)
	{
		if ((object)venus != null)
		{
			return RecoverSinglePhase(character, attempt, sourceHash);
		}
		return false;
	}

	public bool RecoverSinglePhase(long character, long attempt, string sourceHash)
	{
		if (!HasSinglePhaseRecovery || State != RunState.Fighting || attempt != Attempt || !participants.Contains(character) || members[character].DisconnectedAt.HasValue || phaseRecoveryUses.ContainsKey(character) || sourceHash.Length != 64 || sourceHash.Any((char c) => !Uri.IsHexDigit(c)))
		{
			return false;
		}
		Life life = MemberLife(character);
		bool flag = life?.Dead ?? false;
		phaseRecoveryUses.Add(character, new PhaseRecoveryUse(life?.Generation ?? 0, flag, sourceHash));
		if (flag)
		{
			lives[character] = life with
			{
				Dead = false
			};
			FreeRevivesUsed++;
		}
		return true;
	}

	public bool BattleExpired(DateTimeOffset now, int timeoutSeconds, int reviveLimit) => BattleExpired(now, timeoutSeconds, reviveLimit, true);

	public bool BattleExpired(DateTimeOffset now, int timeoutSeconds, int reviveLimit, bool allowPhaseRecovery)
	{
		if (State == RunState.Fighting && timeoutSeconds > 0 && reviveLimit >= 0)
		{
			if (!(now >= EnteredAt.Value.AddSeconds(timeoutSeconds)))
			{
				if ((!allowPhaseRecovery || !HasSinglePhaseRecovery || !participants.Any((long id) => !members[id].Expired && !phaseRecoveryUses.ContainsKey(id))) && participants.Any((long id) => !members[id].Expired) && participants.Where((long id) => !members[id].Expired).All((long id) => MemberLife(id)?.Dead ?? false))
				{
					return RevivesUsed >= reviveLimit;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public bool FailBattle(long attempt, DateTimeOffset now, int timeoutSeconds, int reviveLimit) => FailBattle(attempt, now, timeoutSeconds, reviveLimit, true);

	public bool FailBattle(long attempt, DateTimeOffset now, int timeoutSeconds, int reviveLimit, bool allowPhaseRecovery)
	{
		if (attempt != Attempt || !BattleExpired(now, timeoutSeconds, reviveLimit, allowPhaseRecovery))
		{
			return false;
		}
		bool num = rules.RetryCount >= 0 && Retries >= rules.RetryCount;
		checked
		{
			Retries++;
			ReturnFromBattle();
			if (num)
			{
				State = RunState.Abandoned;
			}
			return true;
		}
	}

	public Life? MemberLife(long character)
	{
		return lives.GetValueOrDefault(character);
	}

	public int PotionsUsed(long character)
	{
		return potions.GetValueOrDefault(character);
	}

	public bool Died(long character, long attempt, Life death)
	{
		if (State == RunState.Fighting && attempt == Attempt && participants.Contains(character) && !members[character].DisconnectedAt.HasValue && death.Dead && death.Generation == (MemberLife(character)?.Generation ?? 0) + 1)
		{
			Life life = MemberLife(character);
			if ((object)life == null || !life.Dead)
			{
				lives[character] = death;
				return true;
			}
		}
		return false;
	}

	public bool Revive(long character, long attempt, int generation, int limit)
	{
		if (State == RunState.Fighting && attempt == Attempt && participants.Contains(character) && !members[character].DisconnectedAt.HasValue && limit >= 0 && RevivesUsed < limit)
		{
			Life life = MemberLife(character);
			if ((object)life != null && life.Dead && life.Generation == generation)
			{
				RevivesUsed++;
				lives[character] = life with
				{
					Dead = false
				};
				return true;
			}
		}
		return false;
	}

	public bool UsePotion(long character, long attempt, int limit)
	{
		if (State == RunState.Fighting && attempt == Attempt && participants.Contains(character) && !members[character].DisconnectedAt.HasValue)
		{
			Life life = MemberLife(character);
			if (((object)life == null || !life.Dead) && limit >= 0 && PotionsUsed(character) < limit)
			{
				potions[character] = checked(PotionsUsed(character) + 1);
				return true;
			}
		}
		return false;
	}

	private void ResetBattleUse()
	{
		lives.Clear();
		potions.Clear();
		phaseRecoveryUses.Clear();
		RevivesUsed = 0;
		FreeRevivesUsed = 0;
		ResetBattleR208(); // R208 durable remapped scene lifetime
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(1, Id, Content, RulesHash, Difficulty, Leader, State, Phase, order.ToArray(), pools.Select((int[] p) => p.ToArray()).ToArray(), members.Values.OrderBy((Member m) => m.Character).ToArray(), offers.ToArray(), SelectedId, Reselections, Retries, Attempt, ReadyAt, SelectionDeadline, EnteredAt, ClearReadyAt, ClearMilliseconds, clears.ToArray(), participants.Order().ToArray(), acknowledgements.Order().ToArray(), frozenReward.ToArray(), randomState)
		{
			RewardDraw = rewardDraw.ToArray(),
			Recruitment = Recruitment?.Copy(),
			Lives = new Dictionary<long, Life>(lives),
			Potions = new Dictionary<long, int>(potions),
			RevivesUsed = RevivesUsed,
			Venus = venus?.Copy(),
			Apocalypse = apocalypse?.Copy(),
			BattleR208 = CopyBattleR208(battleR208),
			FreeRevivesUsed = FreeRevivesUsed,
			PhaseRecoveryUses = new Dictionary<long, PhaseRecoveryUse>(phaseRecoveryUses)
		};
	}

	private LegionRun(PvfLegionCatalog.Definition rules, Checkpoint c)
	{
		this.rules = rules;
		Id = c.Id;
		Difficulty = c.Difficulty;
		Leader = c.Leader;
		State = c.State;
		Phase = c.Phase;
		order = c.Order.ToArray();
		pools = c.Pools.Select((int[] p) => p.ToArray()).ToArray();
		offers = c.Offers.ToArray();
		SelectedId = c.SelectedId;
		Reselections = c.Reselections;
		Retries = c.Retries;
		Attempt = c.Attempt;
		ReadyAt = c.ReadyAt;
		SelectionDeadline = c.SelectionDeadline;
		EnteredAt = c.EnteredAt;
		ClearReadyAt = c.ClearReadyAt;
		ClearMilliseconds = c.ClearMilliseconds;
		randomState = c.RandomState;
		frozenReward = c.FrozenReward.ToArray();
		rewardDraw = c.RewardDraw.ToArray();
		venus = c.Venus?.Copy();
		apocalypse = c.Apocalypse?.Copy();
		foreach (KeyValuePair<long, Life> life in c.Lives)
		{
			lives.Add(life.Key, life.Value);
		}
		foreach (KeyValuePair<long, int> potion in c.Potions)
		{
			potions.Add(potion.Key, potion.Value);
		}
		RevivesUsed = c.RevivesUsed;
		FreeRevivesUsed = c.FreeRevivesUsed;
		foreach (KeyValuePair<long, PhaseRecoveryUse> phaseRecoveryUse in c.PhaseRecoveryUses)
		{
			phaseRecoveryUses.Add(phaseRecoveryUse.Key, phaseRecoveryUse.Value);
		}
		Recruitment = c.Recruitment?.Copy();
		Member[] array = c.Members;
		foreach (Member member in array)
		{
			members.Add(member.Character, member);
		}
		if (apocalypse != null && members.Count == 1 && apocalypse.Role != 0 && apocalypse.MemberRoles.All((uint r) => r == 0))
		{
			uint[] migrated = new uint[4];
			migrated[members.Values.Single().Seat] = apocalypse.Role;
			apocalypse = apocalypse with { MemberRoles = migrated };
		}
		clears.AddRange(c.Clears);
		participants.UnionWith(c.Participants);
		acknowledgements.UnionWith(c.Acknowledgements);
		RestoreBattleR208(c.BattleR208);
	}

	public static LegionRun Restore(PvfLegionCatalog.Definition rules, Checkpoint c, DateTimeOffset now, bool disconnect = true)
	{
		if (c.Members.All((Member m) => m.Seat == byte.MaxValue))
		{
			c = c with
			{
				Members = c.Members.Select((Member m, int i) => m with
				{
					Seat = checked((byte)i)
				}).ToArray()
			};
		}
		ApocalypseProgress apocalypseProgress = c.Apocalypse;
		if ((object)apocalypseProgress != null)
		{
			uint[] memberRoles = apocalypseProgress.MemberRoles;
			bool[] shortcutOpen = apocalypseProgress.ShortcutOpen;
			if (memberRoles != null && memberRoles.Length == 4 && shortcutOpen != null && shortcutOpen.Length == 4)
			{
				uint[] phaseMarks = apocalypseProgress.PhaseMarks;
				if (phaseMarks != null && phaseMarks.Length == 6)
				{
					goto IL_00d0;
				}
			}
			throw new InvalidDataException("Invalid Apocalypse native marker arrays");
		}
		goto IL_00d0;
		IL_00d0:
		bool fixedRoute = rules.OperationModes.Count == 0;
		bool flag = c.Version != 1 || c.Id == Guid.Empty || c.Content != rules.Name || c.RulesHash != rules.RulesHash || (!rules.OperationModes.ContainsKey(c.Difficulty) && !fixedRoute) || !Enum.IsDefined(c.State) || c.Reselections < 0 || c.Retries < 0 || c.Attempt < 0;
		if (!flag)
		{
			int num = c.Members.Length;
			bool flag2 = ((num < 1 || num > 4) ? true : false);
			flag = flag2;
		}
		if (flag || !c.Members.Any((Member m) => m.Character == c.Leader) || c.Members.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection < 0 || (m.Expired && !m.DisconnectedAt.HasValue) || m.Connection == 0 != m.DisconnectedAt.HasValue) || c.Members.Select((Member m) => m.Account).Distinct().Count() != c.Members.Length || c.Members.Select((Member m) => m.Character).Distinct().Count() != c.Members.Length || c.Members.Any((Member m) => m.Seat > 3) || c.Members.Select((Member m) => m.Seat).Distinct().Count() != c.Members.Length || (from m in c.Members
			where m.Connection > 0
			select m.Connection).Distinct().Count() != c.Members.Count((Member m) => m.Connection > 0) || c.Order.Length != rules.LastPhase + 1 || c.Phase < 0 || c.Phase >= c.Order.Length || c.Order.Distinct().Count() != c.Order.Length || c.Order.Any((int i) => i < 0 || i >= rules.Stages.Length) || c.Pools.Length != c.Order.Length || c.Pools.Any((int[] p) => (!fixedRoute) ? (p.Length == 0 || p.Distinct().Count() != p.Length) : (p.Length != 0)) || c.FrozenReward.Length > 1048576 || c.RewardDraw.Length > 524288 || c.Participants.Distinct().Count() != c.Participants.Length || c.Acknowledgements.Distinct().Count() != c.Acknowledgements.Length || c.Participants.Any((long id) => !c.Members.Any((Member m) => m.Character == id)) || c.Acknowledgements.Any((long id) => !c.Participants.Contains(id)))
		{
			throw new InvalidDataException("Invalid legion checkpoint identity or route");
		}
		LegionRun run = new LegionRun(rules, c);
		run.ValidateVenusCheckpoint();
		run.ValidateApocalypseCheckpoint();
		run.ValidateForestHardCheckpoint();
		run.ValidateCloisterPools();
		if (c.RevivesUsed < 0 || c.Lives.Any((KeyValuePair<long, Life> p) => !run.members.ContainsKey(p.Key) || p.Value.Generation <= 0) || c.Potions.Any((KeyValuePair<long, int> p) => !run.members.ContainsKey(p.Key) || p.Value < 0) || c.FreeRevivesUsed < 0 || c.FreeRevivesUsed != Enumerable.Count(c.PhaseRecoveryUses.Values, (PhaseRecoveryUse u) => u.RevivedDead) || c.PhaseRecoveryUses.Any((KeyValuePair<long, PhaseRecoveryUse> p) => !run.HasSinglePhaseRecovery || !run.members.ContainsKey(p.Key) || p.Value.Generation < 0 || p.Value.Generation > (run.MemberLife(p.Key)?.Generation ?? 0) || p.Value.SourceHash.Length != 64 || p.Value.SourceHash.Any((char ch) => !Uri.IsHexDigit(ch)) || (p.Value.RevivedDead && p.Value.Generation == 0)) || (long)c.RevivesUsed + (long)c.FreeRevivesUsed != c.Lives.Values.Sum((Life l) => (long)l.Generation - (long)(l.Dead ? 1 : 0)))
		{
			throw new InvalidDataException("Invalid legion life/consumable checkpoint");
		}
		RecruitmentState recruitment = c.Recruitment;
		flag = (object)recruitment != null;
		if (flag)
		{
			bool flag2 = recruitment.Options.SlotFilters.Length != 8;
			if (!flag2)
			{
				byte capacity = recruitment.Options.Capacity;
				bool flag3 = ((capacity < 1 || capacity > 4) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || c.Members.Any((Member m) => m.Seat >= recruitment.Options.Capacity);
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid saved legion recruitment");
		}
		if ((!fixedRoute && run.pools.Any((int[] p) => p.Any((int v) => !run.Candidates(v).Any()))) || c.Offers.Length != run.pools[c.Phase].Length || c.Offers.Where((Offer o, int i) => o.Pool != run.pools[c.Phase][i] || !run.ValidOffer(o)).Any())
		{
			throw new InvalidDataException("Invalid legion checkpoint offers");
		}
		if (c.Clears.Any((ClearedStage s) =>
		{
			Offer selectedOffer = s.SelectedOffer;
			return (object)selectedOffer != null && (selectedOffer.Id != s.Operation || !run.ValidOffer(selectedOffer));
		}))
		{
			throw new InvalidDataException("Invalid saved historical legion operation");
		}
		RunState state = c.State;
		flag = (((uint)(state - 3) <= 5u || state == RunState.PhaseComplete) ? true : false);
		bool flag4 = flag;
		state = c.State;
		flag = (((uint)(state - 5) <= 3u || state == RunState.PhaseComplete) ? true : false);
		bool flag5 = flag;
		state = c.State;
		flag = (uint)(state - 7) <= 1u;
		bool flag6 = flag;
		state = c.State;
		flag = (uint)(state - 6) <= 2u;
		bool flag7 = flag;
		int[] apocalypseClears = (((object)run.apocalypse == null) ? null : run.ApocalypseExpectedClears(flag6 || c.State == RunState.PhaseComplete));
		if ((!flag4 || !(fixedRoute ? (c.SelectedId != 0) : (!c.Offers.Any((Offer o) => o.Id == c.SelectedId)))) && (flag4 || c.State == RunState.Abandoned || c.SelectedId == ((!fixedRoute) ? (-1) : 0)) && c.State == RunState.Selecting == c.SelectionDeadline.HasValue && ((c.State == RunState.Fighting) | flag5) == c.EnteredAt.HasValue && flag5 == c.ClearReadyAt.HasValue && flag7 == (c.FrozenReward.Length != 0) && !(c.ClearReadyAt < c.EnteredAt) && (flag5 || c.RewardDraw.Length == 0) && (!((c.State == RunState.Fighting) | flag5) || (c.Attempt != 0L && c.Participants.Length != 0)) && (((c.State == RunState.Fighting) | flag5) || c.Participants.Length == 0) && (flag6 || c.Acknowledgements.Length == 0))
		{
			int num2 = c.Clears.Length;
			int[] array = apocalypseClears;
			int num5;
			if (array == null)
			{
				int? num3 = run.venus?.TerminalPhase;
				int valueOrDefault = default;
				int num4;
				if (num3.HasValue)
				{
					valueOrDefault = num3.GetValueOrDefault();
					num4 = 1;
				}
				else
				{
					num4 = 0;
				}
				num5 = ((((uint)num4 & (flag6 ? 1u : 0u)) != 0) ? (valueOrDefault + 1) : (c.Phase + ((flag6 || c.State == RunState.PhaseComplete) ? 1 : 0)));
			}
			else
			{
				num5 = array.Length;
			}
			if (num2 == num5 && (c.State != RunState.Complete || run.IsTerminalStage) && !c.Clears.Where((ClearedStage s, int i) => s.Index != ((apocalypseClears == null) ? c.Order[i] : apocalypseClears[i]) || s.Attempt <= 0 || s.Attempt > c.Attempt || (!fixedRoute && !rules.OperationModes[c.Difficulty].Contains(s.Operation)) || (i > 0 && s.Attempt <= c.Clears[i - 1].Attempt)).Any())
			{
				if (disconnect)
				{
					Member[] array2 = run.members.Values.ToArray();
					foreach (Member member in array2)
					{
						run.members[member.Character] = member with
						{
							Connection = 0L,
							DisconnectedAt = (member.DisconnectedAt ?? now)
						};
					}
					if (run.State == RunState.Fighting)
					{
						run.ReturnFromBattle();
					}
				}
				return run;
			}
		}
		throw new InvalidDataException("Inconsistent legion checkpoint transition");
	}

	private bool ValidOffer(Offer offer)
	{
		PvfLegionCatalog.Operation operation = Candidates(offer.Pool).SingleOrDefault((PvfLegionCatalog.Operation o) => o.Id == offer.Id);
		if ((object)operation == null || offer.FixedValue != operation.FixedValue.GetValueOrDefault() || !double.IsFinite(offer.Value))
		{
			return false;
		}
		PvfLegionCatalog.OperationRange[] array = PvfLegionCatalog.Ranges(operation);
		if (array.Length != 1)
		{
			return false;
		}
		PvfLegionCatalog.OperationRange operationRange = array[0];
		if (offer.Value < operationRange.Minimum || offer.Value > operationRange.Maximum)
		{
			return false;
		}
		double num = ((operationRange.Step > 0.0) ? operationRange.Step : 1.0);
		if (operationRange.Minimum != operationRange.Maximum)
		{
			return Math.Abs((offer.Value - operationRange.Minimum) / num - Math.Round((offer.Value - operationRange.Minimum) / num)) < 1E-07;
		}
		return true;
	}

	private void ValidateCloisterPools()
	{
		if (Content != "Dimension Cloister" || (rules.LastPhase == 2 && pools.Length == 3 && !pools.Where((int[] pool, int phase) => !pool.SequenceEqual((phase != rules.LastPhase) ? new int[3] { 0, 1, 2 } : new int[4] { 0, 1, 2, 3 })).Any()))
		{
			return;
		}
		throw new InvalidDataException("Cloister transcendence belongs only to its terminal phase");
	}

	public PvfLegionCatalog.Stage StageAt(int phase)
	{
		return rules.Stages[order[phase]];
	}

	public bool Participated(long character)
	{
		return participants.Contains(character);
	}

	public LegionRun(PvfLegionCatalog.Definition rules, string difficulty, long leader, IReadOnlyList<Member> roster, IReadOnlyList<int> stageOrder, IReadOnlyList<int[]> phasePools, ulong seed, DateTimeOffset now, int countdownMilliseconds)
	{
		LegionRun legionRun = this;
		this.rules = rules;
		Difficulty = difficulty;
		Leader = leader;
		if (rules.Name == "Venus Legion")
		{
			venus = new VenusProgress((rules.LateRules ?? throw new InvalidDataException("Venus requires its own authored rules")).Fingerprint, byte.MaxValue, 1);
		}
		if (rules.Name == "Apocalypse")
		{
			apocalypse = new ApocalypseProgress((rules.LateRules ?? throw new InvalidDataException("Apocalypse requires its own authored rules")).Fingerprint);
		}
		order = stageOrder.ToArray();
		pools = phasePools.Select((int[] p) => p.ToArray()).ToArray();
		randomState = seed;
		bool fixedRoute = rules.OperationModes.Count == 0;
		int num;
		if (rules.RulesHash.Length == 64 && (rules.OperationModes.ContainsKey(difficulty) || fixedRoute) && countdownMilliseconds > 0)
		{
			int? selectionSeconds = rules.SelectionSeconds;
			num = ((!selectionSeconds.HasValue || selectionSeconds.GetValueOrDefault() <= 0) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		if (!flag)
		{
			int count = roster.Count;
			flag = ((count < 1 || count > 4) ? true : false);
		}
		if (flag || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.DisconnectedAt.HasValue || m.Expired) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count || order.Length != rules.LastPhase + 1 || order.Distinct().Count() != order.Length || order.Any((int i) => i < 0 || i >= rules.Stages.Length) || pools.Length != order.Length || pools.Any((int[] p) => (!fixedRoute) ? (p.Length == 0 || p.Distinct().Count() != p.Length || p.Any((int v) => !legionRun.Candidates(v).Any())) : (p.Length != 0)))
		{
			throw new InvalidDataException("Invalid legion roster, route or operation pools");
		}
		ValidateCloisterPools();
		Member[] array = roster.Select((Member m, int i) => (m.Seat != byte.MaxValue) ? m : m with
		{
			Seat = checked((byte)i)
		}).ToArray();
		if (array.Any((Member m) => m.Seat > 3) || array.Select((Member m) => m.Seat).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid legion seat map");
		}
		Member[] array2 = array;
		foreach (Member member in array2)
		{
			members.Add(member.Character, member);
		}
		ReadyAt = now.AddMilliseconds(countdownMilliseconds);
		DrawOffers();
		if (fixedRoute)
		{
			SelectedId = 0;
		}
	}

	public bool Owns(long account, long character, long connection)
	{
		if (members.TryGetValue(character, out Member value) && value.Account == account && !value.Expired && value.Connection == connection)
		{
			return !value.DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool IsLeader(long actor)
	{
		if (actor == Leader)
		{
			return !members[actor].DisconnectedAt.HasValue;
		}
		return false;
	}

	public bool Ready(DateTimeOffset now)
	{
		if (State != RunState.Countdown || now < ReadyAt)
		{
			return false;
		}
		State = (((object)venus != null || (object)apocalypse != null) ? RunState.Waiting : ((!IsFixedRoute) ? RunState.Waiting : RunState.Ready));
		return true;
	}

	public bool OpenSelection(long actor, bool reselect, DateTimeOffset now)
	{
		if (IsFixedRoute)
		{
			return false;
		}
		if (!IsLeader(actor))
		{
			return false;
		}
		if (State == RunState.Selecting)
		{
			return SelectionDeadline > now;
		}
		bool num;
		if (!reselect)
		{
			num = State != RunState.Waiting;
		}
		else
		{
			if (State != RunState.Ready)
			{
				goto IL_0086;
			}
			if (rules.ReselectCount < 0)
			{
				goto IL_0088;
			}
			num = Reselections >= rules.ReselectCount;
		}
		if (num)
		{
			goto IL_0086;
		}
		goto IL_0088;
		IL_0086:
		return false;
		IL_0088:
		if (reselect)
		{
			Reselections++;
		}
		SelectedId = -1;
		SelectionDeadline = now.AddSeconds(rules.SelectionSeconds.Value);
		State = RunState.Selecting;
		return true;
	}

	public bool Select(long actor, int operation, DateTimeOffset now)
	{
		if (IsFixedRoute)
		{
			if (IsLeader(actor) && State == RunState.Ready)
			{
				return operation == 0;
			}
			return false;
		}
		if (!IsLeader(actor))
		{
			return false;
		}
		if (State == RunState.Ready)
		{
			return SelectedId == operation;
		}
		if (State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now >= selectionDeadline) && offers.Any((Offer o) => o.Id == operation))
			{
				SelectedId = operation;
				State = RunState.Ready;
				SelectionDeadline = null;
				return true;
			}
		}
		return false;
	}

	public bool SelectionTimeout(DateTimeOffset now)
	{
		if (IsFixedRoute)
		{
			return false;
		}
		if (State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now < selectionDeadline))
			{
				SelectedId = offers[0].Id;
				State = RunState.Ready;
				SelectionDeadline = null;
				return true;
			}
		}
		return false;
	}

	public bool Enter(long actor, int dungeon, DateTimeOffset now)
	{
		VenusProgress venusProgress = venus;
		bool flag;
		if ((object)venusProgress == null || venusProgress.Choice != byte.MaxValue)
		{
			ApocalypseProgress apocalypseProgress = apocalypse;
			if (((object)apocalypseProgress == null || apocalypseProgress.Choice != byte.MaxValue) && IsLeader(actor) && State == RunState.Ready && dungeon == Stage.Dungeon && ActiveMembers.Count != 0 && !ActiveMembers.Any((Member m) => m.DisconnectedAt.HasValue))
			{
				State = RunState.Fighting;
				EnteredAt = now;
				checked
				{
					Attempt++;
                    BeginApocalypseEntry(now);
					apocalypseProgress = apocalypse;
				}
				if ((object)apocalypseProgress != null)
				{
					byte choice = apocalypseProgress.Choice;
					if ((uint)(choice - 1) <= 1u)
					{
						flag = true;
						goto IL_00c8;
					}
				}
				flag = false;
				goto IL_00c8;
			}
		}
		return false;
		IL_00c8:
		if (flag && Phase == 1)
		{
			apocalypse = apocalypse with
			{
				ShortcutOpen = (from f in PvfApocalypseGates.Board(rules.LateRules.ApocalypseSelectedOperation(apocalypse.Choice), 0L)
					select f != 0).ToArray()
			};
		}
		ResetBattleUse();
		participants.Clear();
		participants.UnionWith(ActiveMembers.Select((Member m) => m.Character));
		return true;
	}

	public bool Retreat(long actor, long attempt)
	{
		if (!IsLeader(actor) || State != RunState.Fighting || attempt != Attempt || (rules.RetryCount >= 0 && Retries >= rules.RetryCount))
		{
			return false;
		}
		Retries++;
		ReturnFromBattle();
		return true;
	}

	private void ReturnFromBattle()
	{
        if (apocalypse != null) apocalypse = apocalypse with { ReentryPending = true };
		State = RunState.Ready;
		EnteredAt = null;
		ClearReadyAt = null;
		participants.Clear();
		ResetBattleUse();
	}

	public bool Defeat(long actor, long attempt, int dungeon, int boss, DateTimeOffset now, int deathAnimationMilliseconds)
	{
		if (dungeon != Stage.Dungeon || boss != Stage.Boss || ((object)apocalypse != null && Phase == 0))
		{
			return false;
		}
		return DefeatOwnedBattle(actor, attempt, now, deathAnimationMilliseconds);
	}

	private bool DefeatOwnedBattle(long actor, long attempt, DateTimeOffset now, int deathAnimationMilliseconds)
	{
		if (State == RunState.Fighting && Attempt == attempt && participants.Contains(actor) && !members[actor].DisconnectedAt.HasValue && deathAnimationMilliseconds >= 0)
		{
			DateTimeOffset value = now;
			DateTimeOffset? enteredAt = EnteredAt;
			if (!(value < enteredAt))
			{
				ClearMilliseconds = checked((uint)(now - EnteredAt.Value).TotalMilliseconds);
				ClearReadyAt = now.AddMilliseconds(deathAnimationMilliseconds);
				State = RunState.Defeated;
				VenusBossDefeated();
				return true;
			}
		}
		return false;
	}

	public bool FreezeReward(DateTimeOffset now, byte[] resolvedReward)
	{
		if (State == RunState.RewardPending)
		{
			return ((ReadOnlySpan<byte>)frozenReward.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)resolvedReward);
		}
		int num;
		if (((!rules.RewardOnlyLastPhase && (object)venus == null && (object)apocalypse == null) || IsTerminalStage) && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			num = ((now < clearReadyAt) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		if (!flag)
		{
			int num2 = resolvedReward.Length;
			bool flag2 = ((num2 > 1048576 || num2 == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		frozenReward = resolvedReward.ToArray();
		State = RunState.RewardPending;
		return true;
	}

	public bool SaveRewardDraw(DateTimeOffset now, byte[] resolvedDraw)
	{
		int num;
		if (((!rules.RewardOnlyLastPhase && (object)venus == null && (object)apocalypse == null) || IsTerminalStage) && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			num = ((now < clearReadyAt) ? 1 : 0);
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		if (!flag)
		{
			int num2 = resolvedDraw.Length;
			bool flag2 = ((num2 > 524288 || num2 == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		if (rewardDraw.Length != 0)
		{
			return ((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)resolvedDraw);
		}
		rewardDraw = resolvedDraw.ToArray();
		return true;
	}

	public bool RewardCommitted()
	{
		if (State != RunState.RewardPending)
		{
			return false;
		}
		Offer selectedOffer = (IsFixedRoute ? null : offers.Single((Offer o) => o.Id == SelectedId));
		State = RunState.Result;
		int? num = venus?.TerminalPhase;
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			if (valueOrDefault != Phase)
			{
				goto IL_0099;
			}
		}
		clears.Add(new ClearedStage(StageIndex, SelectedId, Attempt, ClearMilliseconds)
		{
			SelectedOffer = selectedOffer
		});
		goto IL_0099;
		IL_0099:
		acknowledgements.Clear();
		acknowledgements.UnionWith(participants.Where((long id) => members[id].Expired));
		return true;
	}

	public bool Acknowledge(long actor)
	{
		if (State != RunState.Result || !participants.Contains(actor) || members[actor].DisconnectedAt.HasValue)
		{
			return false;
		}
		return acknowledgements.Add(actor);
	}

	public bool Advance(long actor)
	{
		if (!IsLeader(actor) || State != RunState.Result || participants.Any((long id) => !acknowledgements.Contains(id)))
		{
			return false;
		}
		AdvanceResult();
		return true;
	}

	private void AdvanceResult(int? nextPhase = null)
	{
		if ((venus?.TerminalPhase).HasValue || ((object)apocalypse != null && IsTerminalStage) || Phase == order.Length - 1)
		{
			State = RunState.Complete;
			return;
		}
		Phase = nextPhase ?? (Phase + 1);
		State = ((!IsFixedRoute) ? RunState.Waiting : RunState.Ready);
		SelectedId = ((!IsFixedRoute) ? (-1) : 0);
		Reselections = 0;
		Retries = 0;
		SelectionDeadline = null;
		EnteredAt = null;
		ClearReadyAt = null;
		ClearMilliseconds = 0u;
		frozenReward = Array.Empty<byte>();
		rewardDraw = Array.Empty<byte>();
		acknowledgements.Clear();
		participants.Clear();
		ResetBattleUse();
		DrawOffers();
	}

	public bool Abandon(long actor)
	{
		bool flag = !IsLeader(actor) || Closed;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 5) <= 2u;
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		if ((object)apocalypse != null)
		{
			ClearReadyAt = null;
			apocalypse = apocalypse with
			{
				GateCamp = false
			};
		}
		State = RunState.Abandoned;
		SelectionDeadline = null;
		EnteredAt = null;
		participants.Clear();
		ResetBattleUse();
		return true;
	}

	public bool Disconnect(long character, long connection, DateTimeOffset now)
	{
		if (!members.TryGetValue(character, out Member value) || value.Connection != connection || value.DisconnectedAt.HasValue)
		{
			return false;
		}
		members[character] = value with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		return true;
	}

	public bool Reconnect(long account, long character, long connection)
	{
		if (Closed || !members.TryGetValue(character, out Member value) || value.Expired || value.Account != account || connection <= 0 || !value.DisconnectedAt.HasValue || members.Values.Any((Member v) => v.Connection == connection))
		{
			return false;
		}
		members[character] = value with
		{
			Connection = connection,
			DisconnectedAt = null
		};
		return true;
	}

	public bool TransferLeader(long actor, long target)
	{
		if (!IsLeader(actor) || !members.TryGetValue(target, out Member value) || value.DisconnectedAt.HasValue || Closed || State == RunState.Fighting)
		{
			return false;
		}
		Leader = target;
		return true;
	}

	private IEnumerable<PvfLegionCatalog.Operation> Candidates(int pool)
	{
		if (!rules.OperationModes.TryGetValue(Difficulty, out int[] value))
		{
			return Enumerable.Empty<PvfLegionCatalog.Operation>();
		}
		return from id in value
			select rules.Operations[id] into o
			where o.Pool == pool && o.Weight > 0
			select o;
	}

	private void DrawOffers()
	{
		if (IsFixedRoute)
		{
			offers = Array.Empty<Offer>();
			return;
		}
		offers = pools[Phase].Select((int pool) =>
		{
			PvfLegionCatalog.Operation[] source = Candidates(pool).ToArray();
			int roll = Next(source.Sum((PvfLegionCatalog.Operation r) => r.Weight));
			PvfLegionCatalog.Operation operation = source.First((PvfLegionCatalog.Operation r) => (roll -= r.Weight) < 0);
			PvfLegionCatalog.OperationRange[] array = PvfLegionCatalog.Ranges(operation);
			if (array.Length != 1)
			{
				throw new InvalidDataException("Legion operation needs an explicit range selector");
			}
			PvfLegionCatalog.OperationRange operationRange = array[0];
			double num = operationRange.Minimum;
			if (operationRange.Minimum != operationRange.Maximum)
			{
				double num2;
				if (!(operationRange.Step > 0.0))
				{
					if (operationRange.Minimum != Math.Truncate(operationRange.Minimum) || operationRange.Maximum != Math.Truncate(operationRange.Maximum))
					{
						throw new InvalidDataException("Non-integral operation range needs a declared step");
					}
					num2 = 1.0;
				}
				else
				{
					num2 = operationRange.Step;
				}
				double num3 = num2;
				num += num3 * (double)Next(checked((int)Math.Floor((operationRange.Maximum - operationRange.Minimum) / num3) + 1));
			}
			return new Offer(operation.Id, pool, operation.FixedValue.GetValueOrDefault(), num);
		}).ToArray();
	}

	private int Next(int maximum)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum, "maximum");
		uint num = (uint)(-maximum) % (uint)maximum;
		uint num5;
		do
		{
			ulong num2 = (randomState += 11400714819323198485uL);
			long num3 = (long)(num2 ^ (num2 >> 30)) * -4658895280553007687L;
			long num4 = (num3 ^ (num3 >>> 27)) * -7723592293110705685L;
			num5 = (uint)((ulong)(num4 ^ (num4 >>> 31)) >> 32);
		}
		while (num5 < num);
		return (int)(num5 % (uint)maximum);
	}

	public bool LeaveForSelection(long account, long character, long connection, DateTimeOffset now)
	{
		bool flag = connection == 0L && members.TryGetValue(character, out Member value) && value.Account == account && !value.Expired && value.Connection == 0L && value.DisconnectedAt.HasValue;
		if ((!Owns(account, character, connection) && !flag) || Closed)
		{
			return false;
		}
		members[character] = members[character] with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true
		};
		if (State == RunState.Result && participants.Contains(character))
		{
			acknowledgements.Add(character);
		}
		FinishMemberExpiry();
		return true;
	}

	public bool LeaveCamp(long account, long character, long connection, DateTimeOffset now)
	{
		bool flag = !Owns(account, character, connection);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 3u;
			flag = !flag2 && (State != RunState.Result || !acknowledgements.Contains(character)) && (!ApocalypseAwaitingGate || !apocalypse.GateCamp);
		}
		if (flag)
		{
			return false;
		}
		members[character] = members[character] with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true
		};
		FinishMemberExpiry();
		return true;
	}

	public bool ExpireDisconnected(DateTimeOffset now)
	{
		if (!Closed)
		{
			int? disconnectWaitSeconds = rules.DisconnectWaitSeconds;
			if (disconnectWaitSeconds.HasValue)
			{
				int seconds = disconnectWaitSeconds.GetValueOrDefault();
				bool flag = false;
				Member[] array = members.Values.Where((Member m) =>
				{
					if (!m.Expired)
					{
						DateTimeOffset? disconnectedAt = m.DisconnectedAt;
						if (disconnectedAt.HasValue)
						{
							DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
							return now >= valueOrDefault.AddSeconds(seconds);
						}
					}
					return false;
				}).ToArray();
				foreach (Member member in array)
				{
					members[member.Character] = member with
					{
						Expired = true
					};
					flag = true;
					if (State == RunState.Result && participants.Contains(member.Character))
					{
						acknowledgements.Add(member.Character);
					}
				}
				return FinishMemberExpiry() | flag;
			}
		}
		return false;
	}

	private bool FinishMemberExpiry()
	{
		bool result = false;
		if (members[Leader].Expired && ActiveMembers.Count > 0)
		{
			Leader = (from m in ActiveMembers
				orderby m.DisconnectedAt.HasValue, m.Seat
				select m).First().Character;
		}
		if (State == RunState.Result && participants.All(acknowledgements.Contains) && members.Values.Any((Member m) => m.Expired))
		{
			AdvanceResult();
			result = true;
		}
		bool flag = ActiveMembers.Count == 0 && !Closed;
		if (flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 5) <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			if (State == RunState.Fighting)
			{
				ReturnFromBattle();
			}
			if ((object)apocalypse != null)
			{
				ClearReadyAt = null;
				apocalypse = apocalypse with
				{
					GateCamp = false
				};
			}
			State = RunState.Abandoned;
			SelectionDeadline = null;
			EnteredAt = null;
			participants.Clear();
			ResetBattleUse();
			result = true;
		}
		return result;
	}

	public bool CompleteForestHardIntermediate(DateTimeOffset now)
	{
		if (!(Content != "ForestOfAwakeningHard") && rules.RewardOnlyLastPhase && IsFixedRoute && !IsTerminalStage && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			if (!(now < clearReadyAt))
			{
				clears.Add(new ClearedStage(StageIndex, 0, Attempt, ClearMilliseconds));
				State = RunState.PhaseComplete;
				return true;
			}
		}
		return false;
	}

	public bool AdvanceForestHardIntermediate(long actor)
	{
		if (Content != "ForestOfAwakeningHard" || !rules.RewardOnlyLastPhase || !IsFixedRoute || !IsLeader(actor) || IsTerminalStage || State != RunState.PhaseComplete || ActiveMembers.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		AdvanceResult();
		return true;
	}

	private void ValidateForestHardCheckpoint()
	{
		bool flag = Content == "ForestOfAwakeningHard" && rules.RewardOnlyLastPhase && !IsTerminalStage;
		if (flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 6) <= 2u;
			flag = flag2 || frozenReward.Length != 0 || rewardDraw.Length != 0;
		}
		if (flag)
		{
			throw new InvalidDataException("Forest hard intermediate phase cannot carry an award");
		}
	}

	public bool OpenVenusSelection(long actor, bool reselect, DateTimeOffset now)
	{
		if (LocalMatch) return false;
		if ((object)venus == null || !IsLeader(actor) || Phase != 0 || venus.TerminalPhase.HasValue)
		{
			return false;
		}
		if (State == RunState.Selecting)
		{
			return SelectionDeadline > now;
		}
		bool num;
		if (!reselect)
		{
			num = State != RunState.Waiting;
		}
		else
		{
			if (State != RunState.Ready)
			{
				goto IL_00a1;
			}
			if (rules.ReselectCount < 0)
			{
				goto IL_00a3;
			}
			num = Reselections >= rules.ReselectCount;
		}
		if (num)
		{
			goto IL_00a1;
		}
		goto IL_00a3;
		IL_00a3:
		if (reselect)
		{
			Reselections++;
		}
		SelectionDeadline = now.AddSeconds(rules.SelectionSeconds.Value);
		State = RunState.Selecting;
		return true;
		IL_00a1:
		return false;
	}

	public bool SelectVenus(long actor, byte choice, byte submode, DateTimeOffset now)
	{
		if (LocalMatch) return false;
		if ((object)venus != null && IsLeader(actor) && Phase == 0 && State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now >= selectionDeadline) && choice <= 2 && rules.LateRules.VenusHpMultiples.Contains(submode))
			{
				string difficulty = VenusDifficulty(choice);
				if ((object)rules.LateRules.VenusOperations.Values.SingleOrDefault((PvfLateLegionCatalog.Operation o) => o.Difficulty == difficulty) == null || !rules.Admissions.Any((PvfLegionCatalog.Admission a) => a.Difficulty == difficulty && a.Members == ((ActiveMembers.Count == 1) ? "solo" : "party")))
				{
					return false;
				}
				venus = venus with
				{
					Choice = choice,
					Submode = submode
				};
				Difficulty = difficulty;
				SelectionDeadline = null;
				State = RunState.Ready;
				return true;
			}
		}
		return false;
	}

	public bool VenusSelectionTimeout(DateTimeOffset now)
	{
		if ((object)venus != null && State == RunState.Selecting)
		{
			DateTimeOffset? selectionDeadline = SelectionDeadline;
			if (!(now < selectionDeadline))
			{
				venus = venus with
				{
					Choice = 0,
					Submode = 1
				};
				Difficulty = "normal";
				SelectionDeadline = null;
				State = RunState.Ready;
				return true;
			}
		}
		return false;
	}

	public bool CompleteVenusIntermediate(DateTimeOffset now)
	{
		if ((object)venus != null && (venus.Choice is <= 2 or 4) && State == RunState.Defeated)
		{
			DateTimeOffset? clearReadyAt = ClearReadyAt;
			if (!(now < clearReadyAt) && !IsTerminalStage)
			{
				venus = venus with
				{
					PreviousEnteredAt = EnteredAt,
					PreviousClearReadyAt = ClearReadyAt,
					PreviousMilliseconds = ClearMilliseconds,
					PreviousAttempt = Attempt,
					PreviousPhase = Phase
				};
				clears.Add(new ClearedStage(StageIndex, 0, Attempt, ClearMilliseconds));
				State = RunState.PhaseComplete;
				return true;
			}
		}
		return false;
	}

	public bool AdvanceVenusIntermediate(long actor)
	{
		if ((object)venus == null || !IsLeader(actor) || State != RunState.PhaseComplete || ActiveMembers.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		AdvanceResult();
		return true;
	}

	public bool EndVenusFourth(long actor, DateTimeOffset now)
	{
		VenusProgress venusProgress = venus;
		if ((object)venusProgress != null && venusProgress.Choice == 2 && !venusProgress.TerminalPhase.HasValue && venusProgress.PreviousPhase == 2 && IsLeader(actor) && Phase == 3 && (State == RunState.Fighting || State == RunState.Ready) && clears.Count == 3 && venusProgress.PreviousEnteredAt.HasValue && venusProgress.PreviousClearReadyAt.HasValue && venusProgress.PreviousAttempt > 0 && venusProgress.PreviousAttempt <= Attempt)
		{
			DateTimeOffset effectiveEnteredAt = EnteredAt ?? venusProgress.PreviousEnteredAt.Value;
			if (!(now < effectiveEnteredAt))
			{
				if (State == RunState.Ready)
				{
					long[] active = ActiveMembers.Select((Member m) => m.Character).ToArray();
					if (active.Length == 0)
					{
						return false;
					}
					EnteredAt = effectiveEnteredAt;
					participants.Clear();
					participants.UnionWith(active);
				}
				venus = venusProgress with
				{
					TerminalPhase = 2,
					TerminalChoice = (byte)1
				};
				Difficulty = "expert";
				SyncBattleDifficultyR208();
				ClearMilliseconds = venusProgress.PreviousMilliseconds;
				ClearReadyAt = now;
				State = RunState.Defeated;
				return true;
			}
		}
		return false;
	}

	public bool ClaimVenusRelic(long actor, uint monster, byte id)
	{
		if ((object)venus == null || State != RunState.Fighting || !participants.Contains(actor) || !members.TryGetValue(actor, out Member value) || value.DisconnectedAt.HasValue || value.Expired || !rules.LateRules.Relics.TryGetValue(id, out PvfLateLegionCatalog.Relic value2) || value2.Monster != monster || (venus.RelicMask & (uint)(1 << (int)id)) != 0)
		{
			return false;
		}
		VenusProgress venusProgress = venus with
		{
			RelicMask = (venus.RelicMask | (uint)(1 << (int)id))
		};
		VenusRelicClaim[] claims = venus.Claims;
		int num = 0;
		VenusRelicClaim[] array = new VenusRelicClaim[1 + claims.Length];
		ReadOnlySpan<VenusRelicClaim> readOnlySpan = new ReadOnlySpan<VenusRelicClaim>(claims);
		readOnlySpan.CopyTo(new Span<VenusRelicClaim>(array).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		array[num] = new VenusRelicClaim(actor, monster, id);
		venusProgress.Claims = array;
		venus = venusProgress;
		return true;
	}

	private void VenusBossDefeated()
	{
		if ((object)venus != null && (((venus.Choice is <= 1 or 4) && Phase == 2) || (venus.Choice == 2 && Phase == 3)))
		{
			venus = venus with
			{
				TerminalPhase = Phase,
				TerminalChoice = venus.Choice
			};
		}
	}

	private static string VenusDifficulty(byte choice)
	{
		return choice switch
		{
			0 => "normal", 
			1 => "expert", 
			2 => "master", 
			4 => "match",
			_ => throw new InvalidDataException("Invalid Venus difficulty choice"), 
		};
	}

	private void ValidateVenusCheckpoint()
	{
		if (Content != "Venus Legion")
		{
			if ((object)venus != null)
			{
				throw new InvalidDataException("Foreign Venus progress");
			}
			return;
		}
		bool flag = rules.LateRules == null || (object)venus == null || venus.RulesHash != rules.LateRules.Fingerprint;
		if (!flag)
		{
			byte choice = venus.Choice;
			bool flag2 = ((choice <= 2 || choice == byte.MaxValue || (choice == 4 && LocalMatch && members.Count is >= 1 and <= 4)) ? true : false);
			flag = !flag2;
		}
		if (!flag && venus.RelicMask <= 127 && rules.LateRules.VenusHpMultiples.Contains(venus.Submode))
		{
			string difficulty = Difficulty;
			byte? terminalChoice = venus.TerminalChoice;
			object obj;
			if (!terminalChoice.HasValue)
			{
				obj = ((venus.Choice == byte.MaxValue) ? "normal" : VenusDifficulty(venus.Choice));
			}
			else
			{
				byte valueOrDefault = terminalChoice.GetValueOrDefault();
				obj = VenusDifficulty(valueOrDefault);
			}
			if (!(difficulty != (string?)obj) && venus.Claims.Select((VenusRelicClaim c) => c.Relic).Distinct().Count() == venus.Claims.Length && !venus.Claims.Any((VenusRelicClaim c) => !members.ContainsKey(c.Character) || !rules.LateRules.Relics.TryGetValue(c.Relic, out PvfLateLegionCatalog.Relic value) || value.Monster != c.Monster) && venus.RelicMask == venus.Claims.Aggregate(0u, (uint mask, VenusRelicClaim c) => mask | (uint)(1 << (int)c.Relic)))
			{
				RunState state = State;
				flag = (uint)(state - 5) <= 3u;
				bool flag3 = flag;
				int? terminalPhase = venus.TerminalPhase;
				if (terminalPhase.HasValue)
				{
					int valueOrDefault2 = terminalPhase.GetValueOrDefault();
					flag = !flag3;
					if (!flag)
					{
						bool flag2 = ((valueOrDefault2 < 2 || valueOrDefault2 > 3) ? true : false);
						flag = flag2;
					}
					if (flag || !venus.TerminalChoice.HasValue || ((valueOrDefault2 != Phase || venus.TerminalChoice != venus.Choice) && (Phase != 3 || valueOrDefault2 != 2 || venus.Choice != 2 || venus.TerminalChoice != 1)))
					{
						throw new InvalidDataException("Invalid Venus terminal stage alias");
					}
				}
				else
				{
					flag = venus.TerminalChoice.HasValue;
					if (!flag)
					{
						state = State;
						bool flag2 = (uint)(state - 6) <= 2u;
						flag = flag2;
					}
					if (flag)
					{
						throw new InvalidDataException("Venus award lacks its terminal stage");
					}
				}
				flag = venus.Choice == byte.MaxValue;
				if (flag)
				{
					bool flag2 = Phase != 0;
					if (!flag2)
					{
						state = State;
						bool flag4 = (((uint)state <= 2u || state == RunState.Abandoned) ? true : false);
						flag2 = !flag4;
					}
					flag = flag2;
				}
				if (flag)
				{
					throw new InvalidDataException("Unselected Venus encounter cannot fight");
				}
				if (State == RunState.PhaseComplete && (venus.PreviousPhase != Phase || venus.PreviousAttempt != Attempt || IsTerminalStage))
				{
					throw new InvalidDataException("Venus intermediate history differs from its battle");
				}
				if (venus.PreviousPhase < -1 || venus.PreviousPhase >= clears.Count || venus.PreviousPhase == -1 != !venus.PreviousEnteredAt.HasValue || !venus.PreviousEnteredAt.HasValue != !venus.PreviousClearReadyAt.HasValue || venus.PreviousClearReadyAt < venus.PreviousEnteredAt || (venus.PreviousPhase >= 0 && (venus.PreviousAttempt != clears[venus.PreviousPhase].Attempt || venus.PreviousMilliseconds != clears[venus.PreviousPhase].Milliseconds)))
				{
					throw new InvalidDataException("Invalid frozen Venus intermediate victory");
				}
				return;
			}
		}
		throw new InvalidDataException("Incompatible Venus progress, choice or relics");
	}
}
