using System.Net.Sockets;

namespace Citris60.Server;

/// <summary>
/// 确定性角色在线互斥租约（Dispose 立即释放，避免依赖 GC WeakReference 延迟回收导致重登被拒，对应 character_leases.h）。
/// </summary>
public sealed class CharacterLease : IDisposable
{
    private readonly CharacterLeases _owner;
    private int _disposed;

    public long CharacterId { get; }
    public bool IsActive => Volatile.Read(ref _disposed) == 0;

    internal CharacterLease(CharacterLeases owner, long characterId)
    {
        _owner = owner;
        CharacterId = characterId;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _owner.Release(this);
    }
}

public sealed class CharacterLeases
{
    private readonly object _mutex = new();
    private readonly Dictionary<long, CharacterLease> _owners = [];

    public CharacterLease? Acquire(long characterId)
    {
        if (characterId <= 0) return null;
        lock (_mutex)
        {
            if (_owners.TryGetValue(characterId, out var existing) && existing.IsActive)
                return null;
            var lease = new CharacterLease(this, characterId);
            _owners[characterId] = lease;
            return lease;
        }
    }

    internal void Release(CharacterLease lease)
    {
        lock (_mutex)
        {
            if (_owners.TryGetValue(lease.CharacterId, out var current) && ReferenceEquals(current, lease))
                _owners.Remove(lease.CharacterId);
        }
    }
}

/// <summary>
/// s230 账号在线互斥（同一个账号不能双开）：同一账号只保留一个已登录会话。
/// Register 返回旧会话（由登录方顶号踢掉），Unregister 只清自己名下登记，避免旧会话清理时误删新会话。
/// </summary>
public sealed class AccountSessions
{
    private readonly object _mutex = new();
    private readonly Dictionary<long, ServerSession> _owners = [];

    public ServerSession? Register(long accountId, ServerSession session)
    {
        if (accountId <= 0) return null;
        lock (_mutex)
        {
            _owners.TryGetValue(accountId, out ServerSession? previous);
            if (ReferenceEquals(previous, session)) return null;
            _owners[accountId] = session;
            return previous;
        }
    }

    public void Unregister(long accountId, ServerSession session)
    {
        if (accountId <= 0) return;
        lock (_mutex)
        {
            if (_owners.TryGetValue(accountId, out ServerSession? current) && ReferenceEquals(current, session))
                _owners.Remove(accountId);
        }
    }
}

/// <summary>
/// 城镇在线角色状态快照（对应 town_presence.h TownPresenceState）。
/// </summary>
public sealed class TownPresenceState
{
    public byte Channel { get; set; }
    public byte Town { get; set; }
    public byte Area { get; set; }
    public byte Direction { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public long PrivateOwner { get; set; }
    public byte[] Identity { get; set; } = [];
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public ushort Slot { get; set; }
    public ushort Fatigue { get; set; }
    public byte Stamina { get; set; } = 100;
    public bool VillageSiegeGhost { get; set; }
    public string Name { get; set; } = string.Empty;
    public PeerAddress Network { get; set; }

    public TownPresenceState Clone()
    {
        var copy = (TownPresenceState)MemberwiseClone();
        copy.Identity = [.. Identity];
        return copy;
    }
}

public sealed partial class TownPresence
{
    public sealed class Connection : IDisposable
    {
        public ushort ActorId { get; }
        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        private int _closed;

        internal bool Visible;
        internal bool Overflow;
        internal bool Disconnect;
        internal bool GuildChanged;
        internal bool FriendsChanged;
        internal bool DisjointUpdated;
        internal bool DisjointForceClosed;
        internal byte Activity;
        internal List<long> WatchedFriends = [];
        internal List<long> WatchedGuildMembers = [];
        internal bool GuildRosterChanged;
        internal TownPresenceState State = new();
        internal PartyDungeonTransfer? DungeonTransfer;
        internal readonly LinkedList<PendingPacket> Pending = new();
        internal readonly Queue<string> PendingGmCommands = new();
        // 2026-12-20 phase11: GM 调试口注入的「模拟客户端上行帧」(op=simcmd)，由会话线程 DrainSimFrames 后走同一 Dispatch 路径。
        internal readonly Queue<WireFrame> PendingSimFrames = new();
        internal int PendingBytes;

