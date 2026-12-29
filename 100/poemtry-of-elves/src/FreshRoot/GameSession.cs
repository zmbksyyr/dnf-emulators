using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameSession
{
    internal (int Character,string Stamp)? TowerPage;
    internal bool StellaEncounter;
    internal int StellaOwner,StellaViewer,StellaShow=-1;
    internal uint StellaDungeon;
    internal DateTimeOffset StellaRun;
    internal int[] CompassBalances;
    internal long NextHorn;
    internal PrivilegePass PrivilegeView;
    internal bool ChallengeVisitor;
    internal int TrialCharacter;
    internal Guid TrialAdmission;
    internal GatheringRun Gathering;
    internal GriefTowerCN.Run Grief;
    internal BloodAltar Altar;
    internal SoulTournament Tournament;
    internal AbaddonCN.Run Abaddon;
    internal (int Character,uint Dungeon,int Stage,int Day,long Ticks)? DimensionEntry;
    internal EliteParty? LoadedEliteParty;
    internal SirocoQuestChain.Layout ActiveDungeonRoute;
    internal (int Character,uint Dungeon,uint Map,long Enter,long Tick,int Count)? PaidSkillCubes;
    internal (int Character,long Tick,byte[] Body)? LastSkillCast;
    internal (int Character,int Week,long Revision,int Day)? WeeklyView;
    internal AeternaCN.Run Expedition;
    internal AeternaCN.View ExpeditionView;
    internal OperationHope.Run Hope;
    internal LostLandCN.Run Land;
    internal GraveTowerCN.Run Grave;
    internal readonly System.Collections.Generic.Dictionary<int,long> PotionReadyAt=new();
    internal int EliteOwner;
    internal (int Character,uint Serial)? PetRenameTarget;
    internal (int Character,byte List,ushort Slot,uint Item,long Until) LastLightRoll;
    internal (int Character,byte List,ushort Slot,uint Item,ushort Material,long Until) LastRemodel;
    internal ushort? EpicSequence;
    internal long EpicFrame;
    internal readonly Queue<(int Character,ushort Op,ushort Sequence,long Frame)> EpicRequests=new();
    public (int Char,uint Quest,bool Combo)? PracticeRound;
    public int PracticeAuto;
    public bool ProductionFatiguePaid;
    public readonly System.Collections.Generic.HashSet<(SiroccoRun Run,uint Id)> TrialFacts = new();
    public readonly System.Collections.Generic.Queue<uint> RecentStorm = new();
	public (int Character,ushort Quest,long Until) ReadyStoryTrigger;
	public int NewBladeCandidateId;
	public uint SirocoChainQuest;
    public bool LayerBossConfirmed, LayerSceneConfirmed;
    public (int Character,uint Town,uint Area,long Until)? DefaultStorySelection;
    public readonly Dictionary<(uint Map, uint Object), int> StoryObjectReports = new();
    public readonly HashSet<uint> FatigueRooms = new();
    public readonly HashSet<uint> LoadedStoryRooms = new();
	public string? Account;

	public string? Mac;

	public bool IsLoopback;

	public string? AdventureGroup;
    public (string Account, string Name, bool Confirmed)? PendingAdventureName;

	public int Peer;
    internal int RelayLoginId;
    internal string LauncherAccount = string.Empty;

	public int GamePort;
    public bool RaidWaiting;
    public AntonRaid? ViewedRaid;
    internal (int Character, ushort Quest, long Until) VideoCall;

	public bool Authed;

	public int TicketProjectionCharacter;

    public byte[]? LastOculusCounts;
    public bool ChannelReconnect;
    public long MineLoginMs, MineClockAt;
    public int MineClockSeconds;
    public int MiningClock(long now)=>MineClockSeconds<=0?0:
        (int)Math.Min(int.MaxValue-3600,MineClockSeconds+Math.Max(0,now-MineClockAt));

    public bool ChannelEntryAreaPending;
    // Only a channel handoff waits for its first position before appearing to other players.
    public long TownPeerPositionDeadline;

    // Buff强化（技能换装）1361 全量每次进城只推一次；重新选角时清零，换角色后仍会重推。
    public bool SkillSwitchPushed;

    public bool EntryQuestSyncPending;
    public long ConquestWake;
    public int AdventureRegionDay;
    internal AdventureRun? AdventureBattle;

    public byte[]? AuctionSearchRequest;
    public ushort AuctionSearchOpcode=186;

    public string? RemoteAddress;

	public List<CharRow> Roster = new List<CharRow>();

	public CharRow? Selected;

	public string Phase = "CharacterList";

	public uint Town = 38u;

	public uint Area;

	public int X = 1677;

	public int Y = 222;

	public byte Dir = 5;

	// DIAG fix-exit-return: town position before entering the dungeon, so
	// op42 returns the player to the pre-entry spot (defaults = old hardcoded
	// Elvenguard point, used only if op16 never saved a position).
	public uint PreDungeonTown = 38u;

	public uint PreDungeonArea = 2u;

	public int PreDungeonX = 131;

	public int PreDungeonY = 249;

	public byte PreDungeonDir = 5;

	// DIAG fix-boss-clear: noti 31 already sent for this dungeon run.
	public bool SettlementStarted = false;

	public bool Blade21Settled;
    public bool SettlementPublished = false;
	internal SiroccoDraw? RaidDraw;
    internal string? RaidFinalKey;
    internal uint RaidFinalGold;
    internal (uint Item,uint Count)[] RaidFinalItems = [];
    public SettlementCardRound? CardRound;
    internal bool ReturnedFromEvildom;
	public int FreeCardIndex=-1, PaidCardIndex=-1;
	public bool CardScrollReady;

	// DIAG ticket507-awaken: UTC time of the last successful ticket use
	// (awakening tickets, 1000ms cooldown per S100 UseCompletionTicket).
	public DateTimeOffset LastTicketUse;
	public DateTimeOffset AutoCardDue; public bool CardLayoutReady;
	public bool FreeCardClaimed;
	public bool PaidCardRevealed;

	// DIAG fix-settle31: UTC time the current dungeon run started (stamped
	// in op16). op46 uses it for the PLAY_RESULT clear time (elapsed ms).
	public int GuildInstance;
    public int BeastCharacter;
    public int BeastSet;
    public volatile NativeDisassemblyShop? DisassemblyShop;
    public NativeDisassemblyShop? VisitingMachine;
    public byte BeastAction;
    public (int Character, DateTimeOffset Run) GaleBuff;
    public byte ActiveAvatarType=byte.MaxValue;
    public int ActiveDoll;
    public long DollExpires;
    public DateTimeOffset DungeonEnteredAt;
    public SeasonRun Season;
    // 成长活动地下城通关随机掉落结果（SeasonClearAsync 发放，op46 结算 N35 展示同一份）。
    public List<(uint Item, uint Count)> GrowthClearRewards;
    internal long NextRuneChange;
    public (int Character, DateTimeOffset Until, byte[] Presets)? DestinyEntry;
    public long JewelExpUntil;
    public int DefenseStage; public bool DefenseAction;
    public DateTimeOffset DefenseStart;
    public DateTimeOffset? LastCombatWearRun;
    public Dictionary<byte,long>? PremiumDeadlines;
    internal long SkillMasterRefreshAt;
    public string? ClientGuildName;
    public string? ClientGuildIntro;
    public string? ClientGuildWitness;
    public bool ClientGuildCertified;
    public DateTimeOffset? HpMpRecoveryUsedRun;
    public int GuildInviteGuild;
    public int GuildInviteFrom;
    public long GuildInviteExpires;
    public string? CrystalCycleScene;
    public DateTimeOffset CrystalCycleStartedAt;

	// DIAG fix-exit-avatar2: op2 sent on op42 exit is discarded by the client
	// mid-transition (fashion stays missing in town). Re-send it on the
	// client's first op31 after entering town, when the client is fully in
	// town and consumes the refresh.
	public bool NeedTownAvatarResend = false;

	public uint DungeonId;

	public byte DungeonDifficulty;

	public bool OculusMovieDone; public int OculusNotifyState=-1; public (uint Item,uint Count)[] OculusRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] SpecialRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] ExileRewards=Array.Empty<(uint,uint)>(); public (uint Item,uint Count)[] ExileTalismanRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] BlackCrowRewards=Array.Empty<(uint,uint)>();
	internal (CharRow Row, CharStore.PurgatoryTarget Target, byte Rolled)? PendingChangeAbility;
	public (uint Item,uint Count)[] SiroccoRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] OzmaRewards=Array.Empty<(uint,uint)>();
	public (uint Item,uint Count)[] PreyRewards=Array.Empty<(uint,uint)>();
	public CosmoFiendWarRun CosmoFiend; public (uint Item,uint Count)[] CosmoFiendRewards=Array.Empty<(uint,uint)>();
	public int MiangPlacedSlot = -1;
    public JadeItem? MiangPlacedItem;
	public int MiangFundingPrice = 0;
	public bool MiangLoadCancelled;
    public MiangRunState? MiangRun;
	public DateTimeOffset OculusGridReplayDue; public uint OculusGridReplayMap;
    public bool SpecialPeerActorsInitialized;
    public bool OzmaRoomTransition;
    internal readonly System.Threading.SemaphoreSlim RaidMarkLock = new(1,1);
    internal Guid RaidMarkInstance;
    internal readonly Dictionary<int,uint> RaidMarks = new();
    public uint RaidClockDue;
    public byte RaidClockPhase;
    public AntonState RaidClockState;
    public HashSet<int> ThroneVisibleActors = new();
    // Dungeon actor lifetime spans multiple independently loaded rooms.
    public HashSet<int> ThroneInitializedActors = new();
	public uint SpecialPeerReadyMap, SpecialPeerPublishedMap; public bool PlayerDead; public Dictionary<uint,DungeonGroundDrop> GroundDrops=new(); public int GroundDropCounter; public uint CardEquipment; public bool WisdomLootGranted; public bool WatcherPrionDropped; public bool EndGuideLootDropped; public DungeonRewards.WisdomPlan? WisdomRewardPlan; public bool WisdomPillarInitialized; public List<(long Item,long Count)>? WisdomLootPlan; public uint WisdomBossMap; public uint MapId;
	public int WisdomBuffShown=-1; // 最近一次已同步给客户端的智慧的引导增益剩余次数（-1=未同步）
	public int PrionBuffShown=-1; // 最近一次已同步给客户端的普利昂追击药水剩余次数（-1=未同步）

	public int Kills;

	public int Room;

	public int Op43Count;

	public HashSet<uint> PickedDrops = new HashSet<uint>();

	public HashSet<uint> RoomKills = new HashSet<uint>();

	// DIAG fix-cleared-room: actor IDs killed per MapId in this dungeon run.
	// A room re-entered after all its monsters died stays empty.
	public readonly SettlementExperience KillSummary = new();
	public Dictionary<uint, HashSet<uint>> KilledByMap = new Dictionary<uint, HashSet<uint>>();

	public bool Op31Sent;

	public uint PartyId;
    public MenuOptions SelectedMenu;
    public long LastMenuApplyTick;
    public HashSet<uint> ListedTownParties = new();
    internal StoryPartyRun? StoryParty;
    public ushort SpecialPartyMode;
    public int SpecialRunMembers; public uint SpecialRunPartyId; public byte SpecialRunKind; public EvildomRun Evildom; public OculusRun Oculus;
	public OzmaRun? Ozma;
	public PreyRun? Prey;
	public AntonRaid? Anton;
	public Guid AntonVisitToken;
	internal Guid AntonMarkedVisit;
	public ExileRun? Exile;
	public BlackCrowRun? BlackCrow;
	public SiroccoChallengeRun? SiroccoChallenge;
	public SiroccoRun? Sirocco;

    public readonly ConcurrentDictionary<int,byte> KnownTownActors = new();

	public Stream? Stream;

	public readonly TaskCompletionSource<bool> HandlerDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public volatile bool TakenOver;

	public void CloseForTakeover()
	{
		TakenOver = true;
		try { Interlocked.Exchange(ref Stream, null)?.Dispose(); } catch { }
	}

	public readonly SemaphoreSlim SendLock = new SemaphoreSlim(1, 1);

	public PartyUdp.UdpEndpoint? UdpEndpoint;

	public byte? LastUdpHostSlot;

	public List<uint> AcceptedQuests = new List<uint>();

	public bool BackpackInitSent;
    public DateTimeOffset TownEquipmentSyncStarted;

    public bool TownAvatarRefreshPending;

	internal readonly Dictionary<ushort, int> InteractionTraceCounts = new();

	public ushort Seq;

	// 最近一次发给客户端的大区共享材料列表45内容（op13 list45），用于背包变动后按需补发。
	public byte[]? LastCommonInventory45;
	// 最近一次发给客户端的账号材料栏列表44内容（op13 list44），用于背包变动后按需补发。
	public byte[]? LastAccountMaterial44;
	// 退选角后客户端会清空完成查询表；保留刚下线的角色，供选角界面重发任务快照。
	public CharRow? LastRosterQuestChar;
	public uint[] LastRosterAcceptedQuests = Array.Empty<uint>();
	public uint LastRosterTown;
	public uint LastRosterArea;
}


