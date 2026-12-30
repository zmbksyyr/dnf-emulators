using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
	public sealed record Checkpoint(int Version, Guid Id, int RaidId, string Content, string RulesHash, string Difficulty, long Leader, RunState State, int PhaseIndex, Member[] Members, ModernRaidPhase.Checkpoint Phase, int[] ActiveDungeons, long[] Participants, long[] Acknowledgements, DateTimeOffset ReadyAt, DateTimeOffset? Deadline, DateTimeOffset? PhaseBreakAt, byte[] FrozenReward, byte[] RewardDraw)
	{
		public RecruitmentState? Recruitment { get; set; }

		public RaidMapOrders.Snapshot? MapOrders { get; set; }

		public DateTimeOffset? PhaseStartedAt { get; set; }

		public Dictionary<int, long[]> BattleMembers { get; set; } = new Dictionary<int, long[]>();

		public Dictionary<long, int[]> ClearCounts { get; set; } = new Dictionary<long, int[]>();

		public WorldBattle[] WorldBattles { get; set; } = Array.Empty<WorldBattle>();

		public int PartyStateVersion { get; set; }

		public PartyState[] Parties { get; set; } = Array.Empty<PartyState>();

		public long[] DeadMembers { get; set; } = Array.Empty<long>();

		public byte? BakalFinaleParty { get; set; }

		public long[] MovieFinished { get; set; } = Array.Empty<long>();

		public RaidAuction.Checkpoint? Auction { get; set; }

		public Dictionary<long, int> PotionsUsed { get; set; } = new Dictionary<long, int>();

		public Dictionary<long, int> PotionsGranted { get; set; } = new Dictionary<long, int>();

		public Dictionary<long, DungeonPotionUse> DungeonPotions { get; set; } = new Dictionary<long, DungeonPotionUse>();

		public BakalBuffState.Checkpoint? BakalBuffs { get; set; }

		public MistChoice[] MistChoices { get; set; } = Array.Empty<MistChoice>();

		public MistActor[] MistActors { get; set; } = Array.Empty<MistActor>();

		public MistStaticBattle[] MistStaticBattles { get; set; } = Array.Empty<MistStaticBattle>();

		public MistDungeonClear[] MistDungeonClears { get; set; } = Array.Empty<MistDungeonClear>();

		public MistRoomPosition[] MistRooms { get; set; } = Array.Empty<MistRoomPosition>();

		public MistRelay[] MistRelays { get; set; } = Array.Empty<MistRelay>();

		public long MistActorSerial { get; set; }

		public int MistLastActor { get; set; }

		public Dictionary<long, byte> MistElements { get; set; } = new Dictionary<long, byte>();

		public MistBeastPulse[] MistBeastPulses { get; set; } = Array.Empty<MistBeastPulse>();

		public long MistBeastPulseSerial { get; set; }

		public MistWeatherPulse[] MistWeatherPulses { get; set; } = Array.Empty<MistWeatherPulse>();

		public long MistWeatherPulseSerial { get; set; }

		public MistTerminusPulse[] MistTerminusPulses { get; set; } = Array.Empty<MistTerminusPulse>();

		public long MistTerminusPulseSerial { get; set; }

		public Dictionary<string, int> MistDamageOffsets { get; set; } = new Dictionary<string, int>();

		public Dictionary<string, int> MistDamageLastReported { get; set; } = new Dictionary<string, int>();

		public InaeVisit[] InaeVisits { get; set; } = Array.Empty<InaeVisit>();

		public long InaeMoveSerial { get; set; }

		public int InaeAppliedPenalty { get; set; }

		public int InaeAppliedCoins { get; set; }

		public long InaeAppliedPause { get; set; }

		public long InaeVanityGeneration { get; set; }

		public InaePendingMove[] InaePendingMoves { get; set; } = Array.Empty<InaePendingMove>();

		public Dictionary<long, long> InaePhaseRevives { get; set; } = new Dictionary<long, long>();

        public InaeMapVoteR178[] InaeMapVotesR178 { get; set; } = Array.Empty<InaeMapVoteR178>();

        public Dictionary<long, Cn110ModernRaidProgressCommitR311> ProgressCommitR311 { get; set; } = new();
	}

	public sealed record RecruitmentState(uint Key, byte Server, byte Channel, RaidCommandCn115.CreateRequest Options, Guid Vote, byte Mode);

	public enum RunState
	{
		Countdown,
		Waiting,
		Fighting,
		PhaseResult,
		Intermission,
		Succeeded,
		Failed,
		Result,
		Complete,
		Abandoned
	}

	public sealed record Member(long Account, long Character, long Connection, DateTimeOffset? DisconnectedAt = null)
	{
		public byte Seat { get; set; } = byte.MaxValue;

		public byte Party { get; set; }

		public bool Expired { get; set; }

		public bool Withdrawn { get; set; }
        public bool ExitAfterAuction { get; init; }

        public string? AuctionDepartureProcessR125 { get; init; }

        public long AuctionDepartureConnectionR125 { get; init; }

        public int AuctionDeparturePhaseR125 { get; init; } = -1;


        public string? BakalProjectionProcessR169 { get; init; }

        public long BakalProjectionConnectionR169 { get; init; }

        public int BakalProjectionPhaseR169 { get; init; } = -1;

        public string? BakalProjectionDigestR169 { get; init; }


        public string? CombatResourceProcessR172 { get; init; }

        public long CombatResourceConnectionR172 { get; init; }

        public int CombatResourcePhaseR172 { get; init; } = -1;

        public string? CombatResourceDigestR172 { get; init; }

        public string? AuctionProjectionProcessR174 { get; init; }
        public long AuctionProjectionConnectionR174 { get; init; }
        public int AuctionProjectionPhaseR174 { get; init; } = -1;
        public long AuctionProjectionRevisionR174 { get; init; } = -1;
        public RaidAuction.Stage AuctionProjectionStageR174 { get; init; }
        public string? AuctionProjectionDigestR174 { get; init; }

        public string? FailureDeliveryProcessR175 { get; init; }
        public long FailureDeliveryConnectionR175 { get; init; }
        public int FailureDeliveryPhaseR175 { get; init; } = -1;
        public long FailurePhaseStartedR175 { get; init; } = long.MinValue;
        public long FailureDeadlineR175 { get; init; } = long.MinValue;

        public string? NabelWorldProcessR176 { get; init; }
        public long NabelWorldConnectionR176 { get; init; }
        public int NabelWorldPhaseR176 { get; init; } = -1;
        public string? NabelWorldDigestR176 { get; init; }

        public string? InaeWorldProcessR177 { get; init; }
        public long InaeWorldConnectionR177 { get; init; }
        public int InaeWorldPhaseR177 { get; init; } = -1;
        public string? InaeWorldDigestR177 { get; init; }

        public string? ResultCardProcessR390 { get; init; }
        public long ResultCardConnectionR390 { get; init; }
        public int ResultCardPhaseR390 { get; init; } = -1;
        public string? ResultCardDigestR390 { get; init; }
        public int ResultCardCountR390 { get; init; }
        public int ResultCardCursorR390 { get; init; }

        public string? ResultHeaderProcessR490 { get; init; }
        public long ResultHeaderConnectionR490 { get; init; }
        public int ResultHeaderPhaseR490 { get; init; } = -1;
        public string? ResultHeaderDigestR490 { get; init; }
        public byte ResultHeaderPacketCountR490 { get; init; }
        public byte ResultHeaderStageR490 { get; init; }

        public Dictionary<string, Cn110RaidAuctionWireR530> AuctionWireR530 { get; init; } = new();

        public Dictionary<string, Cn110RaidWireIdentityR700> WireIdentityR700 { get; init; } = new();
	}

	public sealed record InaeVisit(long Character, int Location, long Serial, DateTimeOffset? IntrusionAvailableAt)
	{
		public int Map { get; set; }

		public int HomeLocation { get; set; }

		public int HomeMap { get; set; }
	}

	public sealed record InaePendingMove(long Character, int SourceLocation, int SourceMap, int TargetLocation, byte NativeFlag, bool Stock, bool Airship);

	public sealed record MistChoice(long Character, int Floor, ushort First, ushort Second);

	public sealed record MistActor(int Dungeon, long Generation, string Type, BakalBattleCn115.Monster Wire, bool Defeated = false);

	public sealed record MistDungeonClear(long Character, int Phase, int Dungeon);

	public sealed record MistBeastPulse(long Serial, int Symbol);

	public sealed record MistRelay(byte Party, int Dungeon, long[] Members);

	public sealed record MistRoomPosition(long Character, int Dungeon, byte X, byte Y, byte[] Placement, long Serial);

	public sealed record MistStaticActor(int Room, uint Map, byte[] Record)
	{
		public ushort Instance => BinaryPrimitives.ReadUInt16LittleEndian(Record.AsSpan(6));
	}

	public sealed record MistStaticBattle(int Dungeon, long Generation, string Type, MistStaticActor[] Actors, bool Defeated = false);

	public sealed record PartyState(byte Party, int? Location, int CoinsUsed)
	{
		public int CoinsGranted { get; set; }

		public int? ReturnCampArea { get; set; }

		public long ReturnSerial { get; set; }

		public int RetreatCount { get; set; }

		public DateTimeOffset? RecoveryUntil { get; set; }

		public RetryTimer[] Retries { get; set; } = Array.Empty<RetryTimer>();

		public string? NabelBattle { get; set; }

		public int? NabelLastField { get; set; }

		public long NabelMoveSerial { get; set; }

		public bool NabelEntered { get; set; }
	}

	public sealed record RetryTimer(int Group, DateTimeOffset Until);

	public sealed record DungeonPotionUse(string Encounter, int Dungeon, int Maximum, int Used);

	public sealed record WorldBattle(int Location, int Dungeon, string Monster, long Generation, byte Party, long[] Members);

	private readonly PvfModernRaidCatalog.Entry rules;

	private readonly PvfModernRaidCatalog.Phase[] phases;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<int> activeDungeons = new HashSet<int>();

	private readonly Dictionary<int, long[]> battleMembers = new Dictionary<int, long[]>();

	private readonly Dictionary<long, int[]> clearCounts = new Dictionary<long, int[]>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private ModernRaidPhase phase;

	private int phaseIndex;

	private DateTimeOffset readyAt;

	private DateTimeOffset? deadline;

	public RaidSquadFriendlyOptions SquadFriendly { get; private set; } = RaidSquadFriendlyOptions.Official;

	private DateTimeOffset? phaseBreakAt;

	private DateTimeOffset? phaseStartedAt;

	private byte[] frozenReward = Array.Empty<byte>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private readonly Dictionary<long, InaeVisit> inaeVisits = new Dictionary<long, InaeVisit>();

	private long inaeMoveSerial;

	private readonly Dictionary<long, long> inaePhaseRevives = new Dictionary<long, long>();

	private int inaeAppliedPenalty;

	private int inaeAppliedCoins;

	private long inaeAppliedPause;

	private long inaeVanityGeneration;

	private readonly Dictionary<long, InaePendingMove> inaePending = new Dictionary<long, InaePendingMove>();

	private readonly RaidMapOrders mapOrders = new RaidMapOrders();

	private readonly Dictionary<long, MistChoice> mistChoices = new Dictionary<long, MistChoice>();

	private readonly Dictionary<int, MistActor> mistActors = new Dictionary<int, MistActor>();

	private readonly HashSet<MistDungeonClear> mistDungeonClears = new HashSet<MistDungeonClear>();

	private long mistActorSerial;

	private int mistLastActor;

	private readonly Dictionary<long, byte> mistElements = new Dictionary<long, byte>();

	private readonly List<MistBeastPulse> mistBeastPulses = new List<MistBeastPulse>();

	private long mistBeastPulseSerial;

	private readonly Dictionary<byte, MistRelay> mistRelays = new Dictionary<byte, MistRelay>();

	private static readonly string[] MistFirstFloorTypes = new string[5] { "fors", "brim", "semiani", "diane", "cladis" };

	private readonly Dictionary<long, MistRoomPosition> mistRooms = new Dictionary<long, MistRoomPosition>();

	private readonly Dictionary<int, MistStaticBattle> mistStaticBattles = new Dictionary<int, MistStaticBattle>();

	private readonly Dictionary<string, int> mistDamageOffsets = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly Dictionary<string, int> mistDamageLastReported = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	public const int NabelHomeLocation = 90;

	private readonly Dictionary<byte, PartyState> parties = new Dictionary<byte, PartyState>();

	private readonly HashSet<long> deadMembers = new HashSet<long>();

	private readonly Dictionary<long, int> potionsUsed = new Dictionary<long, int>();

	private readonly Dictionary<long, int> potionsGranted = new Dictionary<long, int>();

	private readonly Dictionary<long, DungeonPotionUse> dungeonPotions = new Dictionary<long, DungeonPotionUse>();

	private readonly Dictionary<int, WorldBattle> worldBattles = new Dictionary<int, WorldBattle>();

	public RaidAuction? Auction { get; private set; }

	public BakalBuffState? BakalBuffs { get; private set; }

	public RecruitmentState? Recruitment { get; set; }

	public Guid Id { get; private set; } = Guid.NewGuid();

	public int RaidId => rules.Id;

	public string Content => rules.Id.ToString(CultureInfo.InvariantCulture);

	public string RulesHash => rules.RulesFingerprint;

	public string Difficulty { get; }

	public long Leader { get; private set; }

	public RunState State { get; private set; }

	public int PhaseIndex => phaseIndex;

	public PvfModernRaidCatalog.Phase Phase => phase.Rules;

	public ModernRaidPhase RuntimePhase => phase;

	public DateTimeOffset ReadyAt => readyAt;

	public DateTimeOffset? Deadline => deadline;

	public DateTimeOffset? PhaseBreakAt => phaseBreakAt;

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

	public bool HasAuction
	{
		get
		{
			if ((object)rules.AuctionTiming != null)
			{
				if (IsNabel)
				{
					return Difficulty == "hard" && rules.AuctionProbability > 0;
				}
				return true;
			}
			return false;
		}
	}

	public IReadOnlyCollection<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlyCollection<Member> ActiveMembers => (from m in members.Values
		where !m.Expired
		orderby m.Seat
		select m).ToArray();

	public IReadOnlySet<int> ActiveDungeons => activeDungeons.Concat(worldBattles.Values.Select((WorldBattle b) => b.Dungeon)).Concat(mistRelays.Values.Select((MistRelay r) => r.Dungeon)).ToHashSet();

	internal static bool ReleasedFromRecruitment(Member member, RunState state, bool participated) =>
		member.Withdrawn || member.Expired;

	internal bool ReleasedFromRecruitment(Member member) => ReleasedFromRecruitment(member, State, participants.Contains(member.Character));

	public IReadOnlyCollection<long> Participants => participants;

	public IReadOnlyCollection<long> Acknowledgements => acknowledgements;

	public byte[] FrozenReward => frozenReward.ToArray();

	public byte[] RewardDraw => rewardDraw.ToArray();

	private int ConnectedCount => Enumerable.Count(members.Values, (Member m) => IsConnected(m.Character));

	public bool HasEnteredInae => inaeMoveSerial != 0;

	public IReadOnlyDictionary<long, InaePendingMove> InaePendingMoves => inaePending;

	public bool IsInae => rules.Inae != null;

    internal uint? MonsterPieceReward => Cn110RaidMonsterPieces.Select(rules.MonsterPieceRewards, IsNabel, IsInae, Difficulty);

	public IReadOnlyDictionary<long, InaeVisit> InaeVisits => inaeVisits;

	public PvfInaeCatalog InaeRules => rules.Inae ?? throw new InvalidDataException("Not an Inae run");

	public RaidMapOrders.Snapshot MapOrders
	{
		get
		{
			RaidMapOrders raidMapOrders = mapOrders;
			int num = PhaseIndex;
			RunState state = State;
			bool active = (uint)(state - 1) <= 1u;
			return raidMapOrders.Capture(num, active);
		}
	}

	public IReadOnlyCollection<MistChoice> MistChoices => mistChoices.Values.ToArray();

	public IReadOnlyCollection<MistDungeonClear> MistDungeonClears => (from c in mistDungeonClears
		orderby c.Character, c.Phase, c.Dungeon
		select c).ToArray();

	public int MistLastActor => mistLastActor;

	public IReadOnlyCollection<MistActor> MistActors => mistActors.Values.Where((MistActor a) => activeDungeons.Contains(a.Dungeon)).ToArray();

	public IReadOnlyList<MistBeastPulse> MistBeastPulses => mistBeastPulses.ToArray();

	public long MistBeastPulseSerial => mistBeastPulseSerial;

	public IReadOnlyCollection<MistRelay> MistRelays => (from r in mistRelays.Values
		orderby r.Party
		select r with
		{
			Members = r.Members.ToArray()
		}).ToArray();

	public IReadOnlyCollection<MistRoomPosition> MistRooms => mistRooms.Values.Where((MistRoomPosition p) => activeDungeons.Contains(p.Dungeon)).ToArray();

	public IReadOnlyCollection<MistStaticBattle> MistStaticBattles => mistStaticBattles.Values.Where((MistStaticBattle b) => activeDungeons.Contains(b.Dungeon)).Select(CopyMistStatic).ToArray();

	public IReadOnlyCollection<long> MovieFinished => movieFinished.Order().ToArray();

	public bool IsFinalResult
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 5) > 2u)
			{
				if (State == RunState.PhaseResult)
				{
					return phaseIndex == phases.Length - 1;
				}
				return false;
			}
			return true;
		}
	}

	public bool IsNabel => rules.Nabel != null;

	public byte NabelModeValue => PvfNabelCatalog.ModeValue(Difficulty);

	public DateTimeOffset? NabelStartedAt
	{
		get
		{
			if (!IsNabel)
			{
				return null;
			}
			return phaseStartedAt;
		}
	}

	public IReadOnlyCollection<PartyState> Parties => (from p in parties.Values
		orderby p.Party
		select p with
		{
			Retries = p.Retries.ToArray()
		}).ToArray();

	public IReadOnlySet<long> DeadMembers => deadMembers.ToHashSet();

	private int? CoinLimit
	{
		get
		{
			int? partyCoinLimit = rules.PartyCoinLimit;
			if (!partyCoinLimit.HasValue)
			{
				if (!IsNabel && !IsInae)
				{
					return null;
				}
				return Phase.CoinLimit;
			}
			return partyCoinLimit;
		}
	}

	public IReadOnlyDictionary<long, DungeonPotionUse> DungeonPotions => dungeonPotions.ToDictionary();

	public IReadOnlyCollection<WorldBattle> WorldBattles => (from b in worldBattles.Values
		orderby b.Location
		select b with
		{
			Members = b.Members.ToArray()
		}).ToArray();

	public byte? BakalFinaleParty { get; private set; }

	public bool OpenAuction(RaidAuction auction)
	{
		if (State != RunState.Result || Auction != null || (object)rules.AuctionTiming == null || auction.Eligible.Any((long c) => !RewardEligible(c)) || auction.State != RaidAuction.Stage.Preview)
		{
			return false;
		}
		Auction = new RaidAuction(auction.Capture());
		return true;
	}

	public bool UseBakalSkill(long actor, int type, DateTimeOffset now)
	{
		bool flag = ((type < 0 || type >= 5) ? true : false);
		if (flag || !CanAct(actor, now) || !IsPartyLeader(actor) || deadMembers.Contains(actor) || !AtBattlefield(actor) || BakalBuffs == null || rules.BakalMonsters == null)
		{
			return false;
		}
		byte party = members[actor].Party;
		string text = Cn115BakalBuffProjection.Names[type];
		if (!BakalBuffs.Use(text, party, phase.Now))
		{
			return false;
		}
		if (text == "RaidBuffAddCoin")
		{
			parties[party] = parties[party] with
			{
				CoinsGranted = checked(parties[party].CoinsGranted + rules.BakalMonsters.RaidBuffs[text].ServerValue)
			};
		}
		else if (text == "RaidBuffCampTeleport")
		{
			int dungeon = rules.BakalNavigation.Slots[parties[party].Location.Value].Dungeon;
			ApplyBakalPenalty(party, dungeon, now, voluntary: false);
			WorldBattle[] array = worldBattles.Values.Where((WorldBattle b) => b.Party == party).ToArray();
			foreach (WorldBattle worldBattle in array)
			{
				phase.ReleaseWorldMonster(worldBattle.Location, worldBattle.Generation);
				worldBattles.Remove(worldBattle.Location);
				phase.GiveUpDungeon(worldBattle.Dungeon);
			}
			ReturnBakalPartyToCamp(party);
			SynchronizePhase(now);
		}
		return true;
	}

	private void ObserveBakalBuffs()
	{
		if (BakalBuffs == null)
		{
			return;
		}
		ModernRaidPhase.Checkpoint checkpoint = phase.Capture();
		foreach (var (key, monsterName) in checkpoint.WorldMonsters.OrderBy((KeyValuePair<int, string> p) => p.Key))
		{
			BakalBuffs.Observe(checkpoint.WorldGenerations[key], monsterName);
		}
		foreach (WorldBattle value in worldBattles.Values)
		{
			BakalBuffs.Observe(value.Generation, value.Monster);
		}
	}

	private void AdvanceBakalBuffs()
	{
		if (BakalBuffs == null)
		{
			return;
		}
		ObserveBakalBuffs();
		BakalBuffs.Advance(phase.Now);
		ModernRaidPhase.Effect[] array = phase.TakeEffects("add bakal raid buff");
		int num = 0;
		while (num < array.Length)
		{
			PvfToken[] values = array[num].Values;
			if (values != null && values.Length == 2)
			{
				PvfToken pvfToken = values[0];
				if ((object)pvfToken != null && pvfToken.Kind == 0)
				{
					int bits = pvfToken.Bits;
					if (bits >= 0 && bits < 5)
					{
						PvfToken pvfToken2 = values[1];
						if ((object)pvfToken2 != null && pvfToken2.Kind == 0 && pvfToken2.Bits >= 0)
						{
							BakalBuffs.AddCharge(Cn115BakalBuffProjection.Names[pvfToken.Bits], pvfToken2.Bits);
							num++;
							continue;
						}
					}
				}
			}
			throw new InvalidDataException("Invalid authored Bakal raid buff grant");
		}
	}

	private void GrantBakalBuffs(WorldBattle battle, DateTimeOffset now)
	{
		if (BakalBuffs == null)
		{
			return;
		}
		BakalBuffs.Observe(battle.Generation, battle.Monster);
		string[] array = BakalBuffs.Grant(battle.Generation, battle.Party, phase.Now);
		foreach (string text in array)
		{
			if (text != "StackablePotion")
			{
				throw new InvalidDataException("Unmapped instant Bakal party effect");
			}
			int serverValue = rules.BakalMonsters.Buffs[text].ServerValue;
			foreach (Member item in ActiveMembers.Where((Member m) => m.Party == battle.Party))
			{
				potionsGranted[item.Character] = checked(potionsGranted.GetValueOrDefault(item.Character) + serverValue);
			}
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(1, Id, RaidId, Content, RulesHash, Difficulty, Leader, State, phaseIndex, Members.ToArray(), phase.Capture(), activeDungeons.Order().ToArray(), participants.Order().ToArray(), acknowledgements.Order().ToArray(), readyAt, deadline, phaseBreakAt, frozenReward.ToArray(), rewardDraw.ToArray())
		{
			MapOrders = MapOrders,
			PhaseStartedAt = phaseStartedAt,
			BattleMembers = battleMembers.ToDictionary((KeyValuePair<int, long[]> p) => p.Key, (KeyValuePair<int, long[]> p) => p.Value.ToArray()),
			ClearCounts = clearCounts.ToDictionary((KeyValuePair<long, int[]> p) => p.Key, (KeyValuePair<long, int[]> p) => p.Value.ToArray()),
			WorldBattles = WorldBattles.ToArray(),
			Recruitment = CopyRecruitment(Recruitment),
			PartyStateVersion = 1,
			Parties = Parties.ToArray(),
			DeadMembers = deadMembers.Order().ToArray(),
			BakalFinaleParty = BakalFinaleParty,
			MovieFinished = MovieFinished.ToArray(),
			Auction = Auction?.Capture(),
			PotionsUsed = potionsUsed.ToDictionary(),
			PotionsGranted = potionsGranted.ToDictionary(),
			DungeonPotions = dungeonPotions.ToDictionary(),
			BakalBuffs = BakalBuffs?.Capture(),
			MistChoices = MistChoices.ToArray(),
			MistActors = MistActors.ToArray(),
			MistStaticBattles = MistStaticBattles.ToArray(),
			MistDungeonClears = MistDungeonClears.ToArray(),
			MistRooms = MistRooms.Select((MistRoomPosition p) => p with
			{
				Placement = p.Placement.ToArray()
			}).ToArray(),
			MistRelays = MistRelays.ToArray(),
			MistActorSerial = mistActorSerial,
			MistLastActor = mistLastActor,
			MistElements = mistElements.ToDictionary(),
			MistBeastPulses = mistBeastPulses.ToArray(),
			MistBeastPulseSerial = mistBeastPulseSerial,
			MistWeatherPulses = mistWeatherPulses.ToArray(),
			MistWeatherPulseSerial = mistWeatherPulseSerial,
			MistTerminusPulses = mistTerminusPulses.ToArray(),
			MistTerminusPulseSerial = mistTerminusPulseSerial,
			MistDamageOffsets = mistDamageOffsets.ToDictionary((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value, StringComparer.Ordinal),
			MistDamageLastReported = mistDamageLastReported.ToDictionary((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value, StringComparer.Ordinal),
			InaeVisits = inaeVisits.Values.ToArray(),
			InaeMoveSerial = inaeMoveSerial,
			InaeAppliedPenalty = inaeAppliedPenalty,
			InaeAppliedCoins = inaeAppliedCoins,
			InaeAppliedPause = inaeAppliedPause,
			InaeVanityGeneration = inaeVanityGeneration,
			InaePendingMoves = inaePending.Values.ToArray(),
			InaePhaseRevives = inaePhaseRevives.ToDictionary(),
            InaeMapVotesR178 = inaeMapVotesR178.Values.Select(vote => vote with
            {
                RequestBody = vote.RequestBody.ToArray(),
                Members = vote.Members.ToArray()
            }).ToArray(),
            ProgressCommitR311 = new Dictionary<long, Cn110ModernRaidProgressCommitR311>(progressCommitR311)
		};
	}

	private ModernRaidRun(PvfModernRaidCatalog.Entry rules, Checkpoint saved, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		ModernRaidRun modernRaidRun = this;
		this.rules = rules;
		SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		Id = saved.Id;
		Difficulty = saved.Difficulty;
		Leader = saved.Leader;
		State = saved.State;
		Recruitment = CopyRecruitment(saved.Recruitment);
		phases = rules.PhasesFor(Difficulty);
		phaseIndex = saved.PhaseIndex;
		readyAt = saved.ReadyAt;
		deadline = saved.Deadline;
		phaseBreakAt = saved.PhaseBreakAt;
		phaseStartedAt = saved.PhaseStartedAt ?? ((!saved.Deadline.HasValue) ? ((DateTimeOffset?)null) : new DateTimeOffset?(saved.ReadyAt));
		frozenReward = saved.FrozenReward.ToArray();
		rewardDraw = saved.RewardDraw.ToArray();
		Member[] array = saved.Members;
		foreach (Member member in array)
		{
			members.Add(member.Character, member);
		}
		foreach (KeyValuePair<int, long[]> battleMember in saved.BattleMembers)
		{
			battleMembers.Add(battleMember.Key, battleMember.Value.ToArray());
		}
		array = saved.Members;
		int i;
		for (i = 0; i < array.Length; i++)
		{
			Member member2 = array[i];
			clearCounts.Add(member2.Character, saved.ClearCounts.TryGetValue(member2.Character, out int[] value) ? value.ToArray() : new int[phases.Length]);
		}
		activeDungeons.UnionWith(saved.ActiveDungeons);
		participants.UnionWith(saved.Participants);
		acknowledgements.UnionWith(saved.Acknowledgements);
		movieFinished.UnionWith(saved.MovieFinished);
		phase = ModernRaidPhase.Restore(phases[phaseIndex], saved.Phase, SquadFriendly);
		RestoreWorldBattles(saved);
		InitializeParties();
		RestoreMistRelays(saved);
		RestoreParties(saved);
		RestorePotions(saved);
		RestoreMistChoices(saved);
		RestoreMistActors(saved);
		RestoreMistStatics(saved);
		RestoreMistDungeonClears(saved);
		RestoreMistRooms(saved);
		RestoreMistBeasts(saved);
		RestoreMistWeatherTimeline(saved);
		RestoreMistTerminusTimeline(saved);
		if (saved.MistDamageOffsets != null)
		{
			foreach (KeyValuePair<string, int> entry in saved.MistDamageOffsets)
			{
				if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value >= 0)
				{
					mistDamageOffsets[entry.Key] = entry.Value;
				}
			}
		}
		if (saved.MistDamageLastReported != null)
		{
			foreach (KeyValuePair<string, int> entry in saved.MistDamageLastReported)
			{
				if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value >= 0)
				{
					mistDamageLastReported[entry.Key] = entry.Value;
				}
			}
		}
		RestoreInaeVisits(saved);
        RestoreInaeMapVotesR178(saved);
        RestoreProgressCommitR311(saved.ProgressCommitR311);
		mapOrders.Restore(RaidId, PhaseIndex, saved.MapOrders);
		if (rules.BakalMonsters == null != ((object)saved.BakalBuffs == null))
		{
			throw new InvalidDataException("Missing or unexpected Bakal buff checkpoint");
		}
		BakalBuffState.Checkpoint bakalBuffs = saved.BakalBuffs;
		if ((object)bakalBuffs != null)
		{
			BakalBuffs = BakalBuffState.Restore(rules.BakalMonsters, Difficulty == "hard", bakalBuffs, saved.Phase.WorldSerial, parties.Keys.ToHashSet(), phase.Now);
			foreach (KeyValuePair<int, string> worldMonster in saved.Phase.WorldMonsters)
			{
				worldMonster.Deconstruct(out i, out var value2);
				int location = i;
				string name = value2;
				if (!bakalBuffs.Rewards.Any((BakalBuffState.Reward r) => r.Generation == saved.Phase.WorldGenerations[location] && r.Monster == name))
				{
					throw new InvalidDataException("Missing frozen Bakal monster reward");
				}
			}
		}
		byte? bakalFinaleParty = saved.BakalFinaleParty;
		if (bakalFinaleParty.HasValue)
		{
			byte valueOrDefault = bakalFinaleParty.GetValueOrDefault();
			PvfBakalEncounters bakalEncounters = rules.BakalEncounters;
			if (bakalEncounters == null || !parties.ContainsKey(valueOrDefault) || phase.DungeonStates.GetValueOrDefault(bakalEncounters.Palace.Dungeon) != "clear" || phase.Symbol("bakal phase") != 2)
			{
				throw new InvalidDataException("Invalid Bakal finale owner");
			}
		}
		BakalFinaleParty = saved.BakalFinaleParty;
		if ((object)saved.Auction != null)
		{
			RunState state = State;
			if ((uint)(state - 7) > 1u || (object)rules.AuctionTiming == null || saved.Auction.Eligible.Any((long c) => !modernRaidRun.RewardEligible(c)) || (State == RunState.Complete && saved.Auction.State != RaidAuction.Stage.Complete))
			{
				throw new InvalidDataException("Auction is outside its earned result");
			}
			Auction = new RaidAuction(saved.Auction);
		}
	}

	public static ModernRaidRun Restore(PvfModernRaidCatalog.Entry rules, Checkpoint saved, DateTimeOffset now, bool disconnect = true, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		PvfModernRaidCatalog.Phase[] selectedPhases = rules.PhasesFor(saved.Difficulty);
		RecruitmentState recruitment = saved.Recruitment;
		bool flag = (object)recruitment != null;
		if (flag)
		{
			bool flag2 = recruitment.Vote == Guid.Empty;
			if (!flag2)
			{
				ushort num = (ushort)recruitment.Key;
				bool flag3 = ((num == 0 || num == ushort.MaxValue) ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2 || recruitment.Key != RaidRosterCn115.MakeKey((ushort)recruitment.Key, recruitment.Server, recruitment.Channel) || recruitment.Options.Raid != rules.Id || recruitment.Options.NativeOptions.Length != 6;
			if (!flag4)
			{
				int num2 = recruitment.Options.Title.Length;
				bool flag3 = ((num2 < 1 || num2 > 255) ? true : false);
				flag4 = flag3;
			}
			bool hardOption = recruitment.Options.NativeOptions[1] != 0
				|| ((rules.Id == 14 || rules.Id == 15) && recruitment.Options.NativeOptions[4] == 1);
			flag = flag4 || ((ReadOnlySpan<byte>)recruitment.Options.Title).Contains((byte)0) || hardOption != (saved.Difficulty == "hard");
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid modern raid recruitment checkpoint");
		}
		ValidateFormation(saved.Members, rules, saved.Difficulty);
		flag = saved.Version != 1 || saved.Id == Guid.Empty || saved.RaidId != rules.Id || saved.Content != rules.Id.ToString(CultureInfo.InvariantCulture) || saved.RulesHash != rules.RulesFingerprint || !Enum.IsDefined(saved.State) || saved.State == RunState.Intermission || NormalizeDifficulty(saved.Difficulty, rules) != saved.Difficulty || saved.PhaseIndex < 0 || saved.PhaseIndex >= selectedPhases.Length;
		if (!flag)
		{
			int num2 = saved.Members.Length;
			bool flag4 = ((num2 < 1 || num2 > 64) ? true : false);
			flag = flag4;
		}
		if (flag || saved.Members.Length > rules.RaidMemberMax || !saved.Members.Any((Member m) => m.Character == saved.Leader) || saved.Members.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection < 0 || m.Connection == 0 != m.DisconnectedAt.HasValue || (m.Expired && !m.DisconnectedAt.HasValue) || (m.Withdrawn && (!m.Expired || m.Connection != 0))) || saved.Members.Select((Member m) => m.Account).Distinct().Count() != saved.Members.Length || saved.Members.Select((Member m) => m.Character).Distinct().Count() != saved.Members.Length || (from m in saved.Members
			where m.Connection > 0
			select m.Connection).Distinct().Count() != saved.Members.Count((Member m) => m.Connection > 0) || saved.Members.Any((Member m) => m.Seat >= rules.RaidMemberMax) || saved.Members.Select((Member m) => m.Seat).Distinct().Count() != saved.Members.Length || saved.ActiveDungeons.Distinct().Count() != saved.ActiveDungeons.Length || !saved.BattleMembers.Keys.ToHashSet().SetEquals(saved.ActiveDungeons) || saved.BattleMembers.Values.Any((long[] group) => group.Length < 1 || group.Length > rules.PartyMemberMax || group.Any((long id) => !saved.Participants.Contains(id))) || saved.BattleMembers.Values.SelectMany((long[] group) => group).Distinct().Count() != saved.BattleMembers.Values.Sum((long[] group) => group.Length) || saved.ClearCounts.Any((KeyValuePair<long, int[]> pair) => !saved.Members.Any((Member m) => m.Character == pair.Key) || pair.Value.Length != selectedPhases.Length || pair.Value.Any((int c) => c < 0)) || saved.ActiveDungeons.Any((int d) => !selectedPhases[saved.PhaseIndex].Dungeons.Any((PvfModernRaidCatalog.Dungeon x) => x.Index == d)) || saved.Participants.Distinct().Count() != saved.Participants.Length || saved.Acknowledgements.Distinct().Count() != saved.Acknowledgements.Length || saved.Participants.Any((long id) => !saved.Members.Any((Member m) => m.Character == id)) || saved.Acknowledgements.Any((long id) => !saved.Participants.Contains(id)) || saved.FrozenReward.Length > 2097152 || saved.RewardDraw.Length > 524288)
		{
			throw new InvalidDataException("Invalid modern raid checkpoint identity");
		}
		ValidateNabelAuctionRecoveryR125(saved);
        ValidateAuctionProjectionR174(saved);
        ValidateFailureDeliveryR175(saved);
        ValidateNabelWorldProjectionR176(saved);
        ValidateInaeWorldProjectionR177(saved);
        ValidateResultCardCursorR390(saved);
        ValidateResultHeaderR490(saved);
        ValidateAuctionWireR530(saved);
        ValidateWireIdentityR700(saved);
        ValidateInaeMapVotesR178(saved);
        ValidateProgressCommitR311(saved);
		ValidateBakalProjectionR169(saved);
		ValidateCombatResourceDeliveryR172(saved);
		if (saved.Phase.RulesFingerprint != selectedPhases[saved.PhaseIndex].RulesFingerprint)
		{
			throw new InvalidDataException("Modern raid checkpoint phase rules differ");
		}
		RunState state = saved.State;
		flag = (uint)(state - 7) <= 1u;
		bool flag5 = flag;
		flag = saved.MovieFinished.Distinct().Count() != saved.MovieFinished.Length || saved.MovieFinished.Any((long id) => !saved.Members.Any((Member m) => m.Character == id));
		if (!flag)
		{
			bool flag4 = saved.MovieFinished.Length != 0;
			if (flag4)
			{
				state = saved.State;
				bool flag2 = ((state == RunState.PhaseResult || (uint)(state - 5) <= 4u) ? true : false);
				flag4 = !flag2;
			}
			flag = flag4;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid modern raid movie checkpoint");
		}
		if (flag5 != (saved.FrozenReward.Length != 0) || (saved.State == RunState.Complete && saved.Participants.Any((long id) => !saved.Acknowledgements.Contains(id) && !saved.Members.Single((Member m) => m.Character == id).Expired)))
		{
			throw new InvalidDataException("Inconsistent modern raid checkpoint transition");
		}
		ModernRaidRun modernRaidRun = new ModernRaidRun(rules, saved, squadFriendly);
		if (disconnect)
		{
			Member[] array = modernRaidRun.members.Values.ToArray();
			foreach (Member member in array)
			{
				modernRaidRun.members[member.Character] = member with
				{
					Connection = 0L,
					DisconnectedAt = (member.DisconnectedAt ?? now)
				};
			}
			KeyValuePair<int, long>[] array2 = modernRaidRun.phase.EngagedWorldMonsters.ToArray();
			for (int num2 = 0; num2 < array2.Length; num2++)
			{
				KeyValuePair<int, long> keyValuePair = array2[num2];
				modernRaidRun.phase.ReleaseWorldMonster(keyValuePair.Key, keyValuePair.Value);
			}
			modernRaidRun.ReleaseMistTerminusReadiness();
			modernRaidRun.ReleaseMistMuBattleState();
			modernRaidRun.activeDungeons.Clear();
			modernRaidRun.battleMembers.Clear();
			modernRaidRun.worldBattles.Clear();
			modernRaidRun.mistActors.Clear();
			modernRaidRun.mistStaticBattles.Clear();
			modernRaidRun.mistRooms.Clear();
			modernRaidRun.mistRelays.Clear();
			modernRaidRun.deadMembers.Clear();
			modernRaidRun.dungeonPotions.Clear();
			if (modernRaidRun.IsInae)
			{
				long[] array3 = modernRaidRun.inaePending.Keys.ToArray();
				foreach (long character in array3)
				{
					modernRaidRun.CancelInaeMove(character);
				}
				modernRaidRun.ClearInaeMapVotesR178();
				modernRaidRun.UpdateInaeOccupancy();
			}
			PartyState[] array4 = modernRaidRun.parties.Values.ToArray();
			foreach (PartyState partyState in array4)
			{
				if (modernRaidRun.RaidId == 8 && rules.BakalNavigation != null)
				{
					modernRaidRun.ReturnBakalPartyToCamp(partyState.Party, notify: false);
					continue;
				}
				if (modernRaidRun.IsNabel)
				{
					modernRaidRun.ReleaseNabelHold(partyState.Party);
				}
				modernRaidRun.parties[partyState.Party] = modernRaidRun.parties[partyState.Party] with
				{
					Location = null,
					NabelBattle = null
				};
				if (modernRaidRun.IsNabel)
				{
					modernRaidRun.phase.SetNabelParty(partyState.Party, 0, 0);
				}
			}
			if (modernRaidRun.State == RunState.Fighting)
			{
				modernRaidRun.State = RunState.Waiting;
			}
		}
		return modernRaidRun;
	}

	private static RecruitmentState? CopyRecruitment(RecruitmentState? source)
	{
		if ((object)source != null)
		{
			return source with
			{
				Options = source.Options with
				{
					Title = source.Options.Title.ToArray(),
					NativeOptions = source.Options.NativeOptions.ToArray()
				}
			};
		}
		return null;
	}

	public bool Owns(long account, long character, long connection)
	{
		if (connection > 0 && members.TryGetValue(character, out Member value) && value.Account == account && value.Connection == connection && !value.Expired)
		{
			return !value.DisconnectedAt.HasValue;
		}
		return false;
	}

	public static bool AllowSmallGroupStart { get; set; }

	private int EffectiveMinimumStart => AllowSmallGroupStart ? 1 : rules.RaidStartMinimumMember;

	public ModernRaidRun(PvfModernRaidCatalog.Entry rules, string difficulty, long leader, IReadOnlyList<Member> roster, DateTimeOffset now, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		this.rules = rules ?? throw new ArgumentNullException("rules");
		SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		Difficulty = NormalizeDifficulty(difficulty, rules);
		phases = rules.PhasesFor(Difficulty);
		Leader = leader;
		if (phases.Length == 0 || rules.RulesFingerprint.Length != 64 || rules.RulesFingerprint.Any((char c) => !Uri.IsHexDigit(c)) || roster.Count < 1 || roster.Count > rules.RaidMemberMax || roster.Count < EffectiveMinimumStart || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.DisconnectedAt.HasValue || m.Expired) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count)
		{
			throw new ArgumentException("Invalid modern raid roster or rules", "roster");
		}
		ValidateFormation(roster, rules, Difficulty);
		Member[] array = roster.Select((Member m, int i) => m with
		{
			Seat = ((m.Seat == byte.MaxValue) ? checked((byte)i) : m.Seat)
		}).ToArray();
		if (array.Any((Member m) => m.Seat >= rules.RaidMemberMax) || array.Select((Member m) => m.Seat).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Raid roster has duplicate or out-of-range seats");
		}
		Member[] array2 = array;
		foreach (Member member in array2)
		{
			members.Add(member.Character, member);
			clearCounts.Add(member.Character, new int[phases.Length]);
		}
		InitializeParties();
		phaseIndex = 0;
		phase = new ModernRaidPhase(phases[0], now, BitConverter.ToUInt32(Id.ToByteArray()), SquadFriendly);
		PvfBakalMonsterCatalog bakalMonsters = rules.BakalMonsters;
		if (bakalMonsters != null)
		{
			BakalBuffs = new BakalBuffState(bakalMonsters, Difficulty == "hard", BitConverter.ToUInt32(Id.ToByteArray(), 4));
			ObserveBakalBuffs();
		}
		State = RunState.Countdown;
		readyAt = now.AddSeconds(Math.Max(0, rules.StartDelayTime));
	}

	public bool Start(long actor, DateTimeOffset now)
	{
		bool flag = actor != Leader;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 1u;
			flag = !flag2;
		}
		if (flag || now < readyAt || !IsConnected(actor) || ConnectedCount < EffectiveMinimumStart)
		{
			return false;
		}
		DateTimeOffset? dateTimeOffset = phaseStartedAt;
		if (!dateTimeOffset.HasValue)
		{
			phaseStartedAt = now;
			phase = new ModernRaidPhase(phases[phaseIndex], now, BitConverter.ToUInt32(Id.ToByteArray()), SquadFriendly);
			int num = PhaseSeconds();
			deadline = ((num > 0) ? new DateTimeOffset?(now.AddSeconds(num)) : ((DateTimeOffset?)null));
			StartNabel();
		}
		State = RunState.Fighting;
		AdvancePhase(now);
		return State == RunState.Fighting;
	}

	public bool Join(Member member)
	{
		DateTimeOffset? dateTimeOffset = phaseStartedAt;
		if (!dateTimeOffset.HasValue)
		{
			RunState state = State;
			if ((state == RunState.Countdown || state == RunState.Waiting) && member.Account >= 0 && member.Character > 0 && member.Connection > 0 && !member.DisconnectedAt.HasValue && !member.Expired && members.Count < rules.RaidMemberMax && !members.Values.Any((Member m) => m.Account == member.Account || m.Character == member.Character || m.Connection == member.Connection) && member.Party <= ((!(Difficulty == "hard")) ? rules.RaidPartyMax : (rules.HardRaidPartyMax ?? rules.RaidPartyMax)) && (member.Party <= 0 || Enumerable.Count(members.Values, (Member m) => m.Party == member.Party) < rules.PartyMemberMax))
			{
				byte seat = (from i in Enumerable.Range(0, rules.RaidMemberMax)
					select checked((byte)i)).First((byte i) => members.Values.All((Member m) => m.Seat != i));
				members.Add(member.Character, member with
				{
					Seat = seat
				});
				clearCounts.Add(member.Character, new int[phases.Length]);
				InitializeParties();
				return true;
			}
		}
		return false;
	}

	public bool Leave(long character)
	{
		DateTimeOffset? dateTimeOffset = phaseStartedAt;
		if (!dateTimeOffset.HasValue)
		{
			RunState state = State;
			if ((state == RunState.Countdown || state == RunState.Waiting) && character != Leader)
			{
				if (!members.Remove(character, out Member member))
				{
					return false;
				}
				clearCounts.Remove(character);
				if (member.Party > 0 && members.Values.All((Member m) => m.Party != member.Party))
				{
					parties.Remove(member.Party);
				}
				return true;
			}
		}
		return false;
	}

	public bool WithdrawMember(long character, DateTimeOffset now)
	{
		if (!members.TryGetValue(character, out Member value))
		{
			return false;
		}
		if (value.Withdrawn)
		{
			return true;
		}
		bool flag = value.Expired;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (((uint)state <= 2u || state == RunState.Failed) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		members[character] = value with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true,
			Withdrawn = true
		};
		deadMembers.Remove(character);
		if (IsInae)
		{
			CancelInaeMove(character);
			PruneInaeMapVotesR178();
			UpdateInaeOccupancy();
		}
		ExpireBattles();
		if (Leader == character)
		{
			Member member = ActiveMembers.FirstOrDefault();
			if ((object)member != null)
			{
				Leader = member.Character;
			}
		}
		if (ActiveMembers.Count == 0)
		{
			Fail();
			CloseFailed();
		}
		return true;
	}

	public bool EnterDungeon(long actor, int dungeon, DateTimeOffset now, IReadOnlyCollection<long>? party = null)
	{
		long[] array = party?.ToArray() ?? new long[1] { actor };
		if (!CanAct(actor, now) || State != RunState.Fighting || ActiveDungeons.Contains(dungeon) || !phase.DungeonStates.ContainsKey(dungeon) || array.Length < 1 || array.Length > rules.PartyMemberMax || !array.Contains(actor) || array.Distinct().Count() != array.Length || array.Any((long id) => !IsConnected(id) || InBattle(id) || !CanEnterBakalDungeon(id, dungeon, now)))
		{
			return false;
		}
		if (!phase.EnterDungeon(dungeon))
		{
			return false;
		}
		activeDungeons.Add(dungeon);
		battleMembers.Add(dungeon, array);
		participants.UnionWith(array);
		return true;
	}

	public bool ClearDungeon(long actor, int dungeon, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || !activeDungeons.Contains(dungeon) || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor))
		{
			return false;
		}
		if (!phase.ClearDungeon(dungeon))
		{
			return false;
		}
		foreach (long item in value.Where((long id) => !members[id].Expired))
		{
			clearCounts[item][phaseIndex]++;
		}
		activeDungeons.Remove(dungeon);
		battleMembers.Remove(dungeon);
		foreach (long key in (from p in mistRooms
			where p.Value.Dungeon == dungeon
			select p.Key).ToArray())
		{
			mistRooms.Remove(key);
		}
		SynchronizePhase(now);
		return true;
	}

	public bool ClearDiregieFinalPhase(long actor, DateTimeOffset now)
	{
		bool inActiveFight = State == RunState.Fighting || (State == RunState.Waiting && phaseStartedAt.HasValue);
		bool hasConnectedMember = IsConnected(actor) || members.Keys.Any(IsConnected);
		if (RaidId != 14 || !members.TryGetValue(actor, out Member actorMember) || actorMember.Expired || !hasConnectedMember || !inActiveFight || !phase.ClearPhase())
		{
			return false;
		}
		HashSet<long> clearedActors = new HashSet<long> { actor };
		foreach (KeyValuePair<long, Member> entry in members)
		{
			if (!entry.Value.Expired)
			{
				clearedActors.Add(entry.Key);
			}
		}
		foreach (long item in clearedActors)
		{
			if (members.TryGetValue(item, out Member member) && !member.Expired)
			{
				participants.Add(item);
				clearCounts[item][phaseIndex] = Math.Max(clearCounts[item][phaseIndex] + 1, Phase.MinimalDungeonClearCount);
			}
		}
		activeDungeons.Clear();
		battleMembers.Clear();
		worldBattles.Clear();
		deadMembers.Clear();
		deadline = null;
		phaseBreakAt = now;
		State = RunState.Succeeded;
		return true;
	}

	public bool ClearMichaelaPhase(long actor, DateTimeOffset now)
	{
		if (RaidId != 15 || !IsConnected(actor) || deadMembers.Contains(actor) || State != RunState.Fighting)
		{
			return false;
		}
		HashSet<long> clearedActors = new HashSet<long> { actor };
		foreach (KeyValuePair<long, Member> entry in members)
		{
			if (!entry.Value.Expired)
			{
				clearedActors.Add(entry.Key);
			}
		}
		foreach (long item in clearedActors)
		{
			if (members.TryGetValue(item, out Member member) && !member.Expired)
			{
				participants.Add(item);
				clearCounts[item][phaseIndex] = Math.Max(clearCounts[item][phaseIndex] + 1, Phase.MinimalDungeonClearCount);
			}
		}
		activeDungeons.Clear();
		battleMembers.Clear();
		worldBattles.Clear();
		deadMembers.Clear();
		deadline = null;
		phaseBreakAt = now;
		State = RunState.Succeeded;
		return true;
	}

	public bool KillBoss(long actor, int boss, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting)
		{
			return false;
		}
		participants.Add(actor);
		if (!phase.KillBoss(boss))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool KillObject(long actor, string name, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting)
		{
			return false;
		}
		participants.Add(actor);
		if (!phase.KillObject(name))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool GiveUp(long actor, int dungeon, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || !activeDungeons.Contains(dungeon) || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor))
		{
			return false;
		}
		if (!phase.GiveUpDungeon(dungeon))
		{
			return false;
		}
		activeDungeons.Remove(dungeon);
		battleMembers.Remove(dungeon);
		foreach (long key in (from p in mistRooms
			where p.Value.Dungeon == dungeon
			select p.Key).ToArray())
		{
			mistRooms.Remove(key);
		}
		SynchronizePhase(now);
		return true;
	}

	public void Advance(DateTimeOffset now)
	{
		ExpireDisconnected(now);
	}

	private void AdvanceCore(DateTimeOffset now)
	{
		RunState state = State;
		bool flag = (uint)state <= 1u;
		if (flag && now >= readyAt)
		{
			if (IsConnected(Leader) && ConnectedCount >= EffectiveMinimumStart)
			{
				Start(Leader, now);
			}
			else
			{
				State = RunState.Waiting;
			}
		}
		if (State == RunState.Fighting)
		{
			goto IL_007c;
		}
		DateTimeOffset? dateTimeOffset;
		if (State == RunState.Waiting)
		{
			dateTimeOffset = phaseStartedAt;
			if (dateTimeOffset.HasValue)
			{
				goto IL_007c;
			}
		}
		goto IL_0083;
		IL_0083:
		if (State != RunState.PhaseResult)
		{
			return;
		}
		dateTimeOffset = phaseBreakAt;
		if (!dateTimeOffset.HasValue)
		{
			return;
		}
		DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
		if (now >= valueOrDefault)
		{
			if (phaseIndex == phases.Length - 1)
			{
				ClearInaeMapVotesR178();
				State = RunState.Succeeded;
				return;
			}
			phaseIndex++;
			mapOrders.Reset(phaseIndex);
			phase = new ModernRaidPhase(phases[phaseIndex], now, phase.Capture().RandomState, SquadFriendly);
			phaseStartedAt = now;
			activeDungeons.Clear();
			battleMembers.Clear();
			worldBattles.Clear();
			mistRelays.Clear();
			mistRooms.Clear();
			mistDamageOffsets.Clear();
			mistDamageLastReported.Clear();
			ClearInaeMapVotesR178();
			deadMembers.Clear();
			phaseBreakAt = null;
			int num = PhaseSeconds();
			deadline = ((num > 0) ? new DateTimeOffset?(now.AddSeconds(num)) : ((DateTimeOffset?)null));
			State = RunState.Fighting;
		}
		return;
		IL_007c:
		AdvancePhase(now);
		goto IL_0083;
	}

	public bool Continue(long actor, DateTimeOffset now)
	{
		if (actor == Leader && State == RunState.PhaseResult)
		{
			DateTimeOffset? dateTimeOffset = phaseBreakAt;
			if (dateTimeOffset.HasValue)
			{
				DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
				if (!(now < valueOrDefault))
				{
					Advance(now);
					RunState state = State;
					if (state == RunState.Fighting || state == RunState.Succeeded)
					{
						return true;
					}
					return false;
				}
			}
		}
		return false;
	}

	public bool FreezeReward(byte[] payload)
	{
		RunState state = State;
		bool flag = state != RunState.Succeeded && state != RunState.Result;
		if (!flag)
		{
			int num = payload.Length;
			bool flag2 = ((num > 2097152 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		if (frozenReward.Length != 0 && !((ReadOnlySpan<byte>)frozenReward.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)payload))
		{
			return false;
		}
		frozenReward = payload.ToArray();
		State = RunState.Result;
		return true;
	}

	public bool SaveRewardDraw(byte[] payload)
	{
		RunState state = State;
		bool flag = state != RunState.Succeeded && state != RunState.Result;
		if (!flag)
		{
			int num = payload.Length;
			bool flag2 = ((num > 524288 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		if (rewardDraw.Length != 0 && !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)payload))
		{
			return false;
		}
		rewardDraw = payload.ToArray();
		return true;
	}

	public bool Acknowledge(long actor)
	{
		if (State != RunState.Result || !members.ContainsKey(actor) || !participants.Contains(actor))
		{
			return false;
		}
		acknowledgements.Add(actor);
		CompleteIfAcknowledged();
		return true;
	}

	public int Clears(long character, int index)
	{
		if (!clearCounts.TryGetValue(character, out int[] value) || index < 0 || index >= value.Length)
		{
			return 0;
		}
		return value[index];
	}

	public bool RewardEligible(long character)
	{
		if (members.TryGetValue(character, out Member value) && !value.Withdrawn && participants.Contains(character))
		{
			return Clears(character, phaseIndex) >= Phase.MinimalDungeonClearCount;
		}
		return false;
	}

	public bool CloseFailed()
	{
		if (State != RunState.Failed)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	private void CompleteIfAcknowledged()
	{
		if (State != RunState.Result)
		{
			return;
		}
		if (HasAuction)
		{
			RaidAuction? auction = Auction;
			if (auction == null || auction.State != RaidAuction.Stage.Complete)
			{
				return;
			}
		}
		if (participants.All((long id) => acknowledgements.Contains(id) || members[id].Expired))
		{
			State = RunState.Complete;
		}
	}

	public bool FinishResultDelivery()
	{
		CompleteIfAcknowledged();
		return State == RunState.Complete;
	}

	public void Fail()
	{
		RunState state = State;
		if ((uint)state <= 3u)
		{
			KeyValuePair<int, long>[] array = phase.EngagedWorldMonsters.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				KeyValuePair<int, long> keyValuePair = array[i];
				phase.ReleaseWorldMonster(keyValuePair.Key, keyValuePair.Value);
			}
			State = RunState.Failed;
			activeDungeons.Clear();
			battleMembers.Clear();
			worldBattles.Clear();
			mistRelays.Clear();
			mistRooms.Clear();
			mistDamageOffsets.Clear();
			mistDamageLastReported.Clear();
			ClearInaeMapVotesR178();
			deadMembers.Clear();
			ResetNabelParties();
		}
	}

	public bool Disconnect(long character, long connection, DateTimeOffset now)
	{
		if (!members.TryGetValue(character, out Member value) || value.Connection != connection || value.DisconnectedAt.HasValue)
		{
			return false;
		}
		if (IsInae)
		{
			if (State == RunState.Fighting && now > phase.Now)
			{
				AdvancePhase(now);
			}
			CancelInaeMove(character);
		}
		members[character] = value with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		if (IsInae)
		{
			UpdateInaeOccupancy();
		}
		return true;
	}

	public bool Reconnect(long account, long character, long connection, DateTimeOffset now)
	{
		if (!Closed && members.TryGetValue(character, out Member value) && !value.Expired && value.Account == account && !members.Values.Any((Member m) => m.Character != character && m.Connection == connection))
		{
			DateTimeOffset? disconnectedAt = value.DisconnectedAt;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
				if (connection > 0 && !(now >= valueOrDefault.AddSeconds(rules.DisconnMemberWaitTime)))
				{
					members[character] = value with
					{
						Connection = connection,
						DisconnectedAt = null
					};
					if (IsInae)
					{
						UpdateInaeOccupancy();
					}
					return true;
				}
			}
		}
		return false;
	}

	public byte[] ExpireDisconnected(DateTimeOffset now)
	{
		Member[] source = members.Values.Where((Member m) =>
		{
			if (!m.Expired)
			{
				DateTimeOffset? disconnectedAt = m.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					return now >= valueOrDefault.AddSeconds(rules.DisconnMemberWaitTime);
				}
			}
			return false;
		}).ToArray();
		foreach (IGrouping<DateTimeOffset, Member> item in from m in source
			group m by m.DisconnectedAt.Value.AddSeconds(rules.DisconnMemberWaitTime) into g
			orderby g.Key
			select g)
		{
			AdvanceCore((item.Key < phase.Now) ? phase.Now : item.Key);
			foreach (Member item2 in item)
			{
				members[item2.Character] = item2 with
				{
					Connection = 0L,
					Expired = true
				};
			}
			deadMembers.ExceptWith(item.Select((Member m) => m.Character));
			ExpireBattles();
			if (members[Leader].Expired)
			{
				Member member = (from m in members.Values
					where !m.Expired
					orderby m.DisconnectedAt.HasValue, m.Seat
					select m).FirstOrDefault();
				if ((object)member != null)
				{
					Leader = member.Character;
				}
			}
			if (members.Values.All((Member m) => m.Expired))
			{
				Fail();
			}
			if (!HasAuction)
			{
				CompleteIfAcknowledged();
			}
		}
		AdvanceCore(now);
		return source.Select((Member m) => m.Character).Order().SelectMany(BitConverter.GetBytes)
			.ToArray();
	}

	private void ExpireBattles()
	{
		ExpireWorldBattles();
		ExpireMistRelays();
		KeyValuePair<int, long[]>[] array = battleMembers.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<int, long[]> keyValuePair = array[i];
			long[] array2 = keyValuePair.Value.Where((long id) => !members[id].Expired).ToArray();
			if (array2.Length == 0)
			{
				phase.GiveUpDungeon(keyValuePair.Key);
				battleMembers.Remove(keyValuePair.Key);
				activeDungeons.Remove(keyValuePair.Key);
			}
			else
			{
				battleMembers[keyValuePair.Key] = array2;
			}
		}
		foreach (KeyValuePair<long, MistRoomPosition> entry in mistRooms.ToArray())
		{
			if (!activeDungeons.Contains(entry.Value.Dungeon)
				|| !battleMembers.TryGetValue(entry.Value.Dungeon, out long[] inDungeon)
				|| !inDungeon.Contains(entry.Key)
				|| !members.TryGetValue(entry.Key, out Member memberState)
				|| memberState.Expired)
			{
				mistRooms.Remove(entry.Key);
			}
		}
		ExpireMistTerminusRooms();
		ExpireMistMuRooms();
		foreach (int inactiveDungeon in mistActors.Keys.Where((int d) => !activeDungeons.Contains(d)).ToArray())
		{
			mistActors.Remove(inactiveDungeon);
		}
		foreach (int inactiveDungeon in mistStaticBattles.Keys.Where((int d) => !activeDungeons.Contains(d)).ToArray())
		{
			mistStaticBattles.Remove(inactiveDungeon);
		}
		ExpireNabelParties();
	}

	private void ExpireNabelParties()
	{
		if (!IsNabel || State is not (RunState.Fighting or RunState.Waiting))
		{
			return;
		}
		bool changed = false;
		PartyState[] array = parties.Values.ToArray();
		foreach (PartyState partyState in array)
		{
			if (PartyCharacters(partyState.Party).Any())
			{
				continue;
			}
			if (partyState.NabelBattle != null || partyState.Location.HasValue ||
				phase.Symbol($"party{partyState.Party} location") != 0 ||
				phase.Symbol($"party{partyState.Party} playing dungeon") != 0 ||
				phase.Symbol($"is active party{partyState.Party}") != 0)
			{
				ReleaseNabelHold(partyState.Party);
				parties[partyState.Party] = parties[partyState.Party] with
				{
					Location = null,
					NabelBattle = null
				};
				phase.SetNabelParty(partyState.Party, 0, 0);
				changed = true;
			}
		}
		if (changed)
		{
			byte[] activeParties = (from p in parties.Keys
				where PartyCharacters(p).Any()
				select p).ToArray();
			phase.ActivateNabelParties(activeParties);
		}
	}

	private bool IsConnected(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && !value.Expired && !value.DisconnectedAt.HasValue)
		{
			return value.Connection > 0;
		}
		return false;
	}

	private bool CanAct(long actor, DateTimeOffset now)
	{
		if (!IsConnected(actor) || now < readyAt || now < phase.Now)
		{
			return false;
		}
		Advance(now);
		return State == RunState.Fighting;
	}

	private void AdvancePhase(DateTimeOffset now)
	{
		ModernRaidPhase modernRaidPhase = phase;
		DateTimeOffset? dateTimeOffset = deadline;
		DateTimeOffset target;
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
			if (now > valueOrDefault)
			{
				target = valueOrDefault;
				goto IL_002b;
			}
		}
		target = now;
		goto IL_002b;
		IL_002b:
		modernRaidPhase.Advance(target);
		ApplyMistLifecycle();
		AdvanceBakalBuffs();
		ApplyBakalReturns();
		ApplyNabelEffects();
		ApplyInaeEffects();
		if (phase.Failed)
		{
			Fail();
			return;
		}
		if (phase.Cleared)
		{
			SynchronizePhase(now);
			return;
		}
		dateTimeOffset = deadline;
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset valueOrDefault2 = dateTimeOffset.GetValueOrDefault();
			if (now >= valueOrDefault2)
			{
				Fail();
			}
		}
	}

	private void SynchronizePhase(DateTimeOffset now)
	{
		ApplyMistLifecycle();
		AdvanceBakalBuffs();
		ApplyBakalReturns();
		ApplyNabelEffects();
		ApplyInaeEffects();
		RunState state = State;
		bool flag = (uint)(state - 1) <= 1u;
		if (!flag || !phase.Cleared)
		{
			return;
		}
		foreach (WorldBattle item in worldBattles.Values.Where((WorldBattle b) => phase.Symbols.TryGetValue(b.Monster + " hp", out var value) && value <= 1))
		{
			GrantBakalBuffs(item, now);
			foreach (long item2 in item.Members.Where((long id) => !members[id].Expired))
			{
				clearCounts[item2][phaseIndex]++;
			}
		}
		activeDungeons.Clear();
		battleMembers.Clear();
		worldBattles.Clear();
		mistRelays.Clear();
		mistRooms.Clear();
		ClearInaeMapVotesR178();
		State = RunState.PhaseResult;
		deadMembers.Clear();
		ResetNabelParties();
		phaseBreakAt = ((phaseIndex == phases.Length - 1) ? now : now.AddSeconds(Math.Max(0, rules.PhaseBreakTime.GetValueOrDefault())));
		deadline = null;
	}

	private int PhaseSeconds()
	{
		int raw = (!Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase))
			? rules.PhaseTimeOver.GetValueOrDefault()
			: (rules.HardPhaseTimeOver ?? rules.PhaseTimeOver.GetValueOrDefault());
		return raw > 0 ? SquadFriendly.EffectiveRaidDurationSeconds(raw) : raw;
	}

	private static string NormalizeDifficulty(string difficulty, PvfModernRaidCatalog.Entry rules)
	{
		if (string.IsNullOrWhiteSpace(difficulty))
		{
			throw new ArgumentException("Missing modern raid difficulty", "difficulty");
		}
		string text = difficulty.Trim().ToLowerInvariant();
		if (text == "hard" && !rules.HasHardVariant)
		{
			throw new InvalidDataException("Hard modern raid variant is not authored");
		}
		bool flag = ((text == "normal" || text == "hard") ? true : false);
		if (!flag && !rules.ModePhases.ContainsKey(text))
		{
			throw new InvalidDataException("Unknown modern raid difficulty");
		}
		return text;
	}

	private void ApplyBakalReturns()
	{
		if (RaidId != 8 || rules.BakalNavigation == null)
		{
			return;
		}
		ModernRaidPhase.Effect[] array = phase.TakeEffects("kick out dungeon no penalty");
		int num = 0;
		while (num < array.Length)
		{
			ModernRaidPhase.Effect effect = array[num];
			PvfToken[] values = effect.Values;
			if (values != null && values.Length == 1)
			{
				PvfToken pvfToken = values[0];
				if ((object)pvfToken != null && pvfToken.Kind == 0)
				{
					int dungeon = pvfToken.Bits;
					if (phase.DungeonStates.ContainsKey(dungeon))
					{
						byte[] array2 = (from p in parties.Values.Where((PartyState p) =>
							{
								int? location = p.Location;
								if (location.HasValue)
								{
									int valueOrDefault2 = location.GetValueOrDefault();
									return rules.BakalNavigation.Slots[valueOrDefault2].Dungeon == dungeon;
								}
								return false;
							})
							select p.Party).Concat(from id in battleMembers.GetValueOrDefault(dungeon, Array.Empty<long>())
							select members[id].Party).Distinct().ToArray();
						foreach (byte party in array2)
						{
							byte party2 = party;
							int dungeon2 = dungeon;
							long? atMilliseconds = effect.AtMilliseconds;
							DateTimeOffset now;
							if (atMilliseconds.HasValue)
							{
								long valueOrDefault = atMilliseconds.GetValueOrDefault();
								now = DateTimeOffset.FromUnixTimeMilliseconds(valueOrDefault);
							}
							else
							{
								now = phase.Now;
							}
							ApplyBakalPenalty(party2, dungeon2, now, voluntary: false);
							WorldBattle[] array3 = worldBattles.Values.Where((WorldBattle b) => b.Party == party).ToArray();
							foreach (WorldBattle worldBattle in array3)
							{
								phase.ReleaseWorldMonster(worldBattle.Location, worldBattle.Generation);
								worldBattles.Remove(worldBattle.Location);
							}
							ReturnBakalPartyToCamp(party);
						}
						activeDungeons.Remove(dungeon);
						battleMembers.Remove(dungeon);
						num++;
						continue;
					}
				}
			}
			throw new InvalidDataException("Invalid authored Bakal forced return");
		}
	}

	public bool ReviveInaePhase(long character, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit value) || !phase.InaeObjects.TryGetValue("juris", out ModernRaidPhase.InaeObject value2) || value2.Dead || !value2.Placed || value2.Location != value.Location || phase.Symbol("juris phase change") != 1)
		{
			return false;
		}
		if (inaePhaseRevives.GetValueOrDefault(character) == value2.Generation)
		{
			return !deadMembers.Contains(character);
		}
		inaePhaseRevives[character] = value2.Generation;
		deadMembers.Remove(character);
		return true;
	}

	public PvfModernRaidCatalog.Location? InaeLocation(int id)
	{
		return Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == id);
	}

	public PvfModernRaidCatalog.Location? InaeLocationAt(int dungeon, int x, int y)
	{
		return Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) =>
		{
			if (l.DungeonIndex == dungeon)
			{
				int[] coordinates = l.Coordinates;
				if (coordinates != null && coordinates.Length == 2)
				{
					int num = coordinates[0];
					int num2 = coordinates[1];
					if (num == x)
					{
						return num2 == y;
					}
				}
			}
			return false;
		});
	}

	public bool EnterInae(long character, int location, int map, DateTimeOffset now, bool intrusion = false, bool approved = false)
	{
		if (IsInae && CanAct(character, now))
		{
			PvfModernRaidCatalog.Location rule = InaeLocation(location);
			if ((object)rule != null && !(phase.DungeonStates.GetValueOrDefault(rule.DungeonIndex) != "open") && !(phase.LocationStates.GetValueOrDefault(location) == "blocked"))
			{
				int num = rule.MaxPlayer ?? rules.RaidMemberMax;
				if (phase.InaeObjects.Values.Any((ModernRaidPhase.InaeObject o) => o.Id == "piper" && o.Placed && !o.Dead && o.Location == location))
				{
					num = 1;
				}
				if (!approved && Enumerable.Count(inaeVisits.Values, (InaeVisit v) => v.Character != character && v.Location == location && IsConnected(v.Character)) + Enumerable.Count(inaePending.Values, (InaePendingMove p) => p.Character != character && p.TargetLocation == location) >= num)
				{
					return false;
				}
				inaeVisits.TryGetValue(character, out InaeVisit value);
				bool flag = (intrusion | approved) && (object)value != null && value.HomeLocation == location;
				if (intrusion && !flag && (((object)value != null && value.IntrusionAvailableAt > now) || (((object)value == null || !phase.SpendInaeAirship(value.Location)) && !phase.SpendInaeIntrusion())))
				{
					return false;
				}
				bool flag2 = (object)value == null || InaeLocation(value.Location)?.DungeonIndex != rule.DungeonIndex;
				if ((((object)value != null) & flag2) && phase.DungeonStates.GetValueOrDefault(InaeLocation(value.Location).DungeonIndex) == "close")
				{
					deadMembers.Remove(character);
				}
				bool flag3 = !inaeVisits.Values.Any((InaeVisit v) => v.Character != character && IsConnected(v.Character) && InaeLocation(v.Location)?.DungeonIndex == rule.DungeonIndex);
				if (flag2)
				{
					CancelInaeMove(character);
				}
				DateTimeOffset? intrusionAvailableAt = (flag ? new DateTimeOffset?(now.AddMilliseconds(InaeRules.IntrusionCooldownMilliseconds ?? throw new InvalidDataException("Missing authored Inae intrusion cooldown"))) : value?.IntrusionAvailableAt);
				inaeVisits[character] = new InaeVisit(character, location, ++inaeMoveSerial, intrusionAvailableAt)
				{
					Map = map,
					HomeLocation = (flag2 ? location : value.HomeLocation),
					HomeMap = (flag2 ? map : value.HomeMap)
				};
				PruneInaeMapVotesR178();
				phase.ApplySymbol($"player{members[character].Seat + 1} location", location);
				participants.Add(character);
				UpdateInaeOccupancy();
				if ((flag2 & flag3) && !phase.EnterDungeon(rule.DungeonIndex))
				{
					throw new InvalidDataException("Inae entry state changed");
				}
				phase.EnterMap(map);
				ApplyInaeEffects();
				SynchronizePhase(now);
				return true;
			}
		}
		return false;
	}

	public bool ReserveInaeMove(long character, int location, byte nativeFlag, DateTimeOffset now)
	{
		if (IsInae && CanAct(character, now) && inaeVisits.TryGetValue(character, out InaeVisit value))
		{
			PvfModernRaidCatalog.Location location2 = InaeLocation(location);
			if ((object)location2 != null && InaeLocation(value.Location)?.DungeonIndex == location2.DungeonIndex && !(phase.DungeonStates.GetValueOrDefault(location2.DungeonIndex) != "open") && !(phase.LocationStates.GetValueOrDefault(location) == "blocked"))
			{
				if (value.Location == location)
				{
					return false;
				}
				if (inaePending.TryGetValue(character, out InaePendingMove value2))
				{
					if (value2.SourceLocation == value.Location && value2.SourceMap == value.Map)
					{
						return value2.TargetLocation == location;
					}
					return false;
				}
				bool flag = value.HomeLocation == location;
				if (!flag && value.IntrusionAvailableAt > now)
				{
					return false;
				}
				int num = (phase.InaeObjects.Values.Any((ModernRaidPhase.InaeObject o) => o.Id == "piper" && o.Placed && !o.Dead && o.Location == location) ? 1 : (location2.MaxPlayer ?? rules.RaidMemberMax));
				if (Enumerable.Count(inaeVisits.Values, (InaeVisit v) => v.Character != character && v.Location == location && IsConnected(v.Character)) + Enumerable.Count(inaePending.Values, (InaePendingMove p) => p.TargetLocation == location) >= num)
				{
					return false;
				}
				bool flag2 = !flag && phase.SpendInaeAirship(value.Location);
				bool flag3 = !flag && !flag2;
				if (flag3 && !phase.SpendInaeIntrusion())
				{
					return false;
				}
				inaePending.Add(character, new InaePendingMove(character, value.Location, value.Map, location, nativeFlag, flag3, flag2));
				return true;
			}
		}
		return false;
	}

	public bool CompleteInaeMove(long character, int location, int map, DateTimeOffset now)
	{
		if (!inaePending.TryGetValue(character, out InaePendingMove value) || value.TargetLocation != location || !inaeVisits.TryGetValue(character, out InaeVisit value2) || value2.Location != value.SourceLocation || value2.Map != value.SourceMap)
		{
			return false;
		}
		if (!EnterInae(character, location, map, now, intrusion: false, approved: true))
		{
			CancelInaeMove(character);
			return false;
		}
		inaePending.Remove(character);
		return true;
	}

	private void CancelInaeMove(long character)
	{
		if (inaePending.Remove(character, out InaePendingMove value))
		{
			phase.RefundInaeMove(value.Stock, value.Airship, value.SourceLocation);
		}
	}

	public bool RetreatInae(long character, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit value))
		{
			return false;
		}
		CancelInaeMove(character);
		inaeVisits.Remove(character);
		phase.ResetInaeCharacterDamage(character);
		UpdateInaeOccupancy();
		int dungeon = InaeLocation(value.Location).DungeonIndex;
		if (!inaeVisits.Values.Any((InaeVisit v) =>
		{
			PvfModernRaidCatalog.Location? location = InaeLocation(v.Location);
			return (object)location != null && location.DungeonIndex == dungeon;
		}))
		{
			phase.GiveUpDungeon(dungeon);
		}
		deadMembers.Remove(character);
		ApplyInaeEffects();
		SynchronizePhase(now);
		return true;
	}

	public bool KillInae(long character, string id, long generation, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit visit) || !phase.InaeObjects.TryGetValue(id, out ModernRaidPhase.InaeObject value) || value.Generation != generation || value.Location != visit.Location || value.Dead || !value.Placed)
		{
			return false;
		}
		long[] array = (from v in inaeVisits.Values
			where v.Location == visit.Location && !members[v.Character].Expired
			select v.Character).ToArray();
		PvfInaeCatalog.Group? obj = InaeRules.GroupFor(id);
		bool flag = (object)obj == null || !obj.ExcludeKillCount;
		if (!phase.KillInaeObject(id))
		{
			return false;
		}
		if (flag)
		{
			long[] array2 = array;
			foreach (long key in array2)
			{
				clearCounts[key][phaseIndex]++;
			}
		}
		int[] monsters = InaeRules.Objects[id].Monsters;
		foreach (int boss in monsters)
		{
			phase.KillBoss(boss);
		}
		ApplyInaeEffects();
		SynchronizePhase(now);
		return true;
	}

	public bool KillInaeWave(long character, int location, long generation, int index, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit value) || value.Location != location || !phase.KillInaeEncounter(location, generation, index))
		{
			return false;
		}
		ApplyInaeEffects();
		SynchronizePhase(now);
		return true;
	}

	public bool DamageInae(long character, int type, int monster, long damage, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit value))
		{
			return false;
		}
		long normalized = (damage == long.MinValue) ? long.MaxValue : Math.Abs(damage);
		PvfInaeCatalog.ObjectRule objectRule = InaeRules.Objects.Values.SingleOrDefault((PvfInaeCatalog.ObjectRule o) => o.Type == type && o.Monsters.Contains(monster));
		if ((object)objectRule != null && phase.InaeObjects.TryGetValue(objectRule.Id, out ModernRaidPhase.InaeObject value2) && value2.Location == value.Location)
		{
			return phase.ReportInaeDamage(character, objectRule.Id, value2.Generation, normalized);
		}
		return false;
	}

	public bool ApplyInaeSymbol(long character, int symbol, int value, byte operation, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit visit) || !rules.Symbols.Names.TryGetValue(symbol, out string name))
		{
			return false;
		}
		string op = operation switch
		{
			0 => "=", 
			1 => "+", 
			2 => "-", 
			_ => null, 
		};
		PvfInaeCatalog.Callback callback = InaeRules.Callbacks.FirstOrDefault((PvfInaeCatalog.Callback r) =>
		{
			if (r.Symbol == symbol && r.Operation == op && (r.Value == value || (r.MemberSeat && members.Values.Any((Member m) => m.Seat == value))))
			{
				string text3 = r.Object;
				if (text3 == null)
				{
					if (name == "upper floor clear movie end")
					{
						return phase.Symbol("upper floor clear") == 1;
					}
					return false;
				}
				if (phase.InaeObjects.TryGetValue(text3, out ModernRaidPhase.InaeObject value2) && value2.Placed && !value2.Dead)
				{
					return value2.Location == visit.Location;
				}
				return false;
			}
			return false;
		});
		if ((object)callback == null)
		{
			return false;
		}
		string text = name;
		bool flag = ((text == "upper floor clear movie end" || text == "juris phase change") ? true : false);
		if (flag && phase.Symbol(name) >= 1)
		{
			return true;
		}
		string text2 = callback.Object;
		if (text2 != null && (callback.RestoresHp || callback.RestoresRigidity))
		{
			phase.RestoreInaeObject(text2, callback.RestoresHp, callback.RestoresRigidity);
		}
		int num = checked(op switch
		{
			"=" => value, 
			"+" => phase.Symbol(name) + value, 
			"-" => phase.Symbol(name) - value, 
			_ => throw new InvalidDataException("Unknown Inae symbol operator"), 
		});
		if (name == "apply juris penalty time" && num != 0)
		{
			phase.AddInaePenalty(phase.Symbol("juris penalty time"));
		}
		phase.ApplySymbol(name, num);
		ApplyInaeEffects();
		SynchronizePhase(now);
		return true;
	}

	public bool RigidityInae(long character, int type, int percent, int nativeState, DateTimeOffset now)
	{
		if (!IsInae || !CanAct(character, now) || !inaeVisits.TryGetValue(character, out InaeVisit value))
		{
			return false;
		}
		PvfInaeCatalog.ObjectRule objectRule = InaeRules.Objects.Values.SingleOrDefault((PvfInaeCatalog.ObjectRule o) => o.Type == type);
		if ((object)objectRule != null && phase.InaeObjects.TryGetValue(objectRule.Id, out ModernRaidPhase.InaeObject value2) && value2.Location == value.Location)
		{
			return phase.ReportInaeRigidity(objectRule.Id, percent, nativeState);
		}
		return false;
	}

	private void UpdateInaeOccupancy()
	{
		phase.SetInaeOccupancy((from v in inaeVisits.Values
			where IsConnected(v.Character)
			group v by v.Location).ToDictionary((IGrouping<int, InaeVisit> g) => g.Key, (IGrouping<int, InaeVisit> g) => g.Count()));
	}

	private void ApplyInaeEffects()
	{
		if (!IsInae)
		{
			return;
		}
		if (phase.InaeObjects.TryGetValue("piper", out ModernRaidPhase.InaeObject piper) && piper.Placed && !piper.Dead)
		{
			InaeVisit[] array = (from v in inaeVisits.Values
				where v.Location == piper.Location && IsConnected(v.Character)
				orderby v.Character
				select v).ToArray();
			if (array.Length > 1)
			{
				long keep = phase.SelectInaePlayer(array.Select((InaeVisit v) => v.Character).ToArray());
				foreach (InaeVisit item in array.Where((InaeVisit v) => v.Character != keep))
				{
					CancelInaeMove(item.Character);
					inaeVisits[item.Character] = item with
					{
						Location = item.HomeLocation,
						Map = item.HomeMap,
						Serial = ++inaeMoveSerial
					};
					phase.ApplySymbol($"player{members[item.Character].Seat + 1} location", item.HomeLocation);
					phase.EnterMap(item.HomeMap);
				}
				PruneInaeMapVotesR178();
				UpdateInaeOccupancy();
			}
		}
		if (phase.InaeObjects.TryGetValue("vanity", out ModernRaidPhase.InaeObject value) && value.Placed && !value.Dead && value.Generation != inaeVanityGeneration && phase.InaeObjects.TryGetValue("juris", out ModernRaidPhase.InaeObject juris))
		{
			InaeVisit[] array2 = inaeVisits.Values.Where((InaeVisit v) => v.Location == juris.Location && IsConnected(v.Character) && !deadMembers.Contains(v.Character)).ToArray();
			if (array2.Length != 0)
			{
				long num = phase.SelectInaePlayer(array2.Select((InaeVisit v) => v.Character).ToArray());
				InaeVisit inaeVisit = inaeVisits[num];
				CancelInaeMove(num);
				inaeVisits[num] = inaeVisit with
				{
					Location = value.Location,
					Map = 0,
					Serial = ++inaeMoveSerial
				};
				phase.ApplySymbol($"player{members[num].Seat + 1} location", value.Location);
				inaeVanityGeneration = value.Generation;
				PruneInaeMapVotesR178();
				UpdateInaeOccupancy();
			}
		}
		int inaePenaltySeconds = phase.InaePenaltySeconds;
		long inaePausedMilliseconds = phase.InaePausedMilliseconds;
		DateTimeOffset? dateTimeOffset = deadline;
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset updated = dateTimeOffset.GetValueOrDefault().AddSeconds(inaeAppliedPenalty - inaePenaltySeconds).AddMilliseconds(inaePausedMilliseconds - inaeAppliedPause);
			if (SquadFriendly.BlocksWipeFailure && updated <= phase.Now.AddSeconds(60))
			{
				updated = phase.Now.AddSeconds(60);
			}
			deadline = updated;
		}
		inaeAppliedPenalty = inaePenaltySeconds;
		inaeAppliedPause = inaePausedMilliseconds;
		int inaeCoinsGranted = phase.InaeCoinsGranted;
		PartyState[] array3 = parties.Values.ToArray();
		foreach (PartyState partyState in array3)
		{
			parties[partyState.Party] = partyState with
			{
				CoinsGranted = checked(partyState.CoinsGranted + inaeCoinsGranted - inaeAppliedCoins)
			};
		}
		inaeAppliedCoins = inaeCoinsGranted;
		ModernRaidPhase.Effect[] array4 = phase.TakeEffects("inae min coin refill");
		for (int num2 = 0; num2 < array4.Length; num2++)
		{
			PvfToken[] values = array4[num2].Values;
			if (values == null || values.Length != 1)
			{
				continue;
			}
			PvfToken pvfToken = values[0];
			if ((object)pvfToken == null || pvfToken.Kind != 0)
			{
				continue;
			}
			int bits = pvfToken.Bits;
			array3 = parties.Values.ToArray();
			foreach (PartyState partyState2 in array3)
			{
				int? num4 = RemainingCoins(partyState2.Party);
				if (num4.HasValue)
				{
					int valueOrDefault = num4.GetValueOrDefault();
					if (valueOrDefault < bits)
					{
						parties[partyState2.Party] = partyState2 with
						{
							CoinsGranted = checked(partyState2.CoinsGranted + bits - valueOrDefault)
						};
					}
				}
			}
		}
		array4 = phase.TakeEffects("inae reset stackable limit count");
		for (int num2 = 0; num2 < array4.Length; num2++)
		{
			_ = array4[num2];
			foreach (long key in members.Keys)
			{
				potionsUsed[key] = 0;
				potionsGranted[key] = 0;
			}
		}
		array4 = phase.TakeEffects("inae min stackable limit");
		foreach (ModernRaidPhase.Effect obj in array4)
		{
			PvfToken[] values = obj.Values;
			if (values == null || values.Length != 2)
			{
				continue;
			}
			PvfToken pvfToken = values[0];
			if ((object)pvfToken == null || pvfToken.Kind != 0)
			{
				continue;
			}
			int location = pvfToken.Bits;
			PvfToken pvfToken2 = values[1];
			if ((object)pvfToken2 == null || pvfToken2.Kind != 0)
			{
				continue;
			}
			int bits2 = pvfToken2.Bits;
			foreach (long item2 in from v in inaeVisits.Values
				where v.Location == location
				select v.Character)
			{
				if (RemainingPotions(item2) < bits2)
				{
					potionsGranted[item2] = checked(potionsGranted.GetValueOrDefault(item2) + bits2 - RemainingPotions(item2));
				}
			}
		}
	}

	private void RestoreInaeVisits(Checkpoint saved)
	{
		foreach (KeyValuePair<long, long> inaePhaseRevife in saved.InaePhaseRevives)
		{
			if (!IsInae || !members.ContainsKey(inaePhaseRevife.Key) || inaePhaseRevife.Value <= 0)
			{
				throw new InvalidDataException("Invalid Inae phase revival");
			}
			inaePhaseRevives.Add(inaePhaseRevife.Key, inaePhaseRevife.Value);
		}
		if ((!IsInae && saved.InaeVisits.Length != 0) || saved.InaeMoveSerial < 0 || saved.InaeAppliedPenalty < 0 || saved.InaeAppliedCoins < 0 || saved.InaeAppliedPause < 0)
		{
			throw new InvalidDataException("Invalid Inae run checkpoint");
		}
		InaeVisit[] array = saved.InaeVisits;
		foreach (InaeVisit inaeVisit in array)
		{
			if (!members.ContainsKey(inaeVisit.Character) || (object)InaeLocation(inaeVisit.Location) == null || inaeVisit.Map < 0 || inaeVisit.Serial <= 0 || (object)InaeLocation(inaeVisit.HomeLocation) == null || inaeVisit.HomeMap <= 0 || inaeVisit.Serial > saved.InaeMoveSerial || !inaeVisits.TryAdd(inaeVisit.Character, inaeVisit))
			{
				throw new InvalidDataException("Invalid Inae visit checkpoint");
			}
		}
		inaeMoveSerial = saved.InaeMoveSerial;
		inaeAppliedPenalty = saved.InaeAppliedPenalty;
		inaeAppliedCoins = saved.InaeAppliedCoins;
		inaeAppliedPause = saved.InaeAppliedPause;
		inaeVanityGeneration = saved.InaeVanityGeneration;
		InaePendingMove[] inaePendingMoves = saved.InaePendingMoves;
		foreach (InaePendingMove inaePendingMove in inaePendingMoves)
		{
			if (!inaeVisits.TryGetValue(inaePendingMove.Character, out InaeVisit value) || value.Location != inaePendingMove.SourceLocation || value.Map != inaePendingMove.SourceMap || (object)InaeLocation(inaePendingMove.TargetLocation) == null || (inaePendingMove.Stock && inaePendingMove.Airship) || !inaePending.TryAdd(inaePendingMove.Character, inaePendingMove))
			{
				throw new InvalidDataException("Invalid Inae pending movement");
			}
		}
	}

	public bool ConfirmInaePlacement(long character, long serial, int map)
	{
		if (!IsInae || map <= 0 || !inaeVisits.TryGetValue(character, out InaeVisit value) || value.Serial != serial)
		{
			return false;
		}
		if (value.Map != 0)
		{
			return value.Map == map;
		}
		inaeVisits[character] = value with
		{
			Map = map
		};
		phase.EnterMap(map);
		return true;
	}

	public bool SetMapOrder(long actor, RaidMapOrderCn115.Order order)
	{
		if (actor == Leader && IsConnected(actor) && State == RunState.Fighting)
		{
			return mapOrders.Apply(RaidId, PhaseIndex, order);
		}
		return false;
	}

	public bool ReportMistDamage(long actor, int dungeon, BakalBattleCn115.SymbolChange change, DateTimeOffset now)
	{
		Member value2 = default;
		bool flag = RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || change.Operation != 0 || change.Value < 0 || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor) || !members.TryGetValue(actor, out value2);
		if (!flag)
		{
			byte party = value2.Party;
			bool flag2 = ((party < 1 || party > 3) ? true : false);
			flag = flag2;
		}
		if (flag || !rules.Symbols.Names.TryGetValue(change.Id, out string value3))
		{
			return false;
		}
		string? text = mistActors.GetValueOrDefault(dungeon)?.Type ?? Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon)?.Type;
		if (text == null || value3 != $"{text} party{value2.Party} damage")
		{
			return false;
		}
		int num = phase.Symbol(text + " max hp");
		if (num <= 0)
		{
			num = phase.Symbol("monster max hp");
		}
		if (num <= 0 || change.Value > num)
		{
			return false;
		}
		int currentCommitted = phase.Symbol(value3);
		int offset = currentCommitted == 0 ? 0 : mistDamageOffsets.GetValueOrDefault(value3);
		int lastReported = currentCommitted == 0 ? 0 : mistDamageLastReported.GetValueOrDefault(value3);
		int effectiveValue;
		if (change.Value == 0)
		{
			effectiveValue = currentCommitted;
		}
		else
		{
			if (change.Value < lastReported)
			{
				offset = currentCommitted;
			}
			else if (offset == 0 && lastReported == 0 && currentCommitted > 0 && change.Value < currentCommitted)
			{
				offset = currentCommitted;
			}
			mistDamageOffsets[value3] = offset;
			mistDamageLastReported[value3] = change.Value;
			effectiveValue = (int)Math.Min((long)num, (long)offset + change.Value);
		}
		if (text == "mu")
		{
			if (!WithinInitialMuLock(actor, dungeon, effectiveValue, num, out int clampedValue))
			{
				return false;
			}
			effectiveValue = clampedValue;
		}
		int nextValue = Math.Max(currentCommitted, effectiveValue);
		if (nextValue == currentCommitted)
		{
			return true;
		}
		if (rules.Symbols.Ids.ContainsKey(text + " hp backup"))
		{
			phase.ApplySymbol(text + " hp backup", phase.Symbol(text + " hp"));
		}
		if (!phase.ApplySymbol(value3, nextValue))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool ReportMistKeyPatternResult(long actor, int dungeon, int result, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || !activeDungeons.Contains(dungeon) || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor))
		{
			return false;
		}
		// The battle roster exists before C2188. Never consume a lock for an unready
		// form or a result reported before C654 reached the authored damage cap.
		if (phase.Symbol("floor") == 3)
		{
			if (!mistActors.TryGetValue(dungeon, out MistActor target) || target.Defeated ||
				!(target.Type == "mu" || PvfMistRaidAdventure.IsInitialTerminus(dungeon, target.Type)) ||
				phase.Symbol(target.Type + " dungeon battle state") != 1)
			{
				return false;
			}
			int remaining = phase.Symbol("mu hp lock");
			if (result <= 0 || remaining <= 0)
			{
				return true;
			}
			IReadOnlyList<int>? locks = Phase.MistMuHpLocks?.ForPhase(1);
			if (phase.Symbol("mu dungeon phase") != 1 || locks == null || remaining > locks.Count ||
				phase.Symbol("mu hp") != locks[remaining - 1] || locks[remaining - 1] <= 0)
			{
				return false;
			}
			int nextLock = remaining - 1;
			if (!phase.ApplySymbol("mu hp lock", nextLock))
			{
				return false;
			}
			SynchronizePhase(now);
		}
		return true;
	}

	public bool ReportMistNeutralize(long actor, int dungeon, BakalBattleCn115.SymbolChange change, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || change.Operation != 0 || change.Value < 0 || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor) || !rules.Symbols.Names.TryGetValue(change.Id, out string value2))
		{
			return false;
		}
		string text = mistActors.GetValueOrDefault(dungeon)?.Type ?? Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon)?.Type;
		int num = phase.Symbol("max neutralize gauge");
		bool flag;
		switch (text)
		{
		case null:
		case "terminus":
		case "terminus2":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag || (text == "mu" && (dungeon != 100003667 || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1)) || value2 != text + " neutralize gauge" || num <= 0 || change.Value > num)
		{
			return false;
		}
		if (!phase.ApplySymbol(value2, change.Value))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool SelectMistBuff(long actor, MistRaidCn115.Choice choice, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || InBattle(actor) || !members.TryGetValue(actor, out Member value) || value.Party == 0)
		{
			return false;
		}
		int num = phase.Symbol("buff select floor");
		bool flag = ((num < 1 || num > 3) ? true : false);
		if (flag || phase.Symbol("floor") != num || (num == 3 && MistFloor3Buffs().Count == 0))
		{
			return false;
		}
		if (choice.First == ushort.MaxValue && choice.Second == ushort.MaxValue)
		{
			mistChoices.Remove(actor);
			return true;
		}
		switch (num)
		{
		case 1:
		{
			HashSet<int> hashSet = (from i in Enumerable.Range(0, 3)
				select phase.Symbol($"floor1 buff group{i}") into i
				where i > 0
				select i).ToHashSet();
			HashSet<int> hashSet2 = (from i in Enumerable.Range(3, 3)
				select phase.Symbol($"floor1 buff group{i}") into i
				where i > 0
				select i).ToHashSet();
			if ((choice.First != ushort.MaxValue && !hashSet.Contains(choice.First)) || (choice.Second != ushort.MaxValue && !hashSet2.Contains(choice.Second)))
			{
				return false;
			}
			break;
		}
		case 2:
			if (!MistFloor2Elements().Contains(choice.First))
			{
				return false;
			}
			break;
		default:
			if (choice.First != 0 && !MistFloor3Buffs().Contains(choice.First))
			{
				return false;
			}
			break;
		}
		mistChoices[actor] = new MistChoice(actor, num, choice.First, choice.Second);
		SynchronizePhase(now);
		return true;
	}

	public bool ReportMistControl(long actor, BakalBattleCn115.SymbolChange change, DateTimeOffset now)
	{
		if (RaidId != 11 || actor != Leader || !CanAct(actor, now) || State != RunState.Fighting || InBattle(actor) || change.Operation != 0 || !rules.Symbols.Names.TryGetValue(change.Id, out string value))
		{
			return false;
		}
		int num = phase.Symbol("buff select floor");
		bool flag = ((num < 1 || num > 3) ? true : false);
		if (flag || phase.Symbol("floor") != num || !ValidMistControl(num, value, change.Value))
		{
			return false;
		}
		if (!phase.ApplySymbol(value, change.Value))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool RetreatMistDungeon(long actor, int dungeon, DateTimeOffset now)
	{
		string text = mistActors.GetValueOrDefault(dungeon)?.Type;
		if (RaidId != 11 || !IsPartyLeader(actor) || !ReleaseMistDungeon(actor, dungeon, now))
		{
			return false;
		}
		if ((text == "terminus" || text == "terminus2") ? true : false)
		{
			phase.ApplySymbol(text + " dungeon battle state", 0);
		}
		mistActors.Remove(dungeon);
		mistStaticBattles.Remove(dungeon);
		byte party = members[actor].Party;
		PartyState partyState = parties[party];
		PvfModernRaidCatalog.Dungeon dungeon2 = Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon);
		if (rules.RevivalTime.Length != 0)
		{
			int num = Math.Min(rules.RevivalTime.Length, checked(partyState.RetreatCount + 1));
			partyState = partyState with
			{
				RetreatCount = num,
				RecoveryUntil = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(rules.RevivalTime[num - 1]))
			};
		}
		int? memberRetryTime = dungeon2.MemberRetryTime;
		if (memberRetryTime.HasValue)
		{
			int valueOrDefault = memberRetryTime.GetValueOrDefault();
			if (valueOrDefault > 0)
			{
				int group = dungeon2.RetryTimeGroup ?? dungeon2.Index;
				RetryTimer retryTimer = partyState.Retries.SingleOrDefault((RetryTimer t) => t.Group == group);
				DateTimeOffset dateTimeOffset = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(valueOrDefault));
				if ((object)retryTimer != null && retryTimer.Until > dateTimeOffset)
				{
					dateTimeOffset = retryTimer.Until;
				}
				partyState = partyState with
				{
					Retries = (from t in partyState.Retries.Where((RetryTimer t) => t.Group != @group).Append(new RetryTimer(@group, dateTimeOffset))
						orderby t.Group
						select t).ToArray()
				};
			}
		}
		parties[party] = partyState with
		{
			ReturnSerial = checked(partyState.ReturnSerial + 1)
		};
		return true;
	}

	public bool CanEnterMistDungeon(long actor, int dungeon, DateTimeOffset now)
	{
		if (RaidId != 11 || phase.DungeonStates.GetValueOrDefault(dungeon) != "open" || !members.TryGetValue(actor, out Member value) || !parties.TryGetValue(value.Party, out PartyState value2) || value2.RecoveryUntil > now)
		{
			return false;
		}
		PvfModernRaidCatalog.Dungeon rule = Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon);
		if (rule?.Type == "mu" && (PvfMistRaidAdventure.InitialActorType(rules.Symbols, dungeon, rule.Type) == null || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1))
		{
			return false;
		}
		if ((object)rule != null)
		{
			return !value2.Retries.Any((RetryTimer t) => t.Group == (rule.RetryTimeGroup ?? rule.Index) && t.Until > now);
		}
		return false;
	}

	private void RestoreMistChoices(Checkpoint saved)
	{
		if ((saved.MistChoices.Length != 0 && RaidId != 11) || saved.MistChoices.Select((MistChoice c) => c.Character).Distinct().Count() != saved.MistChoices.Length || saved.MistChoices.Any((MistChoice c) =>
		{
			bool flag = !members.ContainsKey(c.Character);
			if (!flag)
			{
				int floor = c.Floor;
				bool flag2 = ((floor < 1 || floor > 3) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new InvalidDataException("Invalid Mist choice checkpoint ownership");
		}
		MistChoice[] array = saved.MistChoices;
		foreach (MistChoice mistChoice in array)
		{
			mistChoices.Add(mistChoice.Character, mistChoice);
		}
	}

	public bool EnterMistBattle(long actor, int dungeon, BakalBattleCn115.Monster wire, DateTimeOffset now, IReadOnlyCollection<long>? party = null)
	{
		string text = PvfMistRaidAdventure.InitialActorType(rules.Symbols, dungeon, Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon)?.Type);
		long[] array = party?.ToArray() ?? new long[1] { actor };
		bool flag = RaidId != 11 || !members.TryGetValue(actor, out Member leader) || leader.Party == 0 || !IsPartyLeader(actor) || !array.ToHashSet().SetEquals(from m in members.Values
			where !m.Expired && m.Party == leader.Party
			select m.Character) || text == null;
		if (!flag)
		{
			bool flag2 = ((text == "terminus" || text == "terminus2") ? true : false);
			flag = flag2 && (!PvfMistRaidAdventure.IsInitialTerminus(dungeon, text) || !PvfMistRaidAdventure.InitialActorCodeMatches(rules.Symbols, dungeon, wire.Code) || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1);
		}
		if (flag || (text == "mu" && (dungeon != 100003667 || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1)) || wire.Actor <= Math.Max(members.Keys.Max(), mistLastActor) || wire.Actor > 65535 || wire.Code == 0 || mistActors.Values.Any((MistActor a) => a.Wire.Actor == wire.Actor) || !CanEnterMistDungeon(actor, dungeon, now) || !EnterDungeon(actor, dungeon, now, array))
		{
			return false;
		}
		mistLastActor = wire.Actor;
		string damageKey = $"{text} party{members[actor].Party} damage";
		mistDamageOffsets[damageKey] = phase.Symbol(damageKey);
		mistDamageLastReported[damageKey] = 0;
		bool defeated = MistFirstFloorTypes.Contains(text) && phase.Symbols.TryGetValue(text + " hp", out var value) && value == 0;
		mistActors.Add(dungeon, new MistActor(dungeon, checked(++mistActorSerial), text, wire with
		{
			NativeTail = wire.NativeTail.ToArray()
		}, defeated));
		if (text == "fors")
		{
			long[] array2 = array;
			foreach (long num2 in array2)
			{
				mistRooms[num2] = new MistRoomPosition(num2, dungeon, 0, 0, Array.Empty<byte>(), 0L);
			}
		}
		return true;
	}

	public bool DefeatMistActor(long actor, int dungeon, int instance, long generation, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || !mistActors.TryGetValue(dungeon, out MistActor value) || value.Wire.Actor != instance || value.Generation != generation || !battleMembers.TryGetValue(dungeon, out long[] value2) || !value2.Contains(actor))
		{
			return false;
		}
		if (value.Type == "mu" && phase.Symbol("mu dungeon phase") == 1 && phase.Symbol("mu hp lock") > 0)
		{
			return false;
		}
		string hpSymbol = value.Type + " hp";
		int hp = phase.Symbol(hpSymbol);
		if (hp > 1)
		{
			return false;
		}
		if (hp == 1)
		{
			phase.ApplySymbol(hpSymbol, 0);
		}
		if (value.Defeated)
		{
			return true;
		}
		SettleMistDefeat(value);
		SynchronizePhase(now);
		return true;
	}

	private void SettleMistDefeat(MistActor target)
	{
		if (target.Defeated)
		{
			return;
		}
		mistActors[target.Dungeon] = target with
		{
			Defeated = true
		};
		if (target.Wire.Rank != 3 || !MistFirstFloorTypes.Contains(target.Type) || !activeDungeons.Contains(target.Dungeon) || !battleMembers.TryGetValue(target.Dungeon, out long[] value))
		{
			return;
		}
		foreach (long item in value.Where((long c) => !members[c].Expired))
		{
			if (mistDungeonClears.Add(new MistDungeonClear(item, phaseIndex, target.Dungeon)))
			{
				clearCounts[item][phaseIndex] = checked(clearCounts[item][phaseIndex] + 1);
			}
		}
	}

	private void RestoreMistDungeonClears(Checkpoint saved)
	{
		if ((saved.MistDungeonClears.Length != 0 && RaidId != 11) || saved.MistDungeonClears.Distinct().Count() != saved.MistDungeonClears.Length || saved.MistDungeonClears.Any((MistDungeonClear c) => !members.ContainsKey(c.Character) || c.Phase < 0 || c.Phase >= phases.Length || !phases[c.Phase].Dungeons.Any((PvfModernRaidCatalog.Dungeon d) =>
		{
			if (d.Index == c.Dungeon)
			{
				string type = d.Type;
				if (type != null)
				{
					return MistFirstFloorTypes.Contains(type);
				}
			}
			return false;
		})) || (from c in saved.MistDungeonClears
			group c by (Character: c.Character, Phase: c.Phase)).Any((IGrouping<(long Character, int Phase), MistDungeonClear> g) => g.Count() > Clears(g.Key.Character, g.Key.Phase)))
		{
			throw new InvalidDataException("Invalid Mist credited dungeon ownership");
		}
		mistDungeonClears.UnionWith(saved.MistDungeonClears);
	}

	private void RestoreMistActors(Checkpoint saved)
	{
		if (saved.MistActorSerial < 0 || saved.MistActors.Length > rules.RaidPartyMax || (saved.MistActors.Length != 0 && RaidId != 11) || saved.MistActors.Select((MistActor a) => a.Dungeon).Distinct().Count() != saved.MistActors.Length || saved.MistActors.Select((MistActor a) => a.Wire.Actor).Distinct().Count() != saved.MistActors.Length || saved.MistActors.Any((MistActor a) =>
		{
			bool flag2 = a.Generation <= 0 || a.Generation > saved.MistActorSerial || !activeDungeons.Contains(a.Dungeon) || PvfMistRaidAdventure.InitialActorType(rules.Symbols, a.Dungeon, Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == a.Dungeon)?.Type) != a.Type;
			if (!flag2)
			{
				string type = a.Type;
				bool flag3 = ((type == "terminus" || type == "terminus2") ? true : false);
				flag2 = flag3 && (!PvfMistRaidAdventure.IsInitialTerminus(a.Dungeon, a.Type) || !PvfMistRaidAdventure.InitialActorCodeMatches(rules.Symbols, a.Dungeon, a.Wire.Code) || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1);
			}
			return flag2 || a.Wire.Actor <= members.Keys.Max() || a.Wire.Actor > 65535 || a.Wire.Code == 0 || a.Wire.NativeTail.Length != 8;
		}))
		{
			throw new InvalidDataException("Invalid owned Mist actor checkpoint");
		}
		mistLastActor = Math.Max(saved.MistLastActor, saved.MistActors.Select((MistActor a) => a.Wire.Actor).DefaultIfEmpty(0).Max());
		int num = mistLastActor;
		bool flag = ((num < 0 || num > 65535) ? true : false);
		if (flag || (RaidId != 11 && mistLastActor != 0) || (saved.MistLastActor != 0 && saved.MistActors.Any((MistActor a) => a.Wire.Actor > saved.MistLastActor)))
		{
			throw new InvalidDataException("Invalid Mist actor high-water mark");
		}
		mistActorSerial = saved.MistActorSerial;
		MistActor[] array = saved.MistActors;
		foreach (MistActor mistActor in array)
		{
			mistActors.Add(mistActor.Dungeon, mistActor with
			{
				Wire = mistActor.Wire with
				{
					NativeTail = mistActor.Wire.NativeTail.ToArray()
				}
			});
		}
	}

	public byte MistElement(long character)
	{
		if (!members.ContainsKey(character))
		{
			throw new InvalidDataException("Unknown Mist beast owner");
		}
		return mistElements.GetValueOrDefault<long, byte>(character, 5);
	}

	private void ApplyMistBeastEarned(ModernRaidPhase.Effect effect)
	{
		int dungeon = default;
		int bits = default;
		int bits2 = default;
		int num;
		if (rules.MistMaxBeastCount == 1)
		{
			PvfToken[] values = effect.Values;
			if (values != null && values.Length == 3)
			{
				PvfToken pvfToken = values[0];
				if ((object)pvfToken != null && pvfToken.Kind == 0)
				{
					dungeon = pvfToken.Bits;
					PvfToken pvfToken2 = values[1];
					if ((object)pvfToken2 != null && pvfToken2.Kind == 0)
					{
						bits = pvfToken2.Bits;
						PvfToken pvfToken3 = values[2];
						if ((object)pvfToken3 != null && pvfToken3.Kind == 0)
						{
							bits2 = pvfToken3.Bits;
							num = 1;
							goto IL_0094;
						}
					}
				}
			}
			num = 0;
			goto IL_0094;
		}
		int num2 = 1;
		goto IL_009a;
		IL_009a:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((bits2 < 0 || bits2 > 4) ? true : false);
			flag = flag2;
		}
		checked
		{
			if (!flag && rules.Symbols.Names.TryGetValue(bits, out string value))
			{
				string text = Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon)?.Type;
				if (text != null && !(value != text + " charge"))
				{
					if (battleMembers.TryGetValue(dungeon, out long[] value2))
					{
						foreach (long item in value2.Where((long id) => !members[id].Expired))
						{
							if (!mistElements.ContainsKey(item))
							{
								mistElements.Add(item, (byte)bits2);
							}
						}
					}
					mistBeastPulses.Add(new MistBeastPulse(++mistBeastPulseSerial, bits));
					return;
				}
			}
			throw new InvalidDataException("Mist beast grant differs from current PVF");
		}
		IL_0094:
		num2 = ((num == 0) ? 1 : 0);
		goto IL_009a;
	}

	private void RestoreMistBeasts(Checkpoint saved)
	{
		if (saved.MistBeastPulseSerial < 0 || (RaidId != 11 && saved.MistBeastPulseSerial != 0L) || (saved.MistElements.Count != 0 && RaidId != 11) || saved.MistElements.Any((KeyValuePair<long, byte> p) => !members.ContainsKey(p.Key) || p.Value > 4) || saved.MistBeastPulses.Length > 10000 || (saved.MistBeastPulses.Length != 0 && RaidId != 11) || saved.MistBeastPulses.Select((MistBeastPulse p) => p.Serial).Distinct().Count() != saved.MistBeastPulses.Length || saved.MistBeastPulses.Any((MistBeastPulse p) => p.Serial <= 0 || p.Serial > saved.MistBeastPulseSerial || !rules.Symbols.Names.TryGetValue(p.Symbol, out string name) || !MistFirstFloorTypes.Any((string type) => name == type + " charge")) || !saved.MistBeastPulses.SequenceEqual(saved.MistBeastPulses.OrderBy((MistBeastPulse p) => p.Serial)))
		{
			throw new InvalidDataException("Invalid owned Mist beast checkpoint");
		}
		foreach (KeyValuePair<long, byte> mistElement in saved.MistElements)
		{
			mistElements.Add(mistElement.Key, mistElement.Value);
		}
		mistBeastPulses.AddRange(saved.MistBeastPulses);
		mistBeastPulseSerial = saved.MistBeastPulseSerial;
	}

	public bool IsMistRelayDungeon(int dungeon)
	{
		if (RaidId == 11 && phase.Symbol("floor") == 1)
		{
			PvfModernRaidCatalog.Dungeon dungeon2 = Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon);
			if ((object)dungeon2 != null)
			{
				return dungeon2.Type == null;
			}
			return false;
		}
		return false;
	}

	public bool OwnsMistDungeon(long actor, int dungeon)
	{
		if (RaidId == 11 && members.TryGetValue(actor, out Member value))
		{
			if (!battleMembers.TryGetValue(dungeon, out long[] value2) || !value2.Contains(actor))
			{
				if (mistRelays.TryGetValue(value.Party, out MistRelay value3) && value3.Dungeon == dungeon)
				{
					return value3.Members.Contains(actor);
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public bool CrossMistDungeon(long actor, int source, int target, BakalBattleCn115.Monster? wire, DateTimeOffset now, IReadOnlyCollection<long> party)
	{
		long[] array = party.ToArray();
		if (RaidId != 11 || !CanAct(actor, now) || !IsPartyLeader(actor) || source == target || phase.Symbol("floor") != 1 || !OwnsMistDungeon(actor, source) || !array.ToHashSet().SetEquals(from m in members.Values
			where !m.Expired && m.Party == members[actor].Party
			select m.Character) || array.Length == 0 || array.Distinct().Count() != array.Length || array.Any((long c) => !IsConnected(c) || !OwnsMistDungeon(c, source) || !CanEnterMistDungeon(c, target, now)) || phase.DungeonStates.GetValueOrDefault(target) != "open")
		{
			return false;
		}
		bool flag = IsMistRelayDungeon(target);
		if (flag != ((object)wire == null) || (!flag && !MistFirstFloorTypes.Contains(Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == target).Type)))
		{
			return false;
		}
		if (!ReleaseMistDungeon(actor, source, now))
		{
			return false;
		}
		if (!flag)
		{
			return EnterMistBattle(actor, target, wire, now, array);
		}
		if (mistRelays.ContainsKey(members[actor].Party) || array.Any(InBattle) || !phase.EnterDungeon(target))
		{
			return false;
		}
		mistRelays.Add(members[actor].Party, new MistRelay(members[actor].Party, target, array));
		participants.UnionWith(array);
		return true;
	}

	private bool ReleaseMistDungeon(long actor, int dungeon, DateTimeOffset now)
	{
		if (members.TryGetValue(actor, out Member value) && mistRelays.TryGetValue(value.Party, out MistRelay value2) && value2.Dungeon == dungeon && value2.Members.Contains(actor))
		{
			if (!CanAct(actor, now))
			{
				return false;
			}
			mistRelays.Remove(value.Party);
			if (!mistRelays.Values.Any((MistRelay r) => r.Dungeon == dungeon))
			{
				phase.GiveUpDungeon(dungeon);
			}
			SynchronizePhase(now);
			return true;
		}
		if (!GiveUp(actor, dungeon, now))
		{
			return false;
		}
		mistActors.Remove(dungeon);
		mistStaticBattles.Remove(dungeon);
		long[] array = (from p in mistRooms
			where p.Value.Dungeon == dungeon
			select p.Key).ToArray();
		foreach (long key in array)
		{
			mistRooms.Remove(key);
		}
		return true;
	}

	private void ExpireMistRelays()
	{
		MistRelay[] array = mistRelays.Values.ToArray();
		foreach (MistRelay relay in array)
		{
			long[] array2 = relay.Members.Where((long c) => !members[c].Expired).ToArray();
			if (array2.Length == 0)
			{
				mistRelays.Remove(relay.Party);
				if (!mistRelays.Values.Any((MistRelay r) => r.Dungeon == relay.Dungeon))
				{
					phase.GiveUpDungeon(relay.Dungeon);
				}
			}
			else
			{
				mistRelays[relay.Party] = relay with
				{
					Members = array2
				};
			}
		}
	}

	private void ReturnMistRelays(int? dungeon)
	{
		MistRelay[] array = mistRelays.Values.Where((MistRelay r) => !dungeon.HasValue || dungeon == r.Dungeon).ToArray();
		foreach (MistRelay mistRelay in array)
		{
			parties[mistRelay.Party] = parties[mistRelay.Party] with
			{
				ReturnSerial = checked(parties[mistRelay.Party].ReturnSerial + 1)
			};
			mistRelays.Remove(mistRelay.Party);
		}
	}

	private void RestoreMistRelays(Checkpoint saved)
	{
		long[] array = saved.MistRelays.SelectMany((MistRelay r) => r.Members).Concat(battleMembers.Values.SelectMany((long[] r) => r)).Concat(worldBattles.Values.SelectMany((WorldBattle r) => r.Members))
			.ToArray();
		if ((saved.MistRelays.Length != 0 && (RaidId != 11 || State != RunState.Fighting)) || saved.MistRelays.Length > rules.RaidPartyMax || saved.MistRelays.Select((MistRelay r) => r.Party).Distinct().Count() != saved.MistRelays.Length || array.Distinct().Count() != array.Length || saved.MistRelays.Any((MistRelay r) => r.Party == 0 || !parties.ContainsKey(r.Party) || !IsMistRelayDungeon(r.Dungeon) || phase.DungeonStates.GetValueOrDefault(r.Dungeon) != "open" || activeDungeons.Contains(r.Dungeon) || r.Members.Length < 1 || r.Members.Length > rules.PartyMemberMax || r.Members.Any((long c) => !members.TryGetValue(c, out Member value) || value.Expired || value.Party != r.Party || !participants.Contains(c))))
		{
			throw new InvalidDataException("Invalid owned Mist transit checkpoint");
		}
		MistRelay[] array2 = saved.MistRelays;
		foreach (MistRelay mistRelay in array2)
		{
			mistRelays.Add(mistRelay.Party, mistRelay with
			{
				Members = mistRelay.Members.ToArray()
			});
		}
	}

	private void ApplyMistLifecycle()
	{
		if (RaidId != 11)
		{
			return;
		}
		ApplyMistWeatherTimeline();
		ApplyMistTerminusTimeline();
		ReleaseMistTerminusReadiness(lostRoomsOnly: true);
		ReleaseMistMuBattleState(lostRoomsOnly: true);
		phase.InitializeMistMuIdleClock();
		MistActor[] array = mistActors.Values.Where((MistActor a) => MistFirstFloorTypes.Contains(a.Type) && activeDungeons.Contains(a.Dungeon) && !a.Defeated && phase.Symbols.TryGetValue(a.Type + " hp", out var value) && value == 0).ToArray();
		foreach (MistActor target in array)
		{
			SettleMistDefeat(target);
		}
		ModernRaidPhase.Effect[] array2 = phase.TakeMistLifecycleEffects();
		checked
		{
			foreach (ModernRaidPhase.Effect effect in array2)
			{
				if (effect.Name == "init divine beast")
				{
					mistElements.Clear();
					mistBeastPulses.Clear();
					continue;
				}
				if (effect.Name == "mist beast earned")
				{
					ApplyMistBeastEarned(effect);
					continue;
				}
				if (effect.Name == "spawn asrahan monster")
				{
					string type = MistFirstFloorTypes[unchecked(effect.Values.Single().Bits - 1)];
					array = mistActors.Values.Where((MistActor a) => a.Type == type && activeDungeons.Contains(a.Dungeon)).ToArray();
					foreach (MistActor mistActor in array)
					{
						int num3 = mistLastActor + 1;
						if (num3 > 65535)
						{
							throw new InvalidDataException("Mist actor budget exhausted");
						}
						mistLastActor = num3;
						mistActors[mistActor.Dungeon] = mistActor with
						{
							Generation = ++mistActorSerial,
							Wire = mistActor.Wire with
							{
								Actor = num3
							},
							Defeated = false
						};
					}
					continue;
				}
				string name = effect.Name;
				if ((name == "return to village" || name == "return to village from dungeon") ? true : false)
				{
					int? selected = ((effect.Name == "return to village from dungeon") ? new int?(effect.Values.Single().Bits) : ((int?)null));
					ReturnMistRelays(selected);
					int[] array3 = activeDungeons.Where((int d) => !selected.HasValue || selected == d).ToArray();
					foreach (byte item in (from id in array3.SelectMany((int d) => battleMembers.GetValueOrDefault(d, Array.Empty<long>()))
						select members[id].Party).Distinct())
					{
						parties[item] = parties[item] with
						{
							ReturnSerial = parties[item].ReturnSerial + 1
						};
					}
					int[] array4 = array3;
					foreach (int num4 in array4)
					{
						activeDungeons.Remove(num4);
						battleMembers.Remove(num4);
					}
					ReleaseMistMuBattleState(lostRoomsOnly: true);
					array4 = array3;
					foreach (int key in array4)
					{
						mistActors.Remove(key);
						mistStaticBattles.Remove(key);
					}
				}
				else if (effect.Name == "add remain time")
				{
					DateTimeOffset? dateTimeOffset = deadline;
					if (dateTimeOffset.HasValue)
					{
						deadline = dateTimeOffset.GetValueOrDefault().AddSeconds(effect.Values.Single().Bits);
					}
				}
				else if (effect.Name == "reset revival time")
				{
					byte[] array5 = parties.Keys.ToArray();
					foreach (byte key2 in array5)
					{
						parties[key2] = parties[key2] with
						{
							RetreatCount = 0,
							RecoveryUntil = null
						};
					}
				}
				else if (effect.Name == "reset retry dungeon time")
				{
					byte[] array5 = parties.Keys.ToArray();
					foreach (byte key3 in array5)
					{
						parties[key3] = parties[key3] with
						{
							Retries = Array.Empty<RetryTimer>()
						};
					}
				}
			}
			array = mistActors.Values.Where((MistActor a) => MistFirstFloorTypes.Contains(a.Type) && activeDungeons.Contains(a.Dungeon) && !a.Defeated && phase.Symbols.TryGetValue(a.Type + " hp", out var value) && value == 0).ToArray();
			foreach (MistActor target2 in array)
			{
				SettleMistDefeat(target2);
			}
		}
	}

	private bool WithinInitialMuLock(long actor, int dungeon, int cumulative, int maximum, out int clamped)
	{
		clamped = cumulative;
		if (phase.Symbol("floor") != 3)
		{
			return false;
		}
		if (mistActors.TryGetValue(dungeon, out MistActor value) && (value.Type != "mu" || value.Defeated))
		{
			return false;
		}
		if (phase.Symbol("mu dungeon phase") != 1)
		{
			clamped = Math.Clamp(cumulative, 0, maximum);
			return true;
		}
		int num = phase.Symbol("mu hp lock");
		if (num <= 0)
		{
			clamped = Math.Clamp(cumulative, 0, maximum);
			return true;
		}
		PvfMistMuHpLocks? mistMuHpLocks = Phase.MistMuHpLocks;
		if (mistMuHpLocks == null)
		{
			clamped = Math.Clamp(cumulative, 0, maximum);
			return true;
		}
		IReadOnlyList<int> readOnlyList = mistMuHpLocks.ForPhase(1);
		if (readOnlyList.Count == 0)
		{
			clamped = Math.Clamp(cumulative, 0, maximum);
			return true;
		}
		int lockThreshold = readOnlyList[Math.Min(num, readOnlyList.Count) - 1];
		int party = members[actor].Party;
		long otherParties = 0L;
		for (int i = 1; i <= 3; i++)
		{
			if (i != party)
			{
				otherParties += phase.Symbol($"mu party{i} damage");
			}
		}
		int currentParty = phase.Symbol($"mu party{party} damage");
		long maxForParty = Math.Max(0L, (long)maximum - lockThreshold - otherParties);
		int cap = (int)Math.Clamp(Math.Max(currentParty, maxForParty), 0L, maximum);
		clamped = Math.Clamp(cumulative, 0, cap);
		return true;
	}

	public bool ReadyMistMu(long actor, int dungeon, int instance, long generation, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || dungeon != 100003667 || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1 || !activeDungeons.Contains(dungeon) || !mistActors.TryGetValue(dungeon, out MistActor value) || value.Type != "mu" || value.Defeated || value.Generation != generation || value.Wire.Actor != instance || !battleMembers.TryGetValue(dungeon, out long[] value2) || !value2.Contains(actor))
		{
			return false;
		}
		if (!phase.ApplySymbol("mu dungeon battle state", 1))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	private void ExpireMistMuRooms()
	{
		if (RaidId == 11)
		{
			ReleaseMistMuBattleState(lostRoomsOnly: true);
			MistActor[] array = mistActors.Values.Where((MistActor a) => a.Type == "mu" && a.Dungeon == 100003667 && !activeDungeons.Contains(a.Dungeon)).ToArray();
			foreach (MistActor mistActor in array)
			{
				mistActors.Remove(mistActor.Dungeon);
			}
		}
	}

	private void ReleaseMistMuBattleState(bool lostRoomsOnly = false)
	{
		if (RaidId == 11 && mistActors.Values.Any((MistActor a) => a.Type == "mu" && a.Dungeon == 100003667 && (!lostRoomsOnly || !activeDungeons.Contains(a.Dungeon))) && phase.Symbol("mu dungeon battle state") != 0)
		{
			phase.ApplySymbol("mu dungeon battle state", 0);
		}
	}

	public bool MoveMistRoom(long actor, QuestAdventureProfile profile, int sourceRoom, int targetRoom, byte[] placement, DateTimeOffset now)
	{
		checked
		{
			int num = (int)profile.Id;
			if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || phase.Symbol("floor") != 1 || !activeDungeons.Contains(num) || !mistActors.TryGetValue(num, out MistActor value) || value.Type != "fors" || !battleMembers.TryGetValue(num, out long[] value2) || !value2.Contains(actor) || !mistRooms.TryGetValue(actor, out MistRoomPosition value3) || value3.Dungeon != num || placement.Length != 18 || sourceRoom < 0 || sourceRoom >= profile.Rooms.Length || targetRoom < 0 || targetRoom >= profile.Rooms.Length || sourceRoom == targetRoom)
			{
				return false;
			}
			QuestAdventureRoom questAdventureRoom = profile.Rooms[sourceRoom];
			StartMapCn115.Body target = profile.Rooms[targetRoom].Map;
			if (questAdventureRoom.Map.Prefix[0] != value3.X || questAdventureRoom.Map.Prefix[1] != value3.Y || !questAdventureRoom.WarpTargets.Any((int[] p) =>
			{
				if (p != null && p.Length == 2)
				{
					int num2 = p[0];
					int num3 = p[1];
					if (num2 == target.Prefix[0])
					{
						return num3 == target.Prefix[1];
					}
				}
				return false;
			}))
			{
				return false;
			}
			mistRooms[actor] = new MistRoomPosition(actor, num, target.Prefix[0], target.Prefix[1], placement.ToArray(), value3.Serial + 1);
			return true;
		}
	}

	private void RestoreMistRooms(Checkpoint saved)
	{
		if (saved.MistRooms.Length > rules.RaidMemberMax || (saved.MistRooms.Length != 0 && RaidId != 11) || saved.MistRooms.Select((MistRoomPosition p) => p.Character).Distinct().Count() != saved.MistRooms.Length || saved.MistRooms.Any((MistRoomPosition p) =>
		{
			bool flag = p.Serial < 0;
			if (!flag)
			{
				int num3 = p.Placement.Length;
				bool flag2 = ((num3 == 0 || num3 == 18) ? true : false);
				flag = !flag2;
			}
			MistActor value;
			return flag || !mistActors.TryGetValue(p.Dungeon, out value) || value.Type != "fors" || !battleMembers.GetValueOrDefault(p.Dungeon, Array.Empty<long>()).Contains(p.Character);
		}))
		{
			throw new InvalidDataException("Invalid owned Mist room checkpoint");
		}
		HashSet<long> hashSet = mistActors.Values.Where((MistActor a) => a.Type == "fors").SelectMany((MistActor a) => battleMembers[a.Dungeon]).ToHashSet();
		if (saved.MistRooms.Length != 0 && !hashSet.SetEquals(saved.MistRooms.Select((MistRoomPosition p) => p.Character)))
		{
			throw new InvalidDataException("Incomplete owned Mist room checkpoint");
		}
		MistRoomPosition[] array = saved.MistRooms;
		foreach (MistRoomPosition mistRoomPosition in array)
		{
			mistRooms.Add(mistRoomPosition.Character, mistRoomPosition with
			{
				Placement = mistRoomPosition.Placement.ToArray()
			});
		}
		foreach (MistActor item in mistActors.Values.Where((MistActor a) => a.Type == "fors"))
		{
			long[] array2 = battleMembers[item.Dungeon];
			foreach (long num2 in array2)
			{
				if (!mistRooms.ContainsKey(num2))
				{
					mistRooms.Add(num2, new MistRoomPosition(num2, item.Dungeon, 0, 0, Array.Empty<byte>(), 0L));
				}
			}
		}
	}

	private HashSet<int> MistFloor2Elements()
	{
		return new string[5] { "sun", "snow", "wind", "lightning", "rain" }.Select(phase.Symbol).ToHashSet();
	}

	private HashSet<int> MistFloor3Buffs()
	{
		return (from s in Phase.Rules.Where((PvfModernRaidCatalog.Rule r) => r.Trigger.Any((PvfSection s) =>
			{
				if (s.Name == "floor")
				{
					int[] integers = s.Integers;
					if (integers != null && integers.Length == 1)
					{
						return integers[0] == 3;
					}
					return false;
				}
				return false;
			})).SelectMany((PvfModernRaidCatalog.Rule r) => r.Trigger).Where((PvfSection s) =>
			{
				if (s.Name == "floor3 buff")
				{
					int[] integers = s.Integers;
					if (integers != null && integers.Length == 1)
					{
						return integers[0] > 0;
					}
					return false;
				}
				return false;
			})
			select s.Integers[0]).ToHashSet();
	}

	private bool ValidMistControl(int floor, string name, int value)
	{
		switch (floor)
		{
		case 1:
		{
			string text = name;
			int num = ((!(text == "floor1 active buff")) ? ((!(text == "floor1 passive buff")) ? (-1) : 3) : 0);
			int num2 = num;
			if (num2 >= 0 && value > 0 && Enumerable.Range(num2, 3).Any((int i) => phase.Symbol($"floor1 buff group{i}") == value))
			{
				if (phase.Symbol(name) != 0)
				{
					return phase.Symbol(name) == value;
				}
				return true;
			}
			return false;
		}
		case 2:
		{
			if (!Enumerable.Range(1, 3).Any((int p) => name == $"floor2 party{p} buff" || name == $"floor2 party{p} buff temp"))
			{
				return false;
			}
			bool flag3 = name.EndsWith(" temp", StringComparison.Ordinal);
			if ((flag3 && value == -1) || MistFloor2Elements().Contains(value))
			{
				if (!flag3 && phase.Symbol(name) != -1)
				{
					return phase.Symbol(name) == value;
				}
				return true;
			}
			return false;
		}
		default:
		{
			bool flag = MistFloor3Buffs().Count != 0;
			if (flag)
			{
				string text = name;
				bool flag2 = ((text == "floor3 buff" || text == "floor3 buff temp") ? true : false);
				flag = flag2;
			}
			if (flag && ((name == "floor3 buff temp" && value == 0) || MistFloor3Buffs().Contains(value)))
			{
				if (!(name == "floor3 buff temp") && phase.Symbol(name) != 0)
				{
					return phase.Symbol(name) == value;
				}
				return true;
			}
			return false;
		}
		}
	}

	private static MistStaticBattle CopyMistStatic(MistStaticBattle battle)
	{
		return battle with
		{
			Actors = battle.Actors.Select((MistStaticActor a) => a with
			{
				Record = a.Record.ToArray()
			}).ToArray()
		};
	}

	public bool EnterMistStaticBattle(long actor, QuestAdventureProfile profile, DateTimeOffset now, IReadOnlyCollection<long> roster)
	{
		checked
		{
			int num = (int)profile.Id;
			MistStaticActor[] array = PvfMistRaidAdventure.LopesStatics(rules, profile);
			if (RaidId != 11 || phase.Symbol("floor") != 2 || !members.TryGetValue(actor, out Member leader) || leader.Party == 0 || !IsPartyLeader(actor) || !roster.ToHashSet().SetEquals(from m in members.Values
				where !m.Expired && m.Party == leader.Party
				select m.Character) || array.Any((MistStaticActor a) => a.Instance <= Math.Max(members.Keys.Max(), mistLastActor) || mistActors.Values.Any((MistActor d) => d.Wire.Actor == a.Instance)) || !CanEnterMistDungeon(actor, num, now) || !EnterDungeon(actor, num, now, roster))
			{
				return false;
			}
			mistLastActor = ((IEnumerable<MistStaticActor>)array).Max((Func<MistStaticActor, int>)((MistStaticActor a) => a.Instance));
			string staticDamageKey = $"lopes party{leader.Party} damage";
			mistDamageOffsets[staticDamageKey] = phase.Symbol(staticDamageKey);
			mistDamageLastReported[staticDamageKey] = 0;
			mistStaticBattles[num] = new MistStaticBattle(num, ++mistActorSerial, "lopes", array);
			return true;
		}
	}

	public bool OwnsMistStaticRoom(long actor, int dungeon, int room, StartMapCn115.Body map)
	{
		if (RaidId != 11 || phase.Symbol("floor") != 2 || !activeDungeons.Contains(dungeon) || !battleMembers.TryGetValue(dungeon, out long[] value) || !value.Contains(actor) || !mistStaticBattles.TryGetValue(dungeon, out MistStaticBattle value2))
		{
			return false;
		}
		MistStaticActor[] array = value2.Actors.Where((MistStaticActor a) => a.Room == room).ToArray();
		if (array.Length != 0 && array.Length == map.Records.Length && array.All((MistStaticActor a) => a.Map == map.MapId))
		{
			return array.Zip(map.Records).All(((MistStaticActor First, byte[] Second) p) => ((ReadOnlySpan<byte>)p.First.Record.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)p.Second));
		}
		return false;
	}

	public bool DefeatMistStatic(long actor, int dungeon, int instance, long generation, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || !mistStaticBattles.TryGetValue(dungeon, out MistStaticBattle value) || value.Generation != generation || !value.Actors.Any((MistStaticActor a) => a.Instance == instance) || !activeDungeons.Contains(dungeon) || !battleMembers.TryGetValue(dungeon, out long[] value2) || !value2.Contains(actor))
		{
			return false;
		}
		string hpSymbol = value.Type + " hp";
		int hp = phase.Symbol(hpSymbol);
		if (hp > 1)
		{
			return false;
		}
		if (hp == 1)
		{
			phase.ApplySymbol(hpSymbol, 0);
		}
		mistStaticBattles[dungeon] = value with
		{
			Defeated = true
		};
		SynchronizePhase(now);
		return true;
	}

	private void RestoreMistStatics(Checkpoint saved)
	{
		if ((saved.MistStaticBattles.Length != 0 && RaidId != 11) || saved.MistStaticBattles.Length > rules.RaidPartyMax || saved.MistStaticBattles.Select((MistStaticBattle b) => b.Dungeon).Distinct().Count() != saved.MistStaticBattles.Length || saved.MistStaticBattles.Any((MistStaticBattle b) => b.Generation <= 0 || b.Generation > mistActorSerial || b.Type != "lopes" || !activeDungeons.Contains(b.Dungeon) || Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == b.Dungeon)?.Type != b.Type || !battleMembers.TryGetValue(b.Dungeon, out long[] value) || value.Select((long c) => members[c].Party).Distinct().Count() != 1 || members[value[0]].Party == 0 || (b.Defeated && phase.Symbol(b.Type + " hp") != 0) || b.Actors.Length != 1 || b.Actors.Any((MistStaticActor a) => a.Room != 0 || a.Map == 0 || a.Record.Length != 22 || a.Instance <= members.Keys.Max() || a.Instance > mistLastActor || BinaryPrimitives.ReadUInt32LittleEndian(a.Record.AsSpan(8)) == 0)) || (from a in saved.MistStaticBattles.SelectMany((MistStaticBattle b) => b.Actors)
			select a.Instance).Distinct().Count() != saved.MistStaticBattles.Sum((MistStaticBattle b) => b.Actors.Length) || saved.MistStaticBattles.SelectMany((MistStaticBattle b) => b.Actors).Any((MistStaticActor a) => mistActors.Values.Any((MistActor d) => d.Wire.Actor == a.Instance)))
		{
			throw new InvalidDataException("Invalid owned Mist static MAP checkpoint");
		}
		MistStaticBattle[] array = saved.MistStaticBattles;
		foreach (MistStaticBattle mistStaticBattle in array)
		{
			mistStaticBattles.Add(mistStaticBattle.Dungeon, CopyMistStatic(mistStaticBattle));
		}
	}

	private void ExpireMistTerminusRooms()
	{
		if (RaidId == 11)
		{
			ReleaseMistTerminusReadiness(lostRoomsOnly: true);
			MistActor[] array = mistActors.Values.Where((MistActor a) => PvfMistRaidAdventure.IsInitialTerminus(a.Dungeon, a.Type) && !activeDungeons.Contains(a.Dungeon)).ToArray();
			foreach (MistActor mistActor in array)
			{
				mistActors.Remove(mistActor.Dungeon);
			}
		}
	}

	private void ReleaseMistTerminusReadiness(bool lostRoomsOnly = false)
	{
		foreach (MistActor item in mistActors.Values.Where((MistActor a) =>
		{
			string type = a.Type;
			return ((type == "terminus" || type == "terminus2") ? true : false) && (!lostRoomsOnly || !activeDungeons.Contains(a.Dungeon));
		}))
		{
			if (phase.Symbol(item.Type + " dungeon battle state") != 0)
			{
				phase.ApplySymbol(item.Type + " dungeon battle state", 0);
			}
		}
	}

	public bool ReadyMistTerminus(long actor, int dungeon, int instance, long generation, DateTimeOffset now)
	{
		if (RaidId != 11 || !CanAct(actor, now) || State != RunState.Fighting || phase.Symbol("floor") != 3 || phase.Symbol("mu dungeon phase") != 1 || !mistActors.TryGetValue(dungeon, out MistActor value) || !PvfMistRaidAdventure.IsInitialTerminus(dungeon, value.Type) || value.Defeated || value.Generation != generation || value.Wire.Actor != instance || !battleMembers.TryGetValue(dungeon, out long[] value2) || !value2.Contains(actor))
		{
			return false;
		}
		if (!phase.ApplySymbol(value.Type + " dungeon battle state", 1))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	public bool FinishMovie(long character)
	{
		if (!IsFinalResult || !IsConnected(character))
		{
			return false;
		}
		movieFinished.Add(character);
		return true;
	}

	public bool MovieElapsed(DateTimeOffset now)
	{
		int num = ((State == RunState.Failed) ? 3 : 2);
		if (IsFinalResult && rules.MovieEndTime.Length > num && rules.MovieEndTime[num] > 0)
		{
			return now >= phase.Now.AddSeconds(rules.MovieEndTime[num]);
		}
		return false;
	}

	public PvfModernRaidCatalog.Location? NabelLocation(int location)
	{
		if (!IsNabel)
		{
			return null;
		}
		return Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == location);
	}

	public int? NabelLocationAt(int dungeon, int x, int y)
	{
		if (!IsNabel)
		{
			return null;
		}
		return Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) =>
		{
			if (l.DungeonIndex == dungeon)
			{
				int[] coordinates = l.Coordinates;
				if (coordinates != null && coordinates.Length == 2)
				{
					int num = coordinates[0];
					int num2 = coordinates[1];
					if (num == x)
					{
						return num2 == y;
					}
				}
			}
			return false;
		})?.Index;
	}

	public PvfNabelCatalog.ObjectDefinition? NabelDefinition(string id)
	{
		return Phase.Nabel?.Objects.GetValueOrDefault(id);
	}

	public PartyState? NabelParty(long character)
	{
		if (!members.TryGetValue(character, out Member value) || !parties.TryGetValue(value.Party, out PartyState value2))
		{
			return null;
		}
		return value2;
	}

	public bool PlaceNabelParty(long actor, int location, DateTimeOffset now)
	{
		if (IsNabel && CanAct(actor, now) && IsPartyLeader(actor))
		{
			if (NabelParty(actor)?.RecoveryUntil > now) return false;
            PvfModernRaidCatalog.Location location2 = NabelLocation(location);
			if ((object)location2 != null && !phase.IsNabelLocked(location))
			{
				byte party = members[actor].Party;
				ReleaseNabelHold(party);
				parties[party] = parties[party] with
				{
					Location = location,
					NabelBattle = null,
					NabelEntered = true,
					NabelLastField = (ModernRaidPhase.IsNabelField(location) ? new int?(location) : parties[party].NabelLastField)
				};
				participants.UnionWith(PartyCharacters(party));
				phase.SetNabelParty(party, location, location2.DungeonIndex);
				phase.EnterDungeon(location2.DungeonIndex);
				SynchronizePhase(now);
				return true;
			}
		}
		return false;
	}

	public bool EnterNabelBattle(long actor, string id, DateTimeOffset now)
	{
		if (IsNabel && CanAct(actor, now) && IsPartyLeader(actor))
		{
			if (NabelParty(actor)?.RecoveryUntil > now) return false;
            PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
			if ((object)objectDefinition != null && objectDefinition.BattleDungeon > 0)
			{
				byte party = members[actor].Party;
				PartyState partyState = parties[party];
				int? location = partyState.Location;
				if (location.HasValue)
				{
					int valueOrDefault = location.GetValueOrDefault();
					if (partyState.NabelBattle == null && phase.NabelObjects.TryGetValue(id, out ModernRaidPhase.NabelObject value) && value.Location == valueOrDefault && value.Placed && !value.Dead)
					{
						if (!phase.MeetNabelObject(party, id))
						{
							return false;
						}
						parties[party] = partyState with
						{
							NabelBattle = id
						};
						participants.UnionWith(PartyCharacters(party));
						phase.SetNabelParty(party, valueOrDefault, objectDefinition.BattleDungeon);
						phase.EnterDungeon(objectDefinition.BattleDungeon);
						SynchronizePhase(now);
						return true;
					}
				}
				return false;
			}
		}
		return false;
	}

	public bool KillNabelObject(long actor, string id, DateTimeOffset now)
	{
		if (!IsNabel || !CanAct(actor, now) || !members.TryGetValue(actor, out Member value) || !parties.TryGetValue(value.Party, out PartyState value2) || value2.NabelBattle != id)
		{
			return false;
		}
		if (!phase.KillNabelObject(value.Party, id))
		{
			return false;
		}
		foreach (long item in PartyCharacters(value.Party))
		{
			clearCounts[item][phaseIndex]++;
		}
		int addCoin = Math.Max(0, NabelDefinition(id)?.ClearDungeonAddPartyCoin ?? 0);
		PartyState updatedParty = parties[value.Party];
		parties[value.Party] = updatedParty with
		{
			NabelBattle = null,
			CoinsGranted = checked(updatedParty.CoinsGranted + addCoin)
		};
		SynchronizePhase(now);
		return true;
	}

	public bool ReportNabelSymbol(long actor, BakalBattleCn115.SymbolChange change, DateTimeOffset now)
	{
		if (!IsNabel || !CanAct(actor, now) || State != RunState.Fighting || change.Operation > 2 || !rules.Symbols.Names.TryGetValue(change.Id, out string? name))
		{
			return false;
		}
		if (!IsAllowedClientNabelSymbol(name))
		{
			return false;
		}
		int current = phase.Symbol(name);
		int nextValue = change.Operation switch
		{
			0 => change.Value,
			1 => checked(current + change.Value),
			2 => checked(current - change.Value),
			_ => current
		};
		if (!phase.ApplySymbol(name, nextValue))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}

	private static bool IsAllowedClientNabelSymbol(string name)
	{
		return name == "intro movie end"
			|| name.StartsWith("eldirh achieve pattern", StringComparison.Ordinal)
			|| name.StartsWith("first nabel", StringComparison.Ordinal)
			|| name.StartsWith("first anima", StringComparison.Ordinal)
			|| name.StartsWith("first eldirh", StringComparison.Ordinal)
			|| name.EndsWith(" damage total", StringComparison.Ordinal)
			|| name.EndsWith(" eat count", StringComparison.Ordinal);
	}

	public bool ReportNabelDamage(long actor, string id, long total, DateTimeOffset now)
	{
		if (!IsNabel || !CanAct(actor, now) || !members.TryGetValue(actor, out Member value) || !parties.TryGetValue(value.Party, out PartyState value2) || value2.NabelBattle != id)
		{
			return false;
		}
		return phase.ReportNabelDamage(value.Party, id, total);
	}

	public bool ReturnNabelParty(long actor, DateTimeOffset now)
	{
		if (!IsNabel || !CanAct(actor, now) || !IsPartyLeader(actor))
		{
			return false;
		}
		byte party = members[actor].Party;
		if (!parties[party].Location.HasValue)
		{
			return true;
		}
		ReleaseNabelHold(party);
		PartyState retreated = Cn110RaidWave3.Retreat(parties[party], rules.RevivalTime, now);
		if (retreated.RetreatCount > 0 && rules.RevivalTime.Length >= retreated.RetreatCount)
		{
			retreated = retreated with
			{
				RecoveryUntil = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(rules.RevivalTime[retreated.RetreatCount - 1]))
			};
		}
		parties[party] = retreated with
		{
			Location = null,
			NabelBattle = null
		};
		deadMembers.ExceptWith(PartyCharacters(party));
		phase.SetNabelParty(party, 0, 0);
		SynchronizePhase(now);
		return true;
	}

	private void ReleaseNabelHold(byte party)
	{
		if (parties.TryGetValue(party, out PartyState value))
		{
			string nabelBattle = value.NabelBattle;
			if (nabelBattle != null)
			{
				phase.FailNabelHold(party, nabelBattle);
				parties[party] = value with
				{
					NabelBattle = null
				};
			}
		}
	}

	private IEnumerable<long> PartyCharacters(byte party)
	{
		return (from m in members.Values
			where !m.Expired && m.Party == party
			select m.Character).ToArray();
	}

	private void StartNabel()
	{
		if (IsNabel)
		{
			phase.ActivateNabelParties(parties.Keys.ToArray());
		}
	}

	private void ApplyNabelEffects()
	{
		if (!IsNabel)
		{
			return;
		}
		ModernRaidPhase.Effect[] array = phase.TakeEffects("nabel banish");
		for (int i = 0; i < array.Length; i++)
		{
			PvfToken[] values = array[i].Values;
			if (values == null || values.Length < 2)
			{
				continue;
			}
			PvfToken pvfToken = values[1];
			if ((object)pvfToken == null || pvfToken.Kind != 0)
			{
				continue;
			}
			int bits = pvfToken.Bits;
			if (bits >= 1 && bits <= 3 && parties.TryGetValue((byte)bits, out PartyState value))
			{
				PvfModernRaidCatalog.Location location = NabelLocation(90 + bits);
				if ((object)location != null)
				{
					parties[(byte)bits] = value with
					{
						Location = location.Index,
						NabelBattle = null,
						NabelMoveSerial = checked(value.NabelMoveSerial + 1)
					};
					phase.SetNabelParty((byte)bits, location.Index, location.DungeonIndex);
				}
			}
		}
		string[] array2 = new string[5] { "nabel kill", "nabel attack", "nabel remove", "nabel buff", "nabel clear count" };
		foreach (string name in array2)
		{
			phase.TakeEffects(name);
		}
	}

	public bool CloseNabelWithoutCards()
	{
		bool flag = !IsNabel;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Succeeded || state == RunState.Result) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (State == RunState.Succeeded && !FreezeReward("{\"nabel\":\"no-cards-round1\"}"u8.ToArray()))
		{
			return false;
		}
		acknowledgements.UnionWith(participants);
		CompleteIfAcknowledged();
		return State == RunState.Complete;
	}

	private void ResetNabelParties()
	{
		if (IsNabel)
		{
			PartyState[] array = parties.Values.ToArray();
			foreach (PartyState partyState in array)
			{
				parties[partyState.Party] = partyState with
				{
					NabelBattle = null
				};
			}
		}
	}

	public int? RemainingCoins(byte party)
	{
		int? coinLimit = CoinLimit;
		if (coinLimit.HasValue)
		{
			int valueOrDefault = coinLimit.GetValueOrDefault();
			if (parties.TryGetValue(party, out PartyState value))
			{
				return (valueOrDefault < 0) ? int.MaxValue : checked(valueOrDefault + value.CoinsGranted - value.CoinsUsed);
			}
		}
		return null;
	}

	public int NabelRemainingPartyCoins(byte party)
	{
		int? coinLimit = CoinLimit;
		if (!coinLimit.HasValue || coinLimit.GetValueOrDefault() < 0)
		{
			return 0;
		}
		return Math.Max(0, RemainingCoins(party).GetValueOrDefault());
	}

	private void InitializeParties()
	{
		foreach (byte item in (from m in members.Values
			select m.Party into p
			where p > 0
			select p).Distinct())
		{
			parties.TryAdd(item, new PartyState(item, null, 0));
		}
	}

	public bool PlacePartyAtTown(long actor, int town, int area, DateTimeOffset now)
	{
		if (CanAct(actor, now) && rules.WaitingRoom.Length >= 1 && town == rules.WaitingRoom[0])
		{
			PvfBakalNavigation bakalNavigation = rules.BakalNavigation;
			if (bakalNavigation != null && bakalNavigation.Camps.TryGetValue(area, out PvfBakalNavigation.Camp value) && IsPartyLeader(actor) && !members.Values.Any((Member m) => !m.Expired && m.Party == members[actor].Party && InBattle(m.Character)))
			{
				byte party = members[actor].Party;
				parties[party] = parties[party] with
				{
					Location = value.Location,
					ReturnCampArea = area
				};
				SupplyBakalParty(party);
				return true;
			}
		}
		return false;
	}

	public bool PlacePartyAtMap(long actor, int dungeon, int map, DateTimeOffset now)
	{
		if (CanAct(actor, now))
		{
			PvfBakalNavigation bakalNavigation = rules.BakalNavigation;
			if (bakalNavigation != null && bakalNavigation.MapSlots.TryGetValue((dungeon, map), out var location) && IsPartyLeader(actor) && CanEnterBakalDungeon(actor, dungeon, now))
			{
				byte party = members[actor].Party;
				if (worldBattles.Values.Any((WorldBattle b) => b.Party == party && b.Location != location))
				{
					return false;
				}
				parties[party] = parties[party] with
				{
					Location = location
				};
				if (bakalNavigation.Slots[location].Type == "gatekeeper")
				{
					PvfBakalEncounters? bakalEncounters = rules.BakalEncounters;
					if (bakalEncounters != null && bakalEncounters.Encounters.TryGetValue(dungeon, out PvfBakalEncounters.Encounter value) && value.NormalMap == map && !phase.WorldMonsters.ContainsKey(location) && !worldBattles.ContainsKey(location))
					{
						SupplyBakalParty(party);
					}
				}
				return true;
			}
		}
		return false;
	}

	// A disconnected member keeps a roster slot during the reconnect grace
	// period but cannot move a Nabel squad. Use the same choice for the
	// automatic home entry and its committed movement transition.
	public static Member? ResolveNabelLeader(IEnumerable<Member> roster, byte party, long raidLeader)
	{
		if (party == 0) return null;
		return roster.Where(m => m.Party == party && !m.Expired && !m.Withdrawn &&
				m.Connection > 0 && !m.DisconnectedAt.HasValue)
			.OrderByDescending(m => m.Character == raidLeader)
			.ThenBy(m => m.Seat).FirstOrDefault();
	}

	private bool IsPartyLeader(long actor)
	{
		if (members.TryGetValue(actor, out Member member) && member.Party > 0)
		{
			if (IsNabel)
				return ResolveNabelLeader(members.Values, member.Party, Leader)?.Character == actor;
			Member[] squad = (from m in members.Values
				where !m.Expired && m.Party == member.Party
				orderby m.Seat
				select m).ToArray();
			if (squad.Length == 0)
			{
				return false;
			}
			if (squad.Any((Member m) => m.Character == Leader))
			{
				return actor == Leader;
			}
			return squad[0].Character == actor;
		}
		return false;
	}

	private bool AtBattlefield(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && parties.TryGetValue(value.Party, out PartyState value2))
		{
			int? location = value2.Location;
			if (location.HasValue)
			{
				int valueOrDefault = location.GetValueOrDefault();
				PvfBakalNavigation? bakalNavigation = rules.BakalNavigation;
				if (bakalNavigation != null && bakalNavigation.Slots.TryGetValue(valueOrDefault, out PvfBakalNavigation.Slot value3))
				{
					return value3.Type != "camp";
				}
			}
		}
		return false;
	}

	private bool AtOwnedBakalRoom(long actor, int dungeon, int map)
	{
		bool num;
		if (members.TryGetValue(actor, out Member value))
		{
			if (IsInae && inaeVisits.TryGetValue(actor, out InaeVisit value2) && value2.Map == map)
			{
				PvfModernRaidCatalog.Location? location = InaeLocation(value2.Location);
				if ((object)location != null && location.DungeonIndex == dungeon)
				{
					goto IL_01c9;
				}
			}
			if (IsNabel && parties.TryGetValue(value.Party, out PartyState value3))
			{
				int? location2 = value3.Location;
				if (location2.HasValue)
				{
					int valueOrDefault = location2.GetValueOrDefault();
					string nabelBattle = value3.NabelBattle;
					if (nabelBattle == null)
					{
						PvfModernRaidCatalog.Location? location3 = NabelLocation(valueOrDefault);
						if ((object)location3 != null)
						{
							num = location3.DungeonIndex == dungeon;
							goto IL_00c5;
						}
					}
					else
					{
						PvfNabelCatalog.ObjectDefinition? objectDefinition = NabelDefinition(nabelBattle);
						if ((object)objectDefinition != null)
						{
							num = objectDefinition.BattleDungeon == dungeon;
							goto IL_00c5;
						}
					}
				}
			}
			goto IL_00ca;
		}
		return false;
		IL_01c9:
		return true;
		IL_00c5:
		if (!num)
		{
			goto IL_00ca;
		}
		goto IL_01c9;
		IL_00ca:
		if (!AtBattlefield(actor) || !rules.BakalNavigation.MapSlots.TryGetValue((dungeon, map), out var value4) || parties[value.Party].Location != value4)
		{
			PvfBakalEncounters.PalaceSettings palaceSettings = rules.BakalEncounters?.Palace;
			if ((object)palaceSettings != null && dungeon == palaceSettings.FinaleDungeon && palaceSettings.FinaleMaps.Contains(map) && value.Party == BakalFinaleParty && battleMembers.TryGetValue(dungeon, out long[] value5))
			{
				return value5.Contains(actor);
			}
			return false;
		}
		goto IL_01c9;
	}

	public bool RecordPartyDeath(long actor, int dungeon, int map, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || !AtOwnedBakalRoom(actor, dungeon, map))
		{
			return false;
		}
		return deadMembers.Add(actor);
	}

	public bool RevivePartyMember(long actor, int dungeon, int map, DateTimeOffset now)
	{
		return RevivePartyMember(actor, actor, dungeon, map, now);
	}

	public bool RevivePartyMember(long payer, long target, int dungeon, int map, DateTimeOffset now)
	{
		if (CanAct(payer, now) && State == RunState.Fighting && deadMembers.Contains(target) && members.TryGetValue(payer, out Member payerMember) && members.TryGetValue(target, out Member targetMember) && !targetMember.Expired && payerMember.Party > 0 && payerMember.Party == targetMember.Party && AtOwnedBakalRoom(target, dungeon, map))
		{
			int? num = RemainingCoins(payerMember.Party);
			if (num.HasValue && num.GetValueOrDefault() > 0)
			{
				byte party = payerMember.Party;
				parties[party] = parties[party] with
				{
					CoinsUsed = checked(parties[party].CoinsUsed + 1)
				};
				deadMembers.Remove(target);
				return true;
			}
		}
		return false;
	}

	public bool RetreatParty(long actor, int town, int area, DateTimeOffset now)
	{
		if (CanAct(actor, now) && State == RunState.Fighting && IsPartyLeader(actor) && rules.WaitingRoom.Length != 0 && town == rules.WaitingRoom[0])
		{
			PvfBakalNavigation? bakalNavigation = rules.BakalNavigation;
			if (bakalNavigation != null && bakalNavigation.Camps.ContainsKey(area) && AtBattlefield(actor))
			{
				byte party = members[actor].Party;
				int dungeon = rules.BakalNavigation.Slots[parties[party].Location.Value].Dungeon;
				ApplyBakalPenalty(party, dungeon, now, voluntary: true);
				WorldBattle[] array = worldBattles.Values.Where((WorldBattle b) => b.Party == party).ToArray();
				foreach (WorldBattle worldBattle in array)
				{
					if (!GiveUpWorldBattle(actor, worldBattle.Location, now))
					{
						return false;
					}
				}
				deadMembers.ExceptWith(from m in members.Values
					where m.Party == party
					select m.Character);
				return PlacePartyAtTown(actor, town, area, now);
			}
		}
		return false;
	}

	public bool RecordWorldDeath(long actor, int location, long generation, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || !worldBattles.TryGetValue(location, out WorldBattle value) || value.Generation != generation || !value.Members.Contains(actor))
		{
			return false;
		}
		return deadMembers.Add(actor);
	}

	public bool ReviveWorldMember(long actor, int location, long generation, DateTimeOffset now)
	{
		if (CanAct(actor, now) && deadMembers.Contains(actor) && worldBattles.TryGetValue(location, out WorldBattle value) && value.Generation == generation && value.Members.Contains(actor))
		{
			int? num = RemainingCoins(value.Party);
			if (num.HasValue && num.GetValueOrDefault() > 0)
			{
				parties[value.Party] = parties[value.Party] with
				{
					CoinsUsed = checked(parties[value.Party].CoinsUsed + 1)
				};
				deadMembers.Remove(actor);
				return true;
			}
		}
		return false;
	}

	private void RestoreParties(Checkpoint saved)
	{
		InitializeParties();
		if (saved.PartyStateVersion == 0 && saved.Parties.Length == 0 && saved.DeadMembers.Length == 0)
		{
			foreach (WorldBattle value2 in worldBattles.Values)
			{
				parties[value2.Party] = parties[value2.Party] with
				{
					Location = value2.Location
				};
			}
			return;
		}
		if (saved.PartyStateVersion != 1 || saved.Parties.Select((PartyState p) => p.Party).Distinct().Count() != saved.Parties.Length || !saved.Parties.Select((PartyState p) => p.Party).ToHashSet().SetEquals(parties.Keys) || saved.Parties.Any((PartyState p) =>
		{
			if (ValidBakalPenalty(p) && p.ReturnSerial >= 0 && p.CoinsGranted >= 0 && (long)Math.Max(0, CoinLimit.GetValueOrDefault()) + (long)p.CoinsGranted <= int.MaxValue && p.CoinsUsed >= 0)
			{
				int? coinLimit = CoinLimit;
				if (((coinLimit.HasValue && coinLimit.GetValueOrDefault() < 0) || p.CoinsUsed <= (long)CoinLimit.GetValueOrDefault() + (long)p.CoinsGranted) && (p.NabelBattle == null || (IsNabel && p.Location.HasValue)) && p.NabelMoveSerial >= 0)
				{
					coinLimit = p.NabelLastField;
					if (coinLimit.HasValue)
					{
						int valueOrDefault = coinLimit.GetValueOrDefault();
						if (!ModernRaidPhase.IsNabelField(valueOrDefault))
						{
							goto IL_01b9;
						}
					}
					coinLimit = p.ReturnCampArea;
					if (coinLimit.HasValue)
					{
						int valueOrDefault2 = coinLimit.GetValueOrDefault();
						PvfBakalNavigation? bakalNavigation = rules.BakalNavigation;
						if (bakalNavigation == null || !bakalNavigation.Camps.ContainsKey(valueOrDefault2))
						{
							goto IL_01b9;
						}
					}
					coinLimit = p.Location;
					if (coinLimit.HasValue)
					{
						int location = coinLimit.GetValueOrDefault();
						PvfBakalNavigation? bakalNavigation2 = rules.BakalNavigation;
						if (bakalNavigation2 == null || !bakalNavigation2.Slots.ContainsKey(location))
						{
							return !Phase.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == location);
						}
						return false;
					}
					return false;
				}
			}
			goto IL_01b9;
			IL_01b9:
			return true;
		}) || saved.DeadMembers.Distinct().Count() != saved.DeadMembers.Length || saved.DeadMembers.Any((long id) =>
		{
			if (members.TryGetValue(id, out Member member) && !member.Expired)
			{
				if (!InBattle(id) && (!IsInae || !saved.InaeVisits.Any((InaeVisit v) => v.Character == id)))
				{
					int? num2 = saved.Parties.SingleOrDefault((PartyState p) => p.Party == member.Party)?.Location;
					if (num2.HasValue)
					{
						int valueOrDefault = num2.GetValueOrDefault();
						if (!IsNabel)
						{
							PvfBakalNavigation? bakalNavigation = rules.BakalNavigation;
							if (bakalNavigation != null && bakalNavigation.Slots.TryGetValue(valueOrDefault, out PvfBakalNavigation.Slot value))
							{
								return !(value.Type != "camp");
							}
							return true;
						}
						return false;
					}
					return true;
				}
				return false;
			}
			return true;
		}))
		{
			throw new InvalidDataException("Invalid modern raid party checkpoint");
		}
		PartyState[] array = saved.Parties;
		foreach (PartyState partyState in array)
		{
			parties[partyState.Party] = partyState with
			{
				Retries = partyState.Retries.ToArray()
			};
		}
		deadMembers.UnionWith(saved.DeadMembers);
		if (worldBattles.Values.Any((WorldBattle b) => parties[b.Party].Location != b.Location))
		{
			throw new InvalidDataException("Raid party position differs from its owned battle");
		}
	}

	public bool CanEnterBakalDungeon(long actor, int dungeon, DateTimeOffset now)
	{
		if (!members.TryGetValue(actor, out Member value) || value.Expired)
		{
			return false;
		}
		if (RaidId != 8 || !parties.TryGetValue(value.Party, out PartyState value2))
		{
			return true;
		}
		PvfModernRaidCatalog.Dungeon rule = Phase.Dungeons.SingleOrDefault((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon);
		if ((object)rule != null && !(value2.RecoveryUntil > now))
		{
			return !value2.Retries.Any((RetryTimer t) => t.Group == rule.RetryTimeGroup && t.Until > now);
		}
		return false;
	}

	private void ApplyBakalPenalty(byte party, int dungeon, DateTimeOffset now, bool voluntary)
	{
		if (RaidId != 8 || !parties.TryGetValue(party, out PartyState value))
		{
			return;
		}
		PvfModernRaidCatalog.Dungeon dungeon2 = Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon);
		if (voluntary && rules.RevivalTime.Length != 0)
		{
			if (rules.RevivalTime.Any((int t) => t < 0))
			{
				throw new InvalidDataException("Invalid raid recovery schedule");
			}
			int num = Math.Min(rules.RevivalTime.Length, checked(value.RetreatCount + 1));
			value = value with
			{
				RetreatCount = num,
				RecoveryUntil = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(rules.RevivalTime[num - 1]))
			};
		}
		int? memberRetryTime = dungeon2.MemberRetryTime;
		if (memberRetryTime.HasValue)
		{
			int valueOrDefault = memberRetryTime.GetValueOrDefault();
			if (valueOrDefault > 0)
			{
				memberRetryTime = dungeon2.RetryTimeGroup;
				if (memberRetryTime.HasValue)
				{
					int group = memberRetryTime.GetValueOrDefault();
					if (group >= 0)
					{
						DateTimeOffset dateTimeOffset = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(valueOrDefault));
						RetryTimer retryTimer = value.Retries.SingleOrDefault((RetryTimer t) => t.Group == group);
						if ((object)retryTimer != null && retryTimer.Until > dateTimeOffset)
						{
							dateTimeOffset = retryTimer.Until;
						}
						value = value with
						{
							Retries = (from t in value.Retries.Where((RetryTimer t) => t.Group != @group).Append(new RetryTimer(@group, dateTimeOffset))
								orderby t.Group
								select t).ToArray()
						};
					}
				}
			}
		}
		parties[party] = value;
	}

	private bool ValidBakalPenalty(PartyState party)
	{
		bool flag = party.RetreatCount >= 0 && party.RetreatCount <= rules.RevivalTime.Length && party.RetreatCount == 0 == !party.RecoveryUntil.HasValue && (!party.RecoveryUntil.HasValue || ValidDeadline(party.RecoveryUntil.Value)) && party.Retries.Select((RetryTimer t) => t.Group).Distinct().Count() == party.Retries.Length && party.Retries.All((RetryTimer t) => ValidDeadline(t.Until) && Phase.Dungeons.Any((PvfModernRaidCatalog.Dungeon d) => (d.RetryTimeGroup ?? ((RaidId == 11) ? new int?(d.Index) : ((int?)null))) == t.Group && d.MemberRetryTime > 0));
		if (flag)
		{
			int raidId = RaidId;
			if (raidId == 8 || raidId == 11)
			{
				flag = true;
			}
			else if (IsNabel)
			{
				flag = party.Retries.Length == 0;
			}
			else
			{
				flag = party.RetreatCount == 0 && party.Retries.Length == 0;
			}
		}
		return flag;
	}

	private static bool ValidDeadline(DateTimeOffset time)
	{
		long num = time.ToUnixTimeSeconds();
		if (num >= 0)
		{
			return num <= uint.MaxValue;
		}
		return false;
	}

	public int PotionsUsed(long character)
	{
		if (!members.ContainsKey(character))
		{
			throw new InvalidDataException("Unknown raid potion owner");
		}
		return potionsUsed.GetValueOrDefault(character);
	}

	public int RemainingPotions(long character)
	{
		int? potionLimit = rules.PotionLimit;
		if (potionLimit.HasValue)
		{
			int valueOrDefault = potionLimit.GetValueOrDefault();
			if (valueOrDefault >= 0)
			{
				return checked(valueOrDefault + potionsGranted.GetValueOrDefault(character) - PotionsUsed(character));
			}
		}
		throw new InvalidDataException("Raid potion limit is unavailable");
	}

	public bool UseBakalPotion(long actor, int dungeon, int map, DateTimeOffset now)
	{
		if ((RaidId != 8 && !IsNabel && !IsInae) || !CanAct(actor, now) || State != RunState.Fighting || deadMembers.Contains(actor) || !AtOwnedBakalRoom(actor, dungeon, map) || RemainingPotions(actor) <= 0)
		{
			return false;
		}
		potionsUsed[actor] = checked(PotionsUsed(actor) + 1);
		return true;
	}

	public int DungeonPotionsRemaining(long character, string encounter, int maximum)
	{
		if (!members.ContainsKey(character))
		{
			throw new InvalidDataException("Unknown raid potion owner");
		}
		if (!dungeonPotions.TryGetValue(character, out DungeonPotionUse value) || value.Encounter != encounter)
		{
			return maximum;
		}
		if (value.Maximum != maximum)
		{
			throw new InvalidDataException("Raid dungeon potion limit changed during its entry");
		}
		return maximum - value.Used;
	}

	public bool UseDungeonPotion(long actor, int dungeon, int map, string encounter, int maximum, DateTimeOffset now)
	{
		if (!IsNabel || rules.PotionLimit.HasValue || maximum < 0 || string.IsNullOrWhiteSpace(encounter) || encounter.Length > 256 || !CanAct(actor, now) || State != RunState.Fighting || deadMembers.Contains(actor) || !AtOwnedBakalRoom(actor, dungeon, map))
		{
			return false;
		}
		if (maximum == 0)
		{
			return true;
		}
		int num = DungeonPotionsRemaining(actor, encounter, maximum);
		if (num <= 0)
		{
			return false;
		}
		dungeonPotions[actor] = new DungeonPotionUse(encounter, dungeon, maximum, maximum - num + 1);
		return true;
	}

	private void RestorePotions(Checkpoint saved)
	{
		if (saved.PotionsGranted.Any((KeyValuePair<long, int> p) => !members.ContainsKey(p.Key) || p.Value < 0 || !rules.PotionLimit.HasValue || (long)rules.PotionLimit.Value + (long)p.Value > int.MaxValue) || saved.PotionsUsed.Any((KeyValuePair<long, int> p) => !members.ContainsKey(p.Key) || p.Value < 0 || !rules.PotionLimit.HasValue || p.Value > (long)rules.PotionLimit.Value + (long)saved.PotionsGranted.GetValueOrDefault(p.Key)) || saved.DungeonPotions.Any((KeyValuePair<long, DungeonPotionUse> p) => !IsNabel || rules.PotionLimit.HasValue || !members.ContainsKey(p.Key) || string.IsNullOrWhiteSpace(p.Value.Encounter) || p.Value.Encounter.Length > 256 || p.Value.Dungeon <= 0 || p.Value.Maximum <= 0 || p.Value.Used < 1 || p.Value.Used > p.Value.Maximum))
		{
			throw new InvalidDataException("Invalid raid potion checkpoint");
		}
		foreach (KeyValuePair<long, int> item in saved.PotionsUsed)
		{
			potionsUsed.Add(item.Key, item.Value);
		}
		foreach (KeyValuePair<long, int> item2 in saved.PotionsGranted)
		{
			potionsGranted.Add(item2.Key, item2.Value);
		}
		foreach (KeyValuePair<long, DungeonPotionUse> dungeonPotion in saved.DungeonPotions)
		{
			dungeonPotions.Add(dungeonPotion.Key, dungeonPotion.Value);
		}
	}

	private void SupplyBakalParty(byte party)
	{
		if (RaidId != 8 || !parties.TryGetValue(party, out PartyState value))
		{
			return;
		}
		int? guaranteePartyCoin = rules.GuaranteePartyCoin;
		checked
		{
			if (guaranteePartyCoin.HasValue)
			{
				int valueOrDefault = guaranteePartyCoin.GetValueOrDefault();
				if (valueOrDefault >= 0)
				{
					guaranteePartyCoin = RemainingCoins(party);
					if (guaranteePartyCoin.HasValue)
					{
						int valueOrDefault2 = guaranteePartyCoin.GetValueOrDefault();
						if (valueOrDefault2 < valueOrDefault)
						{
							parties[party] = value with
							{
								CoinsGranted = value.CoinsGranted + valueOrDefault - valueOrDefault2
							};
						}
					}
				}
			}
			guaranteePartyCoin = rules.GuaranteePartyPotion;
			if (!guaranteePartyCoin.HasValue)
			{
				return;
			}
			int valueOrDefault3 = guaranteePartyCoin.GetValueOrDefault();
			if (valueOrDefault3 < 0)
			{
				return;
			}
			guaranteePartyCoin = rules.PotionLimit;
			if (!guaranteePartyCoin.HasValue || guaranteePartyCoin.GetValueOrDefault() < 0)
			{
				return;
			}
			foreach (Member item in ActiveMembers.Where((Member m) => m.Party == party))
			{
				int num = RemainingPotions(item.Character);
				if (num < valueOrDefault3)
				{
					potionsGranted[item.Character] = potionsGranted.GetValueOrDefault(item.Character) + valueOrDefault3 - num;
				}
			}
		}
	}

	private void ReturnBakalPartyToCamp(byte party, bool notify = true)
	{
		PartyState partyState = parties[party];
		int? returnCampArea = partyState.ReturnCampArea ?? ((rules.WaitingRoom.Length > 1) ? new int?(rules.WaitingRoom[1]) : ((int?)null));
		int? num;
		if (returnCampArea.HasValue)
		{
			int valueOrDefault = returnCampArea.GetValueOrDefault();
			PvfBakalNavigation? bakalNavigation = rules.BakalNavigation;
			if (bakalNavigation != null && bakalNavigation.Camps.TryGetValue(valueOrDefault, out PvfBakalNavigation.Camp value))
			{
				num = value.Location;
				goto IL_00af;
			}
		}
		num = null;
		goto IL_00af;
		IL_00af:
		int? location = num;
		parties[party] = partyState with
		{
			Location = location,
			ReturnCampArea = returnCampArea,
			ReturnSerial = (notify ? checked(partyState.ReturnSerial + 1) : partyState.ReturnSerial)
		};
		deadMembers.ExceptWith(from m in members.Values
			where m.Party == party
			select m.Character);
		if (location.HasValue)
		{
			SupplyBakalParty(party);
		}
	}

	private static void ValidateFormation(IEnumerable<Member> roster, PvfModernRaidCatalog.Entry rules, string difficulty)
	{
		int maximum = ((!(difficulty == "hard")) ? rules.RaidPartyMax : (rules.HardRaidPartyMax ?? rules.RaidPartyMax));
		if (roster.Any((Member m) => m.Party > maximum) || (from m in roster
			where m.Party > 0
			group m by m.Party).Any((IGrouping<byte, Member> g) => g.Count() > rules.PartyMemberMax))
		{
			throw new InvalidDataException("Raid formation exceeds the authored party limit");
		}
	}

	private bool InBattle(long character)
	{
		if (!battleMembers.Values.Any((long[] p) => p.Contains(character)) && !mistRelays.Values.Any((MistRelay r) => r.Members.Contains(character)))
		{
			return worldBattles.Values.Any((WorldBattle b) => b.Members.Contains(character));
		}
		return true;
	}

	public bool EnterWorldBattle(long actor, int location, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || worldBattles.ContainsKey(location) || !phase.WorldMonsters.TryGetValue(location, out string value) || members[actor].Party == 0)
		{
			return false;
		}
		PvfModernRaidCatalog.Location location2 = Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == location);
		if ((object)location2 == null || !phase.DungeonStates.TryGetValue(location2.DungeonIndex, out string value2) || value2 != "open" || activeDungeons.Contains(location2.DungeonIndex) || !CanEnterBakalDungeon(actor, location2.DungeonIndex, now))
		{
			return false;
		}
		byte party = members[actor].Party;
		Member[] array = (from m in members.Values
			where !m.Expired && m.Party == party
			orderby m.Seat
			select m).ToArray();
		if (array.Length >= 1 && array.Length <= rules.PartyMemberMax && array[0].Character == actor && !array.Any((Member m) => !IsConnected(m.Character) || InBattle(m.Character)))
		{
			int? maxPlayer = location2.MaxPlayer;
			if (!maxPlayer.HasValue || maxPlayer.GetValueOrDefault() <= 0 || !(array.Length > location2.MaxPlayer))
			{
				long generation = phase.Capture().WorldGenerations[location];
				if (!phase.EngageWorldMonster(location, generation))
				{
					return false;
				}
				if (!phase.EnterDungeon(location2.DungeonIndex))
				{
					phase.ReleaseWorldMonster(location, generation);
					return false;
				}
				long[] other = array.Select((Member m) => m.Character).ToArray();
				worldBattles.Add(location, new WorldBattle(location, location2.DungeonIndex, value, generation, party, other));
				parties[party] = parties[party] with
				{
					Location = location
				};
				participants.UnionWith(other);
				return true;
			}
		}
		return false;
	}

	public bool ClearWorldBattle(long actor, int location, long generation, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || !worldBattles.TryGetValue(location, out WorldBattle battle) || battle.Generation != generation || !battle.Members.Contains(actor))
		{
			return false;
		}
		ModernRaidPhase.Checkpoint checkpoint = phase.Capture();
		bool flag = phase.Symbols.TryGetValue(battle.Monster + " hp", out var value);
		if (flag && value > 1)
		{
			return false;
		}
		if (flag && value == 1)
		{
			phase.ApplySymbol(battle.Monster + " hp", 0);
			value = 0;
			checkpoint = phase.Capture();
		}
		if (checkpoint.WorldGenerations.TryGetValue(location, out var value2))
		{
			if (value2 != generation || phase.WorldMonsters[location] != battle.Monster || !phase.DefeatWorldMonster(location, battle.Monster))
			{
				return false;
			}
		}
		else if (!flag || value != 0)
		{
			return false;
		}
		GrantBakalBuffs(battle, now);
		foreach (long item in battle.Members.Where((long id) => !members[id].Expired))
		{
			clearCounts[item][phaseIndex]++;
		}
		worldBattles.Remove(location);
		if (Phase.Rules.Any((PvfModernRaidCatalog.Rule r) => r.Trigger.Any((PvfSection t) =>
		{
			string name = t.Name;
			return ((name == "on change dungeon state" || name == "on clear dungeon") ? true : false) && t.Integers.Contains(battle.Dungeon);
		})))
		{
			phase.ClearDungeon(battle.Dungeon);
		}
		phase.ClearLocation(location);
		SynchronizePhase(now);
		return true;
	}

	public bool GiveUpWorldBattle(long actor, int location, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || State != RunState.Fighting || !worldBattles.TryGetValue(location, out WorldBattle value) || !value.Members.Contains(actor))
		{
			return false;
		}
		worldBattles.Remove(location);
		phase.ReleaseWorldMonster(location, value.Generation);
		deadMembers.ExceptWith(value.Members);
		phase.GiveUpDungeon(value.Dungeon);
		SynchronizePhase(now);
		return true;
	}

	private void ExpireWorldBattles()
	{
		WorldBattle[] array = worldBattles.Values.ToArray();
		foreach (WorldBattle worldBattle in array)
		{
			long[] array2 = worldBattle.Members.Where((long id) => !members[id].Expired).ToArray();
			if (array2.Length == 0)
			{
				worldBattles.Remove(worldBattle.Location);
				phase.ReleaseWorldMonster(worldBattle.Location, worldBattle.Generation);
				phase.GiveUpDungeon(worldBattle.Dungeon);
			}
			else
			{
				worldBattles[worldBattle.Location] = worldBattle with
				{
					Members = array2
				};
			}
		}
	}

	private void RestoreWorldBattles(Checkpoint saved)
	{
		long[] array = saved.WorldBattles.SelectMany((WorldBattle b) => b.Members).Concat(saved.BattleMembers.Values.SelectMany((long[] v) => v)).ToArray();
		if (saved.WorldBattles.Select((WorldBattle b) => b.Location).Distinct().Count() != saved.WorldBattles.Length || array.Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Overlapping modern raid world battles");
		}
		WorldBattle[] array2 = saved.WorldBattles;
		int num = 0;
		while (num < array2.Length)
		{
			WorldBattle battle = array2[num];
			PvfModernRaidCatalog.Location location = Phase.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == battle.Location);
			if (saved.State == RunState.Fighting && (object)location != null && location.DungeonIndex == battle.Dungeon && !saved.ActiveDungeons.Contains(battle.Dungeon) && !string.IsNullOrWhiteSpace(battle.Monster) && battle.Generation > 0 && battle.Generation <= saved.Phase.WorldSerial && battle.Party != 0 && battle.Members.Length >= 1 && battle.Members.Length <= rules.PartyMemberMax && !battle.Members.Any((long id) => !members.TryGetValue(id, out Member value) || value.Expired || value.Party != battle.Party || !participants.Contains(id)))
			{
				int? maxPlayer = location.MaxPlayer;
				if (!maxPlayer.HasValue || maxPlayer.GetValueOrDefault() <= 0 || !(battle.Members.Length > location.MaxPlayer))
				{
					worldBattles.Add(battle.Location, battle with
					{
						Members = battle.Members.ToArray()
					});
					num++;
					continue;
				}
			}
			throw new InvalidDataException("Invalid owned modern raid world battle");
		}
		if (phase.EngagedWorldMonsters.Any((KeyValuePair<int, long> p) => !worldBattles.TryGetValue(p.Key, out WorldBattle value) || value.Generation != p.Value))
		{
			throw new InvalidDataException("Raid patrol engagement has no owned battle");
		}
	}

	public bool BeginBakalFinale(long actor, DateTimeOffset now)
	{
		if (CanAct(actor, now))
		{
			PvfBakalEncounters.PalaceSettings palaceSettings = rules.BakalEncounters?.Palace;
			if ((object)palaceSettings != null && !(phase.DungeonStates.GetValueOrDefault(palaceSettings.Dungeon) != "clear") && phase.Symbol("bakal hp") <= 1 && members.TryGetValue(actor, out Member member) && member.Party != 0)
			{
				byte? bakalFinaleParty = BakalFinaleParty;
				bool flag;
				if (bakalFinaleParty.HasValue)
				{
					byte valueOrDefault = bakalFinaleParty.GetValueOrDefault();
					flag = valueOrDefault != member.Party;
				}
				else
				{
					flag = parties[member.Party].Location != palaceSettings.Location;
				}
				if (!flag)
				{
					if (activeDungeons.Contains(palaceSettings.FinaleDungeon))
					{
						return BakalFinaleParty == member.Party;
					}
					long[] array = (from m in ActiveMembers
						where m.Party == member.Party
						select m.Character).ToArray();
					if (array.Any(InBattle) || !phase.EnterDungeon(palaceSettings.FinaleDungeon))
					{
						return false;
					}
					activeDungeons.Add(palaceSettings.FinaleDungeon);
					battleMembers.Add(palaceSettings.FinaleDungeon, array);
					participants.UnionWith(array);
					BakalFinaleParty = member.Party;
					parties[member.Party] = parties[member.Party] with
					{
						Location = null
					};
					if (phase.Symbol("bakal hp") == 1)
					{
						phase.ApplySymbol("bakal hp", 0);
					}
					return phase.ApplySymbol("bakal phase", 2);
				}
			}
		}
		return false;
	}

	public bool BeginBakalDragonForm(long actor, long generation, DateTimeOffset now)
	{
		if (CanAct(actor, now) && IsPartyLeader(actor))
		{
			PvfBakalEncounters.PalaceSettings palaceSettings = rules.BakalEncounters?.Palace;
			if ((object)palaceSettings != null && worldBattles.TryGetValue(palaceSettings.Location, out WorldBattle value) && value.Generation == generation && value.Members.Contains(actor) && phase.Symbol("bakal phase") == 0)
			{
				int num = phase.Symbol("bakal hp");
				int num2 = phase.Symbol("monster max hp");
				if (num2 <= 0 || num < 0 || (long)num * 100L >= num2 * ((long)palaceSettings.PhaseHpPercent + 1L))
				{
					return false;
				}
				return phase.ApplySymbol("bakal phase", 1);
			}
		}
		return false;
	}

	public bool ReportWorldDamage(long actor, int location, long generation, int symbol, int value, DateTimeOffset now)
	{
		if (!CanAct(actor, now) || RaidId != 8 || !worldBattles.TryGetValue(location, out WorldBattle value2) || value2.Generation != generation || !value2.Members.Contains(actor) || !rules.Symbols.Names.TryGetValue(symbol, out string value3) || value3 != $"{value2.Monster} party{value2.Party} damage" || !phase.Symbols.TryGetValue("monster max hp", out var value4) || value4 <= 0 || value > value4 || value < 0)
		{
			return false;
		}
		int num = phase.Symbol(value3);
		if (value < num)
		{
			return false;
		}
		if (num == value)
		{
			return true;
		}
		if (!phase.ApplySymbol(value3, value))
		{
			return false;
		}
		SynchronizePhase(now);
		return true;
	}
}