        internal struct PendingPacket
        {
            public WireFrame Frame;
            public bool AreaScoped;
            public bool IsDungeonTransfer;
        }

        public Connection(ushort id) => ActorId = id;

        internal void MarkClosed() => Interlocked.Exchange(ref _closed, 1);
        public void Dispose() => MarkClosed();
    }
}

public sealed class PartyIdentity
{
    public ushort Id { get; init; }
    public long Leader { get; set; }
    public byte Channel { get; init; }
    public HellPartyProgress Hell { get; init; } = new();
}

public sealed class PartyEntryMember
{
    public TownPresence.Connection? Connection { get; set; }
    public TownPresenceState State { get; set; } = new();
}

public sealed class PartyEntrySnapshot
{
    public PartyIdentity? Identity { get; set; }
    public PartyEntryMember[] Members { get; } =
    [
        new PartyEntryMember(),
        new PartyEntryMember(),
        new PartyEntryMember(),
        new PartyEntryMember(),
    ];
    public byte Leader { get; set; }
}

public sealed class PartyDungeonLoading
{
    public object Mutex { get; } = new();
    public TownPresence.Connection?[] Members { get; } = new TownPresence.Connection?[4];
    public bool[] Ready { get; } = new bool[4];
    public bool Committed { get; set; }
}

public sealed partial class DungeonWorldState
{
    public sealed class GroundItem
    {
        public CharacterItem Item { get; set; } = new();
        public uint Room { get; set; }
    }

    public struct GroundGold
    {
        public uint Amount;
        public uint Room;
    }

    public SecretShopPlan SecretShop { get; set; } = new();
    public AltarRunState? Altar { get; set; }
    public Dictionary<uint, uint> roomSeeds { get; } = [];
    public QuestRoomOverride questRoom;
    public string mazeScript { get; set; } = string.Empty;
    public bool EventMonsterPlanKnown { get; set; }
    public SortedDictionary<ushort, EventMonsterRow> EventMonsterPlan { get; set; } = [];
    public List<uint> clearConditionProgress { get; } = [];
    public HashSet<uint> clearConditionRooms { get; } = [];
    public byte BossX { get; set; }
    public byte BossY { get; set; }
    public List<(byte X, byte Y)> dummyRoute { get; } = [];
    public int dummyPosition { get; set; }
    public Dictionary<uint, bool> reloadRooms { get; } = [];
    public Dictionary<ushort, bool> dummyBosses { get; } = [];
    public byte towerStageState;
    public ulong towerFloorStartMs { get; set; }
    public ulong towerSettlementDeadline { get; set; }
    public bool towerSettlementFailed { get; set; }
    public int RevivalLimit { get; set; } = -1;
    public int HellRevivalLimit { get; set; } = -1;
    public bool HellCleared { get; set; }
    public bool HellActive { get; set; }
    public bool HellAncient { get; set; }
    public HellPartyProgress? HellProgress { get; set; }
    public List<BossHuntCondition> bossHunt { get; } = [];
    public byte HellDifficulty;
    public Dictionary<ushort, HellMonsterReward> hellMonsters { get; } = [];
    public Dictionary<ulong, ushort> hellGroups { get; } = [];
    /// <summary>
    /// 地下城运行时动态实体（普通怪物、深渊波次恶魔、深渊 APC、祭坛波次怪）起始 UID。
    /// 与 TownPresence 在线玩家 ActorId 区间 [1, 9999] 严格隔离，防止后进频道玩家的 ActorId 与副本动态实体（尤其是同属 0x111 类型的深渊 APC）发生碰撞。
    /// </summary>
    public const ushort MinRuntimeObjectId = 10000;

