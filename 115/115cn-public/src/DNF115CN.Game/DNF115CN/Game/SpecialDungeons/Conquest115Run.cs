using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class Conquest115Run
{
	public enum Kind
	{
		ApostateCastle = 1,
		FinalTrial,
		AzureMain,
		ZodiacLibrary,
		MoonLake,
		TempleOfDeath,
		NightmareWeekly,
		NightmareChallenge,
		EmberResistance,
		WorldBoss,
		DreamTower
	}

	public enum RunState
	{
		Preparing = 1,
		Fighting,
		Retreated,
		Succeeded,
		Rewarding,
		Failed,
		Abandoned
	}

	public sealed record Member(long Account, long Character, long Connection, byte Seat, bool Dead = false, int LifeGeneration = 0, ushort X = 0, ushort Y = 0, DateTimeOffset? DisconnectedAt = null, bool Expired = false, bool Claimed = false, bool Exited = false);

	public sealed record Death(int Room, int Slot, uint Monster);

	public sealed record Coord(int X, int Y);

	public sealed record TempleSupportSlot(int X, int Y, int InteractiveType, int State);

	public sealed record TempleDynamicActor(ushort ActorId, uint MonsterId, byte Rank, bool Dead);

	public sealed record TempleSpawnedGroup(int RoomIndex, int GroupIndex, TempleDynamicActor[] Actors);

	public sealed record ZodiacDynamicActor(int RoomIndex, ushort ActorId, uint MonsterId, byte Rank, int SpawnX, int SpawnY, bool Dead);

	public sealed record ReturnTown(long Character, uint Town, uint Area, ushort X, ushort Y);

	public sealed record EntryContext(byte Server, byte Channel, PartyCn115.CreateRequest Party, ReturnTown[] Returns)
	{
		public EntryContext Copy()
		{
			return this with
			{
				Party = Party with
				{
					Title = Party.Title.ToArray(),
					SlotFilters = Party.SlotFilters.ToArray()
				},
				Returns = Returns.ToArray()
			};
		}
	}

	public sealed record RewardBundle(long Character, Cn115ContentRewards.Draw[] Draws, bool RewardConsumed);

	public sealed record Checkpoint(Guid Id, Kind ContentKind, string RulesHash, string EntryWeek, long Leader, bool IsMatching, Member[] Members, EntryContext Entry, RunState State, long Attempt, int ActorStart, int ActorNext, long ActorAttempt, DateTimeOffset StartedAt, DateTimeOffset ReadyAt, DateTimeOffset Deadline, DateTimeOffset? SucceededAt, int CoinsLimit, int CoinsUsed, int Room, Death[] Deaths, int MazeIndex, int BuffPattern, bool HiddenNamedAlive, ushort KeyGauge, Coord[] ClearedCoords, int Floor, int ClearedFloors, int RotationIndex, int NormalTrialIndex, int SpecialTrialIndex, int SelectedTrialGroup, int SelectedTrialIndex, DateTimeOffset? FloorDeadline, RewardBundle[]? Rewards, ulong KrakenValue = 0uL, bool ReachedAzurePhase1 = false, byte ZodiacSavePoint = 0, uint[]? ZodiacNamedMonsters = null, bool[]? ZodiacNamedAlive = null, uint ZodiacMemoryBuff0 = 0u, uint ZodiacMemoryBuff1 = 0u, byte ZodiacMemoryBuffMask = 0, DateTimeOffset? BossDeadline = null, byte MoonLakeNamedKilledMask = 0, int MoonLakeZermioStop = 0, bool MoonLakeZermioKilled = false, ulong MoonLakeZermioHp = 0uL, uint MoonLakeTroopScore = 0u, uint MoonLakeFeverScore = 0u, byte TempleMajorKilledMask = 0, uint TempleSurvivalCount = 0u, int NightmareActiveDungeonId = 0, int NightmareClearTimeMs = 0, int NightmareChallengeDeaths = 0, int EmberRouteGroup = 0, uint[]? EmberRouteDungeons = null, bool EmberHasBonus = false, short[]? EmberSelectedCards = null, short[]? EmberCandidateCards = null, int[]? EmberRerollsUsed = null, ulong[]? EmberDamageTotals = null, int EmberCardUiCommand = 0, int WorldBossRotationNo = 1, int WorldBossDungeonId = 0, uint WorldBossMode = 0u, ulong WorldBossDamage = 0uL, int WorldBossElapsedSeconds = 0, int DreamTowerFloor = 1, int DreamTowerDungeonId = 0, int DreamTowerProgressPercent = 0, ulong DreamTowerScore = 0uL, int DreamTowerElapsedSeconds = 0, int TemplePhase1MazeIndex = -1, int TempleMoraleLevel = 0, int TempleMoraleExp = 0, Coord? TempleVeroroPos = null, Coord? TempleCenirPos = null, Coord? TempleMoveDungeonPos = null, uint TempleVeroroState = 1u, DateTimeOffset? TempleVeroroStartedAt = null, TempleSupportSlot[]? TempleNormalSupports = null, TempleSupportSlot[]? TempleBonusSupports = null, int[]? TempleCardMainEffects = null, bool[]? TempleCardMainActive = null, int[]? TempleCardSubEffects = null, bool[]? TempleCardSubActive = null, int TempleCardAction = 0, TempleSpawnedGroup[]? TempleSpawnedGroups = null, int EmberBonusDungeonId = 0, bool EmberAwaitingStageMove = false, DateTimeOffset? EmberStageMoveDeadline = null, DateTimeOffset? EmberCardSelectDeadline = null, bool EmberBonusClearedPendingCards = false, DateTimeOffset? EmberFailReturnAt = null, DateTimeOffset? WorldBossWipeDeadline = null, bool ReachedApostatePhase1 = false, uint ZodiacCrossRoad1 = 0u, uint ZodiacCrossRoad2 = 0u, bool ZodiacBossTimeAttackFailed = false, ZodiacDynamicActor[]? ZodiacDynamicActors = null);

	public const string ApostateContentKey = "apostate-castle";

	public const string FinalTrialContentKey = "final-trial";

	public const string AzureMainContentKey = "azure-main";

	public const string ZodiacLibraryContentKey = "grand-turtle-library";

	public const string MoonLakeContentKey = "moon-lake";

	public const string TempleOfDeathContentKey = "temple-of-death";

	public const string NightmareWeeklyContentKey = "unshackled-nightmare";

	public const string NightmareChallengeContentKey = "unshackled-nightmare-challenge";

	public const string EmberResistanceContentKey = "defiance-of-afterglow";

	public const string WorldBossContentKey = "world-boss-contagion";

	public const string DreamTowerContentKey = "memory-of-feat";

	private readonly PvfApostateCastleCatalog? apostateCatalog;

	private readonly PvfFinalTrialCatalog? finalTrialCatalog;

	private readonly PvfAzureMainCatalog? azureCatalog;

	private readonly PvfZodiacLibraryCatalog? zodiacCatalog;

	private readonly PvfMoonLakeCatalog? moonLakeCatalog;

	private readonly PvfTempleOfDeathCatalog? templeCatalog;

	private readonly PvfNightmareCatalog? nightmareCatalog;

	private readonly PvfEmberResistanceCatalog? emberCatalog;

	private readonly PvfWorldBossCatalog? worldBossCatalog;

	private readonly PvfDreamTowerCatalog? dreamTowerCatalog;

	private readonly List<Member> members;

	private readonly List<Death> deaths = new List<Death>();

	private readonly List<Coord> clearedCoords = new List<Coord>();

	private readonly EntryContext entry;

	private RewardBundle[]? rewards;

	private QuestAdventureProfile profile;

	private readonly List<TempleSupportSlot> templeNormalSupports = new List<TempleSupportSlot>();

	private readonly List<TempleSupportSlot> templeBonusSupports = new List<TempleSupportSlot>();

	private readonly List<TempleSpawnedGroup> templeSpawnedGroups = new List<TempleSpawnedGroup>();

	private readonly List<ZodiacDynamicActor> zodiacDynamicActors = new List<ZodiacDynamicActor>();

	public Guid Id { get; }

	public Kind ContentKind { get; }

	public string ContentKey => ContentKind switch
	{
		Kind.ApostateCastle => "apostate-castle", 
		Kind.FinalTrial => "final-trial", 
		Kind.AzureMain => "azure-main", 
		Kind.ZodiacLibrary => "grand-turtle-library", 
		Kind.MoonLake => "moon-lake", 
		Kind.TempleOfDeath => "temple-of-death", 
		Kind.NightmareWeekly => "unshackled-nightmare", 
		Kind.NightmareChallenge => "unshackled-nightmare-challenge", 
		Kind.EmberResistance => "defiance-of-afterglow", 
		Kind.WorldBoss => "world-boss-contagion", 
		Kind.DreamTower => "memory-of-feat", 
		_ => throw new ArgumentOutOfRangeException(), 
	};

	public int CounterDungeon => ContentKind switch
	{
		Kind.ApostateCastle => apostateCatalog.CounterDungeon, 
		Kind.FinalTrial => finalTrialCatalog.CounterDungeon, 
		Kind.AzureMain => azureCatalog.CounterDungeon, 
		Kind.ZodiacLibrary => zodiacCatalog.CounterDungeon, 
		Kind.MoonLake => moonLakeCatalog.CounterDungeon, 
		Kind.TempleOfDeath => templeCatalog.CounterDungeon, 
		Kind.NightmareWeekly => nightmareCatalog.WeeklyCounterDungeon, 
		Kind.NightmareChallenge => nightmareCatalog.ChallengeCounterDungeon, 
		Kind.EmberResistance => emberCatalog.CounterDungeon, 
		Kind.WorldBoss => worldBossCatalog.CounterDungeon, 
		Kind.DreamTower => (DreamTowerDungeonId > 0) ? DreamTowerDungeonId : dreamTowerCatalog.Floors[0].DungeonId, 
		_ => throw new ArgumentOutOfRangeException(), 
	};

	public int DisconnectSeconds => ContentKind switch
	{
		Kind.ApostateCastle => apostateCatalog.DisconnectSeconds, 
		Kind.FinalTrial => finalTrialCatalog.DisconnectSeconds, 
		Kind.AzureMain => azureCatalog.DisconnectSeconds, 
		Kind.ZodiacLibrary => zodiacCatalog.DisconnectSeconds, 
		Kind.MoonLake => moonLakeCatalog.DisconnectSeconds, 
		Kind.TempleOfDeath => templeCatalog.DisconnectSeconds, 
		Kind.NightmareWeekly => nightmareCatalog.WeeklyDisconnectSeconds, 
		Kind.NightmareChallenge => nightmareCatalog.ChallengeDisconnectSeconds, 
		Kind.EmberResistance => emberCatalog.DisconnectSeconds, 
		Kind.WorldBoss => worldBossCatalog.DisconnectSeconds, 
		Kind.DreamTower => dreamTowerCatalog.DisconnectSeconds, 
		_ => throw new ArgumentOutOfRangeException(), 
	};

	public int RewardSeconds => ContentKind switch
	{
		Kind.ApostateCastle => apostateCatalog.RewardSeconds, 
		Kind.FinalTrial => finalTrialCatalog.RewardSeconds, 
		Kind.AzureMain => azureCatalog.RewardSeconds, 
		Kind.ZodiacLibrary => zodiacCatalog.RewardSeconds, 
		Kind.MoonLake => moonLakeCatalog.RewardSeconds, 
		Kind.TempleOfDeath => templeCatalog.RewardSeconds, 
		Kind.NightmareWeekly => nightmareCatalog.WeeklyRewardSeconds, 
		Kind.NightmareChallenge => nightmareCatalog.ChallengeRewardSeconds, 
		Kind.EmberResistance => emberCatalog.RewardSeconds, 
		Kind.WorldBoss => worldBossCatalog.RewardSeconds, 
		Kind.DreamTower => dreamTowerCatalog.RewardSeconds, 
		_ => throw new ArgumentOutOfRangeException(), 
	};

	public string RulesHash { get; }

	public string EntryWeek { get; }

	public long Leader { get; private set; }

	public bool IsMatching { get; }

	public IReadOnlyList<Member> Members => members.AsReadOnly();

	public EntryContext Entry => entry.Copy();

	public RunState State { get; private set; }

	public long Attempt { get; private set; } = 1L;

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public long ActorAttempt { get; private set; }

	public DateTimeOffset StartedAt { get; }

	public DateTimeOffset ReadyAt { get; private set; }

	public DateTimeOffset Deadline { get; private set; }

	public DateTimeOffset? SucceededAt { get; private set; }

	public int CoinsLimit { get; private set; }

	public int CoinsUsed { get; private set; }

	public int CoinsRemaining => Math.Max(0, CoinsLimit - CoinsUsed);

	public int Room { get; private set; }

	public IReadOnlyList<Death> Deaths => deaths.AsReadOnly();

	public int MazeIndex { get; }

	public int BuffPattern { get; }

	public bool HiddenNamedAlive { get; private set; } = true;

	public ushort KeyGauge { get; private set; } = 1;

	public IReadOnlyList<Coord> ClearedCoords => clearedCoords.AsReadOnly();

	public int Floor { get; private set; }

	public int ClearedFloors { get; private set; }

	public int RotationIndex { get; }

	public int NormalTrialIndex { get; private set; }

	public int SpecialTrialIndex { get; private set; }

	public int SelectedTrialGroup { get; private set; } = 2;

	public int SelectedTrialIndex { get; private set; } = -1;

	public DateTimeOffset? FloorDeadline { get; private set; }

	public ulong KrakenValue { get; private set; }

	public bool ReachedAzurePhase1 { get; private set; }

	public bool ReachedApostatePhase1 { get; private set; }

	public byte ZodiacSavePoint { get; private set; }

	public uint[] ZodiacNamedMonsters { get; } = Array.Empty<uint>();

	public bool[] ZodiacNamedAlive { get; } = Array.Empty<bool>();

	public uint ZodiacMemoryBuff0 { get; }

	public uint ZodiacMemoryBuff1 { get; }

	public byte ZodiacMemoryBuffMask { get; private set; }

	public uint ZodiacCrossRoad1 { get; private set; }

	public uint ZodiacCrossRoad2 { get; private set; }

	public bool ZodiacBossTimeAttackFailed { get; private set; }

	public DateTimeOffset? BossDeadline { get; private set; }

	public byte MoonLakeNamedKilledMask { get; private set; }

	public int MoonLakeZermioStop { get; private set; }

	public bool MoonLakeZermioKilled { get; private set; }

	public ulong MoonLakeZermioHp { get; private set; }

	public uint MoonLakeTroopScore { get; private set; }

	public uint MoonLakeFeverScore { get; private set; }

	public PvfMoonLakeCatalog.Position? MoonLakeZermioPosition
	{
		get
		{
			if (ContentKind != Kind.MoonLake || Floor != 1 || MoonLakeZermioKilled || moonLakeCatalog == null || moonLakeCatalog.ZermioStops.Length == 0)
			{
				return null;
			}
			return moonLakeCatalog.ZermioStops[MoonLakeZermioStop % moonLakeCatalog.ZermioStops.Length];
		}
	}

	public byte TempleMajorKilledMask { get; private set; }

	public uint TempleSurvivalCount { get; private set; }

	public int TemplePhase1MazeIndex { get; private set; } = -1;

	public int TempleMoraleLevel { get; private set; } = 4;

	public int TempleMoraleExp { get; private set; }

	public Coord TempleVeroroPos { get; private set; } = new Coord(2, 0);

	public Coord TempleCenirPos { get; private set; } = new Coord(3, 0);

	public Coord TempleMoveDungeonPos { get; private set; } = new Coord(3, 1);

	public uint TempleVeroroState { get; private set; } = 1u;

	public DateTimeOffset? TempleVeroroStartedAt { get; private set; }

	public IReadOnlyList<TempleSupportSlot> TempleNormalSupports => templeNormalSupports.AsReadOnly();

	public IReadOnlyList<TempleSupportSlot> TempleBonusSupports => templeBonusSupports.AsReadOnly();

	public int[] TempleCardMainEffects { get; } = new int[4] { -1, -1, -1, -1 };

	public bool[] TempleCardMainActive { get; } = new bool[4];

	public int[] TempleCardSubEffects { get; } = new int[4] { -1, -1, -1, -1 };

	public bool[] TempleCardSubActive { get; } = new bool[4];

	public int TempleCardAction { get; private set; }

	public IReadOnlyList<TempleSpawnedGroup> TempleSpawnedGroups => templeSpawnedGroups.AsReadOnly();

	public int NightmareActiveDungeonId { get; }

	public int NightmareClearTimeMs { get; private set; }

	public int NightmareChallengeDeaths { get; private set; }

	public int EmberRouteGroup { get; }

	public uint[] EmberRouteDungeons { get; } = new uint[6];

	public bool EmberHasBonus { get; }

	public int EmberBonusDungeonId { get; }

	public bool EmberAwaitingStageMove { get; private set; }

	public DateTimeOffset? EmberStageMoveDeadline { get; private set; }

	public DateTimeOffset? EmberCardSelectDeadline { get; private set; }

	public bool EmberBonusClearedPendingCards { get; private set; }

	public DateTimeOffset? EmberFailReturnAt { get; private set; }

	public DateTimeOffset? WorldBossWipeDeadline { get; private set; }

	public int EmberStageCount => EmberRouteDungeons.Count((uint d) => d != 0);

	public int EmberActiveStageIndex => (EmberAwaitingStageMove && Floor > 0) ? (Floor - 1) : Floor;

	public int EmberCurrentDungeonId
	{
		get
		{
			int stageIndex = EmberActiveStageIndex;
			if (ContentKind != Kind.EmberResistance || stageIndex < 0 || stageIndex >= EmberRouteDungeons.Length || EmberRouteDungeons[stageIndex] == 0)
			{
				return emberCatalog?.CounterDungeon ?? 100005302;
			}
			return checked((int)EmberRouteDungeons[stageIndex]);
		}
	}

	public int EmberPendingTargetDungeonId
	{
		get
		{
			if (ContentKind != Kind.EmberResistance || Floor < 0 || Floor >= EmberRouteDungeons.Length || EmberRouteDungeons[Floor] == 0)
			{
				return 0;
			}
			return checked((int)EmberRouteDungeons[Floor]);
		}
	}

	public short[] EmberSelectedCards { get; } = Enumerable.Repeat((short)(-1), 24).ToArray();

	public short[] EmberCandidateCards { get; } = Enumerable.Repeat((short)(-1), 12).ToArray();

	public int[] EmberRerollsUsed { get; } = new int[4];

	public ulong[] EmberDamageTotals { get; } = new ulong[4];

	public int EmberCardUiCommand { get; private set; }

	public int WorldBossRotationNo { get; } = 1;

	public int WorldBossDungeonId { get; }

	public uint WorldBossMode { get; }

	public ulong WorldBossDamage { get; private set; }

	public int WorldBossElapsedSeconds { get; private set; }

	public int DreamTowerFloor { get; } = 1;

	public int DreamTowerDungeonId { get; }

	public int DreamTowerProgressPercent { get; private set; }

	public ulong DreamTowerScore { get; private set; }

	public int DreamTowerElapsedSeconds { get; private set; }

	public int DreamTowerUnlockedMilestones => Math.Clamp(DreamTowerProgressPercent / 10, 0, 10);

	public QuestAdventureProfile Profile => profile;

	public QuestAdventureRoom CurrentRoom => profile.Rooms[Room];

	public bool RewardsFrozen => rewards != null;

	public bool Closed
	{
		get
		{
			RunState state = State;
			bool flag = (uint)(state - 6) <= 1u;
			bool flag2 = flag;
			if (!flag2)
			{
				RunState state2 = State;
				bool flag3 = (uint)(state2 - 4) <= 1u;
				flag2 = flag3 && members.All((Member m) => m.Expired || m.Exited);
			}
			return flag2;
		}
	}

	public uint? CurrentFinalTrialBoss
	{
		get
		{
			if (ContentKind == Kind.FinalTrial)
			{
				int floor = Floor;
				if (floor >= 1 && floor <= 4)
				{
					return finalTrialCatalog.BossForFloor(RotationIndex, Floor).MonsterId;
				}
			}
			return null;
		}
	}

	public int WirePhase
	{
		get
		{
			switch (State)
			{
			case RunState.Preparing:
				return 1;
			case RunState.Fighting:
			case RunState.Retreated:
				return 2;
			case RunState.Succeeded:
				return 3;
			case RunState.Rewarding:
				return 5;
			case RunState.Failed:
			case RunState.Abandoned:
				return 5;
			default:
				return 14;
			}
		}
	}

	public int WireOutcome
	{
		get
		{
			switch (State)
			{
			case RunState.Succeeded:
			case RunState.Rewarding:
				return 1;
			case RunState.Failed:
			case RunState.Abandoned:
				return 2;
			default:
				return 0;
			}
		}
	}

	public static bool IsConquest115Content(string? content)
	{
		switch (content)
		{
		case "apostate-castle":
		case "temple-of-death":
		case "grand-turtle-library":
		case "unshackled-nightmare":
		case "world-boss-contagion":
		case "final-trial":
		case "azure-main":
		case "moon-lake":
		case "unshackled-nightmare-challenge":
		case "defiance-of-afterglow":
		case "memory-of-feat":
			return true;
		default:
			return false;
		}
	}

	public Conquest115Run(PvfApostateCastleCatalog catalog, QuestAdventureProfile profile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, int mazeIndex, int buffPattern, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("apostate roster");
		}
		apostateCatalog = catalog;
		ContentKind = Kind.ApostateCastle;
		this.profile = profile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		MazeIndex = mazeIndex;
		BuffPattern = buffPattern & 1;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = catalog.CoinLimit;
		HiddenNamedAlive = true;
		KeyGauge = 1;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfFinalTrialCatalog catalog, QuestAdventureProfile lobbyProfile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, int rotationIndex, int normalTrialIndex, int specialTrialIndex, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("final trial roster");
		}
		finalTrialCatalog = catalog;
		ContentKind = Kind.FinalTrial;
		profile = lobbyProfile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		RotationIndex = rotationIndex;
		NormalTrialIndex = normalTrialIndex;
		SpecialTrialIndex = specialTrialIndex;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = catalog.CoinLimit;
		Floor = 0;
		ClearedFloors = 0;
		SelectedTrialGroup = 2;
		SelectedTrialIndex = -1;
	}

	public Conquest115Run(PvfAzureMainCatalog catalog, QuestAdventureProfile profile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, int mazeIndex, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("azure main roster");
		}
		azureCatalog = catalog;
		ContentKind = Kind.AzureMain;
		this.profile = profile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		MazeIndex = mazeIndex;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = ((members.Count == 1) ? catalog.SoloCoins : catalog.PartyCoins);
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfZodiacLibraryCatalog catalog, QuestAdventureProfile profile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, IReadOnlyList<uint> namedMonsters, uint memoryBuff0, uint memoryBuff1, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("zodiac library roster");
		}
		if (namedMonsters.Count != 3)
		{
			throw Bad("zodiac library named monsters");
		}
		zodiacCatalog = catalog;
		ContentKind = Kind.ZodiacLibrary;
		this.profile = profile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = catalog.CoinLimit;
		ZodiacSavePoint = 0;
		ZodiacNamedMonsters = namedMonsters.ToArray();
		ZodiacNamedAlive = new bool[3] { true, true, true };
		ZodiacMemoryBuff0 = memoryBuff0;
		ZodiacMemoryBuff1 = memoryBuff1;
		ZodiacMemoryBuffMask = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfMoonLakeCatalog catalog, QuestAdventureProfile floor1Profile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, int mazeIndex, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("moon lake roster");
		}
		moonLakeCatalog = catalog;
		ContentKind = Kind.MoonLake;
		profile = floor1Profile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		MazeIndex = mazeIndex;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = ((members.Count == 1) ? catalog.SoloStartCoins : catalog.PartyStartCoins);
		Floor = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfTempleOfDeathCatalog catalog, QuestAdventureProfile phase1Profile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, int mazeIndex, DateTimeOffset now, Guid? id = null, Random? random = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("temple of death roster");
		}
		templeCatalog = catalog;
		ContentKind = Kind.TempleOfDeath;
		profile = phase1Profile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		MazeIndex = mazeIndex;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = ((members.Count == 1) ? catalog.SoloStartCoins : catalog.PartyStartCoins);
		Floor = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
		InitializeTempleState(catalog, random ?? Random.Shared);
	}

	public Conquest115Run(PvfNightmareCatalog catalog, bool challenge, int slotIndex, int activeDungeonId, QuestAdventureProfile dungeonProfile, string entryPeriod, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, DateTimeOffset now, Guid? id = null)
	{
		int num = (challenge ? catalog.ChallengeCapacity : catalog.WeeklyCapacity);
		if (members.Count == 0 || members.Count > num || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("nightmare roster");
		}
		if (challenge && ((uint)slotIndex >= (uint)catalog.ChallengeSlots.Length ||
			catalog.ChallengeSlots[slotIndex].DungeonId != activeDungeonId || dungeonProfile.Id != activeDungeonId))
			throw Bad("nightmare challenge slot");
		nightmareCatalog = catalog;
		ContentKind = (challenge ? Kind.NightmareChallenge : Kind.NightmareWeekly);
		profile = dungeonProfile;
		EntryWeek = entryPeriod;
		Leader = leader;
		IsMatching = isMatching && !challenge;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		RotationIndex = slotIndex;
		NightmareActiveDungeonId = activeDungeonId;
		Id = id ?? Guid.NewGuid();
		RulesHash = (challenge ? catalog.ChallengeRulesHash : catalog.WeeklyRulesHash);
		StartedAt = now;
		ReadyAt = now.AddSeconds(challenge ? catalog.ChallengeStartSeconds : catalog.WeeklyStartSeconds);
		Deadline = ReadyAt.AddSeconds(challenge ? catalog.ChallengeTimeLimitSeconds : catalog.WeeklyTimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = ((!challenge) ? catalog.WeeklyCoinLimit : 0);
		Floor = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfEmberResistanceCatalog catalog, PvfEmberResistanceCatalog.RouteGroup route, QuestAdventureProfile firstStageProfile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("ember roster");
		}
		emberCatalog = catalog;
		ContentKind = Kind.EmberResistance;
		profile = firstStageProfile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		EmberRouteGroup = route.GroupId;
		EmberHasBonus = route.BonusDungeon.HasValue;
		EmberBonusDungeonId = route.BonusDungeon ?? 0;
		int[] stageDungeons = route.Dungeons;
		if (route.BonusDungeon.HasValue && !stageDungeons.Contains(route.BonusDungeon.Value) && stageDungeons.Length >= 2 && stageDungeons.Length < 6)
		{
			List<int> withBonus = stageDungeons.ToList();
			withBonus.Insert(2, route.BonusDungeon.Value);
			stageDungeons = withBonus.ToArray();
		}
		for (int num = 0; num < stageDungeons.Length && num < 6; num++)
		{
			EmberRouteDungeons[num] = checked((uint)stageDungeons[num]);
		}
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = catalog.CoinLimit;
		Floor = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfWorldBossCatalog catalog, PvfWorldBossCatalog.BossRotation rotation, int dungeonId, uint mode, QuestAdventureProfile dungeonProfile, string entryWeek, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("world boss roster");
		}
		worldBossCatalog = catalog;
		ContentKind = Kind.WorldBoss;
		profile = dungeonProfile;
		EntryWeek = entryWeek;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		WorldBossRotationNo = rotation.RotationNo;
		WorldBossDungeonId = dungeonId;
		WorldBossMode = mode;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = 64;
		Floor = 0;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	public Conquest115Run(PvfDreamTowerCatalog catalog, PvfDreamTowerCatalog.FloorInfo floorInfo, QuestAdventureProfile dungeonProfile, string monthPeriod, long leader, bool isMatching, IReadOnlyList<Member> members, EntryContext entry, DateTimeOffset now, Guid? id = null)
	{
		if (members.Count == 0 || members.Count > catalog.Capacity || !members.Any((Member m) => m.Character == leader))
		{
			throw Bad("dream tower roster");
		}
		dreamTowerCatalog = catalog;
		ContentKind = Kind.DreamTower;
		profile = dungeonProfile;
		EntryWeek = monthPeriod;
		Leader = leader;
		IsMatching = isMatching;
		this.members = members.OrderBy((Member m) => m.Seat).ToList();
		this.entry = entry.Copy();
		DreamTowerFloor = floorInfo.Level;
		DreamTowerDungeonId = floorInfo.DungeonId;
		Id = id ?? Guid.NewGuid();
		RulesHash = catalog.RulesHash;
		StartedAt = now;
		ReadyAt = now.AddSeconds(catalog.StartSeconds);
		Deadline = ReadyAt.AddSeconds(floorInfo.TimeLimitSeconds);
		State = RunState.Preparing;
		CoinsLimit = 64;
		Floor = floorInfo.Level;
		NormalTrialIndex = -1;
		SpecialTrialIndex = -1;
	}

	private Conquest115Run(PvfApostateCastleCatalog? apostate, PvfFinalTrialCatalog? finalTrial, PvfAzureMainCatalog? azure, PvfZodiacLibraryCatalog? zodiac, PvfMoonLakeCatalog? moonLake, PvfTempleOfDeathCatalog? temple, PvfNightmareCatalog? nightmare, PvfEmberResistanceCatalog? ember, PvfWorldBossCatalog? worldBoss, PvfDreamTowerCatalog? dreamTower, QuestAdventureProfile profile, Checkpoint cp)
	{
		apostateCatalog = apostate;
		finalTrialCatalog = finalTrial;
		azureCatalog = azure;
		zodiacCatalog = zodiac;
		moonLakeCatalog = moonLake;
		templeCatalog = temple;
		nightmareCatalog = nightmare;
		emberCatalog = ember;
		worldBossCatalog = worldBoss;
		dreamTowerCatalog = dreamTower;
		this.profile = profile;
		Id = cp.Id;
		ContentKind = cp.ContentKind;
		RulesHash = cp.RulesHash;
		EntryWeek = cp.EntryWeek;
		Leader = cp.Leader;
		IsMatching = cp.IsMatching;
		members = cp.Members.OrderBy((Member m) => m.Seat).ToList();
		entry = cp.Entry.Copy();
		State = cp.State;
		Attempt = cp.Attempt;
		ActorStart = cp.ActorStart;
		ActorNext = cp.ActorNext;
		ActorAttempt = cp.ActorAttempt;
		StartedAt = cp.StartedAt;
		ReadyAt = cp.ReadyAt;
		Deadline = cp.Deadline;
		SucceededAt = cp.SucceededAt;
		CoinsLimit = cp.CoinsLimit;
		CoinsUsed = cp.CoinsUsed;
		Room = Math.Clamp(cp.Room, 0, Math.Max(0, profile.Rooms.Length - 1));
		deaths.AddRange(cp.Deaths);
		MazeIndex = cp.MazeIndex;
		BuffPattern = cp.BuffPattern;
		HiddenNamedAlive = cp.HiddenNamedAlive;
		KeyGauge = cp.KeyGauge;
		clearedCoords.AddRange(cp.ClearedCoords);
		Floor = cp.Floor;
		ClearedFloors = cp.ClearedFloors;
		RotationIndex = cp.RotationIndex;
		NormalTrialIndex = cp.NormalTrialIndex;
		SpecialTrialIndex = cp.SpecialTrialIndex;
		SelectedTrialGroup = cp.SelectedTrialGroup;
		SelectedTrialIndex = cp.SelectedTrialIndex;
		FloorDeadline = cp.FloorDeadline;
		KrakenValue = cp.KrakenValue;
		ReachedAzurePhase1 = cp.ReachedAzurePhase1;
		ReachedApostatePhase1 = cp.ReachedApostatePhase1;
		ZodiacSavePoint = cp.ZodiacSavePoint;
		ZodiacNamedMonsters = cp.ZodiacNamedMonsters?.ToArray() ?? Array.Empty<uint>();
		ZodiacNamedAlive = cp.ZodiacNamedAlive?.ToArray() ?? Array.Empty<bool>();
		ZodiacMemoryBuff0 = cp.ZodiacMemoryBuff0;
		ZodiacMemoryBuff1 = cp.ZodiacMemoryBuff1;
		ZodiacMemoryBuffMask = cp.ZodiacMemoryBuffMask;
		ZodiacCrossRoad1 = cp.ZodiacCrossRoad1;
		ZodiacCrossRoad2 = cp.ZodiacCrossRoad2;
		ZodiacBossTimeAttackFailed = cp.ZodiacBossTimeAttackFailed;
		BossDeadline = cp.BossDeadline;
		if (cp.ZodiacDynamicActors != null && cp.ZodiacDynamicActors.Length > 0)
		{
			zodiacDynamicActors.AddRange(cp.ZodiacDynamicActors);
		}
		MoonLakeNamedKilledMask = cp.MoonLakeNamedKilledMask;
		MoonLakeZermioStop = cp.MoonLakeZermioStop;
		MoonLakeZermioKilled = cp.MoonLakeZermioKilled;
		MoonLakeZermioHp = cp.MoonLakeZermioHp;
		MoonLakeTroopScore = cp.MoonLakeTroopScore;
		MoonLakeFeverScore = cp.MoonLakeFeverScore;
		TempleMajorKilledMask = cp.TempleMajorKilledMask;
		TempleSurvivalCount = cp.TempleSurvivalCount;
		TemplePhase1MazeIndex = cp.TemplePhase1MazeIndex;
		TempleMoraleLevel = ((cp.TempleMoraleLevel > 0) ? cp.TempleMoraleLevel : (templeCatalog?.MoraleBeginLevel ?? 4));
		TempleMoraleExp = Math.Max(0, cp.TempleMoraleExp);
		int[] templeCardMainEffects;
		if (ContentKind == Kind.TempleOfDeath && templeCatalog != null)
		{
			if (cp.TempleVeroroPos != null && cp.TempleCenirPos != null && cp.TempleMoveDungeonPos != null)
			{
				TempleVeroroPos = cp.TempleVeroroPos;
				TempleCenirPos = cp.TempleCenirPos;
				TempleMoveDungeonPos = cp.TempleMoveDungeonPos;
				TempleVeroroState = cp.TempleVeroroState;
				TempleVeroroStartedAt = cp.TempleVeroroStartedAt;
				TempleSupportSlot[] array = cp.TempleNormalSupports;
				if (array != null && array.Length > 0)
				{
					templeNormalSupports.AddRange(cp.TempleNormalSupports);
				}
				array = cp.TempleBonusSupports;
				if (array != null && array.Length > 0)
				{
					templeBonusSupports.AddRange(cp.TempleBonusSupports);
				}
				templeCardMainEffects = cp.TempleCardMainEffects;
				if (templeCardMainEffects != null && templeCardMainEffects.Length == 4)
				{
					Array.Copy(cp.TempleCardMainEffects, TempleCardMainEffects, 4);
				}
				bool[] templeCardMainActive = cp.TempleCardMainActive;
				if (templeCardMainActive != null && templeCardMainActive.Length == 4)
				{
					Array.Copy(cp.TempleCardMainActive, TempleCardMainActive, 4);
				}
				templeCardMainEffects = cp.TempleCardSubEffects;
				if (templeCardMainEffects != null && templeCardMainEffects.Length == 4)
				{
					Array.Copy(cp.TempleCardSubEffects, TempleCardSubEffects, 4);
				}
				templeCardMainActive = cp.TempleCardSubActive;
				if (templeCardMainActive != null && templeCardMainActive.Length == 4)
				{
					Array.Copy(cp.TempleCardSubActive, TempleCardSubActive, 4);
				}
				TempleCardAction = cp.TempleCardAction;
				TempleSpawnedGroup[] array2 = cp.TempleSpawnedGroups;
				if (array2 != null && array2.Length > 0)
				{
					array2 = cp.TempleSpawnedGroups;
					foreach (TempleSpawnedGroup templeSpawnedGroup in array2)
					{
						templeSpawnedGroups.Add(templeSpawnedGroup with
						{
							Actors = templeSpawnedGroup.Actors.ToArray()
						});
					}
				}
			}
			else
			{
				InitializeTempleState(templeCatalog, Random.Shared);
			}
		}
		NightmareActiveDungeonId = cp.NightmareActiveDungeonId;
		NightmareClearTimeMs = cp.NightmareClearTimeMs;
		NightmareChallengeDeaths = cp.NightmareChallengeDeaths;
		EmberRouteGroup = cp.EmberRouteGroup;
		uint[] emberRouteDungeons = cp.EmberRouteDungeons;
		if (emberRouteDungeons != null && emberRouteDungeons.Length > 0)
		{
			Array.Copy(cp.EmberRouteDungeons, EmberRouteDungeons, Math.Min(6, cp.EmberRouteDungeons.Length));
		}
		EmberHasBonus = cp.EmberHasBonus || cp.EmberBonusDungeonId > 0;
		EmberBonusDungeonId = (cp.EmberBonusDungeonId > 0)
			? cp.EmberBonusDungeonId
			: (EmberHasBonus ? ((EmberRouteDungeons[2] != 0) ? checked((int)EmberRouteDungeons[2]) : 100005313) : 0);
		EmberAwaitingStageMove = cp.EmberAwaitingStageMove;
		EmberStageMoveDeadline = cp.EmberStageMoveDeadline;
		EmberCardSelectDeadline = cp.EmberCardSelectDeadline;
		EmberBonusClearedPendingCards = cp.EmberBonusClearedPendingCards;
		EmberFailReturnAt = cp.EmberFailReturnAt;
		WorldBossWipeDeadline = cp.WorldBossWipeDeadline;
		short[] emberSelectedCards = cp.EmberSelectedCards;
		if (emberSelectedCards != null && emberSelectedCards.Length > 0)
		{
			Array.Copy(cp.EmberSelectedCards, EmberSelectedCards, Math.Min(24, cp.EmberSelectedCards.Length));
		}
		emberSelectedCards = cp.EmberCandidateCards;
		if (emberSelectedCards != null && emberSelectedCards.Length > 0)
		{
			Array.Copy(cp.EmberCandidateCards, EmberCandidateCards, Math.Min(12, cp.EmberCandidateCards.Length));
		}
		templeCardMainEffects = cp.EmberRerollsUsed;
		if (templeCardMainEffects != null && templeCardMainEffects.Length > 0)
		{
			Array.Copy(cp.EmberRerollsUsed, EmberRerollsUsed, Math.Min(4, cp.EmberRerollsUsed.Length));
		}
		ulong[] emberDamageTotals = cp.EmberDamageTotals;
		if (emberDamageTotals != null && emberDamageTotals.Length > 0)
		{
			Array.Copy(cp.EmberDamageTotals, EmberDamageTotals, Math.Min(4, cp.EmberDamageTotals.Length));
		}
		EmberCardUiCommand = cp.EmberCardUiCommand;
		WorldBossRotationNo = ((cp.WorldBossRotationNo <= 0) ? 1 : cp.WorldBossRotationNo);
		WorldBossDungeonId = cp.WorldBossDungeonId;
		WorldBossMode = cp.WorldBossMode;
		WorldBossDamage = cp.WorldBossDamage;
		WorldBossElapsedSeconds = cp.WorldBossElapsedSeconds;
		DreamTowerFloor = ((cp.DreamTowerFloor <= 0) ? 1 : cp.DreamTowerFloor);
		DreamTowerDungeonId = cp.DreamTowerDungeonId;
		DreamTowerProgressPercent = Math.Clamp(cp.DreamTowerProgressPercent, 0, 100);
		DreamTowerScore = cp.DreamTowerScore;
		DreamTowerElapsedSeconds = cp.DreamTowerElapsedSeconds;
		rewards = cp.Rewards?.Select(CloneBundle).ToArray();
	}

	public static Conquest115Run Restore(PvfApostateCastleCatalog? apostate, PvfFinalTrialCatalog? finalTrial, QuestAdventureProfile profile, Checkpoint cp, PvfAzureMainCatalog? azure = null, PvfZodiacLibraryCatalog? zodiac = null, PvfMoonLakeCatalog? moonLake = null, PvfTempleOfDeathCatalog? temple = null, PvfNightmareCatalog? nightmare = null, PvfEmberResistanceCatalog? ember = null, PvfWorldBossCatalog? worldBoss = null, PvfDreamTowerCatalog? dreamTower = null)
	{
		return new Conquest115Run(apostate, finalTrial, azure, zodiac, moonLake, temple, nightmare, ember, worldBoss, dreamTower, profile, cp);
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, ContentKind, RulesHash, EntryWeek, Leader, IsMatching, members.ToArray(), entry.Copy(), State, Attempt, ActorStart, ActorNext, ActorAttempt, StartedAt, ReadyAt, Deadline, SucceededAt, CoinsLimit, CoinsUsed, Room, deaths.ToArray(), MazeIndex, BuffPattern, HiddenNamedAlive, KeyGauge, clearedCoords.ToArray(), Floor, ClearedFloors, RotationIndex, NormalTrialIndex, SpecialTrialIndex, SelectedTrialGroup, SelectedTrialIndex, FloorDeadline, rewards?.Select(CloneBundle).ToArray(), KrakenValue, ReachedAzurePhase1, ZodiacSavePoint, ZodiacNamedMonsters.ToArray(), ZodiacNamedAlive.ToArray(), ZodiacMemoryBuff0, ZodiacMemoryBuff1, ZodiacMemoryBuffMask, BossDeadline, MoonLakeNamedKilledMask, MoonLakeZermioStop, MoonLakeZermioKilled, MoonLakeZermioHp, MoonLakeTroopScore, MoonLakeFeverScore, TempleMajorKilledMask, TempleSurvivalCount, NightmareActiveDungeonId, NightmareClearTimeMs, NightmareChallengeDeaths, EmberRouteGroup, EmberRouteDungeons.ToArray(), EmberHasBonus, EmberSelectedCards.ToArray(), EmberCandidateCards.ToArray(), EmberRerollsUsed.ToArray(), EmberDamageTotals.ToArray(), EmberCardUiCommand, WorldBossRotationNo, WorldBossDungeonId, WorldBossMode, WorldBossDamage, WorldBossElapsedSeconds, DreamTowerFloor, DreamTowerDungeonId, DreamTowerProgressPercent, DreamTowerScore, DreamTowerElapsedSeconds, TemplePhase1MazeIndex, TempleMoraleLevel, TempleMoraleExp, TempleVeroroPos, TempleCenirPos, TempleMoveDungeonPos, TempleVeroroState, TempleVeroroStartedAt, templeNormalSupports.ToArray(), templeBonusSupports.ToArray(), TempleCardMainEffects.ToArray(), TempleCardMainActive.ToArray(), TempleCardSubEffects.ToArray(), TempleCardSubActive.ToArray(), TempleCardAction, templeSpawnedGroups.Select((TempleSpawnedGroup g) => g with
		{
			Actors = g.Actors.ToArray()
		}).ToArray(), EmberBonusDungeonId, EmberAwaitingStageMove, EmberStageMoveDeadline, EmberCardSelectDeadline, EmberBonusClearedPendingCards, EmberFailReturnAt, WorldBossWipeDeadline, ReachedApostatePhase1, ZodiacCrossRoad1, ZodiacCrossRoad2, ZodiacBossTimeAttackFailed, zodiacDynamicActors.ToArray());
	}

	public bool Owns(long account, long character, long connection)
	{
		return members.Any((Member m) => m.Account == account && m.Character == character && m.Connection == connection && connection > 0 && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited);
	}

	public Member? FindMember(long character)
	{
		return members.SingleOrDefault((Member m) => m.Character == character);
	}

	public RewardBundle? RewardsFor(long character)
	{
		RewardBundle rewardBundle = rewards?.SingleOrDefault((RewardBundle r) => r.Character == character);
		if ((object)rewardBundle == null)
		{
			return null;
		}
		return CloneBundle(rewardBundle);
	}

	public bool ReserveActors(int first)
	{
		if (first <= 0 || first > 65535)
		{
			return false;
		}
		int num = profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		if (first > 65535 - Math.Max(1, num))
		{
			return false;
		}
		ActorStart = first;
		ActorNext = checked(first + num + 8);
		ActorAttempt = Attempt;
		return true;
	}

	public bool Advance(DateTimeOffset now)
	{
		bool result = false;
		for (int i = 0; i < members.Count; i++)
		{
			Member member = members[i];
			if (State == RunState.Rewarding && member.Claimed && !member.Exited && member.DisconnectedAt.HasValue)
			{
				members[i] = member with
				{
					Exited = true
				};
				result = true;
			}
			else if (!member.Expired)
			{
				DateTimeOffset? disconnectedAt = member.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds))
				{
					members[i] = member with
					{
						Expired = true
					};
					result = true;
				}
			}
		}
		bool flag = members.All((Member m) => m.Expired || m.Exited);
		RunState state;
		if (flag)
		{
			state = State;
			bool flag2 = (uint)(state - 1) <= 2u;
			flag = flag2;
		}
		if (flag)
		{
			State = RunState.Failed;
			return true;
		}
		Member member2 = members.SingleOrDefault((Member m) => m.Character == Leader);
		if ((object)member2 != null && (member2.Expired || member2.Exited))
		{
			Member member3 = members.FirstOrDefault((Member m) => !m.Expired && !m.Exited);
			if ((object)member3 != null)
			{
				Leader = member3.Character;
				result = true;
			}
		}
		state = State;
		flag = (uint)(state - 1) <= 2u;
		if (flag && now >= Deadline)
		{
			State = RunState.Failed;
			return true;
		}
		if (ContentKind == Kind.FinalTrial && State == RunState.Fighting && Floor > 0)
		{
			DateTimeOffset? disconnectedAt = FloorDeadline;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
				if (now >= valueOrDefault)
				{
					ReturnToFinalTrialLobby(Random.Shared);
					return true;
				}
			}
		}
		if (ContentKind == Kind.ZodiacLibrary && State == RunState.Fighting)
		{
			DateTimeOffset? disconnectedAt = BossDeadline;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault2 = disconnectedAt.GetValueOrDefault();
				if (now >= valueOrDefault2)
				{
					State = RunState.Retreated;
					BossDeadline = null;
					ZodiacBossTimeAttackFailed = true;
					if (ZodiacNamedAlive.Length > 1 && ZodiacNamedAlive[1])
					{
						ZodiacSavePoint = zodiacCatalog?.FindSavePoint(2, 3)?.Index ?? 3;
					}
					else if (ZodiacNamedAlive.Length > 2 && ZodiacNamedAlive[2])
					{
						ZodiacSavePoint = zodiacCatalog?.FindSavePoint(4, 3)?.Index ?? 4;
					}
					ResetLifeForNewScene();
					return true;
				}
			}
		}
		if (ContentKind == Kind.EmberResistance && State == RunState.Fighting)
		{
			if (members.Count > 0 && members.Any((Member m) => m.Dead) && members.All((Member m) => m.Dead || m.Expired || m.Exited))
			{
				if (!EmberFailReturnAt.HasValue)
				{
					EmberFailReturnAt = now.AddSeconds(3);
					result = true;
				}
				if (now >= EmberFailReturnAt.Value)
				{
					State = RunState.Failed;
					return true;
				}
				return result;
			}
			else if (EmberFailReturnAt.HasValue)
			{
				EmberFailReturnAt = null;
				result = true;
			}
			if (EmberAwaitingStageMove && EmberStageMoveDeadline.HasValue && now >= EmberStageMoveDeadline.Value)
			{
				CommitEmberStageMoveInternal(now);
				return true;
			}
			if (!EmberAwaitingStageMove && EmberCardSelectDeadline.HasValue && now >= EmberCardSelectDeadline.Value)
			{
				bool autoPicked = AutoSelectPendingEmberCards();
				EmberCardSelectDeadline = null;
				if (EmberBonusClearedPendingCards && !HasAnyPendingEmberCandidates())
				{
					EmberBonusClearedPendingCards = false;
					BeginEmberStageTransition(Random.Shared, now);
					return true;
				}
				if (autoPicked)
				{
					return true;
				}
				result = true;
			}
			else if (!EmberAwaitingStageMove && EmberBonusClearedPendingCards && !HasAnyPendingEmberCandidates())
			{
				EmberBonusClearedPendingCards = false;
				BeginEmberStageTransition(Random.Shared, now);
				return true;
			}
			else if (!EmberAwaitingStageMove && EmberBonusClearedPendingCards && HasAnyPendingEmberCandidates() && !EmberCardSelectDeadline.HasValue)
			{
				EmberCardSelectDeadline = now.AddSeconds(emberCatalog?.CardSelectSeconds ?? 35);
				return true;
			}
		}
		if (ContentKind == Kind.WorldBoss && State == RunState.Fighting)
		{
			bool allDead = members.Count > 0 && members.Any((Member m) => m.Dead) && members.All((Member m) => m.Dead || m.Expired || m.Exited);
			if (allDead)
			{
				if (!WorldBossWipeDeadline.HasValue)
				{
					WorldBossWipeDeadline = now.AddSeconds(10);
					result = true;
				}
				if (now >= WorldBossWipeDeadline.Value)
				{
					State = RunState.Failed;
					return true;
				}
			}
			else if (WorldBossWipeDeadline.HasValue)
			{
				WorldBossWipeDeadline = null;
				result = true;
			}
		}
		if (State == RunState.Preparing && now >= ReadyAt)
		{
			State = RunState.Fighting;
			return true;
		}
		return result;
	}

	public bool Disconnect(long character, long connection, DateTimeOffset now)
	{
		int num = members.FindIndex((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.Exited);
		if (num < 0 || members[num].DisconnectedAt.HasValue)
		{
			return false;
		}
		members[num] = members[num] with
		{
			DisconnectedAt = now
		};
		Advance(now);
		return true;
	}

	public bool LeaveMember(long account, long character, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (Closed)
		{
			return false;
		}
		int num = members.FindIndex((Member m) => m.Account == account && m.Character == character && !m.Expired && !m.Exited && (m.Connection == connection || m.DisconnectedAt.HasValue));
		if (num < 0)
		{
			return false;
		}
		members[num] = members[num] with
		{
			Connection = 0L,
			DisconnectedAt = members[num].DisconnectedAt ?? now,
			Exited = true
		};
		if (members.All((Member m) => m.Expired || m.Exited))
		{
			RunState state = State;
			if ((uint)(state - 1) <= 2u)
			{
				State = RunState.Abandoned;
			}
		}
		else if (Leader == character)
		{
			Member? nextLeader = members.FirstOrDefault((Member m) => !m.Expired && !m.Exited);
			if ((object)nextLeader != null)
			{
				Leader = nextLeader.Character;
			}
		}
		Advance(now);
		return true;
	}

	public bool Reconnect(long account, long character, long newConnection, DateTimeOffset now)
	{
		Advance(now);
		RunState state = State;
		bool flag = (uint)(state - 6) <= 1u;
		if (flag || newConnection <= 0)
		{
			return false;
		}
		int num = members.FindIndex((Member m) => m.Account == account && m.Character == character && !m.Expired && !m.Exited);
		if (num < 0 || !members[num].DisconnectedAt.HasValue)
		{
			return false;
		}
		members[num] = members[num] with
		{
			Connection = newConnection,
			DisconnectedAt = null
		};
		return true;
	}

	public bool ActorAlive(int room, int slot)
	{
		if (room < 0 || room >= profile.Rooms.Length || slot < 0 || slot >= profile.Rooms[room].Map.Records.Length)
		{
			return false;
		}
		if (ContentKind == Kind.MoonLake && Floor == 1 && moonLakeCatalog != null && BinaryPrimitives.ReadUInt32LittleEndian(profile.Rooms[room].Map.Records[slot].AsSpan(8)) == moonLakeCatalog.ZermioNamed)
		{
			PvfMoonLakeCatalog.Position moonLakeZermioPosition = MoonLakeZermioPosition;
			if (moonLakeZermioPosition == null || profile.Rooms[room].Map.Prefix[0] != moonLakeZermioPosition.X || profile.Rooms[room].Map.Prefix[1] != moonLakeZermioPosition.Y)
			{
				return false;
			}
		}
		return !deaths.Any((Death d) => d.Room == room && d.Slot == slot);
	}

	public bool RoomCleared(int room)
	{
		if (room < 0 || room >= profile.Rooms.Length)
		{
			return false;
		}
		QuestAdventureRoom source = profile.Rooms[room];
		StartMapCn115.Body map = source.Map;
		return Enumerable.Range(0, map.Records.Length).All((int slot) => !ActorAlive(room, slot) || source.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(map.Records[slot].AsSpan(6))));
	}

	public bool Kill(long character, long connection, long attempt, int room, int slot, uint monster, DateTimeOffset now, Random random, out bool returnedToLobby)
	{
		returnedToLobby = false;
		Advance(now);
		if (State != RunState.Fighting || attempt != Attempt || room != Room || !ActorAlive(room, slot))
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue) == null)
		{
			return false;
		}
		byte[] array = CurrentRoom.Map.Records[slot];
		if (BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8)) != monster)
		{
			return false;
		}
		deaths.Add(new Death(room, slot, monster));
		if (ContentKind == Kind.ApostateCastle)
		{
			PvfApostateCastleCatalog pvfApostateCastleCatalog = apostateCatalog;
			if (RoomCleared(room))
			{
				Coord coord = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordApostateClearedCoord(coord);
				EvaluateApostateHiddenNamed(pvfApostateCastleCatalog);
			}
			if (monster == (uint)pvfApostateCastleCatalog.BossMonster && array[13] == 3 && CurrentRoom.Map.MapId == profile.ClearMap)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				ReviveAllAfterClear();
			}
			return true;
		}
		if (ContentKind == Kind.AzureMain)
		{
			PvfAzureMainCatalog pvfAzureMainCatalog = azureCatalog;
			if (RoomCleared(room))
			{
				Coord coord2 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord2, 10);
				if (IsAzurePhase1Coord(pvfAzureMainCatalog, coord2.X, coord2.Y))
				{
					ReachedAzurePhase1 = true;
				}
			}
			if (monster == (uint)pvfAzureMainCatalog.Boss && array[13] == 3 && CurrentRoom.Map.MapId == profile.ClearMap)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				ReviveAllAfterClear();
			}
			return true;
		}
		if (ContentKind == Kind.ZodiacLibrary)
		{
			PvfZodiacLibraryCatalog pvfZodiacLibraryCatalog = zodiacCatalog;
			for (int num = 0; num < ZodiacNamedMonsters.Length && num < ZodiacNamedAlive.Length; num++)
			{
				if (ZodiacNamedAlive[num] && ZodiacNamedMonsters[num] == monster)
				{
					ZodiacNamedAlive[num] = false;
				}
			}
			if (RoomCleared(room))
			{
				Coord coord3 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord3, 24);
			}
			if (monster == pvfZodiacLibraryCatalog.BossMonster && array[13] == 3 && CurrentRoom.Map.MapId == profile.ClearMap)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				BossDeadline = null;
				ReviveAllAfterClear();
			}
			return true;
		}
		if (ContentKind == Kind.MoonLake)
		{
			PvfMoonLakeCatalog pvfMoonLakeCatalog = moonLakeCatalog;
			MoonLakeTroopScore = (uint)Math.Min(pvfMoonLakeCatalog.TroopMaxScore, (int)MoonLakeTroopScore + pvfMoonLakeCatalog.TroopKillScore);
			MoonLakeFeverScore = (uint)Math.Min(pvfMoonLakeCatalog.FeverMaxScore, (int)MoonLakeFeverScore + pvfMoonLakeCatalog.FeverKillScore);
			if (Floor == 0)
			{
				if (monster == pvfMoonLakeCatalog.ForestNamed)
				{
					MoonLakeNamedKilledMask |= 1;
				}
				else if (monster == pvfMoonLakeCatalog.LakeNamed)
				{
					MoonLakeNamedKilledMask |= 2;
				}
				else if (monster == pvfMoonLakeCatalog.CampNamed)
				{
					MoonLakeNamedKilledMask |= 4;
				}
				else if (monster == pvfMoonLakeCatalog.DoorKeeperNamed && (MoonLakeNamedKilledMask & 8) == 0)
				{
					MoonLakeNamedKilledMask |= 8;
					int val = ((members.Count == 1) ? pvfMoonLakeCatalog.SingleCoinLimit : pvfMoonLakeCatalog.PartyCoinLimit);
					CoinsLimit = Math.Min(val, CoinsLimit + pvfMoonLakeCatalog.GatekeeperBonusCoins);
				}
				if (RoomCleared(room))
				{
					Coord coord4 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
					RecordClearedCoord(coord4, 24);
					if (CurrentRoom.Map.MapId == profile.ClearMap)
					{
						Floor = 1;
						Room = 0;
						deaths.Clear();
						ResetLifeForNewScene();
						Attempt++;
					}
				}
			}
			else
			{
				if (monster == pvfMoonLakeCatalog.ZermioNamed)
				{
					MoonLakeZermioKilled = true;
					MoonLakeZermioHp = 0uL;
					MoonLakeTroopScore = (uint)pvfMoonLakeCatalog.TroopMaxScore;
				}
				if (RoomCleared(room))
				{
					Coord coord5 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
					RecordClearedCoord(coord5, 24);
				}
				if (monster == pvfMoonLakeCatalog.Floor2Boss && array[13] == 3 && CurrentRoom.Map.MapId == profile.ClearMap)
				{
					State = RunState.Succeeded;
					SucceededAt = now;
					ReviveAllAfterClear();
				}
			}
			return true;
		}
		if (ContentKind == Kind.TempleOfDeath)
		{
			PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = templeCatalog;
			ApplyTempleKillProgress(pvfTempleOfDeathCatalog, monster, now, out var _);
			if (RoomCleared(room))
			{
				Coord coord6 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord6, 24);
			}
			uint num2 = pvfTempleOfDeathCatalog.CanonicalMonster(monster);
			if (Floor == 2 && num2 == pvfTempleOfDeathCatalog.VissimaBoss && array[13] == 3)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				ReviveAllAfterClear();
			}
			return true;
		}
		Kind contentKind = ContentKind;
		if ((uint)(contentKind - 7) <= 1u)
		{
			if (RoomCleared(room))
			{
				Coord coord7 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord7, 8);
			}
			if (monster == profile.HuntMonster && array[13] == 3)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				NightmareClearTimeMs = Math.Max(0, (int)(now - ReadyAt).TotalMilliseconds);
				ReviveAllAfterClear();
			}
			return true;
		}
		if (ContentKind == Kind.EmberResistance)
		{
			if (!EmberAwaitingStageMove
				&& ((CurrentRoom.Map.MapId == profile.ClearMap && RoomCleared(room))
					|| (profile.HuntMonster != 0 && monster == profile.HuntMonster && array[13] == 3)))
			{
				ClearedFloors = Math.Max(ClearedFloors, Floor + 1);
				if (Floor + 1 < EmberStageCount)
				{
					if (EmberBonusDungeonId > 0 && EmberCurrentDungeonId == EmberBonusDungeonId && HasAnyPendingEmberCandidates())
					{
						EmberBonusClearedPendingCards = true;
						EmberCardSelectDeadline ??= now.AddSeconds(emberCatalog?.CardSelectSeconds ?? 35);
						ReviveAllAfterClear();
					}
					else
					{
						AutoSelectPendingEmberCards();
						EmberCardSelectDeadline = null;
						BeginEmberStageTransition(random, now);
					}
				}
				else
				{
					AutoSelectPendingEmberCards();
					State = RunState.Succeeded;
					SucceededAt = now;
					EmberCardUiCommand = 0;
					EmberAwaitingStageMove = false;
					EmberStageMoveDeadline = null;
					EmberCardSelectDeadline = null;
					EmberBonusClearedPendingCards = false;
					ReviveAllAfterClear();
				}
			}
			return true;
		}
		if (ContentKind == Kind.WorldBoss)
		{
			if (RoomCleared(room))
			{
				Coord coord8 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord8, 8);
			}
			if (monster == profile.HuntMonster)
			{
				State = RunState.Succeeded;
				SucceededAt = now;
				WorldBossElapsedSeconds = Math.Max(0, (int)(now - ReadyAt).TotalSeconds);
				if (WorldBossDamage < (ulong)(worldBossCatalog?.BossHp ?? 100000000000L))
				{
					WorldBossDamage = (ulong)(worldBossCatalog?.BossHp ?? 100000000000L);
				}
				ReviveAllAfterClear();
			}
			return true;
		}
		if (ContentKind == Kind.DreamTower)
		{
			if (RoomCleared(room))
			{
				Coord coord9 = new Coord(CurrentRoom.Map.Prefix[0], CurrentRoom.Map.Prefix[1]);
				RecordClearedCoord(coord9, 8);
			}
			PvfDreamTowerCatalog.FloorInfo floorInfo = dreamTowerCatalog?.FloorByLevel(DreamTowerFloor);
			if (floorInfo != null && floorInfo.BossMonsters.Length >= 2 && monster == floorInfo.BossMonsters[0])
			{
				DreamTowerProgressPercent = Math.Max(DreamTowerProgressPercent, 50);
			}
			if (monster == profile.HuntMonster || (CurrentRoom.Map.MapId == profile.ClearMap && RoomCleared(room)))
			{
				DreamTowerProgressPercent = 100;
				DreamTowerElapsedSeconds = Math.Max(0, (int)(now - ReadyAt).TotalSeconds);
				ulong num3 = (ulong)((floorInfo != null) ? floorInfo.Score : 1000000);
				if (DreamTowerScore < num3)
				{
					DreamTowerScore = num3;
				}
				State = RunState.Succeeded;
				SucceededAt = now;
				ReviveAllAfterClear();
			}
			return true;
		}
		PvfFinalTrialCatalog pvfFinalTrialCatalog = finalTrialCatalog;
		int floor = Floor;
		if (floor >= 1 && floor <= 4)
		{
			PvfFinalTrialCatalog.BossInfo bossInfo = pvfFinalTrialCatalog.BossForFloor(RotationIndex, Floor);
			if (monster == bossInfo.MonsterId && array[13] == 3)
			{
				ClearedFloors = Math.Max(ClearedFloors, Floor);
				ReviveAllAfterClear();
				if (Floor >= 4)
				{
					State = RunState.Succeeded;
					SucceededAt = now;
				}
				else
				{
					FloorDeadline = null; // 清场后只保留整场时限，以免等待选层时被送回大厅。
					// 等客户端发 2423 再进入下一层；returnedToLobby 仅用于触发清场 31 包。
					returnedToLobby = true;
				}
			}
		}
		return true;
	}

	private void RecordApostateClearedCoord(Coord coord)
	{
		RecordClearedCoord(coord, 20);
	}

	private void RecordClearedCoord(Coord coord, int maxCount)
	{
		if (!(coord == new Coord(0, 0)) && !clearedCoords.Contains(coord) && clearedCoords.Count < maxCount)
		{
			clearedCoords.Add(coord);
		}
	}

	private static bool IsAzurePhase1Coord(PvfAzureMainCatalog rule, int x, int y)
	{
		if (rule.Grids.Length > 1)
		{
			return rule.Grids[1].Cells.Any((PvfAzureMainCatalog.Position c) => c.X == x && c.Y == y);
		}
		return false;
	}

	private void EvaluateApostateHiddenNamed(PvfApostateCastleCatalog rule)
	{
		if (!HiddenNamedAlive || !rule.HiddenNamedConditions.All((PvfApostateCastleCatalog.Position req) => clearedCoords.Contains(new Coord(req.X, req.Y))))
		{
			return;
		}
		HiddenNamedAlive = false;
		int num = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == rule.HiddenNamedPos.X && r.Map.Prefix[1] == rule.HiddenNamedPos.Y);
		if (num < 0)
		{
			return;
		}
		byte[][] records = profile.Rooms[num].Map.Records;
		for (int num2 = 0; num2 < records.Length; num2++)
		{
			uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(records[num2].AsSpan(8));
			if (num3 == (uint)rule.HiddenNamedMonster && ActorAlive(num, num2))
			{
				deaths.Add(new Death(num, num2, num3));
			}
		}
		if (RoomCleared(num))
		{
			RecordApostateClearedCoord(new Coord(rule.HiddenNamedPos.X, rule.HiddenNamedPos.Y));
		}
	}

	public bool Move(long character, long connection, long attempt, int x, int y, DateTimeOffset now)
	{
		Advance(now);
		bool flag;
		switch (ContentKind)
		{
		case Kind.ApostateCastle:
		case Kind.AzureMain:
		case Kind.ZodiacLibrary:
		case Kind.MoonLake:
		case Kind.TempleOfDeath:
		case Kind.NightmareWeekly:
		case Kind.NightmareChallenge:
		case Kind.EmberResistance:
		case Kind.WorldBoss:
		case Kind.DreamTower:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag || State != RunState.Fighting || attempt != Attempt || character != Leader)
		{
			return false;
		}
		Member? member = members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead);
		bool flag2 = ContentKind == Kind.MoonLake || (ContentKind == Kind.TempleOfDeath && Floor < 2);
		if (member == null || (!flag2 && !RoomCleared(Room)))
		{
			return false;
		}
		int num = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == Room)
		{
			return false;
		}
		QuestAdventureRoom current = CurrentRoom;
		QuestAdventureRoom questAdventureRoom = profile.Rooms[num];
		int num2 = x - current.Map.Prefix[0];
		int num3 = y - current.Map.Prefix[1];
		switch (num2)
		{
		case 1:
			if (num3 != 0)
			{
				goto default;
			}
			flag = (current.Doors & 1) != 0 && (questAdventureRoom.Doors & 4) != 0;
			break;
		case -1:
			if (num3 != 0)
			{
				goto default;
			}
			flag = (current.Doors & 4) != 0 && (questAdventureRoom.Doors & 1) != 0;
			break;
		case 0:
			if (num3 != -1)
			{
				if (num3 != 1)
				{
					goto default;
				}
				flag = (current.Doors & 8) != 0 && (questAdventureRoom.Doors & 2) != 0;
				break;
			}
			flag = (current.Doors & 2) != 0 && (questAdventureRoom.Doors & 8) != 0;
			break;
		default:
			flag = false;
			break;
		}
		bool flag3 = flag;
		bool flag4 = ContentKind switch
		{
			Kind.ApostateCastle => apostateCatalog.Warps.Any((PvfApostateCastleCatalog.Warp w) => w.From.X == current.Map.Prefix[0] && w.From.Y == current.Map.Prefix[1] && w.To.X == x && w.To.Y == y), 
			Kind.AzureMain => azureCatalog.Warps.Any((PvfAzureMainCatalog.Warp w) => w.From.X == current.Map.Prefix[0] && w.From.Y == current.Map.Prefix[1] && w.To.X == x && w.To.Y == y), 
			Kind.ZodiacLibrary => zodiacCatalog.Warps.Any((PvfZodiacLibraryCatalog.Warp w) => w.From.X == current.Map.Prefix[0] && w.From.Y == current.Map.Prefix[1] && w.To.X == x && w.To.Y == y), 
			_ => false, 
		};
		bool flag5 = current.WarpTargets.Any((int[] w) => w.Length == 2 && w[0] == x && w[1] == y) | flag4;
		if (!flag3 && !flag5)
		{
			return false;
		}
		int previousRoom = Room;
		Room = num;
		if (ContentKind == Kind.AzureMain && IsAzurePhase1Coord(azureCatalog, x, y))
		{
			ReachedAzurePhase1 = true;
		}
		if (ContentKind == Kind.ApostateCastle && x >= apostateCatalog.Phase1Start.X)
		{
			ReachedApostatePhase1 = true;
		}
		if (ContentKind == Kind.ZodiacLibrary)
		{
			for (int i = 0; i < zodiacDynamicActors.Count; i++)
			{
				if (zodiacDynamicActors[i].RoomIndex == previousRoom && !zodiacDynamicActors[i].Dead)
				{
					zodiacDynamicActors[i] = zodiacDynamicActors[i] with { Dead = true };
				}
			}
			PvfZodiacLibraryCatalog pvfZodiacLibraryCatalog = zodiacCatalog;
			PvfZodiacLibraryCatalog.SavePointEntry savePointEntry = pvfZodiacLibraryCatalog.FindSavePoint(x, y);
			if ((object)savePointEntry != null && savePointEntry.Position.X > pvfZodiacLibraryCatalog.SavePointPosition(ZodiacSavePoint).X)
			{
				ZodiacSavePoint = savePointEntry.Index;
			}
			if (x == 2 && y == 2)
			{
				ZodiacCrossRoad1 = 1u;
			}
			else if (x == 2 && y == 4)
			{
				ZodiacCrossRoad1 = 2u;
			}
			else if (x == 4 && y == 2)
			{
				ZodiacCrossRoad2 = 1u;
			}
			else if (x == 4 && y == 4)
			{
				ZodiacCrossRoad2 = 2u;
			}
			if (x == pvfZodiacLibraryCatalog.BossPos.X && y == pvfZodiacLibraryCatalog.BossPos.Y)
			{
				bool optionalNamedAlive = (ZodiacNamedAlive.Length > 1 && ZodiacNamedAlive[1]) || (ZodiacNamedAlive.Length > 2 && ZodiacNamedAlive[2]);
				if (optionalNamedAlive)
				{
					DateTimeOffset dateTimeOffset = now.AddSeconds(pvfZodiacLibraryCatalog.BossLimitTimeSeconds);
					BossDeadline = ((dateTimeOffset < Deadline) ? dateTimeOffset : Deadline);
				}
				else
				{
					BossDeadline = null;
				}
			}
			else
			{
				BossDeadline = null;
			}
		}
		return true;
	}

	public bool AcquireZodiacMemoryBuff(long character, long connection, long attempt, int slot, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.ZodiacLibrary || State != RunState.Fighting || attempt != Attempt || (slot != 0 && slot != 1))
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		int x = CurrentRoom.Map.Prefix[0];
		int y = CurrentRoom.Map.Prefix[1];
		bool validRoom = ((slot == 0) ? (x == 2 && (y == 1 || y == 5)) : (x == 4 && (y == 1 || y == 5)));
		if (!validRoom)
		{
			return false;
		}
		ZodiacMemoryBuffMask |= (byte)((slot == 0) ? 1 : 2);
		return true;
	}

	public bool SpawnZodiacDynamicMonster(long character, long connection, long attempt, uint monsterId, int spawnX, int spawnY, DateTimeOffset now, out BakalBattleCn115.Monster? spawned)
	{
		spawned = null;
		Advance(now);
		if (ContentKind != Kind.ZodiacLibrary || State != RunState.Fighting || attempt != Attempt || zodiacCatalog == null || monsterId == 0)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		int x = CurrentRoom.Map.Prefix[0];
		int y = CurrentRoom.Map.Prefix[1];
		byte rank;
		bool singleInstance = false;
		if (x == 2 && (y == 1 || y == 5))
		{
			uint expectedBook = (ZodiacNamedMonsters.Length > 1) ? zodiacCatalog.BookMonsterFor(ZodiacNamedMonsters[1]) : 0u;
			if (expectedBook == 0 || monsterId != expectedBook || (ZodiacMemoryBuffMask & 1) != 0)
			{
				return false;
			}
			rank = 2;
			singleInstance = true;
		}
		else if (x == 4 && (y == 1 || y == 5))
		{
			uint expectedBook = (ZodiacNamedMonsters.Length > 2) ? zodiacCatalog.BookMonsterFor(ZodiacNamedMonsters[2]) : 0u;
			if (expectedBook == 0 || monsterId != expectedBook || (ZodiacMemoryBuffMask & 2) != 0)
			{
				return false;
			}
			rank = 2;
			singleInstance = true;
		}
		else if (zodiacCatalog.IsBranchPosition(x, y))
		{
			if (!zodiacCatalog.IsScrollMonster(monsterId))
			{
				return false;
			}
			if (zodiacDynamicActors.Count((ZodiacDynamicActor a) => a.RoomIndex == Room) >= 64)
			{
				return false;
			}
			rank = 0;
		}
		else
		{
			int namedIdx = Array.FindIndex(zodiacCatalog.NamedPositions, (PvfZodiacLibraryCatalog.Position p) => p.X == x && p.Y == y);
			if (namedIdx < 0 || namedIdx >= ZodiacNamedMonsters.Length || ZodiacNamedMonsters[namedIdx] != monsterId)
			{
				return false;
			}
			rank = 2;
			singleInstance = true;
		}
		if (singleInstance && zodiacDynamicActors.Any((ZodiacDynamicActor a) => a.RoomIndex == Room && a.MonsterId == monsterId && !a.Dead))
		{
			return true;
		}
		int nextActor = Math.Max(ActorNext, Math.Max(ActorStart + 16, checked((int)members.Max((Member m) => m.Character) + 16)));
		if (nextActor >= 65535)
		{
			return false;
		}
		checked
		{
			ushort actorId = (ushort)nextActor;
			ActorNext = nextActor + 1;
			byte level = (byte)Math.Clamp(zodiacCatalog.BasisLevel, 1, 200);
			zodiacDynamicActors.Add(new ZodiacDynamicActor(Room, actorId, monsterId, rank, spawnX, spawnY, Dead: false));
			spawned = new BakalBattleCn115.Monster((sbyte)x, (sbyte)y, actorId, monsterId, level, rank, spawnX, spawnY)
			{
				NativeFlag = 0,
				NativeValue = 100,
				NativeTail = new byte[8]
			};
			return true;
		}
	}

	public ZodiacDynamicActor? FindZodiacDynamicActor(ushort actorId)
	{
		for (int i = 0; i < zodiacDynamicActors.Count; i++)
		{
			if (zodiacDynamicActors[i].ActorId == actorId)
			{
				return zodiacDynamicActors[i];
			}
		}
		return null;
	}

	public bool KillZodiacDynamic(long character, long connection, long attempt, ushort actorId, DateTimeOffset now, out uint monsterId, out bool isBoss)
	{
		monsterId = 0u;
		isBoss = false;
		Advance(now);
		if (ContentKind != Kind.ZodiacLibrary || State != RunState.Fighting || attempt != Attempt)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue) == null)
		{
			return false;
		}
		for (int i = 0; i < zodiacDynamicActors.Count; i++)
		{
			ZodiacDynamicActor dyn = zodiacDynamicActors[i];
			if (dyn.ActorId == actorId)
			{
				if (dyn.Dead)
				{
					return false;
				}
				zodiacDynamicActors[i] = dyn with { Dead = true };
				monsterId = dyn.MonsterId;
				isBoss = dyn.Rank == 3;
				return true;
			}
		}
		return false;
	}

	public BakalBattleCn115.Monster[] AliveZodiacDynamicMonstersInRoom(int roomIdx)
	{
		if (ContentKind != Kind.ZodiacLibrary || zodiacCatalog == null || roomIdx < 0 || roomIdx >= profile.Rooms.Length)
		{
			return Array.Empty<BakalBattleCn115.Monster>();
		}
		QuestAdventureRoom room = profile.Rooms[roomIdx];
		int x = room.Map.Prefix[0];
		int y = room.Map.Prefix[1];
		byte level = (byte)Math.Clamp(zodiacCatalog.BasisLevel, 1, 200);
		List<BakalBattleCn115.Monster> list = new List<BakalBattleCn115.Monster>();
		foreach (ZodiacDynamicActor dyn in zodiacDynamicActors)
		{
			if (dyn.RoomIndex == roomIdx && !dyn.Dead)
			{
				list.Add(checked(new BakalBattleCn115.Monster((sbyte)x, (sbyte)y, dyn.ActorId, dyn.MonsterId, level, dyn.Rank, dyn.SpawnX, dyn.SpawnY)
				{
					NativeFlag = 0,
					NativeValue = 100,
					NativeTail = new byte[8]
				}));
			}
		}
		return list.ToArray();
	}

	public bool ReportKraken(long character, long connection, long attempt, AzureMainCn115.KrakenRequest request, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.AzureMain || State != RunState.Fighting || attempt != Attempt || request.Delta <= 0)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		if (request.X != CurrentRoom.Map.Prefix[0] || request.Y != CurrentRoom.Map.Prefix[1])
		{
			return false;
		}
		if (!azureCatalog.Krakens.Any((PvfAzureMainCatalog.Kraken k) => k.Monster == request.Monster && k.Position.X == request.X && k.Position.Y == request.Y && CurrentRoom.Map.Records.Select((byte[] record, int slot) => (record: record, slot: slot)).Any(((byte[] record, int slot) a) => ActorAlive(Room, a.slot) && BinaryPrimitives.ReadUInt32LittleEndian(a.record.AsSpan(8)) == (uint)k.DeathMonster)) || (ulong)request.Delta > long.MaxValue - KrakenValue)
		{
			return false;
		}
		KrakenValue += (ulong)request.Delta;
		return true;
	}

	public bool TriggerMoonLakeFever(long character, long connection, long attempt, DateTimeOffset now, out uint consumedScore)
	{
		consumedScore = 0u;
		Advance(now);
		if (ContentKind != Kind.MoonLake || State != RunState.Fighting || attempt != Attempt || MoonLakeFeverScore == 0)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		consumedScore = MoonLakeFeverScore;
		MoonLakeFeverScore = 0u;
		return true;
	}

	public bool ReportMoonLakeZermio(long character, long connection, long attempt, Conquest115Cn115.MoonLakeZermioReport report, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.MoonLake || State != RunState.Fighting || Floor != 1 || attempt != Attempt || MoonLakeZermioKilled)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		PvfMoonLakeCatalog pvfMoonLakeCatalog = moonLakeCatalog;
		MoonLakeZermioHp = report.Hp;
		if (pvfMoonLakeCatalog.ZermioStops.Length > 1)
		{
			MoonLakeZermioStop = (MoonLakeZermioStop + 1) % pvfMoonLakeCatalog.ZermioStops.Length;
		}
		return true;
	}

	public bool RecordTempleOfDeathSurvival(long character, long connection, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		TempleSurvivalCount++;
		return true;
	}

	private void InitializeTempleState(PvfTempleOfDeathCatalog catalog, Random rng)
	{
		TemplePhase1MazeIndex = catalog.SelectPhase2Maze(rng);
		TempleMoraleLevel = catalog.MoraleBeginLevel;
		TempleMoraleExp = catalog.MoraleBeginExp;
		TempleVeroroState = 1u;
		TempleVeroroStartedAt = null;
		PvfTempleOfDeathCatalog.Position vPos = catalog.VeroroGrid[rng.Next(catalog.VeroroGrid.Length)];
		TempleVeroroPos = new Coord(vPos.X, vPos.Y);
		PvfTempleOfDeathCatalog.Position[] array = catalog.CenirGrid.Where((PvfTempleOfDeathCatalog.Position p) => p.X != vPos.X || p.Y != vPos.Y).ToArray();
		if (array.Length == 0)
		{
			array = catalog.CenirGrid;
		}
		PvfTempleOfDeathCatalog.Position cPos = array[rng.Next(array.Length)];
		TempleCenirPos = new Coord(cPos.X, cPos.Y);
		PvfTempleOfDeathCatalog.Position[] array2 = catalog.VissimaGrid.Where((PvfTempleOfDeathCatalog.Position p) => (p.X != vPos.X || p.Y != vPos.Y) && (p.X != cPos.X || p.Y != cPos.Y)).ToArray();
		if (array2.Length == 0)
		{
			array2 = catalog.VissimaGrid;
		}
		PvfTempleOfDeathCatalog.Position position = array2[rng.Next(array2.Length)];
		TempleMoveDungeonPos = new Coord(position.X, position.Y);
		templeNormalSupports.Clear();
		List<Coord> list = new List<Coord>();
		for (int num = 1; num <= 5; num++)
		{
			for (int num2 = 0; num2 <= 2; num2++)
			{
				Coord coord = new Coord(num, num2);
				if (coord != TempleVeroroPos && coord != TempleCenirPos && coord != TempleMoveDungeonPos)
				{
					list.Add(coord);
				}
			}
		}
		List<int> list2 = new int[8] { 11, 12, 13, 14, 15, 16, 5, 10 }.OrderBy((int _) => rng.Next()).Take(3).ToList();
		List<Coord> list3 = list.OrderBy((Coord _) => rng.Next()).Take(3).ToList();
		for (int num3 = 0; num3 < 3 && num3 < list2.Count && num3 < list3.Count; num3++)
		{
			templeNormalSupports.Add(new TempleSupportSlot(list3[num3].X, list3[num3].Y, list2[num3], 1));
		}
		templeBonusSupports.Clear();
		int[] array3 = new int[6] { 18, 19, 20, 21, 17, 22 };
		int[] array4 = new int[2] { 23, 24 };
		templeBonusSupports.Add(new TempleSupportSlot(TempleVeroroPos.X, TempleVeroroPos.Y, array3[rng.Next(array3.Length)], 1));
		templeBonusSupports.Add(new TempleSupportSlot(TempleCenirPos.X, TempleCenirPos.Y, array4[rng.Next(array4.Length)], 1));
		for (int num4 = 0; num4 < 4; num4++)
		{
			int[] array5 = ((num4 < catalog.CardEffectPools.Length && catalog.CardEffectPools[num4].Length != 0) ? catalog.CardEffectPools[num4] : new int[1] { num4 * 3 });
			TempleCardMainEffects[num4] = array5[rng.Next(array5.Length)];
			TempleCardMainActive[num4] = true;
			TempleCardSubEffects[num4] = -1;
			TempleCardSubActive[num4] = false;
		}
		TempleCardAction = 0;
	}

	private void ApplyTempleMorale(PvfTempleOfDeathCatalog rule, uint monsterId)
	{
		uint key = rule.CanonicalMonster(monsterId);
		if (rule.MoraleAddValues.TryGetValue(monsterId, out var value) || rule.MoraleAddValues.TryGetValue(key, out value))
		{
			AddTempleMorale(rule, value.IsLevel, value.Value);
		}
	}

	private void AddTempleMorale(PvfTempleOfDeathCatalog rule, bool isLevel, int amount)
	{
		if (amount <= 0)
		{
			return;
		}
		if (isLevel)
		{
			TempleMoraleLevel = Math.Min(rule.MoraleLevelMax, TempleMoraleLevel + amount);
			if (TempleMoraleLevel >= rule.MoraleLevelMax)
			{
				TempleMoraleExp = 0;
			}
		}
		else if (TempleMoraleLevel >= rule.MoraleLevelMax)
		{
			TempleMoraleExp = 0;
		}
		else
		{
			int num = TempleMoraleExp + amount;
			int num2 = num / rule.MoraleLevelUpExp;
			TempleMoraleLevel = Math.Min(rule.MoraleLevelMax, TempleMoraleLevel + num2);
			TempleMoraleExp = ((TempleMoraleLevel < rule.MoraleLevelMax) ? (num % rule.MoraleLevelUpExp) : 0);
		}
	}

	private void ApplyTempleKillProgress(PvfTempleOfDeathCatalog rule, uint monster, DateTimeOffset now, out bool transitionedPhase)
	{
		transitionedPhase = false;
		uint num = rule.CanonicalMonster(monster);
		ApplyTempleMorale(rule, monster);
		if (num == rule.CamirakMonster)
		{
			TempleMajorKilledMask |= 1;
			TempleCardMainActive[0] = false;
		}
		else if (num == rule.RubraMonster)
		{
			TempleMajorKilledMask |= 2;
			TempleCardMainActive[1] = false;
		}
		else if (num == rule.TaigoMonster)
		{
			TempleMajorKilledMask |= 4;
			if (Floor == 0 && !TempleVeroroStartedAt.HasValue)
			{
				TempleVeroroStartedAt = now;
			}
		}
		else if (num == rule.OstryMonster)
		{
			TempleMajorKilledMask |= 8;
			if (Floor == 0 && !TempleVeroroStartedAt.HasValue)
			{
				TempleVeroroStartedAt = now;
			}
		}
		else if (num == rule.VeroroMonster)
		{
			TempleMajorKilledMask |= 16;
			TempleVeroroState = 2u;
		}
		else if (num == rule.CenirMonster)
		{
			TempleMajorKilledMask |= 32;
			TempleCardMainActive[2] = false;
		}
		else if (num == rule.VissimaBoss)
		{
			TempleMajorKilledMask |= 64;
		}
		if (Floor == 0 && num == rule.CamirakMonster)
		{
			Floor = 1;
			Room = 0;
			deaths.Clear();
			templeSpawnedGroups.Clear();
			TempleVeroroState = 1u;
			TempleVeroroStartedAt = null;
			ResetLifeForNewScene();
			Attempt++;
			transitionedPhase = true;
		}
	}

	private bool IsTempleVoteGroupActiveAt(PvfTempleOfDeathCatalog rule, int x, int y, uint passiveObjectId)
	{
		if (!rule.InteractiveTypeByPassiveObject.TryGetValue(passiveObjectId, out var value))
		{
			return false;
		}
		if (Floor == 0)
		{
			PvfTempleOfDeathCatalog.Phase0MazeCoords phase0MazeCoords = rule.Phase1CoordsFor(MazeIndex);
			switch (value)
			{
			case 27:
				if (x == phase0MazeCoords.Taigo.X && y == phase0MazeCoords.Taigo.Y)
				{
					return (TempleMajorKilledMask & 4) == 0;
				}
				return false;
			case 28:
				if (x == phase0MazeCoords.Ostry.X && y == phase0MazeCoords.Ostry.Y)
				{
					return (TempleMajorKilledMask & 8) == 0;
				}
				return false;
			default:
				return false;
			}
		}
		if (Floor == 1)
		{
			switch (value)
			{
			case 29:
				if (x == TempleVeroroPos.X && y == TempleVeroroPos.Y)
				{
					return TempleVeroroState == 1;
				}
				return false;
			case 30:
				if (x == TempleCenirPos.X && y == TempleCenirPos.Y)
				{
					return (TempleMajorKilledMask & 0x20) == 0;
				}
				return false;
			default:
				return false;
			}
		}
		return false;
	}

	public bool SpawnTempleMonsterGroup(long character, long connection, long attempt, uint mapId, int groupIndex, int x, int y, DateTimeOffset now, out BakalBattleCn115.Monster[] spawned)
	{
		spawned = Array.Empty<BakalBattleCn115.Monster>();
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt || Floor >= 2 || templeCatalog == null)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		int roomIdx = FindTempleRoomIndex(mapId, x, y);
		if (roomIdx < 0)
		{
			return false;
		}
		QuestTempleSummonGroup questTempleSummonGroup = profile.Rooms[roomIdx].TempleSummonGroups.FirstOrDefault((QuestTempleSummonGroup g) => g.GroupIndex == groupIndex);
		if (questTempleSummonGroup == null || questTempleSummonGroup.Monsters.Length == 0)
		{
			return false;
		}
		return SpawnTempleGroupCore(roomIdx, x, y, questTempleSummonGroup, out spawned);
	}

	public bool SpawnTempleVoteMonsterGroup(long attempt, uint mapId, int groupIndex, int voteId, int x, int y, DateTimeOffset now, out BakalBattleCn115.Monster[] spawned)
	{
		spawned = Array.Empty<BakalBattleCn115.Monster>();
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt || Floor >= 2 || templeCatalog == null)
		{
			return false;
		}
		int roomIdx = FindTempleRoomIndex(mapId, x, y);
		if (roomIdx < 0)
		{
			return false;
		}
		QuestTempleSummonGroup[] groups = profile.Rooms[roomIdx].TempleSummonGroups;
		QuestTempleSummonGroup? questTempleSummonGroup = groups.FirstOrDefault((QuestTempleSummonGroup g) => g.IsVoteObject && g.GroupIndex == groupIndex);
		if (questTempleSummonGroup == null)
		{
			int expectedType = voteId switch
			{
				1 => PvfTempleOfDeathCatalog.TypeTaigo,
				2 => PvfTempleOfDeathCatalog.TypeOstry,
				3 => PvfTempleOfDeathCatalog.TypeVeroro,
				4 => PvfTempleOfDeathCatalog.TypeCenir,
				_ => 0,
			};
			if (expectedType > 0)
			{
				questTempleSummonGroup = groups.FirstOrDefault((QuestTempleSummonGroup g) => g.IsVoteObject && templeCatalog.InteractiveTypeByPassiveObject.TryGetValue(g.PassiveObjectId, out int t) && t == expectedType);
			}
		}
		questTempleSummonGroup ??= groups.FirstOrDefault((QuestTempleSummonGroup g) => g.IsVoteObject && IsTempleVoteGroupActiveAt(templeCatalog, x, y, g.PassiveObjectId));
		if (questTempleSummonGroup == null || questTempleSummonGroup.Monsters.Length == 0)
		{
			return false;
		}
		return SpawnTempleGroupCore(roomIdx, x, y, questTempleSummonGroup, out spawned);
	}

	private int FindTempleRoomIndex(uint mapId, int x, int y)
	{
		int roomIdx = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y && (mapId == 0 || r.Map.MapId == mapId));
		if (roomIdx < 0)
		{
			roomIdx = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		}
		return roomIdx;
	}

	private bool SpawnTempleGroupCore(int roomIdx, int x, int y, QuestTempleSummonGroup questTempleSummonGroup, out BakalBattleCn115.Monster[] spawned)
	{
		spawned = Array.Empty<BakalBattleCn115.Monster>();
		if (templeSpawnedGroups.Any((TempleSpawnedGroup g) => g.RoomIndex == roomIdx && g.GroupIndex == questTempleSummonGroup.GroupIndex))
		{
			return true;
		}
		PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = templeCatalog!;
		if (questTempleSummonGroup.IsVoteObject && !IsTempleVoteGroupActiveAt(pvfTempleOfDeathCatalog, x, y, questTempleSummonGroup.PassiveObjectId))
		{
			return false;
		}
		int num = Math.Max(ActorNext, Math.Max(ActorStart + 16, checked((int)members.Max((Member m) => m.Character) + 16)));
		if (num + questTempleSummonGroup.Monsters.Length >= 65535)
		{
			return false;
		}
		List<TempleDynamicActor> list = new List<TempleDynamicActor>(questTempleSummonGroup.Monsters.Length);
		List<BakalBattleCn115.Monster> list2 = new List<BakalBattleCn115.Monster>(questTempleSummonGroup.Monsters.Length);
		checked
		{
			byte level = (byte)Math.Clamp(pvfTempleOfDeathCatalog.SummonMonsterLevel, 1, 200);
			QuestTempleSummonMonster[] monsters = questTempleSummonGroup.Monsters;
			foreach (QuestTempleSummonMonster questTempleSummonMonster in monsters)
			{
				ushort num3 = (ushort)num++;
				byte rank = pvfTempleOfDeathCatalog.MonsterRankFor(questTempleSummonMonster.MonsterId);
				list.Add(new TempleDynamicActor(num3, questTempleSummonMonster.MonsterId, rank, Dead: false));
				byte[] array = new byte[8];
				BinaryPrimitives.WriteInt32LittleEndian(array, questTempleSummonGroup.GroupIndex);
				list2.Add(new BakalBattleCn115.Monster((sbyte)x, (sbyte)y, num3, questTempleSummonMonster.MonsterId, level, rank, questTempleSummonMonster.X, questTempleSummonMonster.Y)
				{
					NativeFlag = 0,
					NativeValue = 100,
					NativeTail = array
				});
			}
			ActorNext = num;
			templeSpawnedGroups.Add(new TempleSpawnedGroup(roomIdx, questTempleSummonGroup.GroupIndex, list.ToArray()));
			spawned = list2.ToArray();
			return true;
		}
	}

	public TempleDynamicActor? FindTempleDynamicActor(ushort actorId)
	{
		foreach (TempleSpawnedGroup templeSpawnedGroup in templeSpawnedGroups)
		{
			for (int i = 0; i < templeSpawnedGroup.Actors.Length; i++)
			{
				if (templeSpawnedGroup.Actors[i].ActorId == actorId)
				{
					return templeSpawnedGroup.Actors[i];
				}
			}
		}
		return null;
	}

	public bool KillTempleDynamic(long character, long connection, long attempt, ushort actorId, DateTimeOffset now, out uint monsterId, out bool isBoss, out bool transitionedPhase)
	{
		monsterId = 0u;
		isBoss = false;
		transitionedPhase = false;
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt || templeCatalog == null)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue) == null)
		{
			return false;
		}
		for (int num = 0; num < templeSpawnedGroups.Count; num++)
		{
			TempleSpawnedGroup templeSpawnedGroup = templeSpawnedGroups[num];
			for (int num2 = 0; num2 < templeSpawnedGroup.Actors.Length; num2++)
			{
				TempleDynamicActor templeDynamicActor = templeSpawnedGroup.Actors[num2];
				if (templeDynamicActor.ActorId == actorId)
				{
					if (templeDynamicActor.Dead)
					{
						return false;
					}
					TempleDynamicActor[] array = templeSpawnedGroup.Actors.ToArray();
					array[num2] = templeDynamicActor with
					{
						Dead = true
					};
					templeSpawnedGroups[num] = templeSpawnedGroup with
					{
						Actors = array
					};
					monsterId = templeDynamicActor.MonsterId;
					isBoss = templeDynamicActor.Rank == 3;
					ApplyTempleKillProgress(templeCatalog, templeDynamicActor.MonsterId, now, out transitionedPhase);
					uint canonical = templeCatalog.CanonicalMonster(templeDynamicActor.MonsterId);
					if (Floor == 2 && canonical == templeCatalog.VissimaBoss && isBoss)
					{
						State = RunState.Succeeded;
						SucceededAt = now;
						ReviveAllAfterClear();
					}
					return true;
				}
			}
		}
		return false;
	}

	public bool AdvanceTemplePhaseClear(long character, long connection, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt || Floor != 1)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue) == null)
		{
			return false;
		}
		Floor = 2;
		Room = 0;
		deaths.Clear();
		templeSpawnedGroups.Clear();
		ResetLifeForNewScene();
		Attempt++;
		return true;
	}

	public bool ActivateTempleSurvivalSupport(long character, long connection, long attempt, int interactiveObjType, Random random, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.TempleOfDeath || State != RunState.Fighting || attempt != Attempt || Floor != 1 || templeCatalog == null)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Dead) == null)
		{
			return false;
		}
		PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = templeCatalog;
		bool flag = false;
		for (int num = 0; num < templeNormalSupports.Count; num++)
		{
			if (templeNormalSupports[num].InteractiveType == interactiveObjType && templeNormalSupports[num].State == 1)
			{
				templeNormalSupports[num] = templeNormalSupports[num] with
				{
					State = 2
				};
				flag = true;
				break;
			}
		}
		if (!flag)
		{
			for (int num2 = 0; num2 < templeBonusSupports.Count; num2++)
			{
				TempleSupportSlot templeSupportSlot = templeBonusSupports[num2];
				if (templeSupportSlot.InteractiveType == interactiveObjType && templeSupportSlot.State == 1)
				{
					if (interactiveObjType >= 17 && interactiveObjType <= 22 && TempleVeroroState != 2)
					{
						return false;
					}
					bool flag2 = (uint)(interactiveObjType - 23) <= 1u;
					if (flag2 && (TempleMajorKilledMask & 0x20) == 0)
					{
						return false;
					}
					templeBonusSupports[num2] = templeSupportSlot with
					{
						State = 2
					};
					flag = true;
					break;
				}
			}
		}
		if (!flag)
		{
			return false;
		}
		TempleSurvivalCount++;
		switch (interactiveObjType)
		{
		case 5:
			AddTempleMorale(pvfTempleOfDeathCatalog, isLevel: true, 6);
			break;
		case 6:
			AddTempleMorale(pvfTempleOfDeathCatalog, isLevel: true, 9);
			break;
		case 10:
		case 11:
		case 12:
		case 13:
		case 14:
		case 15:
		case 17:
		case 18:
		case 19:
		case 20:
			AddTempleMorale(pvfTempleOfDeathCatalog, isLevel: true, 3);
			break;
		case 16:
		case 21:
			AddTempleMorale(pvfTempleOfDeathCatalog, isLevel: true, 3);
			CoinsLimit += 2;
			break;
		case 22:
			AddTempleMorale(pvfTempleOfDeathCatalog, isLevel: true, 5);
			break;
		case 23:
		{
			int current = TempleCardMainEffects[3];
			int[] array2 = ((pvfTempleOfDeathCatalog.CardEffectPools.Length >= 4 && pvfTempleOfDeathCatalog.CardEffectPools[3].Length != 0) ? pvfTempleOfDeathCatalog.CardEffectPools[3] : new int[4] { 9, 10, 11, 12 });
			int[] array3 = array2.Where((int e) => e != current).ToArray();
			TempleCardMainEffects[3] = ((array3.Length != 0) ? array3[random.Next(array3.Length)] : array2[0]);
			TempleCardMainActive[3] = true;
			TempleCardAction = 2;
			break;
		}
		case 24:
		{
			int[] array = ((pvfTempleOfDeathCatalog.VissimaSubEffectPool.Length != 0) ? pvfTempleOfDeathCatalog.VissimaSubEffectPool : new int[3] { 13, 14, 15 });
			TempleCardSubEffects[3] = array[random.Next(array.Length)];
			TempleCardSubActive[3] = true;
			TempleCardAction = 1;
			break;
		}
		}
		return true;
	}

	public byte[] EncodeTempleObjectInfo()
	{
		PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = templeCatalog;
		List<Conquest115Cn115.TempleOfDeathObjectSlot> list = new List<Conquest115Cn115.TempleOfDeathObjectSlot>(5);
		List<Conquest115Cn115.TempleOfDeathObjectSlot> list2 = new List<Conquest115Cn115.TempleOfDeathObjectSlot>(3);
		List<Conquest115Cn115.TempleOfDeathObjectSlot> list3 = new List<Conquest115Cn115.TempleOfDeathObjectSlot>(2);
		if (Floor == 0)
		{
			PvfTempleOfDeathCatalog.Phase0MazeCoords phase0MazeCoords = pvfTempleOfDeathCatalog.Phase1CoordsFor(MazeIndex);
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(phase0MazeCoords.Taigo.X, phase0MazeCoords.Taigo.Y, 27, ((TempleMajorKilledMask & 4) == 0) ? 1 : 3));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(phase0MazeCoords.Ostry.X, phase0MazeCoords.Ostry.Y, 28, ((TempleMajorKilledMask & 8) == 0) ? 1 : 3));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(4, 1, 25, ((TempleMajorKilledMask & 1) == 0) ? 1 : 3));
		}
		else if (Floor == 1)
		{
			int state = ((TempleVeroroState == 2) ? 3 : ((TempleVeroroState == 1) ? 1 : 0));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(TempleVeroroPos.X, TempleVeroroPos.Y, 29, state));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(TempleCenirPos.X, TempleCenirPos.Y, 30, ((TempleMajorKilledMask & 0x20) == 0) ? 1 : 3));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(TempleMoveDungeonPos.X, TempleMoveDungeonPos.Y, 31, 1));
			list.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(0, 1, 26, ((TempleMajorKilledMask & 2) == 0) ? 1 : 3));
			foreach (TempleSupportSlot templeNormalSupport in templeNormalSupports)
			{
				list2.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(templeNormalSupport.X, templeNormalSupport.Y, templeNormalSupport.InteractiveType, templeNormalSupport.State));
			}
			foreach (TempleSupportSlot templeBonusSupport in templeBonusSupports)
			{
				list3.Add(new Conquest115Cn115.TempleOfDeathObjectSlot(templeBonusSupport.X, templeBonusSupport.Y, templeBonusSupport.InteractiveType, templeBonusSupport.State));
			}
		}
		return Conquest115Cn115.EncodeTempleOfDeathObjectInfo(list, list2, list3);
	}

	public byte[] EncodeTempleCardInfo()
	{
		return Conquest115Cn115.EncodeTempleOfDeathCardInfo(new Conquest115Cn115.TempleOfDeathCardSnapshot(TempleCardAction, TempleCardMainEffects, TempleCardMainActive, TempleCardSubEffects, TempleCardSubActive));
	}

	public (int X, int Y, byte[] Body)[] EncodeTempleMonsterGroups()
	{
		if (ContentKind != Kind.TempleOfDeath || Floor >= 2 || templeCatalog == null)
		{
			return Array.Empty<(int, int, byte[])>();
		}
		PvfTempleOfDeathCatalog rule = templeCatalog;
		List<(int, int, byte[])> list = new List<(int, int, byte[])>();
		for (int roomIdx = 0; roomIdx < profile.Rooms.Length; roomIdx++)
		{
			QuestAdventureRoom questAdventureRoom = profile.Rooms[roomIdx];
			if (questAdventureRoom.TempleSummonGroups.Length == 0)
			{
				continue;
			}
			int num = questAdventureRoom.Map.Prefix[0];
			int num2 = questAdventureRoom.Map.Prefix[1];
			List<Conquest115Cn115.TempleOfDeathMonsterGroupEntry> list2 = new List<Conquest115Cn115.TempleOfDeathMonsterGroupEntry>(questAdventureRoom.TempleSummonGroups.Length);
			QuestTempleSummonGroup[] templeSummonGroups = questAdventureRoom.TempleSummonGroups;
			foreach (QuestTempleSummonGroup g in templeSummonGroups)
			{
				bool flag = templeSpawnedGroups.Any((TempleSpawnedGroup s) => s.RoomIndex == roomIdx && s.GroupIndex == g.GroupIndex);
				bool flag2 = g.IsVoteObject && !IsTempleVoteGroupActiveAt(rule, num, num2, g.PassiveObjectId);
				uint[] monsters = ((flag | flag2) ? Array.Empty<uint>() : g.Monsters.Select((QuestTempleSummonMonster m) => m.MonsterId).ToArray());
				list2.Add(new Conquest115Cn115.TempleOfDeathMonsterGroupEntry(g.GroupIndex, monsters));
			}
			list.Add((num, num2, Conquest115Cn115.EncodeTempleOfDeathMonsterGroup(num, num2, list2)));
		}
		return list.ToArray();
	}

	public BakalBattleCn115.Monster[] AliveTempleDynamicMonstersInRoom(int roomIdx)
	{
		if (ContentKind != Kind.TempleOfDeath || Floor >= 2 || templeCatalog == null || roomIdx < 0 || roomIdx >= profile.Rooms.Length)
		{
			return Array.Empty<BakalBattleCn115.Monster>();
		}
		QuestAdventureRoom questAdventureRoom = profile.Rooms[roomIdx];
		int num = questAdventureRoom.Map.Prefix[0];
		int num2 = questAdventureRoom.Map.Prefix[1];
		byte level = checked((byte)Math.Clamp(templeCatalog.SummonMonsterLevel, 1, 200));
		List<BakalBattleCn115.Monster> list = new List<BakalBattleCn115.Monster>();
		foreach (TempleSpawnedGroup grp in templeSpawnedGroups)
		{
			if (grp.RoomIndex != roomIdx)
			{
				continue;
			}
			QuestTempleSummonGroup questTempleSummonGroup = questAdventureRoom.TempleSummonGroups.FirstOrDefault((QuestTempleSummonGroup g) => g.GroupIndex == grp.GroupIndex);
			for (int num3 = 0; num3 < grp.Actors.Length; num3++)
			{
				TempleDynamicActor templeDynamicActor = grp.Actors[num3];
				if (!templeDynamicActor.Dead)
				{
					int spawnX = ((questTempleSummonGroup != null && num3 < questTempleSummonGroup.Monsters.Length) ? questTempleSummonGroup.Monsters[num3].X : 600);
					int spawnY = ((questTempleSummonGroup != null && num3 < questTempleSummonGroup.Monsters.Length) ? questTempleSummonGroup.Monsters[num3].Y : 350);
					byte[] array = new byte[8];
					BinaryPrimitives.WriteInt32LittleEndian(array, grp.GroupIndex);
					list.Add(checked(new BakalBattleCn115.Monster((sbyte)num, (sbyte)num2, templeDynamicActor.ActorId, templeDynamicActor.MonsterId, level, templeDynamicActor.Rank, spawnX, spawnY)
					{
						NativeFlag = 0,
						NativeValue = 100,
						NativeTail = array
					}));
				}
			}
		}
		return list.ToArray();
	}

	public byte[] EncodeTempleVeroroTime(DateTimeOffset now)
	{
		int elapsedSeconds = 0;
		if (Floor == 0 && TempleVeroroStartedAt.HasValue && templeCatalog != null)
		{
			elapsedSeconds = Math.Clamp((int)(now - TempleVeroroStartedAt.Value).TotalSeconds, 0, templeCatalog.Phase1LimitSeconds);
		}
		return Conquest115Cn115.EncodeTempleOfDeathVeroroTime(elapsedSeconds);
	}

	public bool RetryNightmareChallenge(long character, long connection, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.NightmareChallenge;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 2) <= 1u;
			flag = !flag2;
		}
		if (flag || character != Leader)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue))
		{
			return false;
		}
		State = RunState.Fighting;
		Room = 0;
		deaths.Clear();
		clearedCoords.Clear();
		NightmareChallengeDeaths = 0;
		NightmareClearTimeMs = 0;
		ReadyAt = now;
		Deadline = now.AddSeconds(nightmareCatalog.ChallengeTimeLimitSeconds);
		ResetLifeForNewScene();
		Attempt++;
		return true;
	}

	public bool SelectFinalTrialOption(long character, long connection, int group, int trialIndex, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.FinalTrial || State != RunState.Fighting || (Floor != 0 && Floor != ClearedFloors) || character != Leader)
		{
			return false;
		}
		if (!Owns(members.Single((Member m) => m.Character == character).Account, character, connection))
		{
			return false;
		}
		if (!(group switch
		{
			0 => trialIndex == NormalTrialIndex, 
			1 => trialIndex == SpecialTrialIndex, 
			_ => false, 
		}) || finalTrialCatalog.FindTrial(group, trialIndex) == null)
		{
			return false;
		}
		SelectedTrialGroup = group;
		SelectedTrialIndex = trialIndex;
		return true;
	}

	public bool EnterNextFinalTrialFloor(long character, long connection, DateTimeOffset now, Func<int, uint?, QuestAdventureProfile> buildFloor)
	{
		Advance(now);
		if (ContentKind != Kind.FinalTrial || State != RunState.Fighting || (Floor != 0 && Floor != ClearedFloors) || ClearedFloors >= 4 || character != Leader)
		{
			return false;
		}
		if (members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue) == null)
		{
			return false;
		}
		int selectedTrialGroup = SelectedTrialGroup;
		if ((uint)selectedTrialGroup > 1u)
		{
			SelectedTrialGroup = 0;
			SelectedTrialIndex = NormalTrialIndex;
		}
		PvfFinalTrialCatalog pvfFinalTrialCatalog = finalTrialCatalog;
		PvfFinalTrialCatalog.TrialOption trialOption = pvfFinalTrialCatalog.FindTrial(SelectedTrialGroup, SelectedTrialIndex) ?? pvfFinalTrialCatalog.NormalTrials[0];
		int num = ClearedFloors + 1;
		uint monsterId = pvfFinalTrialCatalog.BossForFloor(RotationIndex, num).MonsterId;
		profile = buildFloor(num, monsterId);
		Floor = num;
		Room = 0;
		deaths.Clear();
		if (CoinsRemaining < pvfFinalTrialCatalog.MinCoinLimit)
		{
			CoinsUsed = Math.Max(0, CoinsLimit - pvfFinalTrialCatalog.MinCoinLimit);
		}
		FloorDeadline = now.AddSeconds(trialOption.TimeoutSeconds);
		if (FloorDeadline > Deadline)
		{
			FloorDeadline = Deadline;
		}
		ResetLifeForNewScene();
		Attempt++;
		return true;
	}

	private void ReturnToFinalTrialLobby(Random random)
	{
		PvfFinalTrialCatalog pvfFinalTrialCatalog = finalTrialCatalog;
		Floor = 0;
		Room = 0;
		deaths.Clear();
		FloorDeadline = null;
		NormalTrialIndex = pvfFinalTrialCatalog.NormalTrials[0].Index;
		SpecialTrialIndex = pvfFinalTrialCatalog.RollSpecialTrial(random).Index;
		SelectedTrialGroup = 2;
		SelectedTrialIndex = -1;
		ResetLifeForNewScene();
		Attempt++;
	}

	public void AttachProfile(QuestAdventureProfile nextProfile)
	{
		profile = nextProfile;
		Room = Math.Clamp(Room, 0, Math.Max(0, profile.Rooms.Length - 1));
	}

	public bool Die(long character, long connection, long attempt, int lifeGeneration, ushort x, ushort y, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Fighting || attempt != Attempt)
		{
			return false;
		}
		int num = members.FindIndex((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue);
		if (num < 0 || members[num].Dead || lifeGeneration != members[num].LifeGeneration + 1)
		{
			return false;
		}
		members[num] = members[num] with
		{
			Dead = true,
			LifeGeneration = lifeGeneration,
			X = x,
			Y = y
		};
		if (ContentKind == Kind.NightmareChallenge)
		{
			NightmareChallengeDeaths++;
		}
		else if (ContentKind == Kind.EmberResistance && members.All((Member m) => m.Dead || m.Expired || m.Exited))
		{
			EmberFailReturnAt ??= now.AddSeconds(3);
		}
		else if (ContentKind == Kind.WorldBoss && members.All((Member m) => m.Dead || m.Expired || m.Exited))
		{
			WorldBossWipeDeadline ??= now.AddSeconds(10);
		}
		return true;
	}

	public bool Revive(long character, long connection, long attempt, int lifeGeneration, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Fighting || attempt != Attempt || CoinsRemaining <= 0)
		{
			return false;
		}
		int num = members.FindIndex((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue);
		if (num < 0 || !members[num].Dead || members[num].LifeGeneration != lifeGeneration)
		{
			return false;
		}
		CoinsUsed++;
		members[num] = members[num] with
		{
			Dead = false
		};
		if (ContentKind == Kind.WorldBoss)
		{
			WorldBossWipeDeadline = null;
			if (!profile.IsPractice && worldBossCatalog != null)
			{
				Deadline = Deadline.AddSeconds(-worldBossCatalog.CoinPenaltySeconds);
			}
		}
		else if (ContentKind == Kind.DreamTower && dreamTowerCatalog != null)
		{
			Deadline = Deadline.AddSeconds(-dreamTowerCatalog.FloorByLevel(DreamTowerFloor).CoinPenaltySeconds);
		}
		return true;
	}

	public bool Retreat(long character, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Fighting || character != Leader)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue))
		{
			return false;
		}
		State = RunState.Retreated;
		FloorDeadline = null;
		BossDeadline = null;
		if (ContentKind == Kind.FinalTrial)
		{
			Floor = 0;
			SelectedTrialGroup = 2;
			SelectedTrialIndex = -1;
		}
		else if (ContentKind == Kind.EmberResistance)
		{
			EmberAwaitingStageMove = false;
			EmberStageMoveDeadline = null;
			EmberCardSelectDeadline = null;
			EmberBonusClearedPendingCards = false;
		}
		ResetLifeForNewScene();
		return true;
	}

	public bool ResumeFromRetreat(long character, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Retreated || character != Leader)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue))
		{
			return false;
		}
		State = RunState.Fighting;
		Attempt++;
		if (ContentKind == Kind.ApostateCastle)
		{
			int val = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == apostateCatalog.Phase0Start.X && r.Map.Prefix[1] == apostateCatalog.Phase0Start.Y);
			if (ReachedApostatePhase1 || clearedCoords.Any((Coord coord) => coord.X >= apostateCatalog.Phase1Start.X))
			{
				int num = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == apostateCatalog.Phase1Start.X && r.Map.Prefix[1] == apostateCatalog.Phase1Start.Y);
				if (num >= 0)
				{
					val = num;
				}
			}
			Room = Math.Max(0, val);
			if (CoinsRemaining < apostateCatalog.CoinCorrectionCount)
			{
				CoinsUsed = Math.Max(0, CoinsLimit - apostateCatalog.CoinCorrectionCount);
			}
		}
		else if (ContentKind == Kind.AzureMain)
		{
			PvfAzureMainCatalog pvfAzureMainCatalog = azureCatalog;
			PvfAzureMainCatalog.Position targetPos = ((ReachedAzurePhase1 && pvfAzureMainCatalog.Grids.Length > 1) ? pvfAzureMainCatalog.Grids[1].Start : pvfAzureMainCatalog.Grids[0].Start);
			int val2 = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == targetPos.X && r.Map.Prefix[1] == targetPos.Y);
			Room = Math.Max(0, val2);
		}
		else if (ContentKind == Kind.ZodiacLibrary)
		{
			PvfZodiacLibraryCatalog pvfZodiacLibraryCatalog = zodiacCatalog;
			PvfZodiacLibraryCatalog.Position targetPos2 = pvfZodiacLibraryCatalog.SavePointPosition(ZodiacSavePoint);
			int val3 = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == targetPos2.X && r.Map.Prefix[1] == targetPos2.Y);
			Room = Math.Max(0, val3);
			BossDeadline = null;
			zodiacDynamicActors.Clear();
			if (CoinsRemaining < pvfZodiacLibraryCatalog.CoinCorrectionCount)
			{
				CoinsUsed = Math.Max(0, CoinsLimit - pvfZodiacLibraryCatalog.CoinCorrectionCount);
			}
		}
		else if (ContentKind == Kind.MoonLake)
		{
			PvfMoonLakeCatalog pvfMoonLakeCatalog = moonLakeCatalog;
			Room = 0;
			if (CoinsRemaining < pvfMoonLakeCatalog.CoinCorrectionCount)
			{
				CoinsUsed = Math.Max(0, CoinsLimit - pvfMoonLakeCatalog.CoinCorrectionCount);
			}
		}
		else if (ContentKind == Kind.TempleOfDeath)
		{
			PvfTempleOfDeathCatalog pvfTempleOfDeathCatalog = templeCatalog;
			Room = 0;
			if (CoinsRemaining < pvfTempleOfDeathCatalog.CoinCorrectionCount)
			{
				CoinsUsed = Math.Max(0, CoinsLimit - pvfTempleOfDeathCatalog.CoinCorrectionCount);
			}
		}
		else if (ContentKind == Kind.FinalTrial && finalTrialCatalog != null)
		{
			Floor = 0;
			Room = 0;
			deaths.Clear();
			if (CoinsRemaining < finalTrialCatalog.MinCoinLimit)
			{
				CoinsUsed = Math.Max(0, CoinsLimit - finalTrialCatalog.MinCoinLimit);
			}
		}
		else
		{
			Room = 0;
			deaths.Clear();
			if (ContentKind == Kind.EmberResistance)
			{
				EmberAwaitingStageMove = false;
				EmberStageMoveDeadline = null;
				EmberBonusClearedPendingCards = false;
				if (HasAnyPendingEmberCandidates())
				{
					EmberCardSelectDeadline = now.AddSeconds(emberCatalog?.CardSelectSeconds ?? 35);
					EmberCardUiCommand = 3;
				}
			}
		}
		ResetLifeForNewScene();
		return true;
	}

	public bool Abandon(long character, long connection, DateTimeOffset now, bool allowDisconnected = false)
	{
		Advance(now);
		RunState state = State;
		if ((uint)(state - 4) <= 3u)
		{
			return false;
		}
		if (character != Leader)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.Exited && (allowDisconnected || !m.DisconnectedAt.HasValue)))
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool EnterRewarding(DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Succeeded)
		{
			return false;
		}
		State = RunState.Rewarding;
		return true;
	}

	public bool FreezeRewards(IReadOnlyList<RewardBundle> bundles)
	{
		bool flag = rewards != null;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 4) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		rewards = bundles.Select(CloneBundle).ToArray();
		return true;
	}

	public bool MarkClaimed(long character)
	{
		bool flag = rewards == null;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 4) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		int num = members.FindIndex((Member m) => m.Character == character);
		if (num < 0 || members[num].Claimed)
		{
			return false;
		}
		members[num] = members[num] with
		{
			Claimed = true
		};
		return true;
	}

	public bool MarkExited(long character)
	{
		int num = members.FindIndex((Member m) => m.Character == character);
		if (num < 0 || members[num].Exited)
		{
			return false;
		}
		members[num] = members[num] with
		{
			Exited = true
		};
		return true;
	}

	public byte[] EncodeInfo(DateTimeOffset now)
	{
		RunState state;
		bool flag;
		if (ContentKind == Kind.ApostateCastle)
		{
			state = State;
			flag = (uint)(state - 1) <= 2u;
			int remainingSeconds = (flag ? Math.Max(0, (int)Math.Ceiling((Deadline - now).TotalSeconds)) : 0);
			return Conquest115Cn115.EncodeApostateInfo(checked(new Conquest115Cn115.ApostateSnapshot(WirePhase, WireOutcome, remainingSeconds, (ushort)CoinsRemaining, (ushort)CoinsUsed, KeyGauge, BuffPattern, HiddenNamedAlive, clearedCoords.Select((Coord c) => new Conquest115Cn115.RoomCoord(c.X, c.Y)).ToArray())));
		}
		if (ContentKind == Kind.AzureMain)
		{
			state = State;
			flag = (uint)(state - 1) <= 2u;
			uint seconds = (flag ? ((uint)Math.Max(0, (int)Math.Ceiling((Deadline - now).TotalSeconds))) : 0u);
			return AzureMainCn115.EncodeInfo(checked(new AzureMainCn115.Snapshot((uint)WirePhase, (uint)WireOutcome, seconds, KrakenValue, (short)CoinsUsed, (uint)CoinsRemaining, clearedCoords.Select((Coord c) => new AzureMainCn115.Room(c.X, c.Y)).ToArray(), AzureMainCn115.NativeFields.ConstructorDefaults)));
		}
		PvfZodiacLibraryCatalog pvfZodiacLibraryCatalog;
		int remainingSeconds2;
		int num;
		if (ContentKind == Kind.ZodiacLibrary)
		{
			pvfZodiacLibraryCatalog = zodiacCatalog;
			state = State;
			flag = (uint)(state - 1) <= 2u;
			remainingSeconds2 = (flag ? Math.Max(0, (int)Math.Ceiling((Deadline - now).TotalSeconds)) : 0);
			if (State == RunState.Fighting)
			{
				DateTimeOffset? bossDeadline = BossDeadline;
				if (bossDeadline.HasValue)
				{
					num = (int)checked((uint)Math.Max(0L, bossDeadline.GetValueOrDefault().ToUnixTimeSeconds()));
					goto IL_01e2;
				}
			}
			num = 0;
			goto IL_01e2;
		}
		if (ContentKind == Kind.MoonLake)
		{
			PvfMoonLakeCatalog pvfMoonLakeCatalog = moonLakeCatalog;
			state = State;
			flag = (uint)(state - 1) <= 2u;
			long deadlineEpochSeconds = (flag ? Deadline.ToUnixTimeSeconds() : 0);
			Conquest115Cn115.RoomCoord gatekeeperPos = ((Floor == 0) ? new Conquest115Cn115.RoomCoord(0, 4) : new Conquest115Cn115.RoomCoord(-1, -1));
			PvfMoonLakeCatalog.Position moonLakeZermioPosition = MoonLakeZermioPosition;
			Conquest115Cn115.RoomCoord zermioPos = (((object)moonLakeZermioPosition != null) ? new Conquest115Cn115.RoomCoord(moonLakeZermioPosition.X, moonLakeZermioPosition.Y) : new Conquest115Cn115.RoomCoord(-1, -1));
			return Conquest115Cn115.EncodeMoonLakeInfo(checked(new Conquest115Cn115.MoonLakeSnapshot(WirePhase, WireOutcome, deadlineEpochSeconds, (byte)Math.Clamp(CoinsUsed, 0, 255), (uint)Floor, gatekeeperPos, new _003C_003Ez__ReadOnlyArray<Conquest115Cn115.MoonLakeNamedState>(new Conquest115Cn115.MoonLakeNamedState[4]
			{
				NamedSlot(pvfMoonLakeCatalog.ForestNamed, 1),
				NamedSlot(pvfMoonLakeCatalog.LakeNamed, 2),
				NamedSlot(pvfMoonLakeCatalog.CampNamed, 4),
				NamedSlot(pvfMoonLakeCatalog.DoorKeeperNamed, 8)
			}), zermioPos, MoonLakeZermioKilled, MoonLakeZermioHp, MoonLakeTroopScore, MoonLakeFeverScore)));
		}
		if (ContentKind == Kind.TempleOfDeath)
		{
			state = State;
			flag = (uint)(state - 1) <= 2u;
			uint deadlineEpochSeconds2;
			uint subTimerDeadlineEpoch;
			byte[] array;
			checked
			{
				deadlineEpochSeconds2 = (flag ? ((uint)Math.Max(0L, Deadline.ToUnixTimeSeconds())) : 0u);
				subTimerDeadlineEpoch = ((State == RunState.Fighting && Floor == 0 && TempleVeroroStartedAt.HasValue && templeCatalog != null) ? ((uint)Math.Max(0L, TempleVeroroStartedAt.Value.AddSeconds(templeCatalog.Phase1LimitSeconds).ToUnixTimeSeconds())) : 0u);
				array = new byte[7];
			}
			for (int num2 = 0; num2 < 7; num2++)
			{
				array[num2] = (((TempleMajorKilledMask & (1 << num2)) != 0) ? ((byte)1) : ((byte)0));
			}
			uint veroroState = (((TempleMajorKilledMask & 0x10) != 0) ? 2u : ((Floor >= 1) ? TempleVeroroState : 0u));
			flag = Floor > 0;
			if (!flag)
			{
				state = State;
				bool flag2 = (uint)(state - 4) <= 1u;
				flag = flag2;
			}
			uint stage0State = (flag ? 3u : ((State == RunState.Fighting) ? 1u : 0u));
			flag = Floor > 1;
			if (!flag)
			{
				state = State;
				bool flag2 = (uint)(state - 4) <= 1u;
				flag = flag2;
			}
			uint stage1State = (flag ? 3u : ((Floor == 1 && State == RunState.Fighting) ? 1u : 0u));
			state = State;
			flag = (uint)(state - 4) <= 1u;
			uint stage2State = (flag ? 3u : ((Floor == 2 && State == RunState.Fighting) ? 1u : 0u));
			return Conquest115Cn115.EncodeTempleOfDeathInfo(checked(new Conquest115Cn115.TempleOfDeathSnapshot(WirePhase, WireOutcome, (uint)Floor, deadlineEpochSeconds2, subTimerDeadlineEpoch, veroroState, array, (short)CoinsLimit, (short)CoinsUsed, 5, (uint)Math.Max(1, TempleMoraleLevel), (uint)Math.Max(0, TempleMoraleExp), stage0State, stage1State, stage2State)));
		}
		if (ContentKind == Kind.NightmareWeekly)
		{
			state = State;
			flag = (uint)(state - 1) <= 2u;
			int remainingTimeMs = (flag ? Math.Max(0, (int)(Deadline - now).TotalMilliseconds) : NightmareClearTimeMs);
			return Conquest115Cn115.EncodeNightmareWeeklyState(checked(new Conquest115Cn115.NightmareWeeklyStateSnapshot(WirePhase, (uint)WireOutcome, remainingTimeMs, (uint)CoinsRemaining, (uint)CoinsLimit)));
		}
		if (ContentKind == Kind.NightmareChallenge)
		{
			state = State;
			flag = (uint)(state - 1) <= 2u;
			int remainingTimeMs2 = (flag ? Math.Max(0, (int)(Deadline - now).TotalMilliseconds) : NightmareClearTimeMs);
			int diePenaltyTotal = NightmareChallengeDeaths * (nightmareCatalog?.ActionPointDiePenalty ?? (-50000));
			return Conquest115Cn115.EncodeNightmareChallengeState(new Conquest115Cn115.NightmareChallengeStateSnapshot(WirePhase, checked((uint)WireOutcome), remainingTimeMs2, diePenaltyTotal));
		}
		if (ContentKind == Kind.EmberResistance)
		{
			short[,] array2 = new short[4, 6];
			for (int num3 = 0; num3 < 4; num3++)
			{
				for (int num4 = 0; num4 < 6; num4++)
				{
					array2[num3, num4] = EmberSelectedCards[num3 * 6 + num4];
				}
				if (EmberBonusDungeonId == 0)
				{
					array2[num3, 4] = array2[num3, 3];
				}
			}
			short[,] array3 = new short[4, 3];
			for (int num5 = 0; num5 < 4; num5++)
			{
				for (int num6 = 0; num6 < 3; num6++)
				{
					array3[num5, num6] = EmberCandidateCards[num5 * 3 + num6];
				}
			}
			return Conquest115Cn115.EncodeEmberState(new Conquest115Cn115.EmberStateSnapshot(WirePhase, checked((uint)WireOutcome), EmberRouteDungeons, EmberBonusDungeonId, Floor, array2, array3, EmberCardUiCommand));
		}
		if (ContentKind == Kind.WorldBoss)
		{
			long num7;
			if (State == RunState.Fighting)
			{
				num7 = Math.Max(0L, (long)(now - ReadyAt).TotalSeconds);
			}
			else
			{
				state = State;
				flag = (uint)(state - 4) <= 1u;
				num7 = (flag ? WorldBossElapsedSeconds : (-1));
			}
			long elapsedSeconds = num7;
			return Conquest115Cn115.EncodeWorldBossState(checked(new Conquest115Cn115.WorldBossStateSnapshot((uint)WirePhase, (uint)WireOutcome, elapsedSeconds, (uint)CoinsUsed)));
		}
		if (ContentKind == Kind.DreamTower)
		{
			long num7;
			if (State == RunState.Fighting)
			{
				num7 = Math.Max(0L, (long)(now - ReadyAt).TotalSeconds);
			}
			else
			{
				state = State;
				flag = (uint)(state - 4) <= 1u;
				num7 = (flag ? DreamTowerElapsedSeconds : (-1));
			}
			long elapsedSeconds2 = num7;
			return Conquest115Cn115.EncodeDreamTowerState(checked(new Conquest115Cn115.DreamTowerStateSnapshot(WirePhase, (uint)WireOutcome, (State == RunState.Fighting) ? ((byte)1) : ((byte)0), elapsedSeconds2, (uint)CoinsUsed)));
		}
		state = State;
		flag = (uint)(state - 1) <= 2u;
		long deadlineEpochSeconds3 = (flag ? ((Floor > 0 && FloorDeadline.HasValue) ? FloorDeadline.Value : Deadline).ToUnixTimeSeconds() : 0);
		return Conquest115Cn115.EncodeFinalTrialInfo(new Conquest115Cn115.FinalTrialSnapshot(WirePhase, WireOutcome, deadlineEpochSeconds3, CoinsRemaining, ClearedFloors, RotationIndex, NormalTrialIndex, SpecialTrialIndex, SelectedTrialGroup, SelectedTrialIndex));
		IL_01e2:
		uint bossDeadlineEpoch = (uint)num;
		uint namedKillBuff = ((pvfZodiacLibraryCatalog.NamedKillBuffs.Length != 0) ? pvfZodiacLibraryCatalog.NamedKillBuffs[0] : 0u);
		uint namedKillBuff2 = ((pvfZodiacLibraryCatalog.NamedKillBuffs.Length > 1) ? pvfZodiacLibraryCatalog.NamedKillBuffs[1] : 0u);
		bool named0Killed = ZodiacNamedAlive.Length != 0 && !ZodiacNamedAlive[0];
		bool named1Killed = ZodiacNamedAlive.Length > 1 && !ZodiacNamedAlive[1];
		bool named2Killed = ZodiacNamedAlive.Length > 2 && !ZodiacNamedAlive[2];
		bool optionalNamedAliveForTimer = !named1Killed || !named2Killed;
		uint bossTimeAttackSeconds = (State == RunState.Fighting && BossDeadline.HasValue)
			? checked((uint)Math.Max(0, (int)Math.Ceiling((BossDeadline.Value - now).TotalSeconds)))
			: ((State == RunState.Fighting && optionalNamedAliveForTimer && !ZodiacBossTimeAttackFailed)
				? checked((uint)pvfZodiacLibraryCatalog.BossLimitTimeSeconds)
				: 0u);
		uint timeAttackFailAlert = ((ZodiacBossTimeAttackFailed && optionalNamedAliveForTimer) ? 1u : 0u);
		return Conquest115Cn115.EncodeZodiacLibraryInfo(new Conquest115Cn115.ZodiacLibrarySnapshot(WirePhase, WireOutcome, remainingSeconds2, CoinsRemaining, CoinsUsed, bossDeadlineEpoch, ZodiacSavePoint, ZodiacMemoryBuff0, ZodiacMemoryBuff1, namedKillBuff, namedKillBuff2, (ZodiacMemoryBuffMask & 1) != 0, (ZodiacMemoryBuffMask & 2) != 0, named1Killed, named2Killed, (ZodiacNamedMonsters.Length != 0) ? ZodiacNamedMonsters[0] : 0u, (ZodiacNamedMonsters.Length > 1) ? ZodiacNamedMonsters[1] : 0u, (ZodiacNamedMonsters.Length > 2) ? ZodiacNamedMonsters[2] : 0u, named0Killed, named1Killed, named2Killed, ZodiacCrossRoad1, ZodiacCrossRoad2, (byte)(ZodiacBossTimeAttackFailed ? 1 : 0), bossTimeAttackSeconds, timeAttackFailAlert));
		Conquest115Cn115.MoonLakeNamedState NamedSlot(uint monsterId, byte bit)
		{
			sbyte state2 = (sbyte)(((MoonLakeNamedKilledMask & bit) == 0) ? (-1) : 0);
			if (Floor == 0)
			{
				QuestAdventureRoom questAdventureRoom = profile.Rooms.FirstOrDefault((QuestAdventureRoom r) => r.Map.Records.Any((byte[] rec) => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == monsterId));
				if (questAdventureRoom != null)
				{
					return new Conquest115Cn115.MoonLakeNamedState(questAdventureRoom.Map.Prefix[0], questAdventureRoom.Map.Prefix[1], state2);
				}
			}
			return new Conquest115Cn115.MoonLakeNamedState(-1, -1, state2);
		}
	}

	public byte[] EncodeNightmareChallengeScore()
	{
		PvfNightmareCatalog pvfNightmareCatalog = nightmareCatalog;
		RunState state = State;
		bool flag = (uint)(state - 4) <= 1u;
		bool flag2 = flag;
		int killScore = (flag2 ? pvfNightmareCatalog.ActionPointKillMonster : 0);
		int timePenalty = (flag2 ? (NightmareClearTimeMs / 1000 * pvfNightmareCatalog.ActionPointTimePenalty) : 0);
		int diePenalty = NightmareChallengeDeaths * pvfNightmareCatalog.ActionPointDiePenalty;
		return Conquest115Cn115.EncodeNightmareChallengeScore(new Conquest115Cn115.NightmareChallengeScoreSnapshot(checked((uint)RotationIndex), killScore, timePenalty, 0, 0, diePenalty));
	}

	public bool CommitEmberStageMove(long character, long connection, int targetDungeonId, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.EmberResistance
			|| State != RunState.Fighting
			|| Floor <= 0
			|| character != Leader
			|| targetDungeonId <= 0
			|| targetDungeonId != EmberPendingTargetDungeonId)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		if (!EmberAwaitingStageMove)
		{
			return true;
		}
		CommitEmberStageMoveInternal(now);
		return true;
	}

	private void BeginEmberStageTransition(Random random, DateTimeOffset now)
	{
		Floor++;
		RollEmberCandidatesForAll(random);
		EmberCardUiCommand = 3;
		EmberAwaitingStageMove = true;
		EmberStageMoveDeadline = now.AddSeconds(10.0);
		ReviveAllAfterClear();
	}

	private void CommitEmberStageMoveInternal(DateTimeOffset now)
	{
		EmberAwaitingStageMove = false;
		EmberStageMoveDeadline = null;
		EmberCardSelectDeadline = HasAnyPendingEmberCandidates()
			? now.AddSeconds(emberCatalog?.CardSelectSeconds ?? 35)
			: null;
		Room = 0;
		deaths.Clear();
		ResetLifeForNewScene();
		Attempt++;
	}

	private bool HasPendingEmberCandidatesForSeat(int seat)
	{
		if (seat < 0 || seat >= 4)
		{
			return false;
		}
		for (int i = 0; i < 3; i++)
		{
			if (EmberCandidateCards[seat * 3 + i] >= 0)
			{
				return true;
			}
		}
		return false;
	}

	private bool HasAnyPendingEmberCandidates()
	{
		foreach (Member member in members)
		{
			if (!member.Expired && !member.Exited && HasPendingEmberCandidatesForSeat(member.Seat))
			{
				return true;
			}
		}
		return false;
	}

	private bool AutoSelectPendingEmberCards()
	{
		bool changed = false;
		int slot = Math.Clamp(Floor, 0, 5);
		foreach (Member member in members)
		{
			if (member.Expired || member.Exited || member.Seat >= 4)
			{
				continue;
			}
			int seat = member.Seat;
			short picked = -1;
			for (int k = 0; k < 3; k++)
			{
				short cand = EmberCandidateCards[seat * 3 + k];
				if (cand >= 0 && picked < 0)
				{
					picked = cand;
				}
				EmberCandidateCards[seat * 3 + k] = -1;
			}
			if (picked >= 0)
			{
				EmberSelectedCards[seat * 6 + slot] = picked;
				changed = true;
			}
		}
		if (changed)
		{
			EmberCardUiCommand = 0;
		}
		return changed;
	}

	public bool ApplyEmberCardAction(long character, long connection, Conquest115Cn115.EmberCardRequest req, Random random, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.EmberResistance;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag || EmberAwaitingStageMove)
		{
			return false;
		}
		Member? member = members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited);
		if (member == null || member.Seat >= 4)
		{
			return false;
		}
		int seat = member.Seat;
		if (req.Action == 2)
		{
			EmberCardUiCommand = 0;
			if (HasAnyPendingEmberCandidates() && !EmberCardSelectDeadline.HasValue)
			{
				EmberCardSelectDeadline = now.AddSeconds(emberCatalog?.CardSelectSeconds ?? 35);
			}
			return true;
		}
		if (req.Action == 1)
		{
			if (!HasPendingEmberCandidatesForSeat(seat) || EmberRerollsUsed[seat] >= 1)
			{
				return false;
			}
			EmberRerollsUsed[seat]++;
			short[] alreadySelected = (from s in Enumerable.Range(0, 6)
				select EmberSelectedCards[seat * 6 + s] into v
				where v >= 0
				select v).ToArray();
			short[] avoid = new short[3]
			{
				EmberCandidateCards[seat * 3],
				EmberCandidateCards[seat * 3 + 1],
				EmberCandidateCards[seat * 3 + 2]
			};
			short[] array = emberCatalog.RollCandidateCards(random, alreadySelected, avoid);
			for (int num = 0; num < 3; num++)
			{
				EmberCandidateCards[seat * 3 + num] = array[num];
			}
			EmberCardUiCommand = 2;
			return true;
		}
		if (req.Action == 3)
		{
			if (!HasPendingEmberCandidatesForSeat(seat) || req.CardId < 0 || req.CardId > 32767)
			{
				return false;
			}
			short requestedCard = checked((short)req.CardId);
			bool validCandidate = (req.Slot < 3 && EmberCandidateCards[seat * 3 + req.Slot] == requestedCard)
				|| (req.Slot >= 3 && (EmberCandidateCards[seat * 3] == requestedCard || EmberCandidateCards[seat * 3 + 1] == requestedCard || EmberCandidateCards[seat * 3 + 2] == requestedCard));
			if (!validCandidate)
			{
				return false;
			}
			int num2 = Math.Clamp(Floor, 0, 5);
			EmberSelectedCards[seat * 6 + num2] = requestedCard;
			for (int num3 = 0; num3 < 3; num3++)
			{
				EmberCandidateCards[seat * 3 + num3] = -1;
			}
			EmberCardUiCommand = 0;
			if (!HasAnyPendingEmberCandidates())
			{
				EmberCardSelectDeadline = null;
				if (EmberBonusClearedPendingCards)
				{
					EmberBonusClearedPendingCards = false;
					BeginEmberStageTransition(random, now);
				}
			}
			return true;
		}
		return false;
	}

	public bool RecordEmberDamage(long character, long connection, long damageDiv1024, DateTimeOffset now)
	{
		Advance(now);
		if (ContentKind != Kind.EmberResistance || damageDiv1024 < 0)
		{
			return false;
		}
		Member? member = members.SingleOrDefault((Member m) => m.Character == character && m.Connection == connection && !m.Expired);
		if (member == null || member.Seat >= 4)
		{
			return false;
		}
		int seat = member.Seat;
		ulong num2 = checked((ulong)damageDiv1024);
		EmberDamageTotals[seat] = (((ulong)(-1L - (long)EmberDamageTotals[seat]) < num2) ? ulong.MaxValue : (EmberDamageTotals[seat] + num2));
		return true;
	}

	public byte[] EncodeEmberDamageMvp()
	{
		return Conquest115Cn115.EncodeEmberDamageMvp(EmberDamageTotals);
	}

	private ulong MaxWorldBossDamage()
	{
		ulong bossHp = (ulong)Math.Max(worldBossCatalog?.BossHp ?? 100000000000L, 1000000L);
		return (bossHp > (ulong)long.MaxValue / 1000uL) ? (ulong)long.MaxValue : (bossHp * 1000uL);
	}

	public bool RecordWorldBossDamage(long character, long connection, ulong currentDamage, ulong totalDamage, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.WorldBoss;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		ulong num = Math.Min(Math.Max(currentDamage, totalDamage), MaxWorldBossDamage());
		if (num > WorldBossDamage)
		{
			WorldBossDamage = num;
		}
		return true;
	}

	public bool SubmitWorldBossScore(long character, long connection, ulong score, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.WorldBoss;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag || !members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		ulong clampedScore = Math.Min(score, MaxWorldBossDamage());
		if (State == RunState.Fighting)
		{
			if (CurrentRoom.Map.MapId != profile.ClearMap || (!RoomCleared(Room) && (WorldBossDamage == 0 || now < ReadyAt.AddSeconds(1.0))))
			{
				return false;
			}
			if (clampedScore > WorldBossDamage)
			{
				WorldBossDamage = clampedScore;
			}
			State = RunState.Succeeded;
			SucceededAt = now;
			WorldBossElapsedSeconds = Math.Max(0, (int)(now - ReadyAt).TotalSeconds);
			ReviveAllAfterClear();
			return true;
		}
		if (clampedScore > WorldBossDamage)
		{
			WorldBossDamage = clampedScore;
		}
		return true;
	}

	public byte[] EncodeWorldBossResultUi()
	{
		return checked(Conquest115Cn115.EncodeWorldBossResultUi(WorldBossDamage, (uint)WorldBossDungeonId, (uint)Math.Max(0, WorldBossElapsedSeconds)));
	}

	public byte[] EncodeWorldBossRecord()
	{
		ulong num = Math.Max(WorldBossDamage, 100000uL);
		return Conquest115Cn115.EncodeWorldBossRecord(new Conquest115Cn115.WorldBossRecordSnapshot((WorldBossMode == 1) ? 1 : 0, num, num, Math.Min(14000000uL, num / 1000 + 100000), 1u, 1u, HasRecord: true, HasRankReward: true));
	}

	public bool RecordDreamTowerHp(long character, long connection, Conquest115Cn115.DreamTowerHpReport report, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.DreamTower;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (!members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired))
		{
			return false;
		}
		if (report.MaxHp <= 0)
		{
			return false;
		}
		long currentHp = Math.Clamp(report.CurrentHp, 0L, report.MaxHp);
		long dealtHp = report.MaxHp - currentHp;
		decimal bossPercent = (currentHp == 0L)
			? 100m
			: ((decimal)dealtHp * 100m / report.MaxHp);
		PvfDreamTowerCatalog.FloorInfo? floorInfo = dreamTowerCatalog?.FloorByLevel(DreamTowerFloor);
		int num2;
		if (floorInfo != null && floorInfo.BossMonsters.Length >= 2)
		{
			if (report.MonsterId == floorInfo.BossMonsters[1])
			{
				num2 = (currentHp == 0L)
					? 100
					: (int)Math.Floor(50m + bossPercent / 2m);
			}
			else
			{
				num2 = (currentHp == 0L)
					? 50
					: (int)Math.Floor(bossPercent / 2m);
			}
		}
		else
		{
			num2 = (currentHp == 0L)
				? 100
				: (int)Math.Floor(bossPercent);
		}
		if (num2 > DreamTowerProgressPercent)
		{
			DreamTowerProgressPercent = Math.Clamp(num2, 0, 100);
		}
		return true;
	}

	public bool SubmitDreamTowerScore(long character, long connection, ulong score, DateTimeOffset now)
	{
		Advance(now);
		bool flag = ContentKind != Kind.DreamTower;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag || !members.Any((Member m) => m.Character == character && m.Connection == connection && !m.Expired && !m.DisconnectedAt.HasValue && !m.Exited))
		{
			return false;
		}
		PvfDreamTowerCatalog.FloorInfo floorInfo = dreamTowerCatalog?.FloorByLevel(DreamTowerFloor);
		ulong floorScore = (ulong)Math.Max(floorInfo?.Score ?? 1000000L, 1000000L);
		ulong maxScore = (floorScore > (ulong)long.MaxValue / 2uL) ? (ulong)long.MaxValue : (floorScore * 2uL);
		if (score > maxScore)
		{
			return false;
		}
		if (State == RunState.Fighting)
		{
			if (CurrentRoom.Map.MapId != profile.ClearMap || (!RoomCleared(Room) && DreamTowerProgressPercent < 100))
			{
				return false;
			}
			if (score > DreamTowerScore)
			{
				DreamTowerScore = score;
			}
			if (DreamTowerScore < floorScore)
			{
				DreamTowerScore = floorScore;
			}
			DreamTowerProgressPercent = 100;
			DreamTowerElapsedSeconds = Math.Max(0, (int)(now - ReadyAt).TotalSeconds);
			State = RunState.Succeeded;
			SucceededAt = now;
			ReviveAllAfterClear();
			return true;
		}
		if (score > DreamTowerScore)
		{
			DreamTowerScore = score;
		}
		return true;
	}

	public byte[] EncodeDreamTowerMilestones()
	{
		return Conquest115Cn115.EncodeDreamTowerMilestones(DreamTowerUnlockedMilestones);
	}

	public byte[] EncodeDreamTowerResultUi()
	{
		return checked(Conquest115Cn115.EncodeDreamTowerResultUi(DreamTowerScore, (uint)DreamTowerFloor, (uint)Math.Max(0, DreamTowerElapsedSeconds)));
	}

	private void RollEmberCandidatesForAll(Random random)
	{
		PvfEmberResistanceCatalog pvfEmberResistanceCatalog = emberCatalog;
		Array.Fill(EmberCandidateCards, (short)(-1));
		Array.Clear(EmberRerollsUsed);
		foreach (Member member in members)
		{
			if (member.Expired || member.Exited || member.Seat >= 4)
			{
				continue;
			}
			int seat = member.Seat;
			short[] alreadySelected = (from s in Enumerable.Range(0, 6)
				select EmberSelectedCards[seat * 6 + s] into v
				where v >= 0
				select v).ToArray();
			short[] array = pvfEmberResistanceCatalog.RollCandidateCards(random, alreadySelected);
			for (int num = 0; num < 3; num++)
			{
				EmberCandidateCards[seat * 3 + num] = array[num];
			}
		}
	}

	private void ReviveAllAfterClear()
	{
		EmberFailReturnAt = null;
		WorldBossWipeDeadline = null;
		for (int i = 0; i < members.Count; i++)
		{
			if (members[i].Dead)
			{
				members[i] = members[i] with
				{
					Dead = false
				};
			}
		}
	}

	private void ResetLifeForNewScene()
	{
		for (int i = 0; i < members.Count; i++)
		{
			members[i] = members[i] with
			{
				Dead = false,
				LifeGeneration = 0,
				X = 0,
				Y = 0
			};
		}
	}

	private static RewardBundle CloneBundle(RewardBundle b)
	{
		return new RewardBundle(b.Character, b.Draws.Select((Cn115ContentRewards.Draw d) => d with { }).ToArray(), b.RewardConsumed);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Conquest 115 run: " + detail);
	}
}
