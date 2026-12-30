using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Conquest115Preparation(Cn115PartyDirectory parties, Conquest115RunStore runs, SqliteSpecialDungeonStore counters, PvfApostateCastleCatalog apostateRules, PvfFinalTrialCatalog finalTrialRules, Func<int, QuestAdventureProfile> apostateScene, Func<int, uint?, QuestAdventureProfile> finalTrialScene, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ContentRewards rewards, Cn115Fatigue fatigue, Func<DateTimeOffset, string> weekPeriod, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member, PvfLegionCatalog.Area recruiting)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public PvfLegionCatalog.Area Recruiting = recruiting;

		public LogicalSession.IdentityStamp Identity = member.Connection?.Session.ReadIdentity() ?? default(LogicalSession.IdentityStamp);

		public int Step;

		public bool SkipCampReturn;
	}

	internal sealed class TempleVoteState(InaeCn115.MapVote request, DateTimeOffset deadline, byte starter)
	{
		public readonly InaeCn115.MapVote Request = request;
		public readonly DateTimeOffset Deadline = deadline;
		public readonly Dictionary<byte, bool?> Choices = new();

		public bool SameStart(byte seat, InaeCn115.MapVote candidate, DateTimeOffset now) =>
			now < Deadline && starter == seat && Request.Body.AsSpan().SequenceEqual(candidate.Body);

		public bool TryCast(byte seat, bool agree, DateTimeOffset now)
		{
			if (now >= Deadline || !Choices.TryGetValue(seat, out bool? prior) || (prior.HasValue && prior != agree))
				return false;
			Choices[seat] = agree;
			return true;
		}
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	private readonly Dictionary<string, Conquest115Battle> battles = new Dictionary<string, Conquest115Battle>();

	private readonly Dictionary<(long Connection, long Character), Departure> departures = new Dictionary<(long, long), Departure>();

	private readonly Dictionary<(string Run, long Connection), byte[]> infoViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), byte[]> auxViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), byte[]> templeObjectViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), byte[]> templeCardViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Attempt, long Connection, int X, int Y), byte[]> templeGroupViews = new Dictionary<(string, long, long, int, int), byte[]>();

	private readonly Dictionary<(string Run, long Connection), byte[]> templeVeroroTimeViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<(string Run, long Connection), int> templeInfoWirePhases = new Dictionary<(string, long), int>();

	private readonly Dictionary<string, TempleVoteState> templeVotes = new Dictionary<string, TempleVoteState>();

	private readonly Dictionary<(string Run, long Connection), bool> challengeRetryUiViews = new Dictionary<(string, long), bool>();

	private readonly HashSet<(string Run, long Connection)> challengeResultSent = new HashSet<(string, long)>();

	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, int ChannelType, uint SlotOrDgn)> nightmareTownViews = new Dictionary<long, (LogicalSession.IdentityStamp, int, uint)>();

	private readonly Dictionary<long, LogicalSession.IdentityStamp> emberTownViews = new Dictionary<long, LogicalSession.IdentityStamp>();

	private readonly Dictionary<(string Run, long Connection), byte[]> emberDamageViews = new Dictionary<(string, long), byte[]>();

	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, int RotationNo, uint Mode)> worldBossTownViews = new Dictionary<long, (LogicalSession.IdentityStamp, int, uint)>();

	private readonly Dictionary<long, uint> worldBossSelectedModes = new Dictionary<long, uint>();

	private readonly HashSet<(string Run, long Connection)> worldBossResultSent = new HashSet<(string, long)>();

	private long worldBossTotalNormalDamage;

	private long worldBossTotalChallengeDamage;

	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, string Month, int ClearedMask)> dreamTowerTownViews = new Dictionary<long, (LogicalSession.IdentityStamp, string, int)>();

	private readonly HashSet<(string Run, long Connection)> dreamTowerResultSent = new HashSet<(string, long)>();

	private readonly Dictionary<(string Run, long Attempt, long Connection, long Character), DungeonCharacterLife> lifeViews = new Dictionary<(string, long, long, long), DungeonCharacterLife>();

	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, string Week, int Entries, int Rewards)> townCounterViews = new Dictionary<long, (LogicalSession.IdentityStamp, string, int, int)>();

	private readonly HashSet<(string Run, long Connection)> pendingQuests = new HashSet<(string, long)>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Cn115QuestAdventure? adventure;

	private Task? timerLoop;

	private bool recovered;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Random Random { get; set; } = System.Random.Shared;

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; set; }

	public Cn115ConquestEntrySync? ConquestEntries { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public PvfAzureMainCatalog? AzureRules { get; set; }

	public PvfConquest115DropPool? AzureDrops { get; set; }

	public Func<int, QuestAdventureProfile>? AzureScene { get; set; }

	public PvfSingleDungeonCatalog.Group? AzureBindingGroup { get; set; }

	public SqliteSpecialDungeonBindings? Bindings { get; set; }

	public PvfZodiacLibraryCatalog? ZodiacRules { get; set; }

	public Func<IReadOnlyList<uint>, QuestAdventureProfile>? ZodiacScene { get; set; }

	public PvfMoonLakeCatalog? MoonLakeRules { get; set; }

	public Func<int, int, QuestAdventureProfile>? MoonLakeScene { get; set; }

	public PvfSingleDungeonCatalog.Group? MoonLakeBindingGroup { get; set; }

	public PvfTempleOfDeathCatalog? TempleOfDeathRules { get; set; }

	public Func<int, int, QuestAdventureProfile>? TempleOfDeathScene { get; set; }

	public PvfSingleDungeonCatalog.Group? TempleOfDeathBindingGroup { get; set; }

	public PvfNightmareCatalog? NightmareRules { get; set; }

	public Func<int, bool, QuestAdventureProfile>? NightmareScene { get; set; }

	public PvfEmberResistanceCatalog? EmberRules { get; set; }

	public Func<int, QuestAdventureProfile>? EmberScene { get; set; }

	public PvfSingleDungeonCatalog.Group? EmberBindingGroup { get; set; }

	public PvfWorldBossCatalog? WorldBossRules { get; set; }

	public Func<int, QuestAdventureProfile>? WorldBossScene { get; set; }

	public PvfDreamTowerCatalog? DreamTowerRules { get; set; }

	public Func<int, QuestAdventureProfile>? DreamTowerScene { get; set; }

	public Cn115RedMineRuntime? RedMineNative { get; set; }

	public PvfApostateCastleCatalog ApostateRules => apostateRules;

	public PvfFinalTrialCatalog FinalTrialRules => finalTrialRules;

	private static Conquest115Run.Kind KindForPartyMode(byte mode)
	{
		return mode switch
		{
			42 => Conquest115Run.Kind.ApostateCastle, 
			43 => Conquest115Run.Kind.FinalTrial, 
			31 => Conquest115Run.Kind.AzureMain, 
			41 => Conquest115Run.Kind.ZodiacLibrary, 
			27 => Conquest115Run.Kind.MoonLake, 
			30 => Conquest115Run.Kind.TempleOfDeath, 
			35 => Conquest115Run.Kind.NightmareWeekly, 
			36 => Conquest115Run.Kind.NightmareChallenge, 
			47 => Conquest115Run.Kind.EmberResistance, 
			39 => Conquest115Run.Kind.WorldBoss, 
			32 => Conquest115Run.Kind.DreamTower, 
			_ => throw new ArgumentOutOfRangeException("mode"), 
		};
	}

	private static byte PartyModeFor(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.ApostateCastle => (byte)42, 
			Conquest115Run.Kind.FinalTrial => (byte)43, 
			Conquest115Run.Kind.AzureMain => (byte)31, 
			Conquest115Run.Kind.ZodiacLibrary => (byte)41, 
			Conquest115Run.Kind.MoonLake => (byte)27, 
			Conquest115Run.Kind.TempleOfDeath => (byte)30, 
			Conquest115Run.Kind.NightmareWeekly => (byte)35, 
			Conquest115Run.Kind.NightmareChallenge => (byte)36, 
			Conquest115Run.Kind.EmberResistance => (byte)47, 
			Conquest115Run.Kind.WorldBoss => (byte)39, 
			Conquest115Run.Kind.DreamTower => (byte)32, 
			_ => throw new ArgumentOutOfRangeException("kind"), 
		};
	}

	private static ulong ContentIdFor(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.ApostateCastle => 36uL, 
			Conquest115Run.Kind.FinalTrial => 37uL, 
			Conquest115Run.Kind.AzureMain => 25uL, 
			Conquest115Run.Kind.ZodiacLibrary => 35uL, 
			Conquest115Run.Kind.MoonLake => 24uL, 
			Conquest115Run.Kind.TempleOfDeath => 26uL, 
			Conquest115Run.Kind.NightmareWeekly => 31uL, 
			Conquest115Run.Kind.NightmareChallenge => 32uL, 
			Conquest115Run.Kind.EmberResistance => 40uL, 
			Conquest115Run.Kind.WorldBoss => 33uL, 
			Conquest115Run.Kind.DreamTower => 30uL, 
			_ => throw new ArgumentOutOfRangeException("kind"), 
		};
	}

	private bool TryKindForContentId(ulong contentId, out Conquest115Run.Kind kind)
	{
		ulong num = contentId - 24;
		if (num <= 16)
		{
			switch ((uint)num)
			{
			case 12u:
				kind = Conquest115Run.Kind.ApostateCastle;
				return true;
			case 13u:
				kind = Conquest115Run.Kind.FinalTrial;
				return true;
			case 1u:
				if (AzureRules != null && AzureScene != null)
				{
					kind = Conquest115Run.Kind.AzureMain;
					return true;
				}
				break;
			case 11u:
				if (ZodiacRules != null && ZodiacScene != null)
				{
					kind = Conquest115Run.Kind.ZodiacLibrary;
					return true;
				}
				break;
			case 0u:
				if (MoonLakeRules != null && MoonLakeScene != null)
				{
					kind = Conquest115Run.Kind.MoonLake;
					return true;
				}
				break;
			case 2u:
				if (TempleOfDeathRules != null && TempleOfDeathScene != null)
				{
					kind = Conquest115Run.Kind.TempleOfDeath;
					return true;
				}
				break;
			case 7u:
				if (NightmareRules != null && NightmareScene != null)
				{
					kind = Conquest115Run.Kind.NightmareWeekly;
					return true;
				}
				break;
			case 8u:
				if (NightmareRules != null && NightmareScene != null)
				{
					kind = Conquest115Run.Kind.NightmareChallenge;
					return true;
				}
				break;
			case 16u:
				if (EmberRules != null && EmberScene != null)
				{
					kind = Conquest115Run.Kind.EmberResistance;
					return true;
				}
				break;
			case 9u:
				if (WorldBossRules != null && WorldBossScene != null)
				{
					kind = Conquest115Run.Kind.WorldBoss;
					return true;
				}
				break;
			case 6u:
				if (DreamTowerRules != null && DreamTowerScene != null)
				{
					kind = Conquest115Run.Kind.DreamTower;
					return true;
				}
				break;
			}
		}
		kind = (Conquest115Run.Kind)0;
		return false;
	}

	private PvfLegionCatalog.Area RecruitingArea(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateRules.Recruiting, 
			Conquest115Run.Kind.FinalTrial => finalTrialRules.Recruiting, 
			Conquest115Run.Kind.AzureMain => AzureRules.Recruiting, 
			Conquest115Run.Kind.ZodiacLibrary => ZodiacRules.Recruiting, 
			Conquest115Run.Kind.MoonLake => MoonLakeRules.Recruiting, 
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathRules.Recruiting, 
			Conquest115Run.Kind.NightmareWeekly => NightmareRules.WeeklyRecruiting, 
			Conquest115Run.Kind.NightmareChallenge => NightmareRules.ChallengeRecruiting, 
			Conquest115Run.Kind.EmberResistance => EmberRules.Recruiting, 
			Conquest115Run.Kind.WorldBoss => WorldBossRules.Recruiting, 
			Conquest115Run.Kind.DreamTower => DreamTowerRules.Recruiting, 
			_ => throw new ArgumentOutOfRangeException("kind"), 
		};
	}

	private PvfLegionCatalog.Area WaitingArea(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateRules.Waiting, 
			Conquest115Run.Kind.FinalTrial => finalTrialRules.Waiting, 
			Conquest115Run.Kind.AzureMain => AzureRules.Waiting, 
			Conquest115Run.Kind.ZodiacLibrary => ZodiacRules.Waiting, 
			Conquest115Run.Kind.MoonLake => MoonLakeRules.Waiting, 
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathRules.Waiting, 
			Conquest115Run.Kind.NightmareWeekly => NightmareRules.WeeklyWaiting, 
			Conquest115Run.Kind.NightmareChallenge => NightmareRules.ChallengeWaiting, 
			Conquest115Run.Kind.EmberResistance => EmberRules.Waiting, 
			Conquest115Run.Kind.WorldBoss => WorldBossRules.Waiting, 
			Conquest115Run.Kind.DreamTower => DreamTowerRules.Waiting, 
			_ => throw new ArgumentOutOfRangeException("kind"), 
		};
	}

	private (string Name, PvfLegionCatalog.Area Recruiting, PvfLegionCatalog.Area Waiting, int Capacity, int MinLevel, int ReqFame, int Fatigue) RulesFor(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.ApostateCastle => (Name: "叛教者城堡", Recruiting: apostateRules.Recruiting, Waiting: apostateRules.Waiting, Capacity: apostateRules.Capacity, MinLevel: apostateRules.MinimumLevel, ReqFame: apostateRules.RequiredFame, Fatigue: apostateRules.Fatigue), 
			Conquest115Run.Kind.FinalTrial => (Name: "最后的试炼", Recruiting: finalTrialRules.Recruiting, Waiting: finalTrialRules.Waiting, Capacity: finalTrialRules.Capacity, MinLevel: finalTrialRules.MinimumLevel, ReqFame: finalTrialRules.RequiredFame, Fatigue: finalTrialRules.Fatigue), 
			Conquest115Run.Kind.AzureMain => (Name: "蔚蓝号", Recruiting: AzureRules.Recruiting, Waiting: AzureRules.Waiting, Capacity: AzureRules.Capacity, MinLevel: AzureRules.MinimumLevel, ReqFame: AzureRules.RequiredFame, Fatigue: AzureRules.Fatigue), 
			Conquest115Run.Kind.ZodiacLibrary => (Name: "星座灵龟大书库", Recruiting: ZodiacRules.Recruiting, Waiting: ZodiacRules.Waiting, Capacity: ZodiacRules.Capacity, MinLevel: ZodiacRules.MinimumLevel, ReqFame: ZodiacRules.RequiredFame, Fatigue: ZodiacRules.Fatigue), 
			Conquest115Run.Kind.MoonLake => (Name: "沉月湖", Recruiting: MoonLakeRules.Recruiting, Waiting: MoonLakeRules.Waiting, Capacity: MoonLakeRules.Capacity, MinLevel: MoonLakeRules.MinimumLevel, ReqFame: MoonLakeRules.RequiredFame, Fatigue: MoonLakeRules.Fatigue), 
			Conquest115Run.Kind.TempleOfDeath => (Name: "幽冥之女神殿", Recruiting: TempleOfDeathRules.Recruiting, Waiting: TempleOfDeathRules.Waiting, Capacity: TempleOfDeathRules.Capacity, MinLevel: TempleOfDeathRules.MinimumLevel, ReqFame: TempleOfDeathRules.RequiredFame, Fatigue: TempleOfDeathRules.Fatigue), 
			Conquest115Run.Kind.NightmareWeekly => (Name: "噩梦循环", Recruiting: NightmareRules.WeeklyRecruiting, Waiting: NightmareRules.WeeklyWaiting, Capacity: NightmareRules.WeeklyCapacity, MinLevel: NightmareRules.MinimumLevel, ReqFame: NightmareRules.RequiredFame, Fatigue: NightmareRules.WeeklyFatigue), 
			Conquest115Run.Kind.NightmareChallenge => (Name: "噩梦循环(挑战)", Recruiting: NightmareRules.ChallengeRecruiting, Waiting: NightmareRules.ChallengeWaiting, Capacity: NightmareRules.ChallengeCapacity, MinLevel: NightmareRules.MinimumLevel, ReqFame: NightmareRules.RequiredFame, Fatigue: NightmareRules.ChallengeFatigue), 
			Conquest115Run.Kind.EmberResistance => (Name: "余烬之抵抗", Recruiting: EmberRules.Recruiting, Waiting: EmberRules.Waiting, Capacity: EmberRules.Capacity, MinLevel: EmberRules.MinimumLevel, ReqFame: EmberRules.RequiredFame, Fatigue: EmberRules.Fatigue), 
			Conquest115Run.Kind.WorldBoss => (Name: "世界领主：感染地", Recruiting: WorldBossRules.Recruiting, Waiting: WorldBossRules.Waiting, Capacity: WorldBossRules.Capacity, MinLevel: WorldBossRules.MinimumLevel, ReqFame: WorldBossRules.RequiredFame, Fatigue: WorldBossRules.Fatigue), 
			Conquest115Run.Kind.DreamTower => (Name: "梦境之塔", Recruiting: DreamTowerRules.Recruiting, Waiting: DreamTowerRules.Waiting, Capacity: DreamTowerRules.Capacity, MinLevel: DreamTowerRules.MinimumLevel, ReqFame: DreamTowerRules.RequiredFame, Fatigue: DreamTowerRules.Fatigue), 
			_ => throw new ArgumentOutOfRangeException("kind"), 
		};
	}

	private bool IsModeEnabled(byte mode)
	{
		switch (mode)
		{
		case 31:
			return AzureRules != null;
		case 41:
			return ZodiacRules != null;
		case 27:
			return MoonLakeRules != null;
		case 30:
			return TempleOfDeathRules != null;
		case 35:
		case 36:
			return NightmareRules != null;
		case 47:
			return EmberRules != null;
		case 39:
			return WorldBossRules != null;
		case 32:
			return DreamTowerRules != null;
		default:
			return Conquest115Cn115.IsConquest115PartyMode(mode);
		}
	}

	private static bool IsConquest115Party(Cn115PartyDirectory.Snapshot party)
	{
		uint valueOrDefault = (party.Members.FirstOrDefault((Cn115PartyDirectory.Member m) => m.Character == party.Leader)?.Connection?.QuestTownId).GetValueOrDefault();
		return Conquest115Cn115.IsConquest115Party(party.Options.Mode, valueOrDefault, party.Options.Selection);
	}

	private PvfSingleDungeonCatalog.Group? BindingGroupFor(Conquest115Run.Kind kind)
	{
		return kind switch
		{
			Conquest115Run.Kind.AzureMain => AzureBindingGroup, 
			Conquest115Run.Kind.MoonLake => MoonLakeBindingGroup, 
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathBindingGroup, 
			Conquest115Run.Kind.EmberResistance => EmberBindingGroup, 
			_ => null, 
		};
	}

	public void Attach(Cn115QuestAdventure engine)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Conquest 115 already attached");
		}
		adventure = engine;
		engine.Conquest115 = this;
	}

	public bool Owns(GameConnectionState c)
	{
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (selectedCharacterId.HasValue)
		{
			long valueOrDefault = selectedCharacterId.GetValueOrDefault();
			if (departures.ContainsKey((c.ConnectionId, valueOrDefault)))
			{
				return true;
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null && IsConquest115Party(snapshot))
		{
			return true;
		}
		return c.QuestAdventure?.Conquest115 != null;
	}

	public bool OwnsActiveRun(long account, long character)
	{
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(account, character);
		if (savedSpecialDungeon != null && !savedSpecialDungeon.Closed)
		{
			return Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content);
		}
		return false;
	}

	private static readonly Conquest115Run.Kind[] WaitingRoomKinds = Enum.GetValues<Conquest115Run.Kind>();

	public bool CanEnterWaitingRoom(GameConnectionState c, uint town, uint area)
	{
		// 多种难度可共用等候区。匹配任一已启用的队伍模式即可。
		bool gated = false;
		foreach (var kind in WaitingRoomKinds)
		{
			byte mode = PartyModeFor(kind);
			if (!IsModeEnabled(mode)) continue;
			var rules = RulesFor(kind);
			if (rules.Waiting.Town != town || rules.Waiting.Index != area ||
				(rules.Recruiting.Town == town && rules.Recruiting.Index == area)) continue;
			gated = true;
			var party = parties.Find(c);
			if (!Cn110WaitingRoomPolicy.OwnsParty(c, party)) return false;
			if (party!.Options.Mode == mode) return true;
		}
		return !gated;
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		uint valueOrDefault = c.QuestTownId.GetValueOrDefault();
		if (!Conquest115Cn115.IsConquest115Party(request.Mode, valueOrDefault, request.Selection) || !IsModeEnabled(request.Mode))
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault2 = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault3 = accountId.GetValueOrDefault();
				CharacterRecord characterRecord = characters.Find(valueOrDefault2, valueOrDefault3) ?? throw new InvalidDataException("Missing Conquest 115 character");
				Conquest115Run.Kind kind = KindForPartyMode(request.Mode);
				(string Name, PvfLegionCatalog.Area Recruiting, PvfLegionCatalog.Area Waiting, int Capacity, int MinLevel, int ReqFame, int Fatigue) tuple = RulesFor(kind);
				if (kind == Conquest115Run.Kind.NightmareChallenge && NightmareRules.ChallengeSlotFor(request.Selection) == null)
					throw new InvalidDataException("噩梦循环挑战目标无效。");
				string item = tuple.Name;
				PvfLegionCatalog.Area item2 = tuple.Recruiting;
				PvfLegionCatalog.Area item3 = tuple.Waiting;
				int item4 = tuple.Capacity;
				int item5 = tuple.MinLevel;
				int item6 = tuple.ReqFame;
				uint num = c.QuestTownId ?? characterRecord.TownId;
				uint num2 = (c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId);
				if (num != (uint)item2.Town || (num2 != (uint)item2.Index && num2 != (uint)item3.Index))
				{
					throw new InvalidDataException("请前往" + item + "专属频道招募区。");
				}
				if (request.Capacity < 1 || request.Capacity > item4)
				{
					throw new InvalidDataException($"{item}队伍最多 {item4} 人。");
				}
				uint num3 = inventory.Fame(characterRecord);
				if (characterRecord.Level < item5 || num3 < item6)
				{
					throw new InvalidDataException($"{item}需要等级 {item5}、名望 {item6}。");
				}
				if (kind == Conquest115Run.Kind.MoonLake && MoonLakeRules is { NeedQuestPartyJoin: > 0 } && !characters.CompletedQuests(valueOrDefault2, valueOrDefault3).Contains(checked((uint)MoonLakeRules.NeedQuestPartyJoin)))
				{
					throw new InvalidDataException($"沉月湖需要完成前置任务 {MoonLakeRules.NeedQuestPartyJoin}。");
				}
				string text = weekPeriod(Clock.GetUtcNow());
				if (Bindings != null)
				{
					PvfSingleDungeonCatalog.Group obj = BindingGroupFor(kind);
					if ((object)obj != null)
					{
						DungeonAccessSettings dungeonAccessSettings = GmDrops?.Access ?? new DungeonAccessSettings();
						long[] array = Bindings.Read(valueOrDefault2, obj.Id, text);
						if (!array.Contains(valueOrDefault3) && array.Length >= dungeonAccessSettings.WeeklyLimit(obj.MaximumCharacters))
						{
							throw new InvalidDataException($"{item}本账号本周已登记 {array.Length} 个角色。");
						}
					}
				}
				if (runs.RemainingEntries(new SpecialDungeonOwner(valueOrDefault2, valueOrDefault3), kind, text) <= 0)
				{
					throw new InvalidDataException(item + "本周入场次数已用完。");
				}
				return;
			}
		}
		throw new InvalidDataException("Conquest 115 recruitment requires selected character");
	}

	public Task ReleaseDisconnectedSoloTrialAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReleaseDisconnectedSoloRunAsync(c, "castle-switch", ct);
	}

	public async Task ReleaseDisconnectedSoloRunAsync(GameConnectionState c, string reason, CancellationToken ct)
	{
		if (c.QuestAdventure != null)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		SavedSpecialDungeon saved = counters.Find(account, character);
		if (saved == null || saved.Closed || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			return;
		}
		string id = saved.RunId;
		if (active.ContainsKey(id))
		{
			await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
			saved = counters.Find(account, character);
			if (saved == null || saved.Closed || saved.RunId != id)
			{
				return;
			}
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
		DateTimeOffset now = Clock.GetUtcNow();
		Conquest115Run conquest115Run = runs.Find(owner, id, now);
		if (conquest115Run == null || conquest115Run.Closed)
		{
			if (active.ContainsKey(id))
			{
				await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			return;
		}
		if (conquest115Run.Leader == character && conquest115Run.Members.Count == 1 && conquest115Run.Members[0].Account == account && conquest115Run.State == Conquest115Run.RunState.Rewarding && conquest115Run.Members[0].Claimed && !conquest115Run.Members[0].Exited)
		{
			if (Commit(owner, id, $"{reason}:exit:{saved.Revision}", now, (Conquest115Run next) =>
			{
				if (next.Members.Count != 1 || next.State != Conquest115Run.RunState.Rewarding || !next.Members[0].Claimed || !next.MarkExited(character))
				{
					throw new InvalidDataException("Solo rewarding conquest run already closed");
				}
			}))
			{
				if (active.ContainsKey(id))
				{
					await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				else
				{
					parties.ReleaseRun(id, disband: false);
				}
				log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Auto-closed settled solo {saved.Content} run ({reason})", c.ConnectionId);
			}
			return;
		}
		bool flag = ((conquest115Run.ContentKind == Conquest115Run.Kind.FinalTrial) ? (conquest115Run.ClearedFloors == 0) : (conquest115Run.ClearedCoords.Count == 0));
		bool flag2 = conquest115Run.Leader != character || conquest115Run.Members.Count != 1 || !flag || conquest115Run.Members[0].Account != account || !conquest115Run.Members[0].DisconnectedAt.HasValue;
		if (!flag2)
		{
			Conquest115Run.RunState state = conquest115Run.State;
			bool flag3 = (uint)(state - 1) <= 2u;
			flag2 = !flag3;
		}
		if (flag2)
		{
			Conquest115Run.Member? disconnectedMember = conquest115Run.FindMember(character);
			bool canReleaseCrossChannelOrRetreated = disconnectedMember != null
				&& disconnectedMember.Account == account
				&& !disconnectedMember.Expired
				&& !disconnectedMember.Exited
				&& disconnectedMember.DisconnectedAt.HasValue
				&& (conquest115Run.Entry.Server != c.Cn115ServerNo
					|| conquest115Run.Entry.Channel != c.Cn115ChannelNo
					|| conquest115Run.State == Conquest115Run.RunState.Retreated);
			if (!canReleaseCrossChannelOrRetreated)
			{
				return;
			}
			Cn115PartyDirectory.Snapshot? runSnapshot = parties.FindRun(id);
			if ((object)runSnapshot != null)
			{
				Cn115PartyDirectory.Member? partyMember = runSnapshot.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Character == character);
				if (partyMember?.Connection != null && Live(partyMember.Connection, disconnectedMember!))
				{
					return;
				}
			}
			if (Commit(owner, id, $"{reason}:leave:{saved.Revision}", now, (Conquest115Run next) =>
			{
				Conquest115Run.Member? m = next.FindMember(character);
				if (m == null || !m.DisconnectedAt.HasValue || !next.LeaveMember(account, character, m.Connection, now))
				{
					throw new InvalidDataException("Disconnected conquest member already resumed");
				}
			}))
			{
				Conquest115Run? updated = runs.Find(owner, id, now);
				ReassignActiveOwner(id, updated);
				await PruneOrReleasePartyAfterMemberLeftAsync(id, updated, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (active.ContainsKey(id))
				{
					await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Released disconnected member character={character} from {saved.Content} run={id} ({reason})", c.ConnectionId);
			}
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot != null)
		{
			if (snapshot.Members.Length != 1 || snapshot.Members[0].Character != character)
			{
				return;
			}
			GameConnectionState connection = snapshot.Members[0].Connection;
			if (connection != null && Live(connection, conquest115Run.Members[0]))
			{
				return;
			}
		}
		if (Commit(owner, id, $"{reason}:{saved.Revision}", now, (Conquest115Run next) =>
		{
			bool flag4 = ((next.ContentKind == Conquest115Run.Kind.FinalTrial) ? (next.ClearedFloors == 0) : (next.ClearedCoords.Count == 0));
			if (next.Members.Count != 1 || next.Leader != character || !next.Members[0].DisconnectedAt.HasValue || !flag4 || !next.Abandon(character, next.Members[0].Connection, now, allowDisconnected: true))
			{
				throw new InvalidDataException("Solo conquest run already resumed");
			}
		}))
		{
			if (active.ContainsKey(id))
			{
				await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else
			{
				parties.ReleaseRun(id, disband: false);
			}
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Released disconnected zero-clear solo {saved.Content} run ({reason})", c.ConnectionId);
		}
	}

	public byte[] PartyCounters(Cn115PartyDirectory.Snapshot party)
	{
		if (!IsModeEnabled(party.Options.Mode))
		{
			return Conquest115Cn115.EncodePartyCounters(Array.Empty<Conquest115Cn115.PartyCounter>());
		}
		Conquest115Run.Kind kind = KindForPartyMode(party.Options.Mode);
		Conquest115Run.Kind kind2 = kind;
		if (((uint)(kind2 - 7) <= 1u || kind2 == Conquest115Run.Kind.DreamTower) ? true : false)
		{
			return Array.Empty<byte>();
		}
		if (kind == Conquest115Run.Kind.EmberResistance)
		{
			uint mult = EmberRules?.DefaultRewardMultiplier ?? 1;
			return Conquest115Cn115.EncodeEmberPartyCounters((from _ in party.Members
				orderby _.Seat
				select ((byte, uint mult))(0, mult: mult)).ToArray());
		}
		if (kind == Conquest115Run.Kind.WorldBoss)
		{
			return Conquest115Cn115.EncodePartyCounters((from _ in party.Members
				orderby _.Seat
				select new Conquest115Cn115.PartyCounter(1, 1)).ToArray());
		}
		string week = weekPeriod(Clock.GetUtcNow());
		return Conquest115Cn115.EncodePartyCounters(party.Members.OrderBy((Cn115PartyDirectory.Member m) => m.Seat).Select(checked((Cn115PartyDirectory.Member m) =>
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
			byte entriesRemaining = (byte)Math.Clamp(runs.RemainingEntries(owner, kind, week), 0, 255);
			byte rewardsRemaining = (byte)Math.Clamp(runs.RemainingSharedRewards(owner, week), 0, 255);
			return new Conquest115Cn115.PartyCounter(entriesRemaining, rewardsRemaining);
		})).ToArray());
	}

	public async Task<bool> HandleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length >= 13)
					{
						if (opcode == 2285)
						{
							if (frame.Length < 21)
							{
								return false;
							}
							byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
							ulong contentId;
							try
							{
								contentId = Conquest115Cn115.ParseStart(array);
							}
							catch (InvalidDataException)
							{
								return false;
							}
							if (!TryKindForContentId(contentId, out var _))
							{
								return false;
							}
							await HandleStartAsync(c, contentId, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
							return true;
						}
						ushort num = opcode;
						if ((uint)(num - 2422) <= 2u)
						{
							await HandleFinalTrialCommandAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
							return true;
						}
						switch (opcode)
						{
						case 2275:
							return await HandleKrakenAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
						case 2277:
							return await HandleMoonLakeFeverAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
						case 2278:
							return await HandleMoonLakeZermioAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
						case 2372:
							return await HandleZodiacSpawnMonsterAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
						case 2392:
							return await HandleZodiacGetBuffAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
						default:
							num = opcode;
							if ((uint)(num - 2268) <= 3u)
							{
								try
								{
									return await HandleTempleOfDeathCommandAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
								{
									log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"TempleOfDeath C{opcode} rejected: {ex2.Message}", c.ConnectionId);
									return true;
								}
							}
							num = opcode;
							if ((uint)(num - 2272) <= 1u)
							{
								try
								{
									return await HandleTempleOfDeathVoteAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? true : false)
								{
									log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"TempleOfDeath vote C{opcode} rejected: {ex3.Message}", c.ConnectionId);
									return true;
								}
							}
							switch (opcode)
							{
							case 2315:
								if (NightmareRules != null)
								{
									if (c.QuestAdventure?.Conquest115 is { } battle)
									{
										var run = runs.Find(Owner(c), battle.RunId, Clock.GetUtcNow(), advanceTime: false);
										if (run?.ContentKind == Conquest115Run.Kind.NightmareChallenge && run.Attempt == battle.Attempt &&
											run.Owns(valueOrDefault, valueOrDefault2, c.ConnectionId))
											await Send(c, 0, 2698, run.EncodeNightmareChallengeScore(), ct);
									}
									else if (c.QuestAdventure == null)
										await SendChallengeTownAsync(c, ChallengeViewSlot(c), ct);
								}
								return true;
							case 2316:
								return await HandleNightmareChallengeRetryAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
							default:
								num = opcode;
								if ((uint)(num - 2471) <= 1u)
								{
									return await HandleEmberCommandAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								num = opcode;
								if ((uint)(num - 2350) <= 3u)
								{
									return await HandleWorldBossCommandAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								num = opcode;
								if ((uint)(num - 2281) <= 2u)
								{
									return await HandleDreamTowerCommandAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								if (!Owns(c) && !OwnsActiveRun(valueOrDefault, valueOrDefault2))
								{
									return false;
								}
								try
								{
									return opcode switch
									{
										13 => await HandleLeavePartyAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false), 
										1736 => await HandleAbandonAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false), 
										1646 => await HandleMovieAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false), 
										_ => false, 
									};
								}
								catch (Exception ex4) when ((ex4 is InvalidDataException || ex4 is ArgumentException || ex4 is OverflowException) ? true : false)
								{
									log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"C{opcode} rejected: {ex4.Message}", c.ConnectionId);
									return true;
								}
							}
						}
					}
				}
			}
		}
		return false;
	}

	private async Task AcknowledgeNavigationAsync(IEnumerable<Conquest115Battle.Participant> members, byte option, CancellationToken ct)
	{
		foreach (Conquest115Battle.Participant p in members)
		{
			if (!p.Connection.Disconnected.IsCancellationRequested && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character)
			{
				try
				{
					await adventure.AcknowledgeLegionResult(p.Connection, 1, option, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					Warn(ex, p.Connection);
				}
			}
		}
	}

	private async Task ExitResultAsync(GameConnectionState c, SpecialDungeonOwner owner, Conquest115Battle battle, CancellationToken ct)
	{
		bool leader = parties.Find(c)?.Leader == owner.Character;
		Conquest115Battle.Participant[] returning = battle.Members.Where((Conquest115Battle.Participant p) => ((p.Connection == c) | leader) && p.Connection.QuestAdventure == p.State && p.RewardSent && p.State.Settled).ToArray();
		if (returning.Any((Conquest115Battle.Participant p) => p.Connection == c) && Commit(owner, battle.RunId, $"town:{battle.Attempt}:{owner.Character}", Clock.GetUtcNow(), (Conquest115Run next) =>
		{
			Conquest115Battle.Participant[] array = returning;
			int num = 0;
			while (num < array.Length)
			{
				Conquest115Battle.Participant participant = array[num];
				if (next.Attempt == battle.Attempt && next.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId))
				{
					Conquest115Run.Member? member = next.FindMember(participant.Character);
					if ((object)member != null && member.Claimed && next.MarkExited(participant.Character))
					{
						num++;
						continue;
					}
				}
				throw new InvalidDataException("Conquest result exit requires delivered rewards");
			}
		}))
		{
			await AcknowledgeNavigationAsync(returning, 2, ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(battle.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private async Task HandleStartAsync(GameConnectionState c, ulong contentId, ReadOnlyMemory<byte> frame, CancellationToken ct, Conquest115Battle? retry = null)
	{
		if (adventure == null || !TryKindForContentId(contentId, out var kind))
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"C2285 rejected: unsupported contentId={contentId}", c.ConnectionId);
			await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 1), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		byte b = PartyModeFor(kind);
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if (party == null || party.Options.Mode != b || party.Closing || party.Leader != owner.Character)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"C2285 rejected kind={kind}: party={party?.Id} mode={party?.Options.Mode} expected={b} closing={party?.Closing} leader={party?.Leader} actor={owner.Character}", c.ConnectionId);
			await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 22), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		string runId = party.RunId;
		if (retry != null && (party.RunId != retry.RunId || party.Members.Length != retry.Members.Count || party.Members.Any((Cn115PartyDirectory.Member m) => !retry.Members.Any((Conquest115Battle.Participant p) => p.Character == m.Character && p.Account == m.Account && p.Connection == m.Connection && p.Connection.QuestAdventure == p.State && p.RewardSent && p.State.Settled))))
		{
			await Send(c, 0, 488, Cn110RaidWave3.Notice("请等待队员完成结算后再挑战。"), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		Cn115PartyDirectory.Member[] members;
		if (runId != null && retry == null)
		{
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			Conquest115Run conquest115Run = runs.Find(owner, runId, now);
			if (conquest115Run == null)
			{
				await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 22), ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			members = party.Members;
			foreach (Cn115PartyDirectory.Member member in members)
			{
				if (member.Connection != null)
				{
					connections[member.Character] = member.Connection;
				}
			}
			active[runId] = owner;
			if (conquest115Run.State == Conquest115Run.RunState.Retreated)
			{
				string key = $"resume:{conquest115Run.Attempt}:{RequestKey(c, frame, "start")}";
				if (!Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.ResumeFromRetreat(owner.Character, c.ConnectionId, now))
					{
						throw new InvalidDataException("Conquest 115 resume unavailable");
					}
				}))
				{
					await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 67), ct).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
			}
			await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: true, 0), ct).ConfigureAwait(continueOnCapturedContext: false);
			StartTimer();
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		(string, PvfLegionCatalog.Area, PvfLegionCatalog.Area, int, int, int, int) tuple = RulesFor(kind);
		PvfLegionCatalog.Area recruiting = tuple.Item2;
		PvfLegionCatalog.Area item = tuple.Item3;
		int item2 = tuple.Item5;
		int item3 = tuple.Item6;
		int item4 = tuple.Item7;
		string text = weekPeriod(now);
		bool flag = GmDrops?.Access.InfiniteFatigue ?? false;
		DungeonAccessSettings dungeonAccessSettings = GmDrops?.Access ?? new DungeonAccessSettings();
		List<uint> list = new List<uint>();
		ushort num2 = 0;
		Dictionary<long, CharacterFatigueConsumption> dictionary = new Dictionary<long, CharacterFatigueConsumption>();
		Conquest115Run.Member[] members2;
		Conquest115Run.EntryContext entry;
		bool flag2;
		checked
		{
			foreach (Cn115PartyDirectory.Member item7 in party.Members.OrderBy((Cn115PartyDirectory.Member x) => x.Seat))
			{
				CharacterRecord characterRecord = characters.Find(item7.Account, item7.Character);
				GameConnectionState connection = item7.Connection;
				if (characterRecord == null || connection == null || connection.Disconnected.IsCancellationRequested || (retry == null && connection.QuestAdventure != null))
				{
					num2 = 22;
					list.Add((uint)item7.Character);
					continue;
				}
				uint num3 = connection.QuestTownId ?? characterRecord.TownId;
				uint num4 = (connection.QuestTownId.HasValue ? connection.QuestTownArea : characterRecord.AreaId);
				if (unchecked(num3 != (uint)recruiting.Town || (num4 != (uint)recruiting.Index && num4 != (uint)item.Index)))
				{
					num2 = 67;
					list.Add((uint)item7.Character);
					continue;
				}
				if (characterRecord.Level < item2 || inventory.Fame(characterRecord) < item3)
				{
					num2 = 341;
					list.Add((uint)item7.Character);
					continue;
				}
				if (kind == Conquest115Run.Kind.MoonLake && MoonLakeRules is { NeedQuestPartyJoin: > 0 } && !characters.CompletedQuests(item7.Account, item7.Character).Contains(checked((uint)MoonLakeRules.NeedQuestPartyJoin)))
				{
					num2 = 341;
					list.Add((uint)item7.Character);
					continue;
				}
				if (Bindings != null)
				{
					PvfSingleDungeonCatalog.Group obj = BindingGroupFor(kind);
					if ((object)obj != null)
					{
						long[] array = Bindings.Read(item7.Account, obj.Id, text);
						if (!array.Contains(item7.Character) && array.Length >= dungeonAccessSettings.WeeklyLimit(obj.MaximumCharacters))
						{
							num2 = 245;
							list.Add((uint)item7.Character);
							continue;
						}
					}
				}
				if (runs.RemainingEntries(new SpecialDungeonOwner(item7.Account, item7.Character), kind, text) <= 0)
				{
					num2 = 245;
					list.Add((uint)item7.Character);
				}
				else if (!flag && item4 > 0)
				{
					CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(item7.Account, item7.Character, (ushort)item4, now);
					if (characterFatigueConsumption == null)
					{
						num2 = 245;
						list.Add((uint)item7.Character);
					}
					else
					{
						dictionary[item7.Character] = characterFatigueConsumption;
					}
				}
			}
			if (list.Count > 0)
			{
				log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"C2285 rejected kind={kind}: error=0x{num2:X} failedActors=[{string.Join(',', list)}]", c.ConnectionId);
				if (retry != null)
				{
					await Send(c, 0, 488, Cn110RaidWave3.Notice("无法再次挑战，请检查入场次数、疲劳和队伍条件。"), ct).ConfigureAwait(continueOnCapturedContext: false);
					await ExitResultAsync(c, owner, retry, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				else
				{
					await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, num2, list.Take(4).ToArray()), ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				return;
			}
			members2 = (from m in party.Members
				orderby m.Seat
				select new Conquest115Run.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Seat, Dead: false, 0, 0, 0)).ToArray();
			entry = new Conquest115Run.EntryContext(party.Server, party.Channel, party.Options, party.Members.Select((Cn115PartyDirectory.Member m) => new Conquest115Run.ReturnTown(m.Character, (uint)recruiting.Town, (uint)recruiting.Index, (ushort)recruiting.X, (ushort)recruiting.Y)).ToArray());
			flag2 = party.Options.ModeValue == Conquest115Cn115.MatchingModeValue || party.Options.NativeByte5 == Conquest115Cn115.MatchingNativeByte5;
		}
		Conquest115Run created;
		if (kind == Conquest115Run.Kind.ApostateCastle)
		{
			int index = apostateRules.SelectMaze(Random).Index;
			int buffPattern = Random.Next(2);
			created = new Conquest115Run(apostateRules, apostateScene(index), text, owner.Character, flag2, members2, entry, index, buffPattern, now);
		}
		else if (kind == Conquest115Run.Kind.AzureMain)
		{
			int index2 = AzureRules.SelectMaze(Random).Index;
			created = new Conquest115Run(AzureRules, AzureScene(index2), text, owner.Character, flag2, members2, entry, index2, now);
		}
		else if (kind == Conquest115Run.Kind.ZodiacLibrary)
		{
			uint[] array2 = ZodiacRules.SelectWeeklyNamedRotation(now);
			(uint Buff0, uint Buff1) tuple2 = ZodiacRules.RollMemoryBuffs(Random);
			uint item5 = tuple2.Buff0;
			uint item6 = tuple2.Buff1;
			created = new Conquest115Run(ZodiacRules, ZodiacScene(array2), text, owner.Character, flag2, members2, entry, array2, item5, item6, now);
		}
		else if (kind == Conquest115Run.Kind.MoonLake)
		{
			int num5 = MoonLakeRules.SelectMaze(Random);
			created = new Conquest115Run(MoonLakeRules, MoonLakeScene(0, num5), text, owner.Character, flag2, members2, entry, num5, now);
		}
		else if (kind == Conquest115Run.Kind.TempleOfDeath)
		{
			int num6 = TempleOfDeathRules.SelectMaze(Random);
			PvfTempleOfDeathCatalog? templeOfDeathRules = TempleOfDeathRules;
			QuestAdventureProfile phase1Profile = TempleOfDeathScene(0, num6);
			long character = owner.Character;
			bool isMatching = flag2;
			DateTimeOffset now2 = now;
			Random random = Random;
			created = new Conquest115Run(templeOfDeathRules, phase1Profile, text, character, isMatching, members2, entry, num6, now2, null, random);
		}
		else if ((uint)(kind - 7) <= 1u)
		{
			bool flag3 = kind == Conquest115Run.Kind.NightmareChallenge;
			var dungeonSlot = flag3 ? NightmareRules.ChallengeSlotFor(party.Options.Selection) : NightmareRules.ActiveWeeklySlot(now);
			if (dungeonSlot == null)
			{
				await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 22), ct);
				return;
			}
			string entryPeriod = (flag3 ? PvfNightmareCatalog.MonthlyPeriod(now) : text);
			created = new Conquest115Run(NightmareRules, flag3, dungeonSlot.Index, dungeonSlot.DungeonId, NightmareScene(dungeonSlot.DungeonId, flag3), entryPeriod, owner.Character, flag2, members2, entry, now);
		}
		else
		{
			switch (kind)
			{
			case Conquest115Run.Kind.EmberResistance:
			{
				PvfEmberResistanceCatalog.RouteGroup routeGroup = EmberRules.PickRoute(Random);
				created = new Conquest115Run(EmberRules, routeGroup, EmberScene(routeGroup.Dungeons[0]), text, owner.Character, flag2, members2, entry, now);
				break;
			}
			case Conquest115Run.Kind.WorldBoss:
			{
				PvfWorldBossCatalog.BossRotation bossRotation = WorldBossRules.ActiveRotation(now);
				int selectedDgn = (int)party.Options.Selection;
				int num7;
				uint num8;
				if (selectedDgn > 0 && WorldBossRules.Rotations.Any((PvfWorldBossCatalog.BossRotation r) => r.NormalDungeonId == selectedDgn || r.ChallengeDungeonId == selectedDgn || r.ExerciseNormalDungeonId == selectedDgn || r.ExerciseChallengeDungeonId == selectedDgn))
				{
					bossRotation = WorldBossRules.RotationForDungeon(selectedDgn);
					num7 = selectedDgn;
					num8 = ((num7 == bossRotation.ChallengeDungeonId || num7 == bossRotation.ExerciseChallengeDungeonId) ? 1u : 0u);
				}
				else
				{
					num8 = worldBossSelectedModes.GetValueOrDefault(owner.Character, 0u);
					num7 = ((num8 == 1) ? bossRotation.ChallengeDungeonId : bossRotation.NormalDungeonId);
				}
				created = new Conquest115Run(WorldBossRules, bossRotation, num7, num8, WorldBossScene(num7), text, owner.Character, flag2, members2, entry, now);
				break;
			}
			case Conquest115Run.Kind.DreamTower:
			{
				string monthPeriod = PvfNightmareCatalog.MonthlyPeriod(now);
				PvfDreamTowerCatalog.FloorInfo floorInfo = ((party.Options.Selection != 0) ? DreamTowerRules.FloorByDungeon(checked((int)party.Options.Selection)) : null);
				if (floorInfo == null)
				{
					floorInfo = DreamTowerRules.Floors.FirstOrDefault((PvfDreamTowerCatalog.FloorInfo f) => !runs.IsDreamTowerFloorCleared(owner, monthPeriod, f.DungeonId)) ?? DreamTowerRules.Floors[^1];
				}
				created = new Conquest115Run(DreamTowerRules, floorInfo, DreamTowerScene(floorInfo.Level), monthPeriod, owner.Character, flag2, members2, entry, now);
				break;
			}
			default:
			{
				int rotationIndex = finalTrialRules.SelectRotation(Random);
				int index3 = finalTrialRules.NormalTrials[0].Index;
				int index4 = finalTrialRules.RollSpecialTrial(Random).Index;
				created = new Conquest115Run(finalTrialRules, finalTrialScene(0, null), text, owner.Character, flag2, members2, entry, rotationIndex, index3, index4, now);
				break;
			}
			}
		}
		if (retry != null && !Commit(owner, retry.RunId, $"retry:{retry.Attempt}", now, (Conquest115Run next) =>
		{
			if (next.Attempt != retry.Attempt || next.State != Conquest115Run.RunState.Rewarding)
			{
				throw new InvalidDataException("Conquest retry not in result phase");
			}
			foreach (Conquest115Battle.Participant member5 in retry.Members)
			{
				if (next.Owns(member5.Account, member5.Character, member5.Connection.ConnectionId))
				{
					Conquest115Run.Member? member4 = next.FindMember(member5.Character);
					if ((object)member4 != null && member4.Claimed && next.MarkExited(member5.Character))
					{
						continue;
					}
				}
				throw new InvalidDataException("Conquest retry requires delivered party rewards");
			}
			if (!next.Closed)
			{
				throw new InvalidDataException("Conquest retry roster changed");
			}
		}))
		{
			return;
		}
		string key2 = RequestKey(c, frame, (retry == null) ? "create" : ("retry:" + retry.RunId));
		bool admitted = false;
		try
		{
			admitted = runs.Create(owner, created, dictionary, key2, frame.ToArray(), new byte[1] { 1 }) != null;
		}
		finally
		{
			if (!admitted && retry != null)
			{
				await adventure.AcknowledgeLegionResult(c, 1, 2, ct).ConfigureAwait(continueOnCapturedContext: false);
				await AdvanceAsync(retry.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		if (!admitted)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"C2285 rejected kind={kind}: runs.Create returned null (stale lock or quota)", c.ConnectionId);
			if (retry == null)
			{
				await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: false, 22), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			return;
		}
		if (retry != null)
		{
			parties.ReleaseRun(retry.RunId, disband: false);
			foreach (Conquest115Battle.Participant member6 in retry.Members)
			{
				if (member6.Connection.QuestAdventure == member6.State)
				{
					member6.Connection.QuestAdventure = null;
				}
			}
			RemoveRuntime(retry.RunId);
		}
		runId = created.Id.ToString("N");
		party = parties.BindRun(c, runId);
		members = party.Members;
		foreach (Cn115PartyDirectory.Member member2 in members)
		{
			if (member2.Connection != null)
			{
				connections[member2.Character] = member2.Connection;
			}
		}
		active[runId] = owner;
		if (retry == null)
		{
			await Send(c, 1, 2285, Conquest115Cn115.StartReply(accepted: true, 0), ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			StartTimer();
			await AcknowledgeNavigationAsync(retry.Members, 0, ct).ConfigureAwait(continueOnCapturedContext: false);
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"F10 admitted members={party.Members.Length}", c.ConnectionId);
		}
		if (PublishParty != null)
		{
			await PublishParty(party, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (ConquestEntries != null)
		{
			Cn115PartyDirectory.Member[] members3 = party.Members;
			foreach (Cn115PartyDirectory.Member member3 in members3)
			{
				if (member3.Connection != null)
				{
					CharacterRecord characterRecord2 = characters.Find(member3.Account, member3.Character);
					if ((object)characterRecord2 != null)
					{
						await ConquestEntries.SendAsync(member3.Connection, characterRecord2, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			}
		}
		StartTimer();
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleFinalTrialCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "final-trial")
		{
			await Send(c, 1, opcode, Conquest115Cn115.EncodeFinalTrialReply(accepted: false, 18), ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		string runId = savedSpecialDungeon.RunId;
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
		DateTimeOffset now = Clock.GetUtcNow();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		byte[] array = ((frame.Length > 13) ? Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
		string key = RequestKey(c, frame, $"ft:{opcode}");
		switch (opcode)
		{
		case 2422:
		{
			Conquest115Cn115.FinalTrialSelectionRequest req;
			try
			{
				req = Conquest115Cn115.ParseFinalTrialSelectTrial(array);
			}
			catch (InvalidDataException)
			{
				await Send(c, 1, opcode, Conquest115Cn115.EncodeFinalTrialReply(accepted: false, 3), ct).ConfigureAwait(continueOnCapturedContext: false);
				break;
			}
			bool flag = Commit(owner, runId, key, now, (Conquest115Run next) =>
			{
				if (!next.SelectFinalTrialOption(owner.Character, c.ConnectionId, req.Group, req.TrialIndex, now))
				{
					throw new InvalidDataException("Invalid Final Trial option");
				}
			});
			await Send(c, 1, opcode, Conquest115Cn115.EncodeFinalTrialReply(flag, (ushort)((!flag) ? 19 : 0)), ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
		case 2423:
		{
			bool flag2 = Commit(owner, runId, key, now, (Conquest115Run next) =>
			{
				if (!next.EnterNextFinalTrialFloor(owner.Character, c.ConnectionId, now, finalTrialScene))
				{
					throw new InvalidDataException($"Cannot enter next Final Trial floor (state={next.State}, floor={next.Floor}, cleared={next.ClearedFloors})");
				}
			});
			await Send(c, 1, opcode, Conquest115Cn115.EncodeFinalTrialReply(flag2, (ushort)((!flag2) ? 21 : 0)), ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
		case 2424:
			if (array.Length >= 5)
			{
				Conquest115Cn115.ParseFinalTrialFloorAction(array);
			}
			await Send(c, 1, opcode, Conquest115Cn115.EncodeFinalTrialReply(accepted: true, 0), ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			break;
		}
	}

	private async Task<bool> HandleKrakenAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 29)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				SpecialDungeonOwner owner = Owner(c);
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
				if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "azure-main")
				{
					return false;
				}
				string runId = savedSpecialDungeon.RunId;
				QuestAdventureState questAdventure = c.QuestAdventure;
				Conquest115Battle battle = questAdventure?.Conquest115;
				if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
				{
					return true;
				}
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 2275, frame.Span.Slice(13), encrypt: false);
				AzureMainCn115.KrakenRequest req;
				try
				{
					req = AzureMainCn115.ParseKraken(array);
				}
				catch (InvalidDataException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "C2275 Kraken parse failed: " + ex.Message, c.ConnectionId);
					return true;
				}
				DateTimeOffset now = Clock.GetUtcNow();
				string key = RequestKey(c, frame, $"kraken:{req.Monster}:{req.X}:{req.Y}");
				bool flag = Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.ReportKraken(owner.Character, c.ConnectionId, battle.Attempt, req, now))
					{
						throw new InvalidDataException($"Kraken report rejected monster={req.Monster} pos=({req.X},{req.Y}) delta={req.Delta}");
					}
				});
				await Send(c, 1, 2275, new byte[1] { flag ? ((byte)1) : ((byte)0) }, ct).ConfigureAwait(continueOnCapturedContext: false);
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
		}
		return false;
	}

	private async Task<bool> HandleMoonLakeFeverAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "moon-lake")
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		QuestAdventureState questAdventure = c.QuestAdventure;
		Conquest115Battle battle = questAdventure?.Conquest115;
		if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
		{
			await Send(c, 1, 2277, Conquest115Cn115.EncodeMoonLakeFeverReply(accepted: false), ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		uint score = 0u;
		string key = RequestKey(c, frame, "moonlake-fever");
		bool flag = Commit(owner, runId, key, now, (Conquest115Run next) =>
		{
			if (!next.TriggerMoonLakeFever(owner.Character, c.ConnectionId, battle.Attempt, now, out score))
			{
				throw new InvalidDataException("Moon Lake fever gauge empty or unavailable");
			}
		});
		byte[] reply = Conquest115Cn115.EncodeMoonLakeFeverReply(flag, score);
		if (!flag)
		{
			await Send(c, 1, 2277, reply, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
			{
				try
				{
					await Send(p.Connection, 1, 2277, reply, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					Warn(ex, p.Connection);
				}
			}
		}
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
		return true;
	}

	private async Task<bool> HandleMoonLakeZermioAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 21)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				SpecialDungeonOwner owner = Owner(c);
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
				if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "moon-lake")
				{
					return false;
				}
				string runId = savedSpecialDungeon.RunId;
				QuestAdventureState questAdventure = c.QuestAdventure;
				Conquest115Battle battle = questAdventure?.Conquest115;
				if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
				{
					return true;
				}
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 2278, frame.Span.Slice(13), encrypt: false);
				Conquest115Cn115.MoonLakeZermioReport report;
				try
				{
					report = Conquest115Cn115.ParseMoonLakeZermio(array);
				}
				catch (InvalidDataException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "C2278 Zermio parse failed: " + ex.Message, c.ConnectionId);
					return true;
				}
				DateTimeOffset now = Clock.GetUtcNow();
				string key = RequestKey(c, frame, $"moonlake-zermio:{report.Hp}:{report.Param}");
				if (Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.ReportMoonLakeZermio(owner.Character, c.ConnectionId, battle.Attempt, report, now))
					{
						throw new InvalidDataException("Moon Lake Zermio escape report rejected");
					}
				}))
				{
					Conquest115Run conquest115Run = runs.Find(owner, runId, now);
					if (conquest115Run != null && battle.Attempt == conquest115Run.Attempt)
					{
						Cn115QuestAdventure.RefreshConquest115(battle, conquest115Run);
					}
				}
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
		}
		return false;
	}

	private async Task<bool> HandleZodiacSpawnMonsterAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 29 && (frame.Length - 13) % 8 == 0)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				SpecialDungeonOwner owner = Owner(c);
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
				if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "grand-turtle-library")
				{
					return false;
				}
				string runId = savedSpecialDungeon.RunId;
				QuestAdventureState questAdventure = c.QuestAdventure;
				Conquest115Battle battle = questAdventure?.Conquest115;
				if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
				{
					return true;
				}
				Conquest115Cn115.ZodiacLibrarySpawnRequest req;
				try
				{
					byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, Conquest115Cn115.ZodiacLibrarySpawnMonster, frame.Span.Slice(13), encrypt: false);
					req = Conquest115Cn115.ParseZodiacLibrarySpawnMonster(array);
				}
				catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "C2372 Zodiac spawn parse failed: " + ex.Message, c.ConnectionId);
					return true;
				}
				if (req.Mode == 1)
				{
					// Client summon confirmation emitted by DNF(1).exe sub_1450bcbd0 after spawning from N2194.
					return true;
				}
				DateTimeOffset now = Clock.GetUtcNow();
				BakalBattleCn115.Monster? spawned = null;
				string key = RequestKey(c, frame, $"zodiac-spawn:{req.MonsterId}:{req.X}:{req.Y}");
				Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.SpawnZodiacDynamicMonster(owner.Character, c.ConnectionId, battle.Attempt, req.MonsterId, req.X, req.Y, now, out spawned))
					{
						throw new InvalidDataException($"Zodiac Library C2372 spawn rejected monster={req.MonsterId} pos=({req.X},{req.Y})");
					}
				});
				if (spawned != null)
				{
					byte[] spawnBody = BakalBattleCn115.EncodeMonsters(new BakalBattleCn115.Monster[1] { spawned });
					foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
					{
						try
						{
							await Send(p.Connection, 0, 2194, spawnBody, ct).ConfigureAwait(continueOnCapturedContext: false);
						}
						catch (IOException ex)
						{
							Warn(ex, p.Connection);
						}
					}
					log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Zodiac Library C2372 spawned monster={req.MonsterId} actor={spawned.Actor} room=({spawned.X},{spawned.Y}) pos=({req.X},{req.Y})", c.ConnectionId);
				}
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
		}
		return false;
	}

	private async Task<bool> HandleZodiacGetBuffAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 29 && (frame.Length - 13) % 16 == 0)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				SpecialDungeonOwner owner = Owner(c);
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
				if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "grand-turtle-library")
				{
					return false;
				}
				string runId = savedSpecialDungeon.RunId;
				QuestAdventureState questAdventure = c.QuestAdventure;
				Conquest115Battle battle = questAdventure?.Conquest115;
				if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
				{
					return true;
				}
				int slot;
				try
				{
					byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, Conquest115Cn115.ZodiacLibraryGetBuff, frame.Span.Slice(13), encrypt: false);
					slot = Conquest115Cn115.ParseZodiacLibraryGetBuff(array);
				}
				catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "C2392 Zodiac buff parse failed: " + ex.Message, c.ConnectionId);
					return true;
				}
				DateTimeOffset now = Clock.GetUtcNow();
				string key = RequestKey(c, frame, $"zodiac-buff:{slot}");
				Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.AcquireZodiacMemoryBuff(owner.Character, c.ConnectionId, battle.Attempt, slot, now))
					{
						throw new InvalidDataException($"Zodiac Library memory buff acquire rejected slot={slot}");
					}
				});
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
		}
		return false;
	}

	private async Task<bool> HandleTempleOfDeathCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return false;
		}
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "temple-of-death")
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		Conquest115Battle battle = c.QuestAdventure?.Conquest115;
		byte[] array = ((frame.Length > 13) ? Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
		DateTimeOffset now = Clock.GetUtcNow();
		switch (opcode)
		{
		case 2268:
		{
			bool flag2 = true;
			if (battle != null)
			{
				string key3 = RequestKey(c, frame, "tod-phase-clear");
				flag2 = Commit(owner, runId, key3, now, (Conquest115Run next) =>
				{
					if (!next.AdvanceTemplePhaseClear(owner.Character, c.ConnectionId, battle.Attempt, now))
					{
						throw new InvalidDataException("Temple of Death phase clear unavailable");
					}
				});
			}
			await Send(c, 1, opcode, new byte[1] { flag2 ? ((byte)1) : ((byte)0) }, ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		case 2269:
		{
			Conquest115Cn115.TempleOfDeathMonsterGroupRequest req = Conquest115Cn115.ParseTempleOfDeathMonsterGroupRequest(array);
			BakalBattleCn115.Monster[] spawned = Array.Empty<BakalBattleCn115.Monster>();
			if (battle != null)
			{
				string key2 = RequestKey(c, frame, $"tod-group:{req.X}:{req.Y}:{req.GroupIndex}");
				Commit(owner, runId, key2, now, (Conquest115Run next) =>
				{
					if (!next.SpawnTempleMonsterGroup(owner.Character, c.ConnectionId, battle.Attempt, req.MapId, req.GroupIndex, req.X, req.Y, now, out spawned))
					{
						throw new InvalidDataException($"Temple of Death group spawn rejected ({req.X},{req.Y}) group={req.GroupIndex}");
					}
				});
			}
			await Send(c, 1, opcode, Conquest115Cn115.EncodeTempleOfDeathInteractReply(req.MapId, req.GroupIndex, req.X, req.Y), ct).ConfigureAwait(continueOnCapturedContext: false);
			if (battle != null && spawned.Length != 0)
			{
				byte[] spawnBody = BakalBattleCn115.EncodeMonsters(spawned);
				foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
				{
					try
					{
						await Send(p.Connection, 0, 2194, spawnBody, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (IOException ex)
					{
						Warn(ex, p.Connection);
					}
				}
			}
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		case 2270:
		{
			int objType = ((array.Length >= 5) ? Conquest115Cn115.ParseTempleOfDeathSurvivalSupportRequest(array) : 0);
			bool flag = false;
			if (battle != null && objType > 0)
			{
				string key = RequestKey(c, frame, $"tod-support:{objType}");
				flag = Commit(owner, runId, key, now, (Conquest115Run next) =>
				{
					if (!next.ActivateTempleSurvivalSupport(owner.Character, c.ConnectionId, battle.Attempt, objType, Random, now))
					{
						throw new InvalidDataException($"Temple of Death survival support {objType} rejected");
					}
				});
			}
			await Send(c, 1, opcode, new byte[1] { flag ? ((byte)1) : ((byte)0) }, ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		case 2271:
		{
			int id = ((array.Length >= 5) ? BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(1)) : 0);
			short x = (short)((array.Length >= 7) ? BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(5)) : 0);
			short y = (short)((array.Length >= 9) ? BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(7)) : 0);
			await Send(c, 1, opcode, Conquest115Cn115.EncodeTempleOfDeathSupportReply(id, x, y), ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		default:
			return false;
		}
	}

	private async Task<bool> HandleTempleOfDeathVoteAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return false;
		}
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "temple-of-death")
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		QuestAdventureState questAdventure = c.QuestAdventure;
		Conquest115Battle battle = questAdventure?.Conquest115;
		if (questAdventure == null || battle == null || !questAdventure.Loaded || battle.RunId != runId)
		{
			return false;
		}
		Conquest115Battle.Participant actor = battle.Members.SingleOrDefault((Conquest115Battle.Participant p) => p.Connection == c);
		if (actor == null || actor.State != questAdventure || actor.Character != specialDungeonOwner.Character || c.Disconnected.IsCancellationRequested)
		{
			return false;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		switch (opcode)
		{
		case 2272:
		{
			InaeCn115.MapVote req = InaeCn115.ParseMapVote(array);
			int reqGroupIndex = ((req.Body.Length >= 41) ? BinaryPrimitives.ReadInt32LittleEndian(req.Body.AsSpan(37)) : (-1));
			Conquest115Battle.Participant[] voters = battle.Members.Where((Conquest115Battle.Participant p) => p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested).ToArray();
			byte[] seats = voters.Select((Conquest115Battle.Participant v) => v.Seat).Distinct().ToArray();
			if (templeVotes.TryGetValue(runId, out var currentVote))
			{
				// A duplicate start may refresh the initiator, never reset the other seats or timer.
				if (currentVote.SameStart(actor.Seat, req, utcNow))
				{
					await Send(c, 1, opcode, new byte[1] { 1 }, ct);
					await Send(c, 0, 2619, InaeCn115.EncodeMapVoteState(currentVote.Choices), ct);
				}
				else await Send(c, 1, opcode, new byte[3] { 0, 1, 0 }, ct);
				return true;
			}
			TempleVoteState vote = new TempleVoteState(req, utcNow.AddSeconds(8.5), actor.Seat);
			byte[] array2 = seats;
			foreach (byte b in array2)
			{
				vote.Choices[b] = ((b == actor.Seat) ? new bool?(true) : ((bool?)null));
			}
			templeVotes[runId] = vote;
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"TempleOfDeath vote start C2272 id={req.Id} kind={req.Kind} pos=({req.X},{req.Y}) map={req.Map} group={reqGroupIndex} voters=[{string.Join(',', seats)}]", c.ConnectionId);
			await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			await BroadcastTempleVoteAsync(voters, 2618, InaeCn115.EncodeMapVoteStart(req, seats), ct).ConfigureAwait(continueOnCapturedContext: false);
			await BroadcastTempleVoteAsync(voters, 2619, InaeCn115.EncodeMapVoteState(vote.Choices), ct).ConfigureAwait(continueOnCapturedContext: false);
			if (vote.Choices.Values.All((bool? v) => v == true))
			{
				await ResolveTempleVotePassedAsync(runId, battle, vote, specialDungeonOwner, utcNow, advanceAfter: true, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			return true;
		}
		case 2273:
		{
			bool agree = InaeCn115.ParseMapBallot(array);
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"TempleOfDeath vote ballot C2273 seat={actor.Seat} agree={agree}", c.ConnectionId);
			if (!templeVotes.TryGetValue(runId, out TempleVoteState vote) || !vote.TryCast(actor.Seat, agree, utcNow))
			{
				await Send(c, 1, opcode, new byte[3] { 0, 1, 0 }, ct);
				return true;
			}
			Conquest115Battle.Participant[] voters = battle.Members.Where((Conquest115Battle.Participant p) => p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested).ToArray();
			HashSet<byte> activeSeats = voters.Select((Conquest115Battle.Participant v) => v.Seat).ToHashSet();
			foreach (byte staleSeat in vote.Choices.Keys.Where((byte s) => !activeSeats.Contains(s)).ToArray())
			{
				vote.Choices.Remove(staleSeat);
			}
			// Do not let the timeout path approve a negative vote if delivery is interrupted.
			if (!agree) templeVotes.Remove(runId);
			await Send(c, 1, opcode, new byte[1] { 1 }, ct);
			await BroadcastTempleVoteAsync(voters, 2619, InaeCn115.EncodeMapVoteState(vote.Choices), ct).ConfigureAwait(continueOnCapturedContext: false);
			if (!agree)
			{
				await BroadcastTempleVoteAsync(voters, 2620, InaeCn115.EncodeMapVoteResult(vote.Request, moved: false), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else if (vote.Choices.Values.All((bool? v) => v == true))
			{
				await ResolveTempleVotePassedAsync(runId, battle, vote, specialDungeonOwner, utcNow, advanceAfter: true, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			return true;
		}
		default:
			return false;
		}
	}

	private async Task ResolveTempleVotePassedAsync(string runId, Conquest115Battle battle, TempleVoteState vote, SpecialDungeonOwner owner, DateTimeOffset now, bool advanceAfter, CancellationToken ct)
	{
		templeVotes.Remove(runId);
		Conquest115Battle.Participant[] voters = battle.Members.Where((Conquest115Battle.Participant p) => p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested).ToArray();
		await BroadcastTempleVoteAsync(voters, 2620, InaeCn115.EncodeMapVoteResult(vote.Request, moved: true), ct).ConfigureAwait(continueOnCapturedContext: false);
		if (vote.Request.Kind == 1 || vote.Request.Kind == 2)
		{
			int groupIndex = ((vote.Request.Body.Length >= 41) ? BinaryPrimitives.ReadInt32LittleEndian(vote.Request.Body.AsSpan(37)) : (-1));
			uint mapId = ((vote.Request.Map > 0) ? checked((uint)vote.Request.Map) : 0u);
			BakalBattleCn115.Monster[] spawned = Array.Empty<BakalBattleCn115.Monster>();
			string key = $"tod-vote-spawn:{battle.Attempt}:{vote.Request.Id}:{vote.Request.X}:{vote.Request.Y}:{groupIndex}";
			bool ok = Commit(owner, runId, key, now, (Conquest115Run next) =>
			{
				if (!next.SpawnTempleVoteMonsterGroup(battle.Attempt, mapId, groupIndex, vote.Request.Id, vote.Request.X, vote.Request.Y, now, out spawned))
				{
					throw new InvalidDataException($"Temple of Death vote spawn rejected id={vote.Request.Id} ({vote.Request.X},{vote.Request.Y}) group={groupIndex}");
				}
			});
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"TempleOfDeath vote passed id={vote.Request.Id} kind={vote.Request.Kind} pos=({vote.Request.X},{vote.Request.Y}) group={groupIndex} ok={ok} spawned={spawned.Length}", 0L);
			if (spawned.Length != 0)
			{
				byte[] spawnBody = BakalBattleCn115.EncodeMonsters(spawned);
				foreach (Conquest115Battle.Participant p in voters)
				{
					try
					{
						await Send(p.Connection, 0, 2194, spawnBody, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (IOException ex)
					{
						Warn(ex, p.Connection);
					}
				}
			}
			if (advanceAfter)
			{
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		else
		{
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"TempleOfDeath vote passed id={vote.Request.Id} kind={vote.Request.Kind} pos=({vote.Request.X},{vote.Request.Y})", 0L);
		}
	}

	private async Task BroadcastTempleVoteAsync(IEnumerable<Conquest115Battle.Participant> recipients, ushort opcode, byte[] body, CancellationToken ct)
	{
		foreach (Conquest115Battle.Participant p in recipients)
		{
			try
			{
				await Send(p.Connection, 0, opcode, body, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (IOException ex)
			{
				Warn(ex, p.Connection);
			}
		}
	}

	private async Task<bool> HandleNightmareChallengeRetryAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "unshackled-nightmare-challenge")
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		string key = RequestKey(c, frame, "nm-challenge-retry");
		bool ok = Commit(owner, runId, key, now, (Conquest115Run next) =>
		{
			if (!next.RetryNightmareChallenge(owner.Character, c.ConnectionId, now))
			{
				throw new InvalidDataException("Nightmare Challenge retry unavailable");
			}
		});
		await Send(c, 1, 2316, new byte[1] { ok ? ((byte)1) : ((byte)0) }, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (ok)
		{
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		return true;
	}

	private async Task<bool> HandleEmberCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "defiance-of-afterglow")
		{
			return false;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		switch (opcode)
		{
		case 2471:
		{
			Conquest115Cn115.EmberCardRequest req;
			try
			{
				req = Conquest115Cn115.ParseEmberCardRequest(array);
			}
			catch (InvalidDataException)
			{
				return true;
			}
			string key2 = RequestKey(c, frame, $"ember-card:{req.Action}:{req.Slot}:{req.CardId}");
			Commit(owner, runId, key2, now, (Conquest115Run next) =>
			{
				if (!next.ApplyEmberCardAction(owner.Character, c.ConnectionId, req, Random, now))
				{
					throw new InvalidDataException("Ember card action rejected");
				}
			});
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		case 2472:
		{
			long dmg;
			try
			{
				dmg = Conquest115Cn115.ParseEmberDamageReport(array);
			}
			catch (InvalidDataException)
			{
				return true;
			}
			string key = RequestKey(c, frame, $"ember-dmg:{dmg}");
			Commit(owner, runId, key, now, (Conquest115Run next) =>
			{
				if (!next.RecordEmberDamage(owner.Character, c.ConnectionId, dmg, now))
				{
					throw new InvalidDataException("Ember damage report rejected");
				}
			});
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		default:
			return false;
		}
	}

	internal static bool TryWorldBossMode(ReadOnlySpan<byte> body, out uint mode)
	{
		mode = 0;
		// One u32 plus block padding. Invalid traffic must not reset an existing mode.
		if (body.Length is not (4 or 8 or 16)) return false;
		mode = Conquest115Cn115.ParseWorldBossModeSelect(body);
		return mode is 0 or 1;
	}

	private async Task<bool> HandleWorldBossCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (WorldBossRules != null)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length >= 13)
			{
				SpecialDungeonOwner owner = Owner(c);
				DateTimeOffset now = Clock.GetUtcNow();
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
				switch (opcode)
				{
				case 2353:
				{
					if (!TryWorldBossMode(array, out uint mode))
					{
						await Send(c, 1, 2353, new byte[3] { 0, 1, 0 }, ct);
						return true;
					}
					worldBossSelectedModes[owner.Character] = mode;
					await Send(c, 1, 2353, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
					PvfWorldBossCatalog.BossRotation rot = WorldBossRules.ActiveRotation(now);
					await Send(c, 0, 2762, Conquest115Cn115.EncodeWorldBossMode(mode), ct).ConfigureAwait(continueOnCapturedContext: false);
					await Send(c, 0, 2763, Conquest115Cn115.EncodeWorldBossGauge((uint)rot.RotationNo, worldBossTotalNormalDamage, (uint)rot.RotationNo, worldBossTotalChallengeDamage), ct).ConfigureAwait(continueOnCapturedContext: false);
					await Send(c, 0, 2768, Conquest115Cn115.EncodeWorldBossRecord(new Conquest115Cn115.WorldBossRecordSnapshot((mode == 1) ? 1 : 0, 0uL, 0uL, 0uL, 1u, 1u, HasRecord: false, HasRankReward: false)), ct).ConfigureAwait(continueOnCapturedContext: false);
					return true;
				}
				case 2352:
					return true;
				default:
				{
					SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
					if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "world-boss-contagion")
					{
						return false;
					}
					string runId = savedSpecialDungeon.RunId;
					switch (opcode)
					{
					case 2351:
					{
						Conquest115Cn115.WorldBossDamageSync sync;
						try
						{
							sync = Conquest115Cn115.ParseWorldBossDamageSync(array);
						}
						catch (InvalidDataException)
						{
							return true;
						}
						string key2 = RequestKey(c, frame, $"wb-dmg:{sync.CurrentDamage}:{sync.TotalDamage}");
						Commit(owner, runId, key2, now, (Conquest115Run next) =>
						{
							ulong worldBossDamage = next.WorldBossDamage;
							if (!next.RecordWorldBossDamage(owner.Character, c.ConnectionId, sync.CurrentDamage, sync.TotalDamage, now))
							{
								throw new InvalidDataException("World Boss damage sync rejected");
							}
							long num = (long)Math.Min(9223372036854775807uL, next.WorldBossDamage - worldBossDamage);
							if (num > 0)
							{
								if (next.WorldBossMode == 1)
								{
									Interlocked.Add(ref worldBossTotalChallengeDamage, num);
								}
								else
								{
									Interlocked.Add(ref worldBossTotalNormalDamage, num);
								}
							}
						});
						await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
						return true;
					}
					case 2350:
					{
						ulong score;
						try
						{
							score = ((array.Length >= 8) ? Conquest115Cn115.ParseWorldBossScoreSubmit(array) : 0uL);
						}
						catch (InvalidDataException)
						{
							return true;
						}
						string key = RequestKey(c, frame, $"wb-score:{score}");
						long damageDelta = 0L;
						uint modeForDelta = 0u;
						if (CommitWithRewardFreeze(owner, runId, key, now, (Conquest115Run next) =>
						{
							ulong prevDamage = next.WorldBossDamage;
							if (!next.SubmitWorldBossScore(owner.Character, c.ConnectionId, score, now))
							{
								throw new InvalidDataException("World Boss score submit rejected");
							}
							damageDelta = (long)Math.Min(9223372036854775807uL, next.WorldBossDamage - prevDamage);
							modeForDelta = next.WorldBossMode;
						}) && damageDelta > 0)
						{
							if (modeForDelta == 1)
							{
								Interlocked.Add(ref worldBossTotalChallengeDamage, damageDelta);
							}
							else
							{
								Interlocked.Add(ref worldBossTotalNormalDamage, damageDelta);
							}
						}
						await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
						return true;
					}
					default:
						return false;
					}
				}
				}
			}
		}
		return false;
	}

	private byte[] BuildDreamTowerTownSnapshot(SpecialDungeonOwner owner, DateTimeOffset now, Conquest115Run? activeRun = null)
	{
		PvfDreamTowerCatalog dreamTowerRules = DreamTowerRules;
		string monthPeriod = PvfNightmareCatalog.MonthlyPeriod(now);
		Conquest115Cn115.DreamTowerFloorRecord[] array = new Conquest115Cn115.DreamTowerFloorRecord[dreamTowerRules.Floors.Length];
		ulong num = 0uL;
		uint num2 = 1u;
		for (int i = 0; i < dreamTowerRules.Floors.Length; i++)
		{
			PvfDreamTowerCatalog.FloorInfo floorInfo = dreamTowerRules.Floors[i];
			bool flag = runs.IsDreamTowerFloorCleared(owner, monthPeriod, floorInfo.DungeonId);
			uint num3 = (flag ? 10000u : 0u);
			long num4 = (flag ? floorInfo.Score : 0);
			if (activeRun != null && activeRun.ContentKind == Conquest115Run.Kind.DreamTower && activeRun.DreamTowerFloor == floorInfo.Level)
			{
				uint num5 = checked((uint)(activeRun.DreamTowerProgressPercent * 100));
				if (num5 > num3)
				{
					num3 = num5;
				}
				if (activeRun.DreamTowerProgressPercent >= 100)
				{
					flag = true;
				}
				if ((long)activeRun.DreamTowerScore > num4)
				{
					num4 = (long)activeRun.DreamTowerScore;
				}
			}
			array[i] = new Conquest115Cn115.DreamTowerFloorRecord(flag, num3, num4);
			num += checked((ulong)Math.Max(0L, num4));
			if (flag && floorInfo.Level >= num2)
			{
				num2 = checked((uint)Math.Min(dreamTowerRules.Floors.Length, floorInfo.Level + 1));
			}
		}
		return Conquest115Cn115.EncodeDreamTowerTownInfo(new Conquest115Cn115.DreamTowerTownSnapshot(num, num2, array));
	}

	private int DreamTowerClearedMask(SpecialDungeonOwner owner, DateTimeOffset now)
	{
		if (DreamTowerRules == null)
		{
			return 0;
		}
		string monthPeriod = PvfNightmareCatalog.MonthlyPeriod(now);
		int num = 0;
		for (int i = 0; i < DreamTowerRules.Floors.Length && i < 30; i++)
		{
			if (runs.IsDreamTowerFloorCleared(owner, monthPeriod, DreamTowerRules.Floors[i].DungeonId))
			{
				num |= 1 << i;
			}
		}
		return num;
	}

	private async Task<bool> HandleDreamTowerCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (DreamTowerRules != null)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length >= 13)
			{
				SpecialDungeonOwner owner = Owner(c);
				DateTimeOffset now = Clock.GetUtcNow();
				if (opcode == 2282)
				{
					await Send(c, 0, 2626, BuildDreamTowerTownSnapshot(owner, now), ct).ConfigureAwait(continueOnCapturedContext: false);
					return true;
				}
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
				if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || savedSpecialDungeon.Content != "memory-of-feat")
				{
					return false;
				}
				string runId = savedSpecialDungeon.RunId;
				byte[] array = ((frame.Length > 13) ? Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
				switch (opcode)
				{
				case 2281:
				{
					Conquest115Cn115.DreamTowerHpReport report;
					try
					{
						report = Conquest115Cn115.ParseDreamTowerHpReport(array);
					}
					catch (InvalidDataException)
					{
						return true;
					}
					string key2 = RequestKey(c, frame, $"dt-hp:{report.MonsterId}:{report.CurrentHp}");
					Commit(owner, runId, key2, now, (Conquest115Run next) =>
					{
						if (!next.RecordDreamTowerHp(owner.Character, c.ConnectionId, report, now))
						{
							throw new InvalidDataException("Dream Tower HP report rejected");
						}
					});
					Conquest115Run updated = runs.Find(owner, runId, now);
					if (updated != null)
					{
						await Send(c, 0, 2629, updated.EncodeDreamTowerMilestones(), ct).ConfigureAwait(continueOnCapturedContext: false);
						await Send(c, 0, 2626, BuildDreamTowerTownSnapshot(owner, now, updated), ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					return true;
				}
				case 2283:
				{
					ulong score = ((array.Length >= 8) ? BinaryPrimitives.ReadUInt64LittleEndian(array) : 0);
					string key = RequestKey(c, frame, $"dt-score:{score}");
					CommitWithRewardFreeze(owner, runId, key, now, (Conquest115Run next) =>
					{
						if (!next.SubmitDreamTowerScore(owner.Character, c.ConnectionId, score, now))
						{
							throw new InvalidDataException("Dream Tower score submit rejected");
						}
					});
					await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
					return true;
				}
				default:
					return false;
				}
			}
		}
		return false;
	}

	private async Task<bool> HandleAbandonAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner owner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || !Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content))
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		string key = RequestKey(c, frame, "abandon");
		if (Commit(owner, runId, key, now, (Conquest115Run next) =>
		{
			if (!next.Abandon(owner.Character, c.ConnectionId, now))
			{
				throw new InvalidDataException("Conquest 115 abandon unavailable");
			}
		}))
		{
			await Send(c, 1, 1736, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
		return true;
	}

	private async Task<bool> HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		SpecialDungeonOwner specialDungeonOwner = Owner(c);
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character);
		if (savedSpecialDungeon == null || savedSpecialDungeon.Closed || !Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content))
		{
			return false;
		}
		string runId = savedSpecialDungeon.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		Conquest115Run conquest115Run = runs.Find(specialDungeonOwner, runId, now);
		bool flag = conquest115Run == null;
		if (!flag)
		{
			Conquest115Run.RunState state = conquest115Run.State;
			bool flag2 = (uint)(state - 4) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return true;
		}
		if (conquest115Run.State == Conquest115Run.RunState.Succeeded)
		{
			Commit(specialDungeonOwner, runId, $"movie:{conquest115Run.Attempt}", now, (Conquest115Run next) =>
			{
				if (next.State == Conquest115Run.RunState.Succeeded)
				{
					next.EnterRewarding(now);
				}
			});
		}
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
		return true;
	}

	private async Task<bool> HandleLeavePartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null)
		{
			return false;
		}
		SpecialDungeonOwner owner = Owner(c);
		(long, long) depKey = (c.ConnectionId, owner.Character);
		if (departures.ContainsKey(depKey))
		{
			await RetryDeparturesAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if (party == null || !IsConquest115Party(party) || c.QuestAdventure != null)
		{
			return false;
		}
		PvfLegionCatalog.Area recruiting = RecruitingArea(KindForPartyMode(party.Options.Mode));
		Cn115PartyDirectory.Member member = party.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Character == owner.Character);
		bool departureQueued = false;
		string runId = party.RunId;
		if (runId != null)
		{
			DateTimeOffset now = Clock.GetUtcNow();
			Conquest115Run conquest115Run = runs.Find(owner, runId, now);
			if (conquest115Run != null && !conquest115Run.Closed)
			{
				bool committed = Commit(owner, runId, RequestKey(c, frame, "leave-party"), now, (Conquest115Run next) =>
				{
					Conquest115Run.RunState state = next.State;
					if ((uint)(state - 1) <= 2u)
					{
						if (!next.LeaveMember(owner.Account, owner.Character, c.ConnectionId, now))
						{
							throw new InvalidDataException("Conquest 115 leave party rejected");
						}
					}
					else if (!next.MarkExited(owner.Character))
					{
						throw new InvalidDataException("Conquest 115 exit party rejected");
					}
				});
				if (committed)
				{
					if (connections.TryGetValue(owner.Character, out GameConnectionState existingConn) && existingConn == c)
					{
						connections.Remove(owner.Character);
					}
					Conquest115Run? updated = runs.Find(owner, runId, now);
					ReassignActiveOwner(runId, updated);
					await PruneOrReleasePartyAfterMemberLeftAsync(runId, updated, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (member != null)
					{
						departures[depKey] = new Departure(party, member, recruiting);
						departureQueued = true;
					}
				}
				await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else
			{
				parties.ReleaseRun(runId, disband: false);
			}
		}
		else
		{
			Cn115PartyDirectory.Snapshot? remainingParty = parties.Leave(c);
			if ((object)remainingParty != null && PublishParty != null)
			{
				try
				{
					await PublishParty(remainingParty, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", ex.Message, 0L);
				}
			}
		}
		if (member != null)
		{
			if (!departureQueued && parties.Find(c) == null)
			{
				departures[depKey] = new Departure(party, member, recruiting);
			}
			if (departures.ContainsKey(depKey))
			{
				StartTimer();
				await RetryDeparturesAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		return true;
	}

	private async Task<bool> HandleCastleGateAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length == 21)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				if (c.QuestAdventure?.Conquest115 != null)
				{
					return true;
				}
				if (c.QuestAdventure != null)
				{
					return false;
				}
				ReadOnlySpan<byte> span = frame.Span;
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 15, span.Slice(13, span.Length - 13), encrypt: false);
				long? accountId = c.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault = accountId.GetValueOrDefault();
					accountId = c.Session.SelectedCharacterId;
					if (accountId.HasValue)
					{
						long valueOrDefault2 = accountId.GetValueOrDefault();
						await ReleaseDisconnectedSoloRunAsync(c, "gate-switch", ct).ConfigureAwait(continueOnCapturedContext: false);
						SavedSpecialDungeon savedSpecialDungeon = counters.Find(valueOrDefault, valueOrDefault2);
						if ((object)savedSpecialDungeon != null && !savedSpecialDungeon.Closed && Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content))
						{
							if (Cn115DungeonEntry.IsMenuRequest(array, c.PreviousQuestSettlement?.Id))
							{
								Conquest115Run? activeRun = runs.Find(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), savedSpecialDungeon.RunId, Clock.GetUtcNow(), advanceTime: false);
								string activeNotice = ((activeRun != null && activeRun.State == Conquest115Run.RunState.Retreated && activeRun.Entry.Server == c.Cn115ServerNo && activeRun.Entry.Channel == c.Cn115ChannelNo)
									? "当前征讨副本处于撤退状态，请由队长在队伍界面点击开始挑战继续，或先退出原队伍。"
									: "当前角色仍有未结束的征讨副本进度，请返回原频道继续挑战，或先退出原队伍。");
								c.QuestDungeonMenu = false;
								await Send(c, 0, 488, Cn110RaidWave3.Notice(activeNotice), ct).ConfigureAwait(continueOnCapturedContext: false);
							}
							return true;
						}
					}
				}
				if (!Cn115DungeonEntry.IsMenuRequest(array, c.PreviousQuestSettlement?.Id))
				{
					return false;
				}
				Conquest115Run.Kind? kind = null;
				if (InArea(c.QuestTownId, c.QuestTownArea, apostateRules.Recruiting, apostateRules.Waiting))
				{
					kind = Conquest115Run.Kind.ApostateCastle;
				}
				else if (AzureRules != null && InArea(c.QuestTownId, c.QuestTownArea, AzureRules.Recruiting, AzureRules.Waiting))
				{
					kind = Conquest115Run.Kind.AzureMain;
				}
				else if (ZodiacRules != null && InArea(c.QuestTownId, c.QuestTownArea, ZodiacRules.Recruiting, ZodiacRules.Waiting))
				{
					kind = Conquest115Run.Kind.ZodiacLibrary;
				}
				else if (MoonLakeRules != null && InArea(c.QuestTownId, c.QuestTownArea, MoonLakeRules.Recruiting, MoonLakeRules.Waiting))
				{
					kind = Conquest115Run.Kind.MoonLake;
				}
				else if (TempleOfDeathRules != null && InArea(c.QuestTownId, c.QuestTownArea, TempleOfDeathRules.Recruiting, TempleOfDeathRules.Waiting))
				{
					kind = Conquest115Run.Kind.TempleOfDeath;
				}
				else if (NightmareRules != null && InArea(c.QuestTownId, c.QuestTownArea, NightmareRules.WeeklyRecruiting, NightmareRules.WeeklyWaiting))
				{
					kind = Conquest115Run.Kind.NightmareWeekly;
				}
				else if (NightmareRules != null && InArea(c.QuestTownId, c.QuestTownArea, NightmareRules.ChallengeRecruiting, NightmareRules.ChallengeWaiting))
				{
					kind = Conquest115Run.Kind.NightmareChallenge;
				}
				else if (EmberRules != null && InArea(c.QuestTownId, c.QuestTownArea, EmberRules.Recruiting, EmberRules.Waiting))
				{
					kind = Conquest115Run.Kind.EmberResistance;
				}
				else if (WorldBossRules != null && InArea(c.QuestTownId, c.QuestTownArea, WorldBossRules.Recruiting, WorldBossRules.Waiting))
				{
					kind = Conquest115Run.Kind.WorldBoss;
				}
				else if (DreamTowerRules != null && InArea(c.QuestTownId, c.QuestTownArea, DreamTowerRules.Recruiting, DreamTowerRules.Waiting))
				{
					kind = Conquest115Run.Kind.DreamTower;
				}
				else if (InArea(c.QuestTownId, c.QuestTownArea, finalTrialRules.Recruiting, finalTrialRules.Waiting))
				{
					kind = Conquest115Run.Kind.FinalTrial;
				}
				if (!kind.HasValue)
				{
					return false;
				}
				c.QuestDungeonMenu = false;
				string item = RulesFor(kind.Value).Name;
				byte b = PartyModeFor(kind.Value);
				string message = ((parties.Find(c)?.Options.Mode == b) ? ("请由队长在" + item + "队伍界面开始挑战。") : ("请先在" + item + "创建或加入队伍，单人也可建队。"));
				await Send(c, 0, 488, Cn110RaidWave3.Notice(message), ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
		}
		return false;
		static bool InArea(uint? townId, uint areaId, PvfLegionCatalog.Area rec, PvfLegionCatalog.Area wait)
		{
			if (townId == (uint?)rec.Town)
			{
				if (areaId != (uint)rec.Index)
				{
					return areaId == (uint)wait.Index;
				}
				return true;
			}
			return false;
		}
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		switch (opcode)
		{
		case 15:
			return await HandleCastleGateAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		default:
			return false;
		case 16:
		case 37:
		case 39:
		case 42:
		case 45:
		case 46:
		case 69:
		case 70:
		case 71:
		case 72:
		case 1426:
		case 2062:
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					byte[] keys = c.Cn115KeyMaterial;
					if (keys != null && keys.Length == 334 && frame.Length >= 13)
					{
						SavedSpecialDungeon savedSpecialDungeon = counters.Find(valueOrDefault, valueOrDefault2);
						bool flag = savedSpecialDungeon != null && !savedSpecialDungeon.Closed && Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content);
						if (!flag && c.QuestAdventure?.Conquest115 == null)
						{
							return false;
						}
						if (opcode == 2062
							&& (!flag
								|| savedSpecialDungeon!.Content != Conquest115Run.EmberResistanceContentKey
								|| c.QuestAdventure?.Conquest115?.RunId != savedSpecialDungeon.RunId))
						{
							return false;
						}
						if (!flag)
						{
							return true;
						}
						try
						{
							string runId = savedSpecialDungeon.RunId;
							SpecialDungeonOwner owner = new SpecialDungeonOwner(valueOrDefault, valueOrDefault2);
							DateTimeOffset now = Clock.GetUtcNow();
							string id = runId;
							ushort num;
							bool flag2;
							if (opcode != 2062)
							{
								await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
							}
							Conquest115Run run = runs.Find(owner, runId, now, advanceTime: opcode != 2062);
							if (run == null || !run.Owns(owner.Account, owner.Character, c.ConnectionId))
							{
								return true;
							}
							if (opcode == 2062)
							{
								await HandleEmberStageCrossAsync(c, owner, runId, run, frame, keys, now, ct).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
							if (opcode == 16 && c.QuestAdventure == null && run.State == Conquest115Run.RunState.Retreated && owner.Character == run.Leader)
							{
								string key = RequestKey(c, frame, "reenter");
								if (Commit(owner, runId, key, now, (Conquest115Run next) =>
								{
									if (!next.ResumeFromRetreat(owner.Character, c.ConnectionId, now))
									{
										throw new InvalidDataException("Conquest 115 re-entry unavailable");
									}
								}))
								{
									StartTimer();
									await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								return true;
							}
							QuestAdventureState state = c.QuestAdventure;
							Conquest115Battle battle = state?.Conquest115;
							if (state == null || battle == null || battle.RunId != runId || battle.Attempt != run.Attempt)
							{
								return true;
							}
							Conquest115Battle.Participant participant = battle.Members.SingleOrDefault((Conquest115Battle.Participant m) => m.Connection == c && m.State == state);
							if (participant == null || !participant.EntrySent || !participant.RoomSent)
							{
								return true;
							}
							byte[] navigation = null;
							if (opcode == 72)
							{
								if (frame.Length < 29 || (frame.Length - 13) % 16 != 0)
								{
									return true;
								}
								ushort op = opcode;
								ReadOnlySpan<byte> span = frame.Span;
								navigation = Cn115PacketCipher.Transform(keys, op, span.Slice(13, span.Length - 13), encrypt: false);
								log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"C72 state={run.State} floor={run.Floor} nav={Convert.ToHexString(navigation.AsSpan(0, 3))}", c.ConnectionId);
								byte b = navigation[0];
								flag2 = (uint)(b - 1) <= 1u;
								if (!flag2 || navigation[1] > 3 || navigation[2] > 1 || adventure == null)
								{
									return true;
								}
								if (navigation[0] == 2 || navigation[1] == 3)
								{
									await adventure.AcknowledgeLegionResult(c, navigation[0], navigation[1], ct).ConfigureAwait(continueOnCapturedContext: false);
									return true;
								}
								if (run.State == Conquest115Run.RunState.Fighting && navigation[1] != 2)
								{
									return true;
								}
							}
							if ((opcode == 42 && frame.Length == 13) || (navigation != null && run.State == Conquest115Run.RunState.Fighting))
							{
								string key2 = RequestKey(c, frame, "leave-dungeon");
								Conquest115Run.RunState state2 = run.State;
								if ((uint)(state2 - 4) <= 1u)
								{
									if (run.State == Conquest115Run.RunState.Succeeded)
									{
										Commit(owner, runId, "rewarding:" + run.Attempt, now, (Conquest115Run next) =>
										{
											next.EnterRewarding(now);
										});
									}
									bool leader = parties.Find(c)?.Leader == owner.Character;
									Conquest115Battle.Participant[] returning = battle.Members.Where((Conquest115Battle.Participant p) => ((p.Connection == c) | leader) && p.Connection.QuestAdventure == p.State).ToArray();
									if (returning.Length == 0)
									{
										returning = new Conquest115Battle.Participant[1] { participant };
									}
									foreach (Conquest115Battle.Participant memberParticipant in returning)
									{
										await EnsureRewardsClaimedAndSentAsync(runId, memberParticipant, now, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
									Commit(owner, runId, key2, now, (Conquest115Run next) =>
									{
										foreach (Conquest115Battle.Participant memberParticipant2 in returning)
										{
											next.MarkExited(memberParticipant2.Character);
										}
									});
									await Send(c, 1, 42, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
									Conquest115Battle.Participant[] teammates = returning.Where((Conquest115Battle.Participant p) => p.Connection != c).ToArray();
									if (teammates.Length != 0)
									{
										await AcknowledgeNavigationAsync(teammates, 2, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
									await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
									return true;
								}
								if (Commit(owner, runId, key2, now, (Conquest115Run next) =>
								{
									if (!next.Retreat(owner.Character, c.ConnectionId, now))
									{
										throw new InvalidDataException("Conquest 115 retreat requires leader");
									}
								}))
								{
									if (navigation != null)
									{
										await AcknowledgeNavigationAsync(battle.Members.Where((Conquest115Battle.Participant p) => p.Connection.QuestAdventure == p.State), 2, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
									else
									{
										await Send(c, 1, 42, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
									await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								return true;
							}
							if (opcode == 16 && run.State == Conquest115Run.RunState.Rewarding && owner.Character == run.Leader && participant.RewardSent)
							{
								ulong contentId = ContentIdFor(run.ContentKind);
								await HandleStartAsync(c, contentId, frame, ct, battle).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
							if (opcode == 46)
							{
								participant.ClearAcknowledged = true;
								if (run.State == Conquest115Run.RunState.Succeeded)
								{
									Commit(owner, runId, $"clear-ack:{run.Attempt}", now, (Conquest115Run next) =>
									{
										next.EnterRewarding(now);
									});
								}
								await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
							num = opcode;
							if (((uint)(num - 69) <= 3u || num == 1426) ? true : false)
							{
								Conquest115Run.RunState state2 = run.State;
								if ((uint)(state2 - 4) > 1u)
								{
									return true;
								}
								if (run.State == Conquest115Run.RunState.Succeeded)
								{
									Commit(owner, runId, $"card-ack:{run.Attempt}", now, (Conquest115Run next) =>
									{
										next.EnterRewarding(now);
									});
									await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								}
								if (!participant.RewardSent || adventure == null)
								{
									return true;
								}
								log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Result C{opcode} character={owner.Character} phase={run.State} delivered={participant.RewardSent}", c.ConnectionId);
								switch (opcode)
								{
								case 69:
									await adventure.AcknowledgeSeonCardAsync(c, 69, ct).ConfigureAwait(continueOnCapturedContext: false);
									break;
								case 70:
									await adventure.ConquestCardLayoutAsync(participant, run.Members.Select((Conquest115Run.Member m) => m.Seat).ToArray(), ct).ConfigureAwait(continueOnCapturedContext: false);
									break;
								default:
								{
									num = opcode;
									if ((num == 71 || num == 1426) ? true : false)
									{
										DungeonCardSelectionCn115.Member[] members = run.Members.Select((Conquest115Run.Member m) => new DungeonCardSelectionCn115.Member(m.Seat, m.Claimed || m.Character == owner.Character, PaidClaimed: false, m.Dead, Array.Empty<DungeonCardSelectionCn115.Item>())).ToArray();
										await Send(c, 1, 71, DungeonCardSelectionCn115.Selection(members), ct).ConfigureAwait(continueOnCapturedContext: false);
										break;
									}
									if (navigation[1] == 0 && ((ReadOnlySpan<byte>)navigation.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0 && owner.Character == run.Leader)
									{
										ulong contentId2 = ContentIdFor(run.ContentKind);
										await HandleStartAsync(c, contentId2, frame, ct, battle).ConfigureAwait(continueOnCapturedContext: false);
										break;
									}
									byte b = navigation[1];
									if ((uint)(b - 1) <= 1u)
									{
										await ExitResultAsync(c, owner, battle, ct).ConfigureAwait(continueOnCapturedContext: false);
									}
									break;
								}
								}
								return true;
							}
							byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
							if (opcode == 37 && array.Length == 16)
							{
								participant.LoadingRequested = true;
								await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
							if (!state.Loaded || state.Room != run.Room)
							{
								return true;
							}
							if (run.State != Conquest115Run.RunState.Fighting)
							{
								return true;
							}
							if ((run.FindMember(owner.Character)?.Dead ?? false) && opcode != 39)
							{
								return true;
							}
							if (opcode == 39 && array.Length >= 88 && array.Length <= 512 && array.Length % 8 == 0)
							{
								ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array);
								await HandleMonsterDiedAsync(c, run, battle, state, actor, ct).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
							flag2 = opcode == 45;
							if (flag2)
							{
								bool flag3;
								switch (run.ContentKind)
								{
								case Conquest115Run.Kind.ApostateCastle:
								case Conquest115Run.Kind.AzureMain:
								case Conquest115Run.Kind.ZodiacLibrary:
								case Conquest115Run.Kind.MoonLake:
								case Conquest115Run.Kind.TempleOfDeath:
								case Conquest115Run.Kind.NightmareWeekly:
								case Conquest115Run.Kind.NightmareChallenge:
								case Conquest115Run.Kind.EmberResistance:
								case Conquest115Run.Kind.WorldBoss:
								case Conquest115Run.Kind.DreamTower:
									flag3 = true;
									break;
								default:
									flag3 = false;
									break;
								}
								flag2 = flag3;
							}
							if (flag2)
							{
								if (array.Length != 128 || owner.Character != run.Leader)
								{
									await Send(c, 1, 45, MoveMapCn115.Failure(0), ct).ConfigureAwait(continueOnCapturedContext: false);
									return true;
								}
								byte[] prefix = state.CurrentRoom.Map.Prefix;
								int targetX = array[0];
								int targetY = array[1];
								string key3 = RequestKey(c, frame, $"move:{targetX}:{targetY}");
								if (!Commit(owner, runId, key3, now, (Conquest115Run next) =>
								{
									if (!next.Move(owner.Character, c.ConnectionId, battle.Attempt, targetX, targetY, now))
									{
										throw new InvalidDataException($"Conquest115 door/warp ({prefix[0]},{prefix[1]})->({targetX},{targetY}) unavailable");
									}
								}))
								{
									await Send(c, 1, 45, MoveMapCn115.Failure(0), ct).ConfigureAwait(continueOnCapturedContext: false);
									return true;
								}
								int num2 = targetX - prefix[0];
								int num3 = targetY - prefix[1];
								byte? b2;
								switch (num2)
								{
								case -1:
									if (num3 != 0)
									{
										goto default;
									}
									b2 = 0;
									break;
								case 1:
									if (num3 != 0)
									{
										goto default;
									}
									b2 = (byte)1;
									break;
								case 0:
									if (num3 != -1)
									{
										if (num3 != 1)
										{
											goto default;
										}
										b2 = (byte)3;
										break;
									}
									b2 = (byte)2;
									break;
								default:
									b2 = null;
									break;
								}
								byte? entryDirection = b2;
								byte[] conquest115Placement = MoveMapCn115.Placement(array);
								Cn115QuestAdventure.RefreshConquest115(run: runs.Find(owner, runId, now), battle: battle);
								foreach (Conquest115Battle.Participant member in battle.Members)
								{
									member.State.EntryDirection = entryDirection;
									member.State.Conquest115Placement = conquest115Placement;
									member.State.Loaded = false;
									member.RoomSent = false;
									member.FullRoomRequired = false;
									member.LoadingRequested = false;
								}
								await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
								return true;
							}
						}
						catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
						{
							log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"Battle C{opcode} rejected: {ex.Message}", c.ConnectionId);
						}
						return true;
					}
				}
			}
			return false;
		}
		}
	}

	private async Task HandleEmberStageCrossAsync(GameConnectionState c, SpecialDungeonOwner owner, string runId, Conquest115Run run, ReadOnlyMemory<byte> frame, byte[] keys, DateTimeOffset now, CancellationToken ct)
	{
		if (run.ContentKind != Conquest115Run.Kind.EmberResistance)
		{
			return;
		}
		if (frame.Length != 61)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"Ember C2062 rejected: invalid frame length={frame.Length}", c.ConnectionId);
			await Send(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		BakalBattleCn115.Crossing req;
		try
		{
			byte[] plain = Cn115PacketCipher.Transform(keys, 2062, frame.Span.Slice(13), encrypt: false);
			req = BakalBattleCn115.ParseCrossing(plain);
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Ember C2062 parse failed: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int expectedDungeon = run.EmberPendingTargetDungeonId;
		if (owner.Character != run.Leader
			|| run.State != Conquest115Run.RunState.Fighting
			|| run.Floor <= 0
			|| req.Dungeon <= 0
			|| req.Dungeon != expectedDungeon)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"Ember C2062 rejected: leader={run.Leader} actor={owner.Character} state={run.State} floor={run.Floor} awaiting={run.EmberAwaitingStageMove} reqDungeon={req.Dungeon} expectedDungeon={expectedDungeon} difficulty={req.Difficulty}", c.ConnectionId);
			await Send(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (now >= run.Deadline)
		{
			await Send(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (!run.EmberAwaitingStageMove)
		{
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Ember C2062 idempotent replay floor={run.Floor} dungeon={req.Dungeon} attempt={run.Attempt}", c.ConnectionId);
			await Send(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct).ConfigureAwait(continueOnCapturedContext: false);
			await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		string key = $"ember-cross:{run.Floor}:{run.Attempt}";
		bool committed = Commit(owner, runId, key, now, (Conquest115Run next) =>
		{
			if (!next.CommitEmberStageMove(owner.Character, c.ConnectionId, req.Dungeon, now))
			{
				throw new InvalidDataException($"Ember C2062 transition rejected floor={next.Floor} dungeon={req.Dungeon}");
			}
		});
		if (!committed)
		{
			await Send(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Ember C2062 accepted floor={run.Floor} dungeon={req.Dungeon} difficulty={req.Difficulty}", c.ConnectionId);
		await Send(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct).ConfigureAwait(continueOnCapturedContext: false);
		await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task HandleMonsterDiedAsync(GameConnectionState c, Conquest115Run run, Conquest115Battle battle, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		byte[][] records = state.CurrentRoom.Map.Records;
		int slot = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (slot < 0)
		{
			if (run.ContentKind == Conquest115Run.Kind.ZodiacLibrary)
			{
				Conquest115Run.ZodiacDynamicActor zodiacActor = run.FindZodiacDynamicActor(actor);
				if ((object)zodiacActor == null)
				{
					return;
				}
				SpecialDungeonOwner zOwner = Owner(c);
				bool zIsBoss = zodiacActor.Rank == 3;
				if (!zodiacActor.Dead)
				{
					DateTimeOffset zNow = Clock.GetUtcNow();
					string zKey = $"kill-zdyn:{run.Attempt}:{actor}";
					if (runs.Execute(zOwner, battle.RunId, zKey, Encoding.UTF8.GetBytes($"{zKey}:{zodiacActor.MonsterId}"), zNow, (Conquest115Run next) =>
					{
						if (!next.KillZodiacDynamic(zOwner.Character, c.ConnectionId, battle.Attempt, actor, zNow, out var _, out zIsBoss))
						{
							throw new InvalidDataException("Zodiac Library dynamic monster kill rejected");
						}
						return new Conquest115RunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())
						{
							Quests = adventure.Conquest115DynamicQuestPlan(battle, next, zodiacActor.MonsterId, battle.RunId + ":" + zKey)
						};
					}) != null)
					{
						foreach (Conquest115Battle.Participant member in battle.Members)
						{
							pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
						}
					}
				}
				foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
				{
					try
					{
						await adventure.SendTotalWarLootDeath(p.Connection, actor, Array.Empty<DungeonDropCn115.Drop>(), zIsBoss, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (IOException ex)
					{
						Warn(ex, p.Connection);
					}
				}
				await AdvanceAsync(battle.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (run.ContentKind != Conquest115Run.Kind.TempleOfDeath)
			{
				return;
			}
			Conquest115Run.TempleDynamicActor dynActor = run.FindTempleDynamicActor(actor);
			if ((object)dynActor == null)
			{
				return;
			}
			SpecialDungeonOwner dynOwner = Owner(c);
			bool dynIsBoss = dynActor.Rank == 3;
			if (!dynActor.Dead)
			{
				DateTimeOffset dynNow = Clock.GetUtcNow();
				string dynKey = $"kill-dyn:{run.Attempt}:{actor}";
				if (runs.Execute(dynOwner, battle.RunId, dynKey, Encoding.UTF8.GetBytes($"{dynKey}:{dynActor.MonsterId}"), dynNow, (Conquest115Run next) =>
				{
					if (!next.KillTempleDynamic(dynOwner.Character, c.ConnectionId, battle.Attempt, actor, dynNow, out var _, out dynIsBoss, out var _))
					{
						throw new InvalidDataException("Temple of Death dynamic monster kill rejected");
					}
					return new Conquest115RunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())
					{
						Quests = adventure.Conquest115DynamicQuestPlan(battle, next, dynActor.MonsterId, battle.RunId + ":" + dynKey)
					};
				}) != null)
				{
					foreach (Conquest115Battle.Participant member in battle.Members)
					{
						pendingQuests.Add((battle.RunId, member.Connection.ConnectionId));
					}
				}
			}
			foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
			{
				try
				{
					await adventure.SendTotalWarLootDeath(p.Connection, actor, Array.Empty<DungeonDropCn115.Drop>(), dynIsBoss, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					Warn(ex, p.Connection);
				}
			}
			await AdvanceAsync(battle.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		int room = state.Room;
		byte[] record = records[slot];
		uint monster = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
		bool isBoss = record[13] == 3;
		SpecialDungeonOwner owner = Owner(c);
		bool returnedToLobby = false;
		if (run.ActorAlive(room, slot))
		{
			DateTimeOffset now = Clock.GetUtcNow();
			string key = $"kill:{run.Attempt}:{room}:{slot}";
			if (runs.Execute(owner, battle.RunId, key, Encoding.UTF8.GetBytes($"{key}:{monster}"), now, (Conquest115Run next) =>
			{
				if (!next.Kill(owner.Character, c.ConnectionId, battle.Attempt, room, slot, monster, now, Random, out returnedToLobby))
				{
					throw new InvalidDataException("Conquest 115 monster kill rejected");
				}
				SpecialDungeonEconomy[] economy = Array.Empty<SpecialDungeonEconomy>();
				if (next.State == Conquest115Run.RunState.Succeeded && !next.RewardsFrozen)
				{
					Conquest115Run.RewardBundle[] bundles = BuildRewardBundles(next);
					next.FreezeRewards(bundles);
					economy = runs.BuildRewardFreezeEconomy(next, bundles);
				}
				return new Conquest115RunStore.Transition(new byte[1] { 1 }, economy)
				{
					Quests = adventure.Conquest115QuestPlan(battle, next, record, battle.RunId + ":" + key)
				};
			}) == null)
			{
				return;
			}
			foreach (Conquest115Battle.Participant member2 in battle.Members)
			{
				pendingQuests.Add((battle.RunId, member2.Connection.ConnectionId));
			}
		}
		foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded))
		{
			try
			{
				await adventure.SendTotalWarLootDeath(p.Connection, actor, Array.Empty<DungeonDropCn115.Drop>(), isBoss, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (returnedToLobby)
				{
					await adventure.ClearConquest115Async(p, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			catch (IOException ex2)
			{
				Warn(ex2, p.Connection);
			}
		}
		await AdvanceAsync(battle.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private Conquest115Run.RewardBundle[] BuildRewardBundles(Conquest115Run run)
	{
		if (run.ContentKind == Conquest115Run.Kind.NightmareChallenge)
		{
			PvfNightmareCatalog.FixedReward[] source = (NightmareRules ?? throw new InvalidOperationException("Nightmare rules not attached")).ChallengeRewardsFor(run.NightmareActiveDungeonId);
			List<Conquest115Run.RewardBundle> list = new List<Conquest115Run.RewardBundle>(run.Members.Count);
			foreach (Conquest115Run.Member member in run.Members)
			{
				if (member.Expired || runs.RemainingMonthlyChallengeRewards(new SpecialDungeonOwner(member.Account, member.Character), run.EntryWeek) <= 0)
				{
					list.Add(new Conquest115Run.RewardBundle(member.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
					continue;
				}
				CharacterRecord character = characters.Find(member.Account, member.Character);
				PvfContentRewardRecipe.Selection[] selections = source.Select((PvfNightmareCatalog.FixedReward r) => new PvfContentRewardRecipe.Selection(r.Item, r.Count, null)).ToArray();
				Cn115ContentRewards.Draw[] draws = rewards.ResolveSelections(selections, "challenge", Random, character);
				list.Add(new Conquest115Run.RewardBundle(member.Character, draws, RewardConsumed: true));
			}
			return list.ToArray();
		}
		if (run.ContentKind == Conquest115Run.Kind.EmberResistance)
		{
			PvfEmberResistanceCatalog pvfEmberResistanceCatalog = EmberRules ?? throw new InvalidOperationException("Ember Resistance rules not attached");
			uint count = ((!run.EmberHasBonus) ? 1u : 2u);
			PvfContentRewardRecipe.Selection[] selections2 = new PvfContentRewardRecipe.Selection[2]
			{
				new PvfContentRewardRecipe.Selection(pvfEmberResistanceCatalog.BoosterRewardItemIndex, count, null),
				new PvfContentRewardRecipe.Selection(pvfEmberResistanceCatalog.CsItemIndex, 1u, null)
			};
			List<Conquest115Run.RewardBundle> list2 = new List<Conquest115Run.RewardBundle>(run.Members.Count);
			foreach (Conquest115Run.Member member2 in run.Members)
			{
				if (member2.Expired)
				{
					list2.Add(new Conquest115Run.RewardBundle(member2.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
					continue;
				}
				CharacterRecord character2 = characters.Find(member2.Account, member2.Character);
				Cn115ContentRewards.Draw[] draws2 = rewards.ResolveSelections(selections2, "ember", Random, character2);
				list2.Add(new Conquest115Run.RewardBundle(member2.Character, draws2, RewardConsumed: true));
			}
			return list2.ToArray();
		}
		if (run.ContentKind == Conquest115Run.Kind.WorldBoss)
		{
			PvfWorldBossCatalog pvfWorldBossCatalog = WorldBossRules ?? throw new InvalidOperationException("World Boss rules not attached");
			List<PvfContentRewardRecipe.Selection> list3 = pvfWorldBossCatalog.ContributeRewards.Select((PvfWorldBossCatalog.FixedReward r) => new PvfContentRewardRecipe.Selection(r.Item, r.Count, null)).ToList();
			list3.Add(new PvfContentRewardRecipe.Selection(pvfWorldBossCatalog.KillReward.Item, pvfWorldBossCatalog.KillReward.Count, null));
			PvfContentRewardRecipe.Selection[] selections3 = list3.ToArray();
			List<Conquest115Run.RewardBundle> list4 = new List<Conquest115Run.RewardBundle>(run.Members.Count);
			foreach (Conquest115Run.Member member3 in run.Members)
			{
				if (member3.Expired || run.Profile.IsPractice || runs.RemainingWeeklyWorldBossRewards(new SpecialDungeonOwner(member3.Account, member3.Character), run.EntryWeek) <= 0)
				{
					list4.Add(new Conquest115Run.RewardBundle(member3.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
					continue;
				}
				CharacterRecord character3 = characters.Find(member3.Account, member3.Character);
				Cn115ContentRewards.Draw[] draws3 = rewards.ResolveSelections(selections3, "worldboss", Random, character3);
				list4.Add(new Conquest115Run.RewardBundle(member3.Character, draws3, RewardConsumed: true));
			}
			return list4.ToArray();
		}
		if (run.ContentKind == Conquest115Run.Kind.DreamTower)
		{
			PvfDreamTowerCatalog.FloorInfo floorInfo = (DreamTowerRules ?? throw new InvalidOperationException("Dream Tower rules not attached")).FloorByLevel(run.DreamTowerFloor);
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			PvfDreamTowerCatalog.MilestoneReward[] milestones = floorInfo.Milestones;
			foreach (PvfDreamTowerCatalog.MilestoneReward milestoneReward in milestones)
			{
				dictionary[milestoneReward.ItemId] = dictionary.GetValueOrDefault(milestoneReward.ItemId) + milestoneReward.Count;
			}
			PvfContentRewardRecipe.Selection[] selections4 = dictionary.Select((KeyValuePair<uint, uint> kv) => new PvfContentRewardRecipe.Selection(kv.Key, kv.Value, null)).ToArray();
			List<Conquest115Run.RewardBundle> list5 = new List<Conquest115Run.RewardBundle>(run.Members.Count);
			foreach (Conquest115Run.Member member4 in run.Members)
			{
				if (member4.Expired || runs.RemainingMonthlyDreamTowerFloorRewards(new SpecialDungeonOwner(member4.Account, member4.Character), run.EntryWeek, floorInfo.DungeonId) <= 0)
				{
					list5.Add(new Conquest115Run.RewardBundle(member4.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
					continue;
				}
				CharacterRecord character4 = characters.Find(member4.Account, member4.Character);
				Cn115ContentRewards.Draw[] draws4 = rewards.ResolveSelections(selections4, "dreamtower", Random, character4);
				list5.Add(new Conquest115Run.RewardBundle(member4.Character, draws4, RewardConsumed: true));
			}
			return list5.ToArray();
		}
		PvfConquest115DropPool pvfConquest115DropPool = run.ContentKind switch
		{
			Conquest115Run.Kind.ApostateCastle => apostateRules.Drops, 
			Conquest115Run.Kind.FinalTrial => finalTrialRules.Drops, 
			Conquest115Run.Kind.AzureMain => AzureDrops ?? throw new InvalidOperationException("Azure Main drops not attached"), 
			Conquest115Run.Kind.ZodiacLibrary => ZodiacRules?.Drops ?? throw new InvalidOperationException("Zodiac Library rules not attached"), 
			Conquest115Run.Kind.MoonLake => MoonLakeRules?.Drops ?? throw new InvalidOperationException("Moon Lake rules not attached"), 
			Conquest115Run.Kind.TempleOfDeath => TempleOfDeathRules?.Drops ?? throw new InvalidOperationException("Temple of Death rules not attached"), 
			Conquest115Run.Kind.NightmareWeekly => NightmareRules?.WeeklyDrops ?? throw new InvalidOperationException("Nightmare rules not attached"), 
			_ => throw new ArgumentOutOfRangeException(), 
		};
		List<Conquest115Run.RewardBundle> list6 = new List<Conquest115Run.RewardBundle>(run.Members.Count);
		foreach (Conquest115Run.Member member5 in run.Members)
		{
			if (member5.Expired)
			{
				list6.Add(new Conquest115Run.RewardBundle(member5.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
				continue;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(member5.Account, member5.Character);
			if (runs.RemainingSharedRewards(owner, run.EntryWeek) <= 0)
			{
				list6.Add(new Conquest115Run.RewardBundle(member5.Character, Array.Empty<Cn115ContentRewards.Draw>(), RewardConsumed: false));
				continue;
			}
			CharacterRecord character5 = characters.Find(member5.Account, member5.Character);
			PvfContentRewardRecipe.Selection[] selections5 = pvfConquest115DropPool.Roll(Random, run.IsMatching);
			Cn115ContentRewards.Draw[] draws5 = rewards.ResolveSelections(selections5, run.IsMatching ? "matching" : "normal", Random, character5);
			list6.Add(new Conquest115Run.RewardBundle(member5.Character, draws5, RewardConsumed: true));
		}
		return list6.ToArray();
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Conquest115Battle conquest115Battle = state.Conquest115 ?? throw new InvalidDataException("Missing Conquest 115 battle");
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		Conquest115Run run = runs.Find(owner, conquest115Battle.RunId, now) ?? throw new InvalidDataException("Missing Conquest 115 run");
		if (death.Character != owner.Character || !death.Dead || run.Attempt != conquest115Battle.Attempt)
		{
			throw new InvalidDataException("Conquest 115 death rejected");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if (runs.Execute(owner, conquest115Battle.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), now, (Conquest115Run next) =>
		{
			if (!next.Die(owner.Character, c.ConnectionId, run.Attempt, death.Generation, death.X, death.Y, now))
			{
				throw new InvalidDataException("Conquest 115 death generation changed");
			}
			return new Conquest115RunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Conquest 115 death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Conquest115Battle conquest115Battle = state.Conquest115 ?? throw new InvalidDataException("Missing Conquest 115 battle");
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset now = Clock.GetUtcNow();
		Conquest115Run run = runs.Find(owner, conquest115Battle.RunId, now) ?? throw new InvalidDataException("Missing Conquest 115 run");
		if (death.Character != owner.Character || !death.Dead || run.Attempt != conquest115Battle.Attempt)
		{
			throw new InvalidDataException("Conquest 115 revive not owned");
		}
		return runs.PrepareBattleUse(owner, conquest115Battle.RunId, now, (Conquest115Run next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, c.ConnectionId, run.Attempt, death.Generation, now));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		Conquest115Battle conquest = state.Conquest115;
		if (conquest == null)
		{
			return;
		}
		SpecialDungeonOwner owner = Owner(c);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		Conquest115Run run = runs.Find(owner, conquest.RunId, utcNow);
		if (run == null)
		{
			return;
		}
		foreach (Conquest115Battle.Participant item in conquest.Members.Where((Conquest115Battle.Participant p) => p.State.Loaded && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await PublishLifeAsync(run, item, force: false, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await ProjectInfoAsync(run, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	public void Recover()
	{
		if (recovered)
		{
			return;
		}
		if (adventure == null || OperationGate == null)
		{
			throw new InvalidOperationException("Conquest 115 composition incomplete");
		}
		Conquest115Run[] array = runs.RecoverOpen(Clock.GetUtcNow());
		foreach (Conquest115Run conquest115Run in array)
		{
			Conquest115Run.EntryContext entry = conquest115Run.Entry;
			Conquest115Run.Member member = conquest115Run.Members[0];
			string text = conquest115Run.Id.ToString("N");
			active[text] = new SpecialDungeonOwner(member.Account, member.Character);
			parties.RestoreDormantRun(text, new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), entry.Server, entry.Channel, conquest115Run.Leader, entry.Party, (from m in conquest115Run.Members
				where !m.Expired && !m.Exited
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
		}
		recovered = true;
		StartTimer();
	}

	private uint ChallengeViewSlot(GameConnectionState c)
	{
		var party = parties.Find(c);
		if (party?.Options.Mode == Conquest115Cn115.NightmareChallengePartyMode && Cn110WaitingRoomPolicy.OwnsParty(c, party)
			&& NightmareRules.ChallengeSlotFor(party.Options.Selection) is { } slot)
			return checked((uint)slot.Index);
		return checked((uint)NightmareRules.ActiveChallengeSlotIndex(Clock.GetUtcNow()));
	}

	private async Task SendChallengeTownAsync(GameConnectionState c, uint slot, CancellationToken ct)
	{
		var owner = c.Session.ReadIdentity();
		var body = Conquest115Cn115.EncodeNightmareChallengeScore(new(slot, 0, 0, 0, 0, 0));
		await Send(c, 0, 2698, body, ct);
		if (c.Session.Owns(owner) && !c.Disconnected.IsCancellationRequested && c.QuestAdventure == null)
			await Send(c, 0, 2399, Conquest115Cn115.EncodeNightmareChallengeFame(NightmareRules.RequiredFame), ct);
	}

	public Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		return ReconcileAsync(c, ct, null);
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct, ActiveSpecialDungeonLookup? activeRuns)
	{
		string[] array = active.Keys.ToArray();
		foreach (string id in array)
		{
			await AdvanceAsync(id, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		long account;
		long actor;
		uint townId;
		bool inNightmareWeeklyTown;
		bool inNightmareChallengeTown;
		bool inEmberTown;
		bool inWorldBossTown;
		bool inDreamTowerTown;
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					actor = accountId.GetValueOrDefault();
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
					{
						if (c.QuestAdventure == null && ConquestEntries != null)
						{
							townId = c.QuestTownId.GetValueOrDefault();
							uint questTownArea = c.QuestTownArea;
							bool flag = townId == (uint)apostateRules.Recruiting.Town && (questTownArea == (uint)apostateRules.Recruiting.Index || questTownArea == (uint)apostateRules.Waiting.Index);
							bool flag2 = townId == (uint)finalTrialRules.Recruiting.Town && (questTownArea == (uint)finalTrialRules.Recruiting.Index || questTownArea == (uint)finalTrialRules.Waiting.Index);
							bool flag3 = AzureRules != null && townId == (uint)AzureRules.Recruiting.Town && (questTownArea == (uint)AzureRules.Recruiting.Index || questTownArea == (uint)AzureRules.Waiting.Index);
							bool flag4 = ZodiacRules != null && townId == (uint)ZodiacRules.Recruiting.Town && (questTownArea == (uint)ZodiacRules.Recruiting.Index || questTownArea == (uint)ZodiacRules.Waiting.Index);
							bool flag5 = MoonLakeRules != null && townId == (uint)MoonLakeRules.Recruiting.Town && (questTownArea == (uint)MoonLakeRules.Recruiting.Index || questTownArea == (uint)MoonLakeRules.Waiting.Index);
							bool flag6 = TempleOfDeathRules != null && townId == (uint)TempleOfDeathRules.Recruiting.Town && (questTownArea == (uint)TempleOfDeathRules.Recruiting.Index || questTownArea == (uint)TempleOfDeathRules.Waiting.Index);
							inNightmareWeeklyTown = NightmareRules != null && townId == (uint)NightmareRules.WeeklyRecruiting.Town && (questTownArea == (uint)NightmareRules.WeeklyRecruiting.Index || questTownArea == (uint)NightmareRules.WeeklyWaiting.Index);
							inNightmareChallengeTown = NightmareRules != null && townId == (uint)NightmareRules.ChallengeRecruiting.Town && (questTownArea == (uint)NightmareRules.ChallengeRecruiting.Index || questTownArea == (uint)NightmareRules.ChallengeWaiting.Index);
							inEmberTown = EmberRules != null && townId == (uint)EmberRules.Recruiting.Town && (questTownArea == (uint)EmberRules.Recruiting.Index || questTownArea == (uint)EmberRules.Waiting.Index);
							inWorldBossTown = WorldBossRules != null && townId == (uint)WorldBossRules.Recruiting.Town && (questTownArea == (uint)WorldBossRules.Recruiting.Index || questTownArea == (uint)WorldBossRules.Waiting.Index);
							inDreamTowerTown = DreamTowerRules != null && townId == (uint)DreamTowerRules.Recruiting.Town && (questTownArea == (uint)DreamTowerRules.Recruiting.Index || questTownArea == (uint)DreamTowerRules.Waiting.Index);
							if (flag | flag2 | flag3 | flag4 | flag5 | flag6 | inNightmareWeeklyTown)
							{
								DateTimeOffset utcNow = Clock.GetUtcNow();
								LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
								string text = weekPeriod(utcNow);
								Conquest115Run.Kind kind = (flag ? Conquest115Run.Kind.ApostateCastle : (flag3 ? Conquest115Run.Kind.AzureMain : (flag4 ? Conquest115Run.Kind.ZodiacLibrary : (flag5 ? Conquest115Run.Kind.MoonLake : (flag6 ? Conquest115Run.Kind.TempleOfDeath : (inNightmareWeeklyTown ? Conquest115Run.Kind.NightmareWeekly : Conquest115Run.Kind.FinalTrial))))));
								SpecialDungeonOwner owner = new SpecialDungeonOwner(account, actor);
								int item = runs.RemainingEntries(owner, kind, text);
								int item2 = runs.RemainingSharedRewards(owner, text);
								(LogicalSession.IdentityStamp stamp, string week, int remEntries, int remRewards) desiredView = (stamp: stamp, week: text, remEntries: item, remRewards: item2);
								if (townCounterViews.TryGetValue(c.ConnectionId, out (LogicalSession.IdentityStamp, string, int, int) value))
								{
									(LogicalSession.IdentityStamp, string, int, int) tuple = value;
									(LogicalSession.IdentityStamp, string, int, int) tuple2 = desiredView;
									if (!(tuple.Item1 != tuple2.Item1) && !(tuple.Item2 != tuple2.Item2) && tuple.Item3 == tuple2.Item3 && tuple.Item4 == tuple2.Item4)
									{
										goto IL_0885;
									}
								}
								CharacterRecord characterRecord = characters.Find(account, actor);
								if (characterRecord != null && c.Session.Owns(stamp))
								{
									try
									{
										await ConquestEntries.SendAsync(c, characterRecord, ct).ConfigureAwait(continueOnCapturedContext: false);
										if (c.Session.Owns(stamp))
										{
											townCounterViews[c.ConnectionId] = desiredView;
										}
									}
									catch (IOException ex)
									{
										Warn(ex, c);
									}
								}
							}
							else
							{
								townCounterViews.Remove(c.ConnectionId);
							}
							goto IL_0885;
						}
						goto IL_13b3;
					}
				}
			}
		}
		townCounterViews.Remove(c.ConnectionId);
		return;
		IL_13b3:
		if (c.QuestAdventure == null && adventure != null)
		{
			Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
			if ((object)snapshot != null && IsConquest115Party(snapshot) && IsModeEnabled(snapshot.Options.Mode))
			{
				Conquest115Run.Kind kind2 = KindForPartyMode(snapshot.Options.Mode);
				PvfLegionCatalog.Area area = RecruitingArea(kind2);
				PvfLegionCatalog.Area area2 = WaitingArea(kind2);
				if ((area.Town != area2.Town || area.Index != area2.Index) && c.QuestTownId == (uint?)area.Town && c.QuestTownArea == (uint)area.Index)
				{
					Cn115PartyDirectory.Member member = snapshot.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Connection == c);
					if (member != null)
					{
						await adventure.ReturnLegionCampAsync(member, area2, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
			}
		}
		ActiveSpecialDungeon saved = counters.FindActive(account, actor, activeRuns);
		if (saved == null || !Conquest115Run.IsConquest115Content(saved.Content))
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
		Conquest115Run conquest115Run = runs.Find(specialDungeonOwner, saved.RunId, now);
		if (conquest115Run == null || conquest115Run.Closed)
		{
			return;
		}
		Conquest115Run.Member member2 = conquest115Run.FindMember(actor);
		if (member2 == null || member2.Expired || member2.Exited)
		{
			return;
		}
		Conquest115Run.EntryContext entry = conquest115Run.Entry;
		if (entry.Server != c.Cn115ServerNo || entry.Channel != c.Cn115ChannelNo)
		{
			return;
		}
		if (!conquest115Run.Owns(account, actor, c.ConnectionId))
		{
			if (c.QuestAdventure != null || !member2.DisconnectedAt.HasValue)
			{
				return;
			}
			string key = $"reconnect:{process}:{actor}:{c.ConnectionId}:{member2.DisconnectedAt.Value.UtcTicks}";
			if (!Commit(specialDungeonOwner, saved.RunId, key, now, (Conquest115Run next) =>
			{
				if (!next.Reconnect(account, actor, c.ConnectionId, now))
				{
					throw new InvalidDataException("Conquest 115 reconnect expired");
				}
			}))
			{
				return;
			}
		}
		bool num = !connections.TryGetValue(actor, out GameConnectionState value2) || value2 != c;
		connections[actor] = c;
		active.TryAdd(saved.RunId, specialDungeonOwner);
		if (num || parties.Find(c)?.RunId != saved.RunId)
		{
			Cn115PartyDirectory.Snapshot arg = parties.RestoreRun(c, saved.RunId, entry.Server, entry.Channel, conquest115Run.Leader, entry.Party, (from m in conquest115Run.Members
				where !m.Expired && !m.Exited
				select new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
			if (PublishParty != null)
			{
				await PublishParty(arg, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		await AdvanceAsync(saved.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
		StartTimer();
		return;
		IL_10db:
		if (inDreamTowerTown)
		{
			DateTimeOffset utcNow2 = Clock.GetUtcNow();
			LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
			SpecialDungeonOwner owner2 = new SpecialDungeonOwner(account, actor);
			string item3 = PvfNightmareCatalog.MonthlyPeriod(utcNow2);
			int item4 = DreamTowerClearedMask(owner2, utcNow2);
			(LogicalSession.IdentityStamp dtStamp, string month, int mask) desiredDt = (dtStamp: stamp, month: item3, mask: item4);
			if (dreamTowerTownViews.TryGetValue(c.ConnectionId, out (LogicalSession.IdentityStamp, string, int) value3))
			{
				(LogicalSession.IdentityStamp, string, int) tuple3 = value3;
				(LogicalSession.IdentityStamp, string, int) tuple4 = desiredDt;
				if (!(tuple3.Item1 != tuple4.Item1) && !(tuple3.Item2 != tuple4.Item2) && tuple3.Item3 == tuple4.Item3)
				{
					goto IL_12ce;
				}
			}
			try
			{
				await Send(c, 0, 2626, BuildDreamTowerTownSnapshot(owner2, utcNow2), ct).ConfigureAwait(continueOnCapturedContext: false);
				if (c.Session.Owns(stamp))
				{
					dreamTowerTownViews[c.ConnectionId] = desiredDt;
				}
			}
			catch (IOException ex2)
			{
				Warn(ex2, c);
			}
		}
		else
		{
			dreamTowerTownViews.Remove(c.ConnectionId);
		}
		goto IL_12ce;
		IL_12ce:
		if (RedMineNative != null && townId == 218)
		{
			CharacterRecord characterRecord2 = characters.Find(account, actor);
			if ((object)characterRecord2 != null)
			{
				try
				{
					await RedMineNative.SyncTownAsync(c, characterRecord2, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex3)
				{
					Warn(ex3, c);
				}
			}
		}
		goto IL_13b3;
		IL_0b1e:
		if (inEmberTown)
		{
			LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
			if (!emberTownViews.TryGetValue(c.ConnectionId, out var value4) || value4 != stamp)
			{
				try
				{
					await Send(c, 0, 2954, Conquest115Cn115.EncodeEmberMultiplier(0, EmberRules.DefaultRewardMultiplier), ct).ConfigureAwait(continueOnCapturedContext: false);
					await Send(c, 0, 2956, Conquest115Cn115.EncodeEmberOption(0, 0, 0), ct).ConfigureAwait(continueOnCapturedContext: false);
					if (c.Session.Owns(stamp))
					{
						emberTownViews[c.ConnectionId] = stamp;
					}
				}
				catch (IOException ex4)
				{
					Warn(ex4, c);
				}
			}
		}
		else
		{
			emberTownViews.Remove(c.ConnectionId);
		}
		if (inWorldBossTown)
		{
			DateTimeOffset utcNow3 = Clock.GetUtcNow();
			LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
			PvfWorldBossCatalog.BossRotation rot = WorldBossRules.ActiveRotation(utcNow3);
			uint mode = worldBossSelectedModes.GetValueOrDefault(actor, 0u);
			(LogicalSession.IdentityStamp nmStamp, int chType, uint slotOrDgn) desiredNm = (nmStamp: stamp, chType: rot.RotationNo, slotOrDgn: mode);
			if (worldBossTownViews.TryGetValue(c.ConnectionId, out (LogicalSession.IdentityStamp, int, uint) value5))
			{
				(LogicalSession.IdentityStamp, int, uint) tuple5 = value5;
				(LogicalSession.IdentityStamp, int, uint) tuple6 = desiredNm;
				if (!(tuple5.Item1 != tuple6.Item1) && tuple5.Item2 == tuple6.Item2 && tuple5.Item3 == tuple6.Item3)
				{
					goto IL_10db;
				}
			}
			try
			{
				await Send(c, 0, 2762, Conquest115Cn115.EncodeWorldBossMode(mode), ct).ConfigureAwait(continueOnCapturedContext: false);
				await Send(c, 0, 2763, Conquest115Cn115.EncodeWorldBossGauge((uint)rot.RotationNo, worldBossTotalNormalDamage, (uint)rot.RotationNo, worldBossTotalChallengeDamage), ct).ConfigureAwait(continueOnCapturedContext: false);
				await Send(c, 0, 2767, Conquest115Cn115.EncodeWorldBossTownInfo(mode), ct).ConfigureAwait(continueOnCapturedContext: false);
				await Send(c, 0, 2768, Conquest115Cn115.EncodeWorldBossRecord(new Conquest115Cn115.WorldBossRecordSnapshot((mode == 1) ? 1 : 0, 0uL, 0uL, 0uL, 1u, 1u, HasRecord: false, HasRankReward: false)), ct).ConfigureAwait(continueOnCapturedContext: false);
				if (c.Session.Owns(stamp))
				{
					worldBossTownViews[c.ConnectionId] = desiredNm;
				}
			}
			catch (IOException ex5)
			{
				Warn(ex5, c);
			}
		}
		else
		{
			worldBossTownViews.Remove(c.ConnectionId);
		}
		goto IL_10db;
		IL_0885:
		if (inNightmareWeeklyTown | inNightmareChallengeTown)
		{
			DateTimeOffset utcNow4 = Clock.GetUtcNow();
			LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
			int item5 = (inNightmareChallengeTown ? 109 : 108);
			uint num2 = checked(inNightmareChallengeTown ? ChallengeViewSlot(c) : ((uint)NightmareRules.ActiveWeeklySlotIndex(utcNow4)));
			(LogicalSession.IdentityStamp nmStamp, int chType, uint slotOrDgn) desiredNm = (nmStamp: stamp, chType: item5, slotOrDgn: num2);
			if (nightmareTownViews.TryGetValue(c.ConnectionId, out (LogicalSession.IdentityStamp, int, uint) value6))
			{
				(LogicalSession.IdentityStamp, int, uint) tuple7 = value6;
				(LogicalSession.IdentityStamp, int, uint) tuple8 = desiredNm;
				if (!(tuple7.Item1 != tuple8.Item1) && tuple7.Item2 == tuple8.Item2 && tuple7.Item3 == tuple8.Item3)
				{
					goto IL_0b1e;
				}
			}
			try
			{
				if (!inNightmareChallengeTown)
				{
					await Send(c, 0, 2694, Conquest115Cn115.EncodeNightmareWeeklyDungeon(num2), ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				else
				{
					await SendChallengeTownAsync(c, num2, ct);
				}
				if (c.Session.Owns(stamp))
				{
					nightmareTownViews[c.ConnectionId] = desiredNm;
				}
			}
			catch (IOException ex6)
			{
				Warn(ex6, c);
			}
		}
		else
		{
			nightmareTownViews.Remove(c.ConnectionId);
		}
		goto IL_0b1e;
	}

	public async Task AdvanceAsync(string id, CancellationToken ct)
	{
		if (!active.TryGetValue(id, out SpecialDungeonOwner owner) || adventure == null)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		Conquest115Run run = runs.Find(owner, id, now, advanceTime: false);
		if (run == null)
		{
			active.Remove(id);
			return;
		}
		if (!run.Closed)
		{
			bool flag = run.Advance(now);
			foreach (Conquest115Run.Member item in run.Members.Where((Conquest115Run.Member x) => !x.Expired && !x.Exited && !x.DisconnectedAt.HasValue))
			{
				if (!connections.TryGetValue(item.Character, out GameConnectionState value) || value.ConnectionId != item.Connection || !Live(value, item))
				{
					flag = true;
				}
			}
			if ((run.State == Conquest115Run.RunState.Succeeded || run.State == Conquest115Run.RunState.Rewarding) && !run.RewardsFrozen)
			{
				flag = true;
			}
			if (run.State == Conquest115Run.RunState.Succeeded)
			{
				DateTimeOffset? soloLobbyDue = run.SucceededAt;
				if (soloLobbyDue.HasValue)
				{
					DateTimeOffset valueOrDefault2 = soloLobbyDue.GetValueOrDefault();
					if (now >= valueOrDefault2.AddSeconds(run.RewardSeconds))
					{
						flag = true;
					}
				}
			}
			if (flag)
			{
				SavedSpecialDungeon savedSpecialDungeon = counters.Find(owner.Account, owner.Character, id);
				if (savedSpecialDungeon != null && !savedSpecialDungeon.Closed)
				{
					string key = $"advance:{savedSpecialDungeon.Revision}:{run.State}:{now.ToUnixTimeSeconds()}";
					CommitWithRewardFreeze(owner, id, key, now, (Conquest115Run next) =>
					{
						Conquest115Run.Member[] array4 = next.Members.Where((Conquest115Run.Member x) => !x.Expired && !x.Exited && !x.DisconnectedAt.HasValue).ToArray();
						foreach (Conquest115Run.Member member3 in array4)
						{
							if (!connections.TryGetValue(member3.Character, out GameConnectionState value3) || value3.ConnectionId != member3.Connection || !Live(value3, member3))
							{
								next.Disconnect(member3.Character, member3.Connection, now);
							}
						}
						next.Advance(now);
						if (next.State == Conquest115Run.RunState.Succeeded)
						{
							DateTimeOffset? succeededAt = next.SucceededAt;
							if (succeededAt.HasValue)
							{
								DateTimeOffset valueOrDefault3 = succeededAt.GetValueOrDefault();
								if (now >= valueOrDefault3.AddSeconds(next.RewardSeconds))
								{
									next.EnterRewarding(now);
								}
							}
						}
					});
					run = runs.Find(owner, id, now);
					if (run == null)
					{
						return;
					}
				}
			}
		}
		await ProjectInfoAsync(run, ct).ConfigureAwait(continueOnCapturedContext: false);
		battles.TryGetValue(id, out Conquest115Battle battle);
		if (battle != null && templeVotes.TryGetValue(id, out TempleVoteState value2) && now >= value2.Deadline)
		{
			foreach (byte seatKey in value2.Choices.Keys.ToArray())
			{
				if (!value2.Choices[seatKey].HasValue)
				{
					value2.Choices[seatKey] = true;
				}
			}
			Conquest115Battle.Participant[] loadedVoters = battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded && !participant.Connection.Disconnected.IsCancellationRequested).ToArray();
			await BroadcastTempleVoteAsync(loadedVoters, 2619, InaeCn115.EncodeMapVoteState(value2.Choices), ct).ConfigureAwait(continueOnCapturedContext: false);
			await ResolveTempleVotePassedAsync(id, battle, value2, owner, now, advanceAfter: false, ct).ConfigureAwait(continueOnCapturedContext: false);
			run = runs.Find(owner, id, now);
			if (run == null)
			{
				return;
			}
			await ProjectInfoAsync(run, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		Conquest115Run.RunState state2 = run.State;
		bool flag2 = ((state2 == Conquest115Run.RunState.Retreated || (uint)(state2 - 6) <= 1u) ? true : false);
		if (flag2 && battle != null)
		{
			bool toWaiting = run.State == Conquest115Run.RunState.Retreated;
			Conquest115Battle.Participant[] array = battle.Members.ToArray();
			foreach (Conquest115Battle.Participant p in array)
			{
				try
				{
					await ReturnParticipantAsync(p, run, toWaiting, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					Warn(ex, p.Connection);
				}
			}
			if (toWaiting)
			{
				battles.Remove(id);
				battle = null;
			}
		}
		state2 = run.State;
		if ((state2 == Conquest115Run.RunState.Fighting || (uint)(state2 - 4) <= 1u) ? true : false)
		{
			Cn115PartyDirectory.Member[] array2 = Online(run);
			if (array2.Length != 0)
			{
				if (run.ActorAttempt != run.Attempt)
				{
					int first = Math.Max(run.ActorNext, Math.Max(checked((int)run.Members.Max((Conquest115Run.Member m) => m.Character) + 1), array2.Max((Cn115PartyDirectory.Member m) => m.Connection.NextOrdinaryMonster)));
					if (!Commit(owner, id, $"actors:{run.Attempt}", now, (Conquest115Run next) =>
					{
						if (!next.ReserveActors(first))
						{
							throw new InvalidDataException("Conquest 115 actor reservation failed");
						}
					}))
					{
						return;
					}
					run = runs.Find(owner, id, now);
				}
				if (battle == null || battle.Attempt != run.Attempt)
				{
					Conquest115Battle conquest115Battle = (battles[id] = adventure.PrepareConquest115(array2, run, this));
					battle = conquest115Battle;
				}
				battle.Roster.RemoveAll((Conquest115Battle.Participant participant) =>
				{
					if (!run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId))
					{
						Conquest115Run.Member? member3 = run.FindMember(participant.Character);
						if ((object)member3 != null && member3.Exited && participant.Connection.QuestAdventure == participant.State)
						{
							return participant.Connection.Disconnected.IsCancellationRequested;
						}
						return true;
					}
					return false;
				});
				Cn115PartyDirectory.Member[] array3 = array2;
				foreach (Cn115PartyDirectory.Member member in array3)
				{
					Conquest115Run.Member? member2 = run.FindMember(member.Character);
					if ((object)member2 == null || !member2.Exited)
					{
						Cn115QuestAdventure.RebindConquest115(battle, member, run);
					}
				}
				Cn115QuestAdventure.RefreshConquest115(battle, run);
				bool toWaiting = false;
				List<Conquest115Battle.Participant>? movedParticipants = (battle.Profile.IndividualMapMovement ? new List<Conquest115Battle.Participant>() : null);
				foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
				{
					try
					{
						if (!p.EntrySent)
						{
							flag2 = run.ContentKind == Conquest115Run.Kind.FinalTrial && run.Attempt > 1;
							if (!flag2)
							{
								Conquest115Run.Kind contentKind = run.ContentKind;
								bool flag3 = contentKind is Conquest115Run.Kind.MoonLake or Conquest115Run.Kind.TempleOfDeath or Conquest115Run.Kind.EmberResistance;
								flag2 = flag3 && run.Floor > 0 && run.Attempt > 1;
							}
							bool preserveState = flag2 && p.PreservePreviousScene;
							await adventure.EnterConquest115Async(p, ct, preserveState).ConfigureAwait(continueOnCapturedContext: false);
							if (p.EntrySent)
							{
								if (run.ContentKind == Conquest115Run.Kind.TempleOfDeath)
								{
									toWaiting = true;
								}
								if (battle.Profile.IndividualMapMovement && p.State.Room != 0)
								{
									p.PeerSyncPendingOnLoad = true;
								}
							}
						}
						else if (!p.RoomSent)
						{
							bool fullRoomRequired = p.FullRoomRequired;
							await adventure.SendConquest115RoomAsync(p, fullRoomRequired, ct).ConfigureAwait(continueOnCapturedContext: false);
							p.FullRoomRequired = false;
							if (p.RoomSent)
							{
								movedParticipants?.Add(p);
							}
						}
					}
					catch (IOException ex2)
					{
						Warn(ex2, p.Connection);
					}
				}
				if (movedParticipants != null && movedParticipants.Count > 0)
				{
					foreach (Conquest115Battle.Participant moved in movedParticipants)
					{
						GameConnectionState[] peerConnections = (from m in battle.Members
							where m != moved && m.EntrySent && m.RoomSent && m.Connection.QuestAdventure == m.State && !m.Connection.Disconnected.IsCancellationRequested
							select m.Connection).ToArray();
						if (peerConnections.Length != 0)
						{
							await adventure.BroadcastPeerRoomAsync(moved.State, peerConnections, ct, 0, null, moved.State.Conquest115Placement).ConfigureAwait(continueOnCapturedContext: false);
						}
					}
				}
				if (toWaiting)
				{
					await ProjectInfoAsync(run, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				if (battle.Members.Count > 0 && battle.Members.All((Conquest115Battle.Participant participant) => participant.EntrySent && participant.RoomSent && participant.LoadingRequested))
				{
					List<Conquest115Battle.Participant>? newlyLoadedReconnects = (battle.Profile.IndividualMapMovement ? new List<Conquest115Battle.Participant>() : null);
					foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => !participant.State.Loaded))
					{
						try
						{
							await adventure.LoadConquest115Async(p, ct).ConfigureAwait(continueOnCapturedContext: false);
							log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Loaded dungeon={p.State.Profile.Id} map={p.State.CurrentRoom.Map.MapId} floor={run.Floor} actors={p.State.CurrentRoom.Map.Records.Length} boss={run.CurrentFinalTrialBoss}", p.Connection.ConnectionId);
							await ReplayRoomAsync(run, p, ct).ConfigureAwait(continueOnCapturedContext: false);
							if (p.PeerSyncPendingOnLoad)
							{
								p.PeerSyncPendingOnLoad = false;
								newlyLoadedReconnects?.Add(p);
							}
						}
						catch (IOException ex3)
						{
							p.State.Loaded = false;
							Warn(ex3, p.Connection);
						}
					}
					if (newlyLoadedReconnects != null && newlyLoadedReconnects.Count > 0)
					{
						foreach (Conquest115Battle.Participant reconnected in newlyLoadedReconnects)
						{
							Conquest115Battle.Participant[] peers = battle.Members.Where((Conquest115Battle.Participant m) => m != reconnected && m.State.Loaded && m.Connection.QuestAdventure == m.State && !m.Connection.Disconnected.IsCancellationRequested).ToArray();
							if (peers.Length == 0)
							{
								continue;
							}
							await adventure.BroadcastPeerRoomAsync(reconnected.State, peers.Select((Conquest115Battle.Participant m) => m.Connection), ct, 0, null, reconnected.State.Conquest115Placement).ConfigureAwait(continueOnCapturedContext: false);
							foreach (Conquest115Battle.Participant peer in peers)
							{
								await adventure.BroadcastPeerRoomAsync(peer.State, new GameConnectionState[1] { reconnected.Connection }, ct, 0, null, peer.State.Conquest115Placement).ConfigureAwait(continueOnCapturedContext: false);
							}
						}
					}
				}
			}
		}
		HashSet<long> returnedChars = new HashSet<long>();
		if (battle != null)
		{
			await PublishQuestsAsync(run, ct).ConfigureAwait(continueOnCapturedContext: false);
			foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => participant.State.Loaded && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				await PublishLifeAsync(run, p, force: false, ct).ConfigureAwait(continueOnCapturedContext: false);
				state2 = run.State;
				if ((uint)(state2 - 4) > 1u)
				{
					continue;
				}
				try
				{
					if (!p.ClearSent)
					{
						await adventure.ClearConquest115Async(p, ct).ConfigureAwait(continueOnCapturedContext: false);
						p.ClearSent = true;
					}
					if (run.State == Conquest115Run.RunState.Rewarding)
					{
						await EnsureRewardsClaimedAndSentAsync(id, p, now, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				catch (IOException ex4)
				{
					Warn(ex4, p.Connection);
				}
			}
			foreach (Conquest115Battle.Participant p in battle.Members.Where((Conquest115Battle.Participant participant) => run.Closed || (run.FindMember(participant.Character)?.Exited ?? false)))
			{
				try
				{
					await ReturnParticipantAsync(p, run, toWaiting: false, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (p.Connection.QuestAdventure == null)
					{
						returnedChars.Add(p.Character);
					}
				}
				catch (IOException ex5)
				{
					Warn(ex5, p.Connection);
				}
			}
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
		if ((object)snapshot != null)
		{
			HashSet<long> remaining = (from m in run.Members.Where((Conquest115Run.Member m) =>
				{
					bool flag4 = !m.Expired && !m.Exited;
					if (flag4)
					{
						Conquest115Run.RunState state3 = run.State;
						bool flag5 = (uint)(state3 - 6) <= 1u;
						flag4 = !flag5;
					}
					return flag4;
				})
				select m.Character).ToHashSet();
			if (snapshot.Leader != run.Leader || !snapshot.Members.Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet().SetEquals(remaining))
			{
				Cn115PartyDirectory.Snapshot snapshot2 = parties.PruneRun(id, run.Leader, remaining);
				PvfLegionCatalog.Area area = RecruitingArea(run.ContentKind);
				foreach (Cn115PartyDirectory.Member item2 in snapshot.Members.Where((Cn115PartyDirectory.Member m) => !remaining.Contains(m.Character) && m.Connection != null))
				{
					bool skipCampReturn = returnedChars.Contains(item2.Character) && item2.Connection.QuestTownId == (uint?)area.Town && item2.Connection.QuestTownArea == (uint)area.Index;
					departures.TryAdd((item2.Connection.ConnectionId, item2.Character), new Departure(snapshot, item2, area)
					{
						Step = 1,
						SkipCampReturn = skipCampReturn
					});
				}
				if (snapshot2.Members.Length != 0 && PublishParty != null)
				{
					try
					{
						await PublishParty(snapshot2, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (IOException ex6)
					{
						log.Write(ProtocolLogLevel.Warn, "CONQUEST115", ex6.Message, 0L);
					}
				}
			}
		}
		await RetryDeparturesAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		if (run.Closed && (battle == null || battle.Members.All((Conquest115Battle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested)))
		{
			parties.ReleaseRun(id, disband: false);
			RemoveRuntime(id);
		}
	}

	private void RemoveRuntime(string id)
	{
		active.Remove(id);
		battles.Remove(id);
		templeVotes.Remove(id);
		(string, long)[] array = infoViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key in array)
		{
			infoViews.Remove(key);
		}
		array = auxViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key2 in array)
		{
			auxViews.Remove(key2);
		}
		array = templeObjectViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key3 in array)
		{
			templeObjectViews.Remove(key3);
		}
		array = templeCardViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key4 in array)
		{
			templeCardViews.Remove(key4);
		}
		(string, long, long, int, int)[] array2 = templeGroupViews.Keys.Where(((string Run, long Attempt, long Connection, int X, int Y) k) => k.Run == id).ToArray();
		foreach ((string, long, long, int, int) key5 in array2)
		{
			templeGroupViews.Remove(key5);
		}
		array = templeVeroroTimeViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key6 in array)
		{
			templeVeroroTimeViews.Remove(key6);
		}
		array = templeInfoWirePhases.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key7 in array)
		{
			templeInfoWirePhases.Remove(key7);
		}
		array = challengeRetryUiViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key8 in array)
		{
			challengeRetryUiViews.Remove(key8);
		}
		array = emberDamageViews.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key9 in array)
		{
			emberDamageViews.Remove(key9);
		}
		worldBossResultSent.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		dreamTowerResultSent.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		challengeResultSent.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
		(string, long, long, long)[] array3 = lifeViews.Keys.Where(((string Run, long Attempt, long Connection, long Character) k) => k.Run == id).ToArray();
		foreach ((string, long, long, long) key10 in array3)
		{
			lifeViews.Remove(key10);
		}
		pendingQuests.RemoveWhere(((string Run, long Connection) k) => k.Run == id);
	}

	private async Task EnsureRewardsClaimedAndSentAsync(string runId, Conquest115Battle.Participant p, DateTimeOffset now, CancellationToken ct)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(p.Account, p.Character);
		Conquest115Run run = runs.Find(owner, runId, now);
		if (run == null || !run.RewardsFrozen)
		{
			return;
		}
		Conquest115Run.Member? member = run.FindMember(p.Character);
		if ((object)member != null && !member.Claimed)
		{
			bool flag = runs.Claim(owner, runId, now, rewards);
			run = runs.Find(owner, runId, now);
			if (run == null)
			{
				goto IL_011a;
			}
			if (!flag)
			{
				Conquest115Run.Member? member2 = run.FindMember(p.Character);
				if ((object)member2 == null || !member2.Claimed)
				{
					goto IL_011a;
				}
			}
		}
		if (p.RewardSent)
		{
			return;
		}
		CharacterRecord player = characters.Find(p.Account, p.Character);
		if (player != null)
		{
			await inventory.SendBagsAsync(p.Connection, player, ct).ConfigureAwait(continueOnCapturedContext: false);
			await inventory.SendGroundGoldAsync(p.Connection, player, ct).ConfigureAwait(continueOnCapturedContext: false);
			if (ConquestEntries != null)
			{
				await ConquestEntries.SendAsync(p.Connection, player, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		await adventure.PublishConquest115QuestsAsync(p.Connection, ct).ConfigureAwait(continueOnCapturedContext: false);
		byte[] cards = BuildRewardCards(run, p);
		await adventure.CardsConquest115Async(p, cards, run.ContentKey, ct).ConfigureAwait(continueOnCapturedContext: false);
		p.RewardSent = true;
		return;
		IL_011a:
		log.Write(ProtocolLogLevel.Warn, "CONQUEST115", $"Reward claim deferred run={runId} character={p.Character}; will retry before exit", p.Connection.ConnectionId);
	}

	private static byte[] BuildRewardCards(Conquest115Run run, Conquest115Battle.Participant p)
	{
		List<DungeonRewardsCn115.FreeCard> list = new List<DungeonRewardsCn115.FreeCard>();
		foreach (Conquest115Run.Member item2 in run.Members.OrderBy((Conquest115Run.Member x) => x.Seat))
		{
			Conquest115Run.RewardBundle rewardBundle = run.RewardsFor(item2.Character);
			if ((object)rewardBundle == null)
			{
				continue;
			}
			Cn115ContentRewards.Draw[] draws = rewardBundle.Draws;
			if (draws != null && draws.Length > 0)
			{
				draws = rewardBundle.Draws;
				foreach (Cn115ContentRewards.Draw draw in draws)
				{
					uint item = ((draw.Item.Item != 1) ? draw.Item.Item : 0u);
					byte[] metadata = ((draw.Item.State.Length >= 175) ? draw.Item.State.AsSpan(154, 21).ToArray() : new byte[21]);
					list.Add(new DungeonRewardsCn115.FreeCard(item2.Seat, item, draw.Item.Quantity, metadata));
				}
			}
		}
		if (list.Count == 0)
		{
			return DungeonRewardsCn115.NoCardCompletion(0u, 0u);
		}
		byte[] array = Convert.FromHexString(p.State.Profile.RewardsHex);
		if (array.Length != 373)
		{
			return DungeonRewardsCn115.NoCardCompletion(0u, 0u);
		}
		return DungeonRewardsCn115.FreeCards(array, 0u, 0u, DungeonRewardsCn115.EnsureLeadingGoldPerSeat(list));
	}

	private async Task ProjectInfoAsync(Conquest115Run run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		ushort infoOpcode = run.ContentKind switch
		{
			Conquest115Run.Kind.ApostateCastle => (ushort)2838, 
			Conquest115Run.Kind.FinalTrial => (ushort)2867, 
			Conquest115Run.Kind.AzureMain => (ushort)2621, 
			Conquest115Run.Kind.ZodiacLibrary => (ushort)2837, 
			Conquest115Run.Kind.MoonLake => (ushort)2622, 
			Conquest115Run.Kind.TempleOfDeath => (ushort)2612, 
			Conquest115Run.Kind.NightmareWeekly => (ushort)2695, 
			Conquest115Run.Kind.NightmareChallenge => (ushort)2699, 
			Conquest115Run.Kind.EmberResistance => (ushort)2953, 
			Conquest115Run.Kind.WorldBoss => (ushort)2764, 
			Conquest115Run.Kind.DreamTower => (ushort)2627, 
			_ => throw new ArgumentOutOfRangeException(), 
		};
		byte[] body = run.EncodeInfo(now);
		Cn115PartyDirectory.Member[] array = Online(run);
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			(string, long) key = (id, c.ConnectionId);
			try
			{
				if (run.ContentKind == Conquest115Run.Kind.NightmareWeekly)
				{
					byte[] aux = Conquest115Cn115.EncodeNightmareWeeklyDungeon(checked((uint)run.RotationIndex));
					if (!auxViews.TryGetValue(key, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)aux))
					{
						await Send(c, 0, 2694, aux, ct).ConfigureAwait(continueOnCapturedContext: false);
						auxViews[key] = aux;
					}
				}
				else if (run.ContentKind == Conquest115Run.Kind.NightmareChallenge)
				{
					byte[] aux = run.EncodeNightmareChallengeScore();
					if (!auxViews.TryGetValue(key, out byte[] value2) || !((ReadOnlySpan<byte>)value2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)aux))
					{
						await Send(c, 0, 2698, aux, ct).ConfigureAwait(continueOnCapturedContext: false);
						auxViews[key] = aux;
					}
					bool retryUi = run.State == Conquest115Run.RunState.Fighting;
					if (!challengeRetryUiViews.TryGetValue(key, out var value3) || value3 != retryUi)
					{
						await Send(c, 0, 2701, Conquest115Cn115.EncodeNightmareChallengeRetryUi(retryUi), ct).ConfigureAwait(continueOnCapturedContext: false);
						challengeRetryUiViews[key] = retryUi;
					}
				}
				if (run.ContentKind == Conquest115Run.Kind.TempleOfDeath && run.State == Conquest115Run.RunState.Preparing)
				{
					byte[] prepCardBody = run.EncodeTempleCardInfo();
					if (!templeCardViews.TryGetValue(key, out byte[] valuePrepCard) || !((ReadOnlySpan<byte>)valuePrepCard.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)prepCardBody))
					{
						await Send(c, 0, 2615, prepCardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
						templeCardViews[key] = prepCardBody;
					}
				}
				if (!infoViews.TryGetValue(key, out byte[] value4) || !((ReadOnlySpan<byte>)value4.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
				{
					await Send(c, 0, infoOpcode, body, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (run.ContentKind == Conquest115Run.Kind.FinalTrial)
					{
						log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"N2867 floor={run.Floor} cleared={run.ClearedFloors} coins={run.CoinsRemaining} phase={run.State}", c.ConnectionId);
					}
					infoViews[key] = body;
				}
				if (run.ContentKind == Conquest115Run.Kind.TempleOfDeath)
				{
					if (templeInfoWirePhases.GetValueOrDefault(key, -1) != run.WirePhase)
					{
						if (run.WirePhase == 2)
						{
							templeObjectViews.Remove(key);
							templeCardViews.Remove(key);
						}
						templeInfoWirePhases[key] = run.WirePhase;
					}
					if (run.State != Conquest115Run.RunState.Preparing)
					{
						byte[] aux = run.EncodeTempleObjectInfo();
						if (!templeObjectViews.TryGetValue(key, out byte[] value5) || !((ReadOnlySpan<byte>)value5.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)aux))
						{
							await Send(c, 0, 2614, aux, ct).ConfigureAwait(continueOnCapturedContext: false);
							templeObjectViews[key] = aux;
						}
						byte[] cardBody = run.EncodeTempleCardInfo();
						if (!templeCardViews.TryGetValue(key, out byte[] value6) || !((ReadOnlySpan<byte>)value6.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
						{
							await Send(c, 0, 2615, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
							templeCardViews[key] = cardBody;
						}
					}
					bool flag = battles.TryGetValue(id, out Conquest115Battle value7) && value7.Attempt == run.Attempt && value7.Members.Any((Conquest115Battle.Participant m) => m.Connection == c && m.EntrySent);
					if ((run.State == Conquest115Run.RunState.Fighting && run.Floor < 2) & flag)
					{
						(int X, int Y, byte[] Body)[] array2 = run.EncodeTempleMonsterGroups();
						for (int num = 0; num < array2.Length; num++)
						{
							(int, int, byte[]) tuple = array2[num];
							int item = tuple.Item1;
							int item2 = tuple.Item2;
							byte[] cardBody = tuple.Item3;
							(string id, long Attempt, long ConnectionId, int gx, int gy) gKey = (id: id, Attempt: run.Attempt, ConnectionId: c.ConnectionId, gx: item, gy: item2);
							if (!templeGroupViews.TryGetValue(gKey, out byte[] value8) || !((ReadOnlySpan<byte>)value8.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
							{
								await Send(c, 0, 2613, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
								templeGroupViews[gKey] = cardBody;
							}
						}
					}
					if (run.State == Conquest115Run.RunState.Fighting && run.Floor == 0 && run.TempleVeroroStartedAt.HasValue)
					{
						byte[] cardBody = run.EncodeTempleVeroroTime(now);
						if (!templeVeroroTimeViews.TryGetValue(key, out byte[] value9) || !((ReadOnlySpan<byte>)value9.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
						{
							await Send(c, 0, 2616, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
							templeVeroroTimeViews[key] = cardBody;
						}
					}
				}
				bool flag2 = run.ContentKind == Conquest115Run.Kind.NightmareChallenge;
				if (flag2)
				{
					Conquest115Run.RunState state = run.State;
					bool flag3 = (uint)(state - 4) <= 1u;
					flag2 = flag3;
				}
				if (flag2 && !challengeResultSent.Contains(key))
				{
					await Send(c, 0, 2700, run.EncodeNightmareChallengeScore(), ct).ConfigureAwait(continueOnCapturedContext: false);
					challengeResultSent.Add(key);
				}
				if (run.ContentKind == Conquest115Run.Kind.EmberResistance
					&& run.State is Conquest115Run.RunState.Succeeded or Conquest115Run.RunState.Rewarding)
				{
					byte[] cardBody = run.EncodeEmberDamageMvp();
					if (!emberDamageViews.TryGetValue(key, out byte[] value10) || !((ReadOnlySpan<byte>)value10.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
					{
						await Send(c, 0, 2955, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
						emberDamageViews[key] = cardBody;
					}
				}
				if (run.ContentKind == Conquest115Run.Kind.WorldBoss)
				{
					byte[] cardBody = Conquest115Cn115.EncodeWorldBossGauge((uint)run.WorldBossRotationNo, worldBossTotalNormalDamage, (uint)run.WorldBossRotationNo, worldBossTotalChallengeDamage);
					if (!auxViews.TryGetValue(key, out byte[] value11) || !((ReadOnlySpan<byte>)value11.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
					{
						await Send(c, 0, 2763, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
						auxViews[key] = cardBody;
					}
					Conquest115Run.RunState state = run.State;
					flag2 = (uint)(state - 4) <= 1u;
					if (flag2 && !worldBossResultSent.Contains(key))
					{
						await Send(c, 0, 2766, run.EncodeWorldBossResultUi(), ct).ConfigureAwait(continueOnCapturedContext: false);
						await Send(c, 0, 2768, run.EncodeWorldBossRecord(), ct).ConfigureAwait(continueOnCapturedContext: false);
						worldBossResultSent.Add(key);
					}
				}
				if (run.ContentKind == Conquest115Run.Kind.DreamTower)
				{
					byte[] cardBody = run.EncodeDreamTowerMilestones();
					if (!auxViews.TryGetValue(key, out byte[] value12) || !((ReadOnlySpan<byte>)value12.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)cardBody))
					{
						await Send(c, 0, 2629, cardBody, ct).ConfigureAwait(continueOnCapturedContext: false);
						auxViews[key] = cardBody;
					}
					Conquest115Run.RunState state = run.State;
					flag2 = (uint)(state - 4) <= 1u;
					if (flag2 && !dreamTowerResultSent.Contains(key))
					{
						await Send(c, 0, 2630, run.EncodeDreamTowerResultUi(), ct).ConfigureAwait(continueOnCapturedContext: false);
						SpecialDungeonOwner owner = new SpecialDungeonOwner(member.Account, member.Character);
						await Send(c, 0, 2626, BuildDreamTowerTownSnapshot(owner, now, run), ct).ConfigureAwait(continueOnCapturedContext: false);
						dreamTowerResultSent.Add(key);
					}
				}
			}
			catch (IOException ex)
			{
				Warn(ex, c);
			}
		}
	}

	private async Task ReplayRoomAsync(Conquest115Run run, Conquest115Battle.Participant p, CancellationToken ct)
	{
		foreach (ushort actor in p.State.Dead)
		{
			byte[][] records = p.State.CurrentRoom.Map.Records;
			int num = Array.FindIndex(records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
			bool boss = num >= 0 && records[num][13] == 3;
			await adventure.SendTotalWarLootDeath(p.Connection, actor, Array.Empty<DungeonDropCn115.Drop>(), boss, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await PublishLifeAsync(run, p, force: true, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (run.ContentKind == Conquest115Run.Kind.TempleOfDeath && run.Floor < 2)
		{
			BakalBattleCn115.Monster[] array = run.AliveTempleDynamicMonstersInRoom(p.State.Room);
			if (array.Length != 0)
			{
				await Send(p.Connection, 0, 2194, BakalBattleCn115.EncodeMonsters(array), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		else if (run.ContentKind == Conquest115Run.Kind.ZodiacLibrary)
		{
			// Ensure DNF(1).exe sub_1450bc490 executes while the client is inside the dungeon so
			// c:1st_Named / c:2nd_Named / c:3rd_Named are always populated before room scripts fire.
			string zRunId = run.Id.ToString("N");
			byte[] zInfo = run.EncodeInfo(Clock.GetUtcNow());
			await Send(p.Connection, 0, 2837, zInfo, ct).ConfigureAwait(continueOnCapturedContext: false);
			infoViews[(zRunId, p.Connection.ConnectionId)] = zInfo;
			BakalBattleCn115.Monster[] zDynamic = run.AliveZodiacDynamicMonstersInRoom(p.State.Room);
			if (zDynamic.Length != 0)
			{
				await Send(p.Connection, 0, 2194, BakalBattleCn115.EncodeMonsters(zDynamic), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		pendingQuests.Add((run.Id.ToString("N"), p.Connection.ConnectionId));
	}

	private async Task PublishLifeAsync(Conquest115Run run, Conquest115Battle.Participant recipient, bool force, CancellationToken ct)
	{
		if (!recipient.State.Loaded || !run.Owns(recipient.Account, recipient.Character, recipient.Connection.ConnectionId))
		{
			return;
		}
		foreach (Conquest115Run.Member item in run.Members.Where((Conquest115Run.Member x) => !x.Expired && x.LifeGeneration > 0))
		{
			DungeonCharacterLife life = new DungeonCharacterLife(item.Character, item.LifeGeneration, item.Dead, item.X, item.Y);
			(string, long, long, long) key = (run.Id.ToString("N"), run.Attempt, recipient.Connection.ConnectionId, item.Character);
			if ((force && life.Dead) || lifeViews.GetValueOrDefault(key) != life)
			{
				try
				{
					byte[] body = CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y);
					await Send(recipient.Connection, 0, 32, body, ct).ConfigureAwait(continueOnCapturedContext: false);
					lifeViews[key] = life;
				}
				catch (IOException ex)
				{
					Warn(ex, recipient.Connection);
				}
			}
		}
	}

	private async Task PublishQuestsAsync(Conquest115Run run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		Cn115PartyDirectory.Member[] array = Online(run);
		foreach (Cn115PartyDirectory.Member member in array)
		{
			GameConnectionState c = member.Connection;
			if (pendingQuests.Contains((id, c.ConnectionId)))
			{
				try
				{
					await adventure.PublishConquest115QuestsAsync(c, ct).ConfigureAwait(continueOnCapturedContext: false);
					pendingQuests.Remove((id, c.ConnectionId));
				}
				catch (IOException ex)
				{
					Warn(ex, c);
				}
			}
		}
	}

	private Task ReturnParticipantAsync(Conquest115Battle.Participant p, Conquest115Run run, bool toWaiting, CancellationToken ct)
	{
		if (run.ContentKind == Conquest115Run.Kind.WorldBoss)
		{
			worldBossTownViews.Remove(p.Connection.ConnectionId);
		}
		PvfLegionCatalog.Area area = WaitingArea(run.ContentKind);
		Conquest115Run.ReturnTown town = (toWaiting ? checked(new Conquest115Run.ReturnTown(p.Character, (uint)area.Town, (uint)area.Index, (ushort)area.X, (ushort)area.Y)) : run.Entry.Returns.Single((Conquest115Run.ReturnTown r) => r.Character == p.Character));
		return adventure.ReturnConquest115Async(p, town, run.ContentKey, ct);
	}

	private async Task RetryDeparturesAsync(CancellationToken ct)
	{
		KeyValuePair<(long Connection, long Character), Departure>[] array = departures.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(long Connection, long Character), Departure> entry = array[i];
			Departure d = entry.Value;
			GameConnectionState c = d.Member.Connection;
			if (c == null || c.Disconnected.IsCancellationRequested || !c.Session.Owns(d.Identity) || parties.Find(c) != null)
			{
				d.Step = 3;
			}
			try
			{
				if (d.Step == 0 && c != null)
				{
					await Send(c, 1, 13, new byte[1] { 1 }, ct).ConfigureAwait(continueOnCapturedContext: false);
					d.Step++;
				}
				if (d.Step == 1 && c != null)
				{
					await Send(c, 0, 9, PartyCn115.EncodeDisband(d.Party.Id, d.Party.Server, d.Party.Channel), ct).ConfigureAwait(continueOnCapturedContext: false);
					d.Step++;
				}
				if (d.Step == 2 && c != null && adventure != null && c.QuestAdventure == null)
				{
					if (!d.SkipCampReturn)
					{
						await adventure.ReturnLegionCampAsync(d.Member, d.Recruiting, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
					d.Step++;
				}
				departures.Remove(entry.Key);
			}
			catch (IOException ex)
			{
				if (c != null)
				{
					Warn(ex, c);
				}
			}
		}
	}

	public Task ReturnToSelectionAsync(GameConnectionState c, ushort sequence, CancellationToken ct)
	{
		return DepartExplicitlyAsync(c, sequence, "selection", ct);
	}

	public Task ExitGameAsync(GameConnectionState c, ushort sequence, CancellationToken ct)
	{
		return DepartExplicitlyAsync(c, sequence, "exit", ct);
	}

	private async Task DepartExplicitlyAsync(GameConnectionState c, ushort sequence, string request, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if (connections.TryGetValue(character, out GameConnectionState existingConn) && existingConn == c)
		{
			connections.Remove(character);
		}
		SavedSpecialDungeon saved = counters.Find(account, character);
		if (saved != null && !saved.Closed && Conquest115Run.IsConquest115Content(saved.Content))
		{
			string runId = saved.RunId;
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
			Conquest115Run run = runs.Find(owner, runId, now);
			if (run != null && !run.Closed)
			{
				Conquest115Run.Member? member = run.FindMember(character);
				if ((object)member != null && !member.Expired && !member.Exited && (member.Connection == c.ConnectionId || member.DisconnectedAt.HasValue))
				{
					long departureConnection = member.Connection;
					byte departingSeat = member.Seat;
					if (Commit(owner, runId, $"{request}-leave:{process}:{character}:{c.ConnectionId}:{sequence}", now, (Conquest115Run next) =>
					{
						if (!next.LeaveMember(account, character, departureConnection, now))
						{
							throw new InvalidDataException("Conquest 115 explicit departure changed");
						}
					}))
					{
						Conquest115Run? updated = runs.Find(owner, runId, now);
						ReassignActiveOwner(runId, updated);
						await PruneOrReleasePartyAfterMemberLeftAsync(runId, updated, ct).ConfigureAwait(continueOnCapturedContext: false);
						if (templeVotes.TryGetValue(runId, out TempleVoteState activeVote))
						{
							activeVote.Choices.Remove(departingSeat);
							if (activeVote.Choices.Count == 0 || updated == null || updated.Closed)
							{
								templeVotes.Remove(runId);
							}
							else if (activeVote.Choices.Values.All((bool? v) => v == true) && battles.TryGetValue(runId, out Conquest115Battle? voteBattle))
							{
								SpecialDungeonOwner nextOwner = active.GetValueOrDefault(runId, owner);
								await ResolveTempleVotePassedAsync(runId, voteBattle, activeVote, nextOwner, now, advanceAfter: false, ct).ConfigureAwait(continueOnCapturedContext: false);
							}
						}
						if (active.ContainsKey(runId))
						{
							await AdvanceAsync(runId, ct).ConfigureAwait(continueOnCapturedContext: false);
						}
						log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Explicit {request} released run={runId} character={character} closed={updated?.Closed}", c.ConnectionId);
						return;
					}
				}
			}
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party != null && party.RunId == null && IsConquest115Party(party))
		{
			Cn115PartyDirectory.Snapshot? remainingParty = parties.Leave(c);
			if ((object)remainingParty != null && PublishParty != null)
			{
				try
				{
					await PublishParty(remainingParty, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", ex.Message, 0L);
				}
			}
			log.Write(ProtocolLogLevel.Info, "CONQUEST115", $"Explicit {request} left recruitment party={party.Id} character={character}", c.ConnectionId);
		}
	}

	private void ReassignActiveOwner(string runId, Conquest115Run? updated)
	{
		if (!active.ContainsKey(runId) || updated == null || updated.Closed)
		{
			return;
		}
		Conquest115Run.Member? nextActive = updated.Members.FirstOrDefault((Conquest115Run.Member m) => !m.Expired && !m.Exited);
		if ((object)nextActive != null)
		{
			active[runId] = new SpecialDungeonOwner(nextActive.Account, nextActive.Character);
		}
	}

	private async Task PruneOrReleasePartyAfterMemberLeftAsync(string runId, Conquest115Run? updated, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot? snapshot = parties.FindRun(runId);
		if ((object)snapshot == null)
		{
			return;
		}
		if (updated == null || updated.Closed)
		{
			parties.ReleaseRun(runId, disband: false);
			return;
		}
		HashSet<long> remaining = updated.Members
			.Where((Conquest115Run.Member m) => !m.Expired && !m.Exited)
			.Select((Conquest115Run.Member m) => m.Character)
			.ToHashSet();
		if (snapshot.Leader != updated.Leader || !snapshot.Members.Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet().SetEquals(remaining))
		{
			Cn115PartyDirectory.Snapshot pruned = parties.PruneRun(runId, updated.Leader, remaining);
			if (pruned.Members.Length != 0 && PublishParty != null)
			{
				try
				{
					await PublishParty(pruned, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", ex.Message, 0L);
				}
			}
		}
	}

	public async Task DisconnectAsync(GameConnectionState c, CancellationToken ct)
	{
		townCounterViews.Remove(c.ConnectionId);
		nightmareTownViews.Remove(c.ConnectionId);
		emberTownViews.Remove(c.ConnectionId);
		worldBossTownViews.Remove(c.ConnectionId);
		dreamTowerTownViews.Remove(c.ConnectionId);
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if (connections.TryGetValue(character, out GameConnectionState? bound) && bound == c)
		{
			connections.Remove(character);
		}
		SavedSpecialDungeon savedSpecialDungeon = counters.Find(valueOrDefault, character);
		if (!(savedSpecialDungeon == null) && !savedSpecialDungeon.Closed && Conquest115Run.IsConquest115Content(savedSpecialDungeon.Content))
		{
			DateTimeOffset now = Clock.GetUtcNow();
			SpecialDungeonOwner owner = new SpecialDungeonOwner(valueOrDefault, character);
			Commit(owner, savedSpecialDungeon.RunId, $"disconnect:{process}:{character}:{c.ConnectionId}", now, (Conquest115Run next) =>
			{
				next.Disconnect(character, c.ConnectionId, now);
			});
			await AdvanceAsync(savedSpecialDungeon.RunId, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private bool Commit(SpecialDungeonOwner owner, string id, string key, DateTimeOffset now, Action<Conquest115Run> change)
	{
		try
		{
			return runs.Execute(owner, id, key, Encoding.UTF8.GetBytes(key), now, (Conquest115Run next) =>
			{
				change(next);
				return new Conquest115RunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null;
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Commit rejected: " + ex.Message, 0L);
			return false;
		}
	}

	private bool CommitWithRewardFreeze(SpecialDungeonOwner owner, string id, string key, DateTimeOffset now, Action<Conquest115Run> change)
	{
		try
		{
			return runs.Execute(owner, id, key, Encoding.UTF8.GetBytes(key), now, (Conquest115Run next) =>
			{
				change(next);
				SpecialDungeonEconomy[] economy = Array.Empty<SpecialDungeonEconomy>();
				if ((next.State == Conquest115Run.RunState.Succeeded || next.State == Conquest115Run.RunState.Rewarding) && !next.RewardsFrozen)
				{
					Conquest115Run.RewardBundle[] bundles = BuildRewardBundles(next);
					next.FreezeRewards(bundles);
					economy = runs.BuildRewardFreezeEconomy(next, bundles);
				}
				return new Conquest115RunStore.Transition(new byte[1] { 1 }, economy);
			}) != null;
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Commit rejected: " + ex.Message, 0L);
			return false;
		}
	}

	private Cn115PartyDirectory.Member[] Online(Conquest115Run run)
	{
		return (from m in run.Members
			where connections.TryGetValue(m.Character, out GameConnectionState value) && Live(value, m) && run.Owns(m.Account, m.Character, value.ConnectionId)
			select new Cn115PartyDirectory.Member(m.Account, m.Character, m.Seat, connections[m.Character])).ToArray();
	}

	private static bool Live(GameConnectionState c, Conquest115Run.Member m)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == m.Account)
		{
			return c.Session.SelectedCharacterId == m.Character;
		}
		return false;
	}

	private static SpecialDungeonOwner Owner(GameConnectionState c)
	{
		return new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
	}

	private string RequestKey(GameConnectionState c, ReadOnlyMemory<byte> frame, string verb)
	{
		return $"{verb}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = opcode % 14;
		int num2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? 16 : 8);
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 Conquest115 {(char)((category == 0) ? 78 : 83)}{opcode}", ct);
	}

	private void Warn(Exception ex, GameConnectionState c)
	{
		log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Projection retained: " + ex.Message, c.ConnectionId);
	}

	private void StartTimer()
	{
		if (OperationGate != null && !stopping.IsCancellationRequested && timerLoop == null)
		{
			timerLoop = TickLoopAsync();
		}
	}

	private async Task TickLoopAsync()
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token).ConfigureAwait(continueOnCapturedContext: false))
			{
				try
				{
					await OperationGate!.WaitAsync(stopping.Token).ConfigureAwait(continueOnCapturedContext: false);
					try
					{
						try
						{
							await RetryDeparturesAsync(stopping.Token).ConfigureAwait(continueOnCapturedContext: false);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
						{
							log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Timer departure tick retained: " + ex.Message, 0L);
						}
						string[] array = active.Keys.ToArray();
						foreach (string id in array)
						{
							try
							{
								await AdvanceAsync(id, stopping.Token).ConfigureAwait(continueOnCapturedContext: false);
							}
							catch (Exception ex) when (!(ex is OperationCanceledException && stopping.IsCancellationRequested))
							{
								log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Timer retained " + id + ": " + ex.Message, 0L);
							}
						}
					}
					finally
					{
						OperationGate.Release();
					}
				}
				catch (OperationCanceledException) when (stopping.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Timer tick failed: " + ex.Message, 0L);
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CONQUEST115", "Timer loop exited unexpectedly: " + ex.Message, 0L);
		}
		finally
		{
			timerLoop = null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
		Task? loop = timerLoop;
		if (loop != null)
		{
			await loop.ConfigureAwait(continueOnCapturedContext: false);
		}
		stopping.Dispose();
	}
}