    public uint RevivalsUsed { get; set; }
    public ushort nextDungeonObjectId = MinRuntimeObjectId;
    public Dictionary<ushort, ushort> runtimeToTemplate { get; } = [];
    public Dictionary<ushort, byte> runtimeToLevel { get; } = [];
    public Dictionary<ushort, byte> runtimeToKind { get; } = [];
    public Dictionary<ushort, ushort> runtimeToCamp { get; } = [];
    public Dictionary<ushort, (byte RandomCount, byte SpecificCount)> runtimeDropCounts { get; } = [];
    public Dictionary<ushort, bool> conditionalMonsters { get; } = [];
    public uint dungeonKillCount { get; set; }
    public byte championMarks { get; set; }
    public uint[] dungeonKillsByKind { get; } = new uint[4];
    public Dictionary<ushort, bool> bossChecks { get; } = [];
    public bool dungeonClearSent { get; set; }
    public ulong bossClearDeadline { get; set; }
    public uint bossClearRoom { get; set; }
    public ulong roomPlayStarted { get; set; }
    public ulong dungeonPlayMs { get; set; }
    public Dictionary<ushort, GroundItem> groundItems { get; } = [];
    public Dictionary<ushort, GroundGold> groundGold { get; } = [];
    public ushort nextGroundItemId = 1;
    public Dictionary<uint, List<ushort>> roomLiveUids { get; } = [];
    public Dictionary<uint, ushort> roomMaps { get; } = [];
    public Dictionary<ushort, uint> monsterRoom { get; } = [];
    public uint currentRoomKey { get; set; }
    public HashSet<uint> cofRooms { get; } = [];
}

public sealed class PartyDungeonEvent
{
    public enum Kind
    {
        Packet,
        Kill,
        Clear,
        Room,
        RoomCleared,
        Reload,
        Revive,
        Settlement,
        ReturnAction,
    }

    public Kind Type { get; set; } = Kind.Packet;
    public WireFrame Packet { get; set; } = new();
    public ushort Monster { get; set; }
    public ushort ExperienceMultiplier { get; set; } = 1;
    public byte Level { get; set; }
    public byte MonsterKind { get; set; }
    public byte Members { get; set; } = 1;
    public byte Score { get; set; }
    public bool Alive { get; set; } = true;
    public ushort Floor { get; set; }
    public uint TowerPoints { get; set; }
    public PartyDungeonLoading? Loading { get; set; }

    public PartyDungeonEvent Clone()
    {
        var copy = (PartyDungeonEvent)MemberwiseClone();
        copy.Packet = Packet.Clone();
        return copy;
    }
}

public sealed class PartyDungeonMember
{
    public TownPresence.Connection? Connection { get; set; }
    public long Account { get; set; }
    public long Character { get; set; }
    public ushort Slot { get; set; }
    public ushort Actor { get; set; }
    public bool Active { get; set; }
    public bool Alive { get; set; } = true;
    public Queue<PartyDungeonEvent> Events { get; } = new();
    public ClearCards Cards { get; set; } = new();
    public SecretShopPlan SecretShop { get; set; } = new();
    public bool SecretShopOpen { get; set; }
    public List<GeneratedDrop> TowerCards { get; set; } = [];
    public bool TowerRewardReady { get; set; }
    public bool ResultRequested { get; set; }
    public bool ResultSent { get; set; }
    public bool HasScore { get; set; }
    public byte Score { get; set; }
    public ulong CardRevisionSent { get; set; }
}

public sealed class PartyDungeonRun
{
    public object Mutex { get; } = new();
    public DungeonWorldState World { get; set; } = new();
    public PartyDungeonMember[] Members { get; } =
    [
        new PartyDungeonMember(),
        new PartyDungeonMember(),
        new PartyDungeonMember(),
        new PartyDungeonMember(),
    ];
    public byte Leader { get; set; }
    public byte LastLootSlot { get; set; }
    public bool Loading { get; set; } = true;
    public bool ScoreKnown { get; set; }
    public byte Score { get; set; }
    public byte ClearMemberCount { get; set; }
    public bool ClearEventsKnown { get; set; }
    public EventEffects ClearEvents { get; set; } = new();
    public uint ClearPartyEventPercent { get; set; }
    public bool Returning { get; set; }
    public ulong SelectionDeadline { get; set; }
    public ulong DeathDeadline { get; set; }
    public ulong CardRevision { get; set; }
    public PartyDungeonLoading? LoadingBarrier { get; set; }
    public ClearCardAllocation? Allocation { get; set; }
}

public sealed class PartyRunGuard : IDisposable
{
    public PartyDungeonRun? Run { get; private set; }
    private bool _locked;

    public PartyRunGuard(PartyDungeonRun? run)
    {
        Run = run;
        if (run is not null)
        {
            Monitor.Enter(run.Mutex, ref _locked);
        }
    }

    public void Dispose()
    {
        if (_locked && Run is not null)
        {
            _locked = false;
            Monitor.Exit(Run.Mutex);
        }
        Run = null;
    }
}

public sealed class DungeonSessionState
{
    public VillageSiegeFight? siegeFight { get; set; }
    public PartyDungeonRun? partyRun { get; set; }
    public DungeonWorldState LocalWorld { get; set; } = new();
    public DungeonWorldState World() => partyRun is not null ? partyRun.World : LocalWorld;
    public PartyDungeonLoading? partyLoading { get; set; }
    public uint pendingCreatureExperience { get; set; }
    public bool characterDead { get; set; }
    public ulong deathReturnDeadline { get; set; }
    public bool dungeonLoadingPending { get; set; }
    public bool dungeonFatigueCharged { get; set; }
    public bool eventDungeonTicketConsumed { get; set; }
    public bool dungeonUsesCof { get; set; } = true;
    public bool eventDungeonRewardAwarded { get; set; }
    public bool dungeonUsesFatigue { get; set; } = true;
    public bool weaknessExempt { get; set; }
    public bool weaknessApplied { get; set; }
    public SpecialDungeonEntry specialEntry { get; set; } = new();
    public byte dungeonMode { get; set; }
    public ushort retryDungeonId { get; set; }
    public byte retryDifficulty { get; set; }
    public bool retrySelectionOpened { get; set; }
    public ushort towerFloor { get; set; }
    public bool towerCube { get; set; }
    public bool towerConsumablesOnly { get; set; }
    public TowerRewardState towerReward { get; set; } = new();
    public int CharacterRevivalLimit { get; set; } = -1;
    public uint CharacterRevivalsUsed { get; set; }
    public ushort activeDungeonId { get; set; }
    public float activeExperienceWeight { get; set; }
    public byte activeBasisLevel { get; set; }
    public ClearCards clearCards { get; set; } = new();
    public bool clearExperienceAwarded { get; set; }
    public int clearQuestScore { get; set; } = -1;
    public int lockedStyleScore { get; set; } = -1;
    public int lockedTechnicScore { get; set; } = -1;
    public HashSet<ushort> rewardedClearQuests { get; set; } = [];
    public bool playResultSent { get; set; }
    public bool partyReturnTogether { get; set; }
    public byte dungeonDifficulty { get; set; }

    public bool RevivalAllowed()
    {
        var world = World();
        return (world.RevivalLimit < 0 || world.RevivalsUsed < (uint)world.RevivalLimit) &&
               (!world.HellActive || world.HellCleared || world.HellRevivalLimit < 0 ||
                world.RevivalsUsed < (uint)world.HellRevivalLimit) &&
               (CharacterRevivalLimit < 0 || CharacterRevivalsUsed < (uint)CharacterRevivalLimit);
    }

    public DungeonSessionState CloneForTransfer()
    {
        var copy = (DungeonSessionState)MemberwiseClone();
        copy.specialEntry = specialEntry.Clone();
        copy.rewardedClearQuests = [.. rewardedClearQuests];
        copy.lockedStyleScore = -1;
        copy.lockedTechnicScore = -1;
        return copy;
    }
}

public sealed class PartyDungeonTransfer
{
    public long CharacterId { get; set; }
    public bool ReturnFromSelection { get; set; }
    public PartyIdentity? SelectionParty { get; set; }
    public DungeonSessionState Dungeon { get; set; } = new();
    public List<WireFrame> Packets { get; set; } = [];
}

public sealed class CharacterSessionState
{
    public DisjointShopState disjointShop { get; set; } = new();
    public PartyIdentity? party { get; set; }
    public byte partyTitle { get; set; }
    public byte partyCapacity { get; set; } = 4;
    public CreatureCommonRule creatureCommon { get; set; } = new();
    public ulong creatureTick { get; set; }
    public uint activeCreatureUid { get; set; }
    public bool creatureConsuming { get; set; }
    public bool creatureDead { get; set; }
    public List<PremiumState> premiums { get; set; } = [];
    public ulong nextPremiumPoll { get; set; }
    /// <summary>
    /// 契约/黑钻「到期播报」防抖：kind → 首次观察到已到期的 TickMs。
    /// 到期是「有效 → 到期」的跳变才会向客户端下发 PREMIUM(kind, 0 秒)，客户端收到后会内置播报「[名称]有效日期已结束」；
    /// 这里要求连续两次轮询（≥1 秒）都确认到期才真正下发，DB 被外部脚本瞬时改成过期又改回时不会误播报。
    /// </summary>
    public Dictionary<ushort, ulong> premiumExpiryPending { get; } = [];
    public ulong nextFreeCoinPoll { get; set; }
    public int syncedFreeCoinEligibility { get; set; } = -1;
    public ulong nextScheduleSync { get; set; }
    public ulong nextReturnPoll { get; set; }
    public bool gmModeActive { get; set; }
    public bool gmUpgradeForceFail { get; set; }
    public bool gmForceHellNext { get; set; }
    public int gmHellLuckPoint { get; set; } = -1;
    public bool selectResponseSent { get; set; }
    public bool townEntryInitialized { get; set; }
    public bool areaInitialized { get; set; }
    /// <summary>登录后是否已把背包里「打不开」的礼包（装扮随机礼包 / [cera package] 礼包）自动展开过一次。</summary>
    public bool stuckPackagesUnpacked { get; set; }

    /// <summary>登录后是否已尝试自动开启背包里的封印之锁魔盒（每次登录只跑一次）。</summary>
    public bool randomBoxesOpened { get; set; }

    /// <summary>
    /// 玩家「定选装扮属性」的偏好序号（//avopt 设置）。
    /// -1 = 未选择（默认）：购买含「可选属性装扮」的礼包时会被服务端拦截并要求先用 //avopt 选好；
    /// -2 = 明确选择随机放行（//avopt random）；
    /// 0..N = 指定属性序号（购买/开礼包所得装扮统一使用，超出该装扮可选范围时取最后一项）。
    /// </summary>
    public int avatarPreferredOption { get; set; } = -1;

    /// <summary>最近一次因未定选装扮属性而被拦截的商城商品 itemId（//avopt list 用来列可选属性表）。</summary>
    public uint avatarOptionPromptGoods { get; set; }
    public bool auctionStateSent { get; set; }
    public ushort syncedCargoCapacity { get; set; } = 8;
    public CharacterRecord selectedCharacter { get; set; } = new();
    public CharacterLease? characterLease { get; set; }
    public string checkedGuildName { get; set; } = string.Empty;
    public string checkedGuildAddress { get; set; } = string.Empty;
    public bool selectedCharacterValid { get; set; }
    public bool tutorialActive { get; set; }
    public bool moduleDungeonRequestPending { get; set; }
    public bool moduleDungeonSelectPending { get; set; }
    public ushort selectedActorId { get; set; }
    public TownPresence.Connection? actorConnection { get; set; }
    public long refreshedCharacter { get; set; }
    public long refreshedDay { get; set; } = -1;
    public long itemRefreshCharacter { get; set; }
    public long itemRefreshDay { get; set; } = -1;
    public byte itemRefreshLevel { get; set; }
    public ulong nextItemRefreshTry { get; set; }
    public ulong nextStaminaPoll { get; set; }
    /// <summary>s253：活动 29「累计在线有奖活动」每秒累计在线心跳节流时刻。</summary>
    public ulong nextOnlineRewardTick { get; set; }
    /// <summary>s254：活动 30「升级成长有礼活动」上次核对的（stamp+等级+职业+转职+觉醒+配置）签名，避免每秒钟重复查询。</summary>
    public string lastGrowthRewardKey { get; set; } = string.Empty;
    /// <summary>s258：活动 43「暗夜使者升级活动」上次核对的（stamp+等级+职业+配置）签名。</summary>
    public string lastThiefRewardKey { get; set; } = string.Empty;
    /// <summary>s258：活动 29「层层阻力」上次下发的黑名单层数（变化时重发角色面板）。</summary>
    public uint lastStubbornBlacklistPoints { get; set; }
    /// <summary>s158：幸运光环 [global effect] 背包扫描节流时刻。</summary>
    public ulong nextAuraSweep { get; set; }
    public ulong fatigueResendAt { get; set; }
    public ulong nextMentorPulse { get; set; }
    public ulong nextMentorSettle { get; set; }
    public bool mentorOnlineAnnounced { get; set; }
    public bool guildRosterAll { get; set; }
    public uint syncedGuildId { get; set; }
    public uint syncedGuildExperience { get; set; }
    public bool guildExperienceDirty { get; set; }
    public byte[] guildInfoPacket { get; set; } = [];
    public byte[] eventPacket { get; set; } = [];
    public ushort lastMaxFatigueBonus { get; set; }
    public bool blackDiamondAnnounced { get; set; }
    public int pendingDerivedStatusSlot { get; set; } = -1;
    public uint pendingDerivedStatusFatigue { get; set; }
    public bool pendingChallengerPremiumNotice { get; set; }
    public bool disjointApproaching { get; set; }
    public ulong disjointApproachDeadline { get; set; }
    public uint lastSyncedCreatureStomach { get; set; } = uint.MaxValue;
    public HashSet<uint> syncedCreatureUids { get; } = [];
    public bool suppressNextGuildSkillInfo { get; set; }
    public DungeonSessionState dungeon { get; set; } = new();
}

public sealed partial class PartyRegistry { }
public sealed partial class PvpRegistry { }
public sealed partial class GuildRegistry { }
public sealed partial class MentorRegistry { }
public sealed partial class PlayerTrades { }
public sealed partial class PrivateStores { }
public sealed partial class EnchantTrades { }

public sealed partial class GameServices
{
    public CharacterLeases Leases { get; } = new();
    public AccountSessions AccountSessions { get; } = new();
    public PartyRegistry Parties { get; } = new();
    public TownPresence Town { get; } = new();
    public PlayerTrades Trades { get; } = new();
    public EnchantTrades Enchants { get; } = new();
    public PvpRegistry Pvp { get; } = new();
    public MentorRegistry Mentors { get; } = new();
    public GuildRegistry Guilds { get; } = new();
    public PrivateStores Stores { get; } = new();
    public DisjointShops DisjointShops { get; } = new();

    public CharacterLease? AcquireCharacterLease(long characterId) => Leases.Acquire(characterId);
}

public sealed partial class ServerSession : IDisposable
{
    internal readonly GameServices services;
    internal readonly Func<bool> isServerRunning;
    internal readonly Socket client;
    internal byte channelId;
    internal readonly EntranceHandler entrance;
    internal readonly FrontendEncodeState _frontend = new();
    internal readonly Hf2009EntranceSession _hf2009Entrance;

    internal bool identified;
    internal bool isEntrance;
    internal bool rosterSent;
    internal readonly List<(long CharacterId, ushort Slot)> rosterCharacters = [];
    internal long accountId;
    internal bool accountRegistered;
    internal bool kickedPreviousLogin;
    private int _kickedByDuplicateLogin;
    internal PeerRelayServer.Lease? relayLease;
    internal PeerAddress peerAddress;
    internal readonly List<byte> buffer = [];
    internal readonly CommerceSequence commerceSequence = new();
    internal CharacterSessionState character = new();

    internal ulong nextItemLockSync;
    internal byte[] lastItemLockSync = [];
    internal ulong nextNpcMoodPoll;
    internal readonly Dictionary<ushort, byte> sentNpcMoods = [];
    internal ulong nextSiegeSync;
    internal uint siegeAreaKey = uint.MaxValue;
    internal uint siegeWindowWins = uint.MaxValue;
    internal uint siegeRevengeEntries = uint.MaxValue;
    internal bool siegeAnnounced;
    internal byte[] siegeSnapshot = [];
    internal long mailCharacter;
    internal ulong nextMailPoll;
    internal ushort mailPending = ushort.MaxValue;
    internal readonly HashSet<long> loadedMail = [];
    internal bool mailBoxSnapshotSent;
    internal int mailBoxCursor;

    private int _disposed;

    public ServerSession(
        GameServices owner,
        Func<bool> serverRunning,
        Socket socket,
        byte channel,
        FrontendProfile profile = FrontendProfile.CitrisCore)
    {
        services = owner;
        isServerRunning = serverRunning;
        client = socket;
        channelId = channel;
        entrance = new EntranceHandler(owner.Channels, owner.Config.Mode);
        _hf2009Entrance = new Hf2009EntranceSession(profile == FrontendProfile.Citris2009);
        _frontend.Profile = profile;
        entrance.SetChannelScript([.. owner.ChannelScript]);
    }

    /// <summary>
    /// s230 同账号重复登录（顶号）：仅断开旧连接的收发，由旧会话主循环自行退出并走 CleanupSession 释放角色/城镇状态。
    /// </summary>
    internal void KickByDuplicateLogin()
    {
        if (Interlocked.Exchange(ref _kickedByDuplicateLogin, 1) != 0)
            return;
        DnfLog.Info(
            "server",
            $"Citris duplicate login: kicking previous session account={accountId} character={character.selectedCharacter.CharacterId}");
        TcpServer.ShutdownBoth(client);
    }

    internal static ulong TickMs() => (ulong)Environment.TickCount64;
    internal static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    internal bool SendEncoded(ReadOnlySpan<byte> bytes) =>
        bytes.Length > 0 && TcpServer.SendAll(client, bytes);

    internal bool SendFrame(WireFrame frame)
    {
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(frame);
        return bytes.Length > 0 && TcpServer.SendAll(client, bytes);
    }

    internal bool SendNotification(ServerNotification id, byte[] body) =>
        SendFrame(new WireFrame { Type = 0, ProtocolId = (ushort)id, Body = body });

    internal bool SendNotification(ushort id, byte[] body) =>
        SendFrame(new WireFrame { Type = 0, ProtocolId = id, Body = body });

    internal bool SendReply(ClientCommand id, byte[] body) =>
        SendFrame(new WireFrame { Type = 1, ProtocolId = (ushort)id, Body = body });

    internal bool SendReply(ushort id, byte[] body) =>
        SendFrame(new WireFrame { Type = 1, ProtocolId = id, Body = body });

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            if (character.selectedCharacterValid)
                services.ResetConsumableCooldownsOnRelog(character.selectedCharacter.CharacterId);
            services.Enchants.Cancel(services, character.actorConnection);
            CleanupSession();
        }
    }

    partial void CleanupSession();
    partial void OnDailyTick(long day, ref bool ok);
}
