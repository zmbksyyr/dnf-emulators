using System.Runtime.CompilerServices;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 全局静态目录与核心游戏运行时服务聚合器
/// （对应 C++ game_services.{h,cpp}、data/tower_rewards.cpp、data/cash_shop_data.cpp、data/npc_favor_data.cpp、data/schedule_data.cpp）。
/// </summary>
public sealed partial class GameServices : IDisposable
{
    private const string LegacyCitrisPvfGuid = "13ff9a94-0204-0410-845a-ceefffe6c719";
    private const string NativeCitrisPvfGuid = "13ff9a94-0204-0410-845a-ceeffe637190";

    private static bool IsCitrisEditionPvf(PvfReader pvf) =>
        pvf.IsCitrisEncrypted ||
        string.Equals(pvf.Guid, LegacyCitrisPvfGuid, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(pvf.Guid, NativeCitrisPvfGuid, StringComparison.OrdinalIgnoreCase);

    private const string LegacyZeroBonusCitrisScript =
        "[dungeon]\n`[elven_guard]`\n`Citris`\n1\n2\n[/dungeon]\n" +
        "[server]\n1\n1\n`Citris`\n0\n`[elven_guard]`\n0\n0\n0\n0\n0\n0\n0\n0\n0\n0\n0\n[/server]\n";

    private const string BuiltinCitrisScript =
        "[dungeon]\n`[elven_guard]`\n`Citris`\n1\n2\n[/dungeon]\n" +
        "[server]\n1\n1\n`Citris`\n0\n`[elven_guard]`\n10\n0\n0\n0\n0\n0\n0\n0\n0\n0\n0\n[/server]\n";

    private static readonly (byte Job, string Path, string SkillList)[] JobCatalogEntries =
    [
        (0, "character/swordman/swordman.chr", "skill/swordmanskill.lst"),
        (1, "character/fighter/fighter.chr", "skill/fighterskill.lst"),
        (2, "character/gunner/gunner.chr", "skill/gunnerskill.lst"),
        (3, "character/mage/mage.chr", "skill/mageskill.lst"),
        (4, "character/priest/priest.chr", "skill/priestskill.lst"),
        (5, "character/gunner/atgunner.chr", "skill/atgunnerskill.lst"),
        (6, "character/thief/thief.chr", "skill/thiefskill.lst"),
    ];

    private static readonly string[] CareerJobTags =
    [
        "`[swordman]`", "`[fighter]`", "`[gunner]`", "`[mage]`",
        "`[priest]`", "`[at gunner]`", "`[thief]`",
    ];

    private bool _initialized;
    private readonly HellDropTable _hellDrops = new();
#if !VANILLA
    /// <summary>2026-12-20 phase12 深渊燃魂（OP·105度 内辅）：免门票 / 四档爆率 / 角色深渊解锁。</summary>
    public AbyssSettings Abyss { get; } = new();
    /// <summary>2026-12-21 phase12 OP·105度游戏管家（内辅）：按角色管家授权 + 内辅运行参数。</summary>
    public QolSettings Qol { get; } = new();
#endif
    private readonly ServerConfig _config;
    private readonly PeerRelayServer _peerRelay = new();

    private readonly SortedDictionary<ushort, Dictionary<string, List<List<string>>>> _questCatalog = new();
    private Dictionary<ushort, ushort> _questCompletionMap = [];
    private readonly List<ushort> _dailyQuestIds = [];
    private List<DailyItemRule> _dailyItemRules = [];
    private ExperienceParameters _experienceParameters = new();
    private string _playResultRules = string.Empty;

    private readonly Dictionary<byte, CharacterStats> _initialStats = [];
    private readonly Dictionary<byte, List<CharacterSkill>> _initialSkills = [];
    private readonly Dictionary<ushort, List<CharacterSkill>> _careerSkills = [];
    private readonly Dictionary<ushort, List<CharacterSkill>> _awakeningSkills = [];
    private readonly Dictionary<ushort, List<CharacterSkill>> _expertSkills = [];

    private TutorialDungeonDefinition _tutorialDungeon = new();
    private readonly List<TutorialRewardEntry> _tutorialRewards = [];
    private readonly Dictionary<ushort, string> _monsterListIndex = [];

    private readonly DropRules _dropRules = new();
    private bool _dropRulesReady;
    private readonly object _dropMutex = new();
    private readonly Random _dropRandom = new();
    private readonly Dictionary<ushort, Dictionary<string, List<string>>> _monsterDropScripts = [];
    private readonly Dictionary<ushort, Dictionary<string, List<string>>> _apcDropScripts = [];
    private readonly Dictionary<ushort, Dictionary<string, List<string>>> _dungeonDropScripts = [];

    private Dictionary<uint, string> _stackableList = [];
    private Dictionary<uint, string> _equipmentList = [];
    private Dictionary<uint, ushort> _auctionCategories = [];
    private readonly SortedDictionary<uint, ExpertProductionRules> _expertProduction = new();
    private DisjointShopRules _disjointShop = new();

    private readonly Dictionary<uint, ItemDefinition> _itemDefinitions = [];
    private readonly object _itemMutex = new();

    private readonly VillageSiegeRuntime _siege = new();
    private readonly CharacterStore _characters = new();
    private readonly ChannelList _channels = new();

    private readonly object _lazyMutex = new();
    private bool _cashShopLoaded;
    private bool _premiumLoaded;
    private bool _mentorLoaded;
    private bool _npcFavorLoaded;
    private bool _scheduleLoaded;
    private bool _emblemPoolLoaded;

    private Dictionary<uint, CashGoods> _cashShopGoods = [];
    private Dictionary<ushort, PremiumDefinition> _premiumDefinitions = [];
    private MentorRules _mentorRules = new();
    private Func<long, bool> _mentorOnlineCheck = static _ => false;
    private NpcFavorCatalog _npcFavor = new();
    private List<(uint Type, uint Id)> _openSchedules = [];
    private Dictionary<uint, List<uint>> _emblemsByRarity = [];

    private readonly object _eventMutex = new();
    private ulong _eventNextRead;
    private byte[] _eventPacket = [];
    private EventRuntime _events = new();
    // s231：活动 60「装备强化乐翻天」上一次看到的 GM 保存标记（dnf_event_log.start_time）与生效强化成功率；
    // long.MinValue / int.MinValue = 本进程还没记录过基线（启动后首次刷新只记基线，不触发清空管家）。
    private long _enhEventStamp = long.MinValue;
    private int _enhEventPct = int.MinValue;
    // s232：活动 59「天空套的合同旅途」上一次看到的 GM 保存标记（dnf_event_log.start_time）与生效天空套合成率；
    // long.MinValue / int.MinValue = 本进程还没记录过基线（启动后首次刷新只记基线，不触发清空管家模块5）。
    private long _composeEventStamp = long.MinValue;
    private int _composeEventPct = int.MinValue;
    // s238：活动 60 / 59「免金币免材料」复选框上一次看到的生效值（变化同样触发清空管家模块4 / 模块5）。
    private bool _enhEventFree;
    private bool _composeEventFree;
    // s252：活动 67「天界的神力」上一次看到的 GM 保存标记（dnf_event_log.start_time）；long.MinValue = 本进程还没记录过基线。
    private long _godEventStamp = long.MinValue;
    // s259：活动 69「谁是幸运儿？」全服每秒只允许一个会话触发一次整点抽奖。
    private readonly object _luckyMutex = new();
    private long _luckyLastTickSecond;
    // s259：活动 70「来自阿拉德的先辈们」整点发 APC 人偶的全局节流。
    private readonly object _apcDollMutex = new();
    private long _apcDollLastTickSecond;

    private readonly record struct ConsumableCooldownEntry(
        ulong Deadline,
        bool MaintainOnDeath,
        bool MaintainOnDungeonExit,
        bool MaintainOnRelog);

    private readonly object _cooldownMutex = new();
    private readonly Dictionary<long, Dictionary<ulong, ConsumableCooldownEntry>> _consumableCooldowns = [];

    private readonly List<ushort> _dungeonIds = [];
    private byte[] _channelScript = [];
    private byte[] _citrisChannelScript = [];
    private byte _channelServerGroup;
    private byte _citrisAllDungeonBonusPercent = 10;
    private ChannelBonusConfig _channelBonuses = new();
    private List<uint> _experienceThresholds = [];

    public GameServices(ServerConfig config)
    {
        _config = config?.Clone() ?? new ServerConfig();
        RuntimeConfig.ResolveServerPaths(_config);
        RuntimeConfig.LoadRelaySettings(_config);
    }

    // ---------------- 全部公开只读目录属性 ----------------

    public ServerConfig Config => _config;
    public IReadOnlyDictionary<ushort, Dictionary<string, List<List<string>>>> QuestCatalog => _questCatalog;
    public IReadOnlyDictionary<ushort, ushort> QuestCompletionMap => _questCompletionMap;
    public IReadOnlyList<ushort> DailyQuestIds => _dailyQuestIds;
    public IReadOnlyList<DailyItemRule> DailyItemRules => _dailyItemRules;
    public ExperienceParameters ExperienceParametersData => _experienceParameters;
    public string PlayResultRules => _playResultRules;
    public IReadOnlyDictionary<byte, CharacterStats> InitialStats => _initialStats;
    public IReadOnlyDictionary<byte, List<CharacterSkill>> InitialSkills => _initialSkills;
    public IReadOnlyDictionary<ushort, List<CharacterSkill>> ExpertSkills => _expertSkills;
    public IReadOnlyDictionary<ushort, List<CharacterSkill>> AwakeningSkills => _awakeningSkills;
    public IReadOnlyDictionary<ushort, List<CharacterSkill>> CareerSkills => _careerSkills;
    public TutorialDungeonDefinition TutorialDungeon => _tutorialDungeon;
    public IReadOnlyList<TutorialRewardEntry> TutorialRewards => _tutorialRewards;
    public IReadOnlyDictionary<ushort, string> MonsterListIndex => _monsterListIndex;
    public IReadOnlyDictionary<uint, string> StackableList => _stackableList;
    public IReadOnlyDictionary<uint, ushort> AuctionCategories => _auctionCategories;
    public IReadOnlyDictionary<uint, ExpertProductionRules> ExpertProduction => _expertProduction;
    public DisjointShopRules DisjointShop => _disjointShop;
    public IReadOnlyDictionary<uint, string> EquipmentList => _equipmentList;
    public IReadOnlyList<ushort> DungeonIds => _dungeonIds;
    public byte[] ChannelScript => _channelScript;
    public byte[] CitrisChannelScript => _citrisChannelScript;
    public byte ChannelServerGroup => _channelServerGroup;
    public byte CitrisAllDungeonBonusPercent => _citrisAllDungeonBonusPercent;
    public ChannelBonusConfig ChannelBonuses => _channelBonuses;
    public IReadOnlyList<uint> ExperienceThresholds => _experienceThresholds;
    public ChannelList Channels => _channels;
    public PvfReader? Pvf { get; private set; }
    public CharacterStore Characters => _characters;
    public VillageSiegeRuntime Siege => _siege;
    public PeerRelayServer Relay => _peerRelay;
    public DropRules DropRules => _dropRules;
    public IReadOnlyDictionary<uint, DropRules.Item> ItemMetadata => _dropRules.Items;

    // ---------------- 生命周期与端口发布 ----------------

    public void PublishNatPorts(ushort a, ushort b)
    {
        _config.NatPrimaryPort = a;
        _config.NatSecondaryPort = b;
    }

    public void PublishRelayPort(ushort port) => _config.RelayTcpPort = port;

    public void PublishChannelPorts(IEnumerable<ushort> ports) => _channels.SetChannelPorts(ports);

    public IReadOnlyDictionary<uint, List<uint>> EmblemsByRarity()
    {
        lock (_lazyMutex)
        {
            if (_emblemPoolLoaded)
                return _emblemsByRarity;

            var pools = new Dictionary<uint, List<uint>>();
            if (Pvf is not null)
            {
                foreach (var kv in _stackableList)
                {
                    uint itemId = kv.Key;
                    ItemDefinition def = ResolveItemDefinition(itemId);
                    if (!def.Valid || !def.Stackable || def.Begin != 169)
                        continue;

                    ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(Pvf.ReadText("stackable/" + kv.Value));
                    if (!info.Valid || info.Rarity > 4)
                        continue;

                    if (!pools.TryGetValue(info.Rarity, out List<uint>? list))
                    {
                        list = [];
                        pools[info.Rarity] = list;
                    }
                    list.Add(itemId);
                }

                foreach (var list in pools.Values)
                    list.Sort();
            }

            _emblemsByRarity = pools;
            _emblemPoolLoaded = true;
            return _emblemsByRarity;
        }
    }

    /// <summary>
    /// 绑定在线角色查询回调（供会话层挂载 TownPresence 后注入师徒在线判定，默认离线）。
    /// </summary>
    public void BindMentorOnlineCheck(Func<long, bool>? check)
    {
        lock (_lazyMutex)
        {
            _mentorOnlineCheck = check ?? (static _ => false);
            if (_mentorLoaded)
            {
                Func<long, bool> activeCheck = _mentorOnlineCheck;
                _characters.ConfigureMentors(_mentorRules, activeCheck);
            }
        }
    }

    public void Initialize()
    {
        if (_initialized)
            return;

        LoadStaticData();
        _channels.Configure(_config.AdvertisedHost, _config.Port, _config.ChannelName);

        if (Pvf is null || !Pvf.Ok || !ChannelList.ReadServerGroup(_channelScript, out _channelServerGroup))
            throw new InvalidOperationException("PVF or channel server group is invalid");

        string channelScriptText = Encoding.UTF8.GetString(_channelScript);
        if (!ChannelBonus.ParseChannelBonus(channelScriptText, out _channelBonuses) ||
            !ChannelBonus.ApplyRecommendedChannelDungeons(Pvf.ReadText("etc/channelrecommendlevel.etc"), _channelBonuses))
        {
            throw new InvalidOperationException("channel bonus configuration is invalid");
        }

        byte citrisGroup = ChannelList.ReadServerGroup(_citrisChannelScript, out byte parsedCitrisGroup) && parsedCitrisGroup != 0
            ? parsedCitrisGroup
            : _channelServerGroup;
        string citrisScriptText = Encoding.UTF8.GetString(_citrisChannelScript);
        if (ChannelBonus.TryReadChannelPercent(citrisScriptText, citrisGroup, 1, out byte citrisBonusPercent))
        {
            _citrisAllDungeonBonusPercent = citrisBonusPercent;
        }
        else if (_channelBonuses.Channels.TryGetValue(((uint)_channelServerGroup << 8) | 1u, out ChannelBonusRule? ch1Rule) &&
                 ch1Rule.DungeonGroup != "[none]")
        {
            _citrisAllDungeonBonusPercent = ch1Rule.Percent;
        }
        else
        {
            _citrisAllDungeonBonusPercent = 10;
        }
        DnfLog.Info("server", $"Citris single-channel all-dungeon exp bonus={_citrisAllDungeonBonusPercent}%");

        bool signedExpEncoding = IsCitrisEditionPvf(Pvf);
        if (!ExperienceAndFatigueRules.ParseExperienceLevels(Pvf.ReadText("character/exptable.tbl"), out _experienceThresholds, signedExpEncoding))
            throw new InvalidOperationException("character/exptable.tbl is invalid");

        _initialized = true;
    }

    public void Dispose()
    {
        _peerRelay.Dispose();
        _characters.Dispose();
    }

    // ---------------- 按需懒加载目录 ----------------

    public IReadOnlyDictionary<uint, CashGoods> CashShopGoods()
    {
        lock (_lazyMutex)
        {
            if (!_cashShopLoaded)
            {
                if (Pvf is not null)
                    _cashShopGoods = CashShopRules.ReadCashGoods(Pvf.ReadText("etc/newcashshop.etc"));
                DnfLog.Info("server", $"Citris cash catalog loaded goods={_cashShopGoods.Count}");
                _cashShopLoaded = true;
            }
            return _cashShopGoods;
        }
    }

    public IReadOnlyDictionary<ushort, PremiumDefinition> PremiumDefinitions()
    {
        lock (_lazyMutex)
        {
            if (!_premiumLoaded)
            {
                if (Pvf is not null)
                    _premiumDefinitions = PremiumRules.ReadPremiumDefinitions(Pvf.ReadText("etc/premiumlist.etc"));
                _premiumLoaded = true;
            }
            return _premiumDefinitions;
        }
    }

    public MentorRules MentorDefinitions()
    {
        lock (_lazyMutex)
        {
            if (!_mentorLoaded)
            {
                string scriptDir = Path.Combine(Path.GetDirectoryName(_config.PvfPath) ?? string.Empty, "script");
                _mentorRules = SocialAndGuildRules.ReadMentorRules(scriptDir);
                if (Pvf is not null)
                {
                    var fields = QuestRules.ReadQuestFields(Pvf.ReadText("etc/serverparameter.etc"));
                    if (QuestRules.QuestValues(fields, "[member bonus fatigue limit]").Count > 0)
                    {
                        if (!QuestRules.QuestNumbers(fields, "[member bonus fatigue limit]", out List<int> limits) ||
                            limits.Count != 2 ||
                            limits[0] < 0 || limits[0] > short.MaxValue ||
                            limits[1] < 0 || limits[1] > short.MaxValue)
                        {
                            _mentorRules.Valid = false;
                        }
                        else
                        {
                            _mentorRules.CharacterFatigueLimit = (ushort)limits[0];
                            _mentorRules.AccountFatigueLimit = (ushort)limits[1];
                        }
                    }
                }

                Func<long, bool> check = _mentorOnlineCheck;
                _characters.ConfigureMentors(_mentorRules, id => check(id));
                if (!_mentorRules.Valid)
                    DnfLog.Err("mentor", "member_cnt_config.tbl or member_exp.tbl is missing/invalid");

                _mentorLoaded = true;
            }
            return _mentorRules;
        }
    }

    public NpcFavorCatalog NpcFavorRules()
    {
        lock (_lazyMutex)
        {
            if (!_npcFavorLoaded)
            {
                if (Pvf is not null)
                    _npcFavor = SocialAndGuildRules.ReadNpcFavorCatalog(Pvf);
                _npcFavorLoaded = true;
            }
            return _npcFavor;
        }
    }

    public byte NpcCurrentMood(ushort npc)
    {
        NpcFavorCatalog rules = NpcFavorRules();
        if (!rules.Npcs.TryGetValue(npc, out NpcFavorRule? found) || found.MoodCycle.Count == 0)
            return 1;

        if (!_characters.LoadNpcMood(npc, found.MoodCycle, out byte mood))
        {
            DnfLog.Warn("npc", $"could not load persistent mood npc={npc}");
            return 1;
        }
        return mood;
    }

    public IReadOnlyList<(uint Type, uint Id)> OpenSchedules()
    {
        lock (_lazyMutex)
        {
            if (!_scheduleLoaded)
            {
                _openSchedules = ScheduleDataRules.LoadOpenSchedules(Pvf, _config);
                _scheduleLoaded = true;
            }
            return _openSchedules;
        }
    }

    // ---------------- 运营活动刷新与缓存 ----------------

    private bool RefreshEventsLocked()
    {
        ulong nowTick = (ulong)Environment.TickCount64;
        if (nowTick < _eventNextRead)
            return true;

        var next = new EventRuntime();
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!_characters.ReadEvents(nowSec, next) || !EventStateHelpers.BuildEventState(next.Active, out byte[] packet))
            return false;

        ushort previousMaxFatigueBonus = _events.Effects.MaxFatigueBonus;
        if (!packet.AsSpan().SequenceEqual(_eventPacket) ||
            !string.Equals(EventEffectSignature(next.Effects), EventEffectSignature(_events.Effects), StringComparison.Ordinal) ||
            !next.Unsupported.SequenceEqual(_events.Unsupported))
        {
            DnfLog.Info("event", $"runtime refreshed active={next.Active.Count} serverEffects={next.Active.Count - next.ClientOnly.Count} clientOnly={next.ClientOnly.Count} unsupported={next.Unsupported.Count} {EventEffectSignature(next.Effects)}");
            foreach (ushort id in next.Unsupported)
                DnfLog.Warn("event", $"unsupported event id={id} has no registered handler; not advertised");
            if (next.ClientOnly.Count > 0)
                DnfLog.Info("event", $"display-only events (client banner only, no server reward): {string.Join(',', next.ClientOnly)}");
        }

        _events = next;
        _eventPacket = packet;
#if !VANILLA
        // s231：活动 60「装备强化乐翻天」每次 GM 在 WebGM「保存并启用 / 取消勾选」（dnf_event_log.start_time 刷新）或生效成功率变化 →
        // 全服清空内辅管家 巅峰模式 模块4 的强化成功率（内辅读到 enhance_pct = -1 会自动取消勾选）。
        // s234：活动 60 开启期间管家模块4 被锁定（修改无法保存也不生效，IsEventActive(60) 判定），活动关闭后管家才可使用。
        // 本进程启动后首次刷新只记基线不触发清空。
        long enhStamp = _characters.ReadEventStartStamp(EventEnhanceRateRules.EventId);
        int enhPct = next.Effects.EnhanceSuccessPercent;
        bool enhFree = next.Effects.EnhanceFreeCost;   // s238：免金币免材料也归属模块4 效果，变化同样清空管家
        if (_enhEventStamp != long.MinValue && (enhStamp != _enhEventStamp || enhPct != _enhEventPct || enhFree != _enhEventFree))
        {
            int cleared = Qol.ClearAllPeakEnhance();
            DnfLog.Info("event", $"event 60 enhance rate saved/changed pct={enhPct} free={(enhFree ? 1 : 0)} stamp={enhStamp} (was pct={_enhEventPct} free={(_enhEventFree ? 1 : 0)} stamp={_enhEventStamp}); cleared peak enhance for {cleared} character(s)");
        }
        _enhEventStamp = enhStamp;
        _enhEventPct = enhPct;
        _enhEventFree = enhFree;
        // s232：活动 59「天空套的合同旅途」每次 GM 在 WebGM「保存并启用 / 取消勾选」（dnf_event_log.start_time 刷新）或生效合成率变化 →
        // 全服清空内辅管家 巅峰模式 模块5 的合成必中率（内辅读到 compose_pct = -1 会自动取消勾选）。
        // s234：活动 59 开启期间管家模块5 被锁定（修改无法保存也不生效，IsEventActive(59) 判定），活动关闭后管家才可使用。
        // 本进程启动后首次刷新只记基线不触发清空。
        long composeStamp = _characters.ReadEventStartStamp(EventComposeRateRules.EventId);
        int composePct = next.Effects.ComposeRarePercent;
        bool composeFree = next.Effects.ComposeFreeCost;   // s238：免金币免材料也归属模块5 效果，变化同样清空管家
        if (_composeEventStamp != long.MinValue && (composeStamp != _composeEventStamp || composePct != _composeEventPct || composeFree != _composeEventFree))
        {
            int cleared = Qol.ClearAllPeakCompose();
            DnfLog.Info("event", $"event 59 sky-avatar compose rate saved/changed pct={composePct} free={(composeFree ? 1 : 0)} stamp={composeStamp} (was pct={_composeEventPct} free={(_composeEventFree ? 1 : 0)} stamp={_composeEventStamp}); cleared peak compose for {cleared} character(s)");
        }
        _composeEventStamp = composeStamp;
        _composeEventPct = composePct;
        _composeEventFree = composeFree;
        // s252：活动 67「天界的神力」每次 GM 在 WebGM「保存并启用 / 应用 / 取消勾选」（dnf_event_log.start_time 刷新）→
        // 全服清空内辅管家「上帝模式」14 项属性调整（内辅读到 god_locked + 全 0 自动清空显示）；
        // 活动 67 开启期间管家上帝模式属性锁定（不生效且无法保存，IsEventActive(67) 判定），活动关闭后管家才可重新设置。本进程启动后首次刷新只记基线。
        long godStamp = _characters.ReadEventStartStamp(EventGodConfig.EventId);
        if (_godEventStamp == long.MinValue)
        {
            // 进程启动后的首次刷新：只记基线；但若活动 67 已经处于生效中（例如 GM 在无人上线时保存了活动 67，
            // 或服务重启时活动 67 仍开着），立即清掉全服管家上帝模式残留属性（活动开启期间管家属性本就不生效且禁止保存）。
            if (EventGodStatsRules.IsActive)
            {
                int cleared = Qol.ClearAllGodStats();
                DnfLog.Info("event", $"event 67 divine power active at startup stamp={godStamp}; cleared god-mode stats for {cleared} character(s)");
            }
        }
        else if (godStamp != _godEventStamp)
        {
            int cleared = Qol.ClearAllGodStats();
            DnfLog.Info("event", $"event 67 divine power saved/changed stamp={godStamp} (was {_godEventStamp}); cleared god-mode stats for {cleared} character(s)");
        }
        _godEventStamp = godStamp;
#endif
        if (next.Effects.MaxFatigueBonus != previousMaxFatigueBonus &&
            !_characters.ApplyMaxFatigueBonus(next.Effects.MaxFatigueBonus))
        {
            DnfLog.Warn("event", $"max-fatigue event bonus apply failed bonus={next.Effects.MaxFatigueBonus}");
        }
        _eventNextRead = nowTick + 1000UL;
        return true;
    }

    /// <summary>活动生效快照的完整签名（用于变更检测与日志）。</summary>
    public static string EventEffectSignature(EventEffects e) =>
        $"unlimited={(e.UnlimitedFatigue ? 1 : 0)} burning={(e.BurningFatigue ? 1 : 0)} clearExp={e.ClearExperiencePercent} " +
        $"drop={e.ItemDropRatio:G6} dropPct={e.DropPercentBonus} suppress={(e.SuppressExperienceItem ? 1 : 0)} couple={e.CoupleExperiencePercent} " +
        $"knightDuel={(e.KnightDuel ? 1 : 0)} femGunner={e.FemaleGunnerPartyPercent} doubleCard={e.DoubleGoldCardChance} monsters={(e.EventMonsters ? 1 : 0)} " +
        $"seria={(e.SeriaDecoration ? 1 : 0)} freeCoin={e.FreeCoinDailyLimit} dailyCera={e.DailyCeraReward} party={e.PartyExperiencePercent}/{e.QuickPartyExperiencePercent}/{e.PriestPartyExperiencePercent} " +
        $"freeGuild={(e.FreeGuildCreation ? 1 : 0)} maxFat={e.MaxFatigueBonus} newGift={e.NewCharacterGiftCoins} newGiftItems={e.NewCharacterGiftItems.Count} noviceExp={e.NoviceClearExpPercent} guideCh=[{string.Join(",", e.GuideChannels)}] " +
        $"pvp={e.PvpWinPointsFlat}+{e.PvpWinPointsPercent}%/exp{e.PvpExpPercent}% boxExtra={e.BoxExtraRolls} potKw=[{string.Join("|", e.PotKeywords)}] potItems=[{string.Join(",", e.PotItems)}] extraCard={e.ExtraGoldCardMailCount} " +
        $"rebate={e.ShopRebatePercent}% freeGoldCard={(e.FreeGoldCard ? 1 : 0)} guildExp={e.GuildExpPercent}% towerPts={e.TowerWinPointsPercent}% " +
        $"cofRelief={e.CofPenaltyReliefPercent}% characterDay={(e.CharacterDay ? 1 : 0)}/job{e.CharacterDayJob} clearBonus={e.ClearExpBonusPercent}% hellSummon={(e.HellSummon ? 1 : 0)} enhPct={e.EnhanceSuccessPercent} composePct={e.ComposeRarePercent} enhFree={(e.EnhanceFreeCost ? 1 : 0)} composeFree={(e.ComposeFreeCost ? 1 : 0)} " +
        $"onlineMin={e.OnlineRewardMinutes} onlineRewards=[{string.Join("|", e.OnlineRewards.Select(r => $"{r.Slot}:{r.ItemId}x{r.Count}"))}] " +
        $"growth={(e.GrowthReward is null ? "-" : e.GrowthReward.Signature())} " +
        $"protection={(e.ProtectionFee is null ? "-" : e.ProtectionFee.Signature())} " +
        $"partyClear={(e.PartyClear is null ? "-" : e.PartyClear.Signature())} " +
        $"mentor={(e.MentorBond is null ? "-" : e.MentorBond.Signature())} " +
        $"stubborn={(e.StubbornLayers is null ? "-" : e.StubbornLayers.Signature())} " +
        $"thiefLevel={(e.ThiefLevel is null ? "-" : e.ThiefLevel.Signature())} " +
        $"lucky={(e.LuckyDraw is null ? "-" : e.LuckyDraw.Signature())}|apc={(e.ApcDolls is null ? "-" : e.ApcDolls.Signature())}|cos={(e.CosParty is null ? "-" : e.CosParty.Signature())}|fivePots={(e.FivePots is null ? "-" : e.FivePots.Signature())}|amazingBox={(e.AmazingBox is null ? "-" : e.AmazingBox.Signature())}|diligent={(e.Diligent is null ? "-" : e.Diligent.Signature())}|seriaCare={(e.SeriaCare is null ? "-" : e.SeriaCare.Signature())}|power56={(e.PowerCards is null ? "-" : e.PowerCards.Signature())}|dressUp={(e.DressUp is null ? "-" : e.DressUp.Signature())}";

    public bool EventPacket(out byte[] body)
    {
        lock (_eventMutex)
        {
            if (!RefreshEventsLocked())
            {
                body = [];
                return false;
            }
            body = (byte[])_eventPacket.Clone();
            return true;
        }
    }

    public bool ActiveEventEffects(out EventEffects effects)
    {
        lock (_eventMutex)
        {
            if (!RefreshEventsLocked())
            {
                effects = new EventEffects();
                return false;
            }
            effects = _events.Effects.Clone();
            // s158：频道幸运光环「财富之幸运光环」（7452，type 1）乘算物品掉落率（20000 → ×2.0）
            double auraDrop = ChannelAuraDropRatioLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (auraDrop > 1.0)
                effects.ItemDropRatio *= auraDrop;
            return true;
        }
    }

    /// <summary>
    /// s253：活动 29「累计在线有奖活动」每秒心跳 —— 活动生效（含单独时间段放行）、分钟数 &gt; 0 且六套奖励非空时，
    /// 为在线角色累计在线时长；达到设定分钟数后按套（slot 1..6）逐套发系统邮件（source_key 幂等，防重发），并发完标记 rewarded=1。
    /// 返回 false 表示读写库失败（调用方仅记日志，不踢线）。
    /// </summary>
    public bool TickOnlineReward(long characterId)
    {
        if (characterId <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) ||
            effects.OnlineRewardMinutes <= 0 ||
            effects.OnlineRewards.Count == 0)
        {
            return true;
        }

        long stamp = _characters.ReadEventStartStamp(29);
        if (stamp <= 0)
            return true;
        if (!_characters.AdvanceOnlineRewardProgress(characterId, stamp, out int seconds, out bool rewarded))
            return false;
        if (rewarded)
            return true;

        long needSeconds = (long)effects.OnlineRewardMinutes * 60L;
        if (seconds < needSeconds)
            return true;

        int sent = 0;
        foreach (EventOnlineReward reward in effects.OnlineRewards)
        {
            ItemDefinition rule = ResolveItemDefinition(reward.ItemId);
            if (!rule.Valid || (rule.Space != 0 && rule.Space != 1 && rule.Space != 7))
            {
                DnfLog.Warn("event", $"event 29 online reward item invalid character={characterId} slot={reward.Slot} item={reward.ItemId} valid={(rule.Valid ? 1u : 0u)}");
                continue;
            }

            uint count = rule.Stackable ? reward.Count : 1u;
            ItemCommerce commerce = ResolveItemCommerce(reward.ItemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = "累计在线有奖活动",
                Body = $"恭喜您活动期间累计在线达到 {effects.OnlineRewardMinutes} 分钟，这是您的活动奖励，请查收！",
                Item = new CharacterItem
                {
                    ItemKey = reward.ItemId,
                    ItemCount = count,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = commerce.Valid ? commerce.Durability : 0u,
                },
            };
            bool mailed = _characters.CreateSystemMail(characterId, $"ev29online:{characterId}:{stamp}:{reward.Slot}", mail);
            if (mailed)
                sent++;
            DnfLog.Info("event", $"event 29 online reward mailed character={characterId} slot={reward.Slot} item={reward.ItemId} count={count} ok={(mailed ? 1u : 0u)}");
        }

        _characters.MarkOnlineRewardRewarded(characterId, stamp);
        DnfLog.Info("event", $"event 29 online reward done character={characterId} minutes={effects.OnlineRewardMinutes} seconds={seconds} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s254：活动 30「升级成长有礼活动」每秒心跳（s255 修正为「活动生效期间实际达成才发」）：
    /// 仅在活动生效（含单独时间段放行）、职业框有效且角色在活动生效期间发生以下变化时发奖：
    ///   · 等级上升并跨过「升至 X 级」目标（lastLevel &lt; X &lt;= level）；
    ///   · 等级上升并跨过「每升 N 级」的整数倍档位（lastLevel &lt; target &lt;= level）；
    ///   · 由未转职变为已转职（lastGrow &lt;= 0 &amp;&amp; grow &gt; 0）；
    ///   · 由未一次觉醒变为已一次觉醒（lastAwakening &lt;= 0 &amp;&amp; awakening &gt; 0，且已转职）。
    /// 角色在本轮活动生效期间首次核对时只记录基线（当前等级/转职/觉醒），不补发活动开始前已存在的状态
    /// （例如 19 点就 52 级并已觉醒的角色，活动时段 20:00~21:00 内首次核对不会拿到觉醒奖励）。
    /// 每项仍用 source_key「ev30growth:{角色}:{stamp}:{项}」幂等发系统邮件；GM 保存刷新 stamp 后重置基线。
    /// </summary>
    public bool TickGrowthReward(long characterId, int level, int job, int grow, int awakening, ref string lastKey)
    {
        if (characterId <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) ||
            effects.GrowthReward is null ||
            effects.GrowthReward.Classes.Count == 0)
        {
            lastKey = string.Empty;
            return true;
        }

        EventGrowthConfig cfg = effects.GrowthReward;
        long stamp = _characters.ReadEventStartStamp(EventGrowthRewardRules.EventId);
        if (stamp <= 0)
            return true;
        string key = $"{stamp}|{level}|{job}|{grow}|{awakening}|{cfg.Signature()}";
        if (string.Equals(key, lastKey, StringComparison.Ordinal))
            return true;
        lastKey = key;

        if (level <= 0)
            return true;

        if (!_characters.ReadGrowthProgress(characterId, stamp,
                out int lastLevel, out int lastJob, out int lastGrow, out int lastAwakening, out bool sameStamp))
        {
            lastKey = string.Empty; // 读库失败：下一秒重试
            return true;
        }

        // 本轮该角色首次被活动看到（无基线 / 上一轮残留 stamp）：只记录当前状态作为基线，不补发任何既有等级/转职/觉醒。
        if (!sameStamp || lastLevel <= 0 || lastGrow < 0 || lastAwakening < 0)
        {
            _characters.SaveGrowthProgress(characterId, stamp, level, job, grow, awakening);
            DnfLog.Info("event",
                $"event 30 growth baseline character={characterId} level={level} job={job} grow={grow} awk={awakening} stamp={stamp}");
            return true;
        }

        bool matched = EventGrowthRewardRules.MatchesCareer(cfg, Pvf, _config, job, grow, awakening);
        int sent = 0;
        void TrySend(string claimKey, ushort itemId, ushort count, string subject, string body)
        {
            if (itemId == 0 || count == 0)
                return;
            ItemDefinition rule = ResolveItemDefinition(itemId);
            if (!rule.Valid || (rule.Space != 0 && rule.Space != 1 && rule.Space != 7))
            {
                DnfLog.Warn("event", $"event 30 growth reward item invalid character={characterId} key={claimKey} item={itemId} valid={(rule.Valid ? 1u : 0u)}");
                return;
            }
            uint finalCount = rule.Stackable ? count : 1u;
            if (rule.Stackable && rule.StackLimit > 0 && finalCount > rule.StackLimit)
                finalCount = rule.StackLimit;
            ItemCommerce commerce = ResolveItemCommerce(itemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = subject,
                Body = body,
                Item = new CharacterItem
                {
                    ItemKey = itemId,
                    ItemCount = finalCount,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = commerce.Valid ? commerce.Durability : 0u,
                },
            };
            bool mailed = _characters.CreateSystemMail(characterId, $"ev30growth:{characterId}:{stamp}:{claimKey}", mail);
            if (mailed)
            {
                sent++;
                DnfLog.Info("event", $"event 30 growth reward mailed character={characterId} key={claimKey} item={itemId} count={finalCount} ok=1");
            }
        }

        if (matched && level > lastLevel)
        {
            // 1) 六组「升至 X 级赠送奖励」：只发本次升级跨过的目标等级（lastLevel < X <= level）
            foreach (EventGrowthMilestone m in cfg.Milestones)
            {
                if (m.Slot < 1 || m.Slot > EventGrowthRewardRules.MaxMilestones || m.Level <= 0)
                    continue;
                if (m.Level <= lastLevel || m.Level > level || m.ItemId == 0 || m.Count == 0)
                    continue;
                TrySend($"m{m.Slot}", m.ItemId, m.Count, "升级成长有礼活动",
                    $"恭喜您角色达到 Lv.{m.Level}，这是您的升级成长奖励，请查收！");
            }

            // 2) 每升 N 级赠送奖励：只发本次升级跨过的 N 的整数倍档位（lastLevel < target <= level）
            if (cfg.RecurringStep > 0 && cfg.RecurringItemId > 0 && cfg.RecurringItemCount > 0)
            {
                int step = Math.Clamp(cfg.RecurringStep, 1, EventGrowthRewardRules.MaxLevel);
                for (int target = step; target <= level && target <= EventGrowthRewardRules.MaxLevel; target += step)
                {
                    if (target <= lastLevel)
                        continue;
                    TrySend($"r{target}", cfg.RecurringItemId, cfg.RecurringItemCount, "升级成长有礼活动",
                        $"恭喜您角色升级成长到 Lv.{target}（每升 {step} 级奖励），这是您的活动奖励，请查收！");
                }
            }
        }

        // 3) 完成初次转职奖励：只认「未转职 → 已转职」的转变（活动生效前已转职的基线不补发）
        if (matched && lastGrow <= 0 && grow > 0 && cfg.JobChangeItemId > 0 && cfg.JobChangeItemCount > 0)
        {
            TrySend("job", cfg.JobChangeItemId, cfg.JobChangeItemCount, "升级成长有礼活动",
                "恭喜您完成初次转职，这是您的转职成长奖励，请查收！");
        }

        // 4) 完成一次觉醒奖励：只认「未觉醒 → 已一次觉醒」的转变（活动生效前已觉醒的基线不补发）
        if (matched && lastAwakening <= 0 && awakening > 0 && grow > 0 && cfg.AwakenItemId > 0 && cfg.AwakenItemCount > 0)
        {
            TrySend("awk", cfg.AwakenItemId, cfg.AwakenItemCount, "升级成长有礼活动",
                "恭喜您完成一次觉醒，这是您的觉醒成长奖励，请查收！");
        }

        // 记录本次状态作为下一拍的比较基线（降级也会更新基线；之后重新升上来按新跨越发奖，已领过的项由 source_key 幂等去重）。
        _characters.SaveGrowthProgress(characterId, stamp, level, job, grow, awakening);
        if (sent > 0)
            DnfLog.Info("event", $"event 30 growth reward done character={characterId} level={level} fromLevel={lastLevel} job={job} grow={grow} awk={awakening} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s258：活动 43「暗夜使者升级活动 / 越战越勇」每秒心跳：
    /// 仅暗夜使者（job=6，含转职/一次觉醒）在活动生效期间实际升级跨过 Step 的整数倍档位（last &lt; target &lt;= level）时，
    /// 每个档位邮件发放一次：金币 + 点券 + 随机 1 件 1~60 级指定品质装备（品质掩码来自 PVF [rarity]）。
    /// 本轮首次看到角色只记录当前等级基线（不补发旧等级）；降级也会刷新基线；source_key 幂等防重发。
    /// </summary>
    public bool TickThiefLevelReward(long characterId, int level, int job, ref string lastKey)
    {
        if (characterId <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.ThiefLevel is null || !effects.ThiefLevel.IsUsable)
        {
            lastKey = string.Empty;
            return true;
        }

        EventThiefLevelConfig cfg = effects.ThiefLevel;
        long stamp = _characters.ReadEventStartStamp(EventThiefLevelRules.EventId);
        if (stamp <= 0)
            return true;
        string key = $"{stamp}|{level}|{job}|{cfg.Signature()}";
        if (string.Equals(key, lastKey, StringComparison.Ordinal))
            return true;
        lastKey = key;

        if (level <= 0 || job != EventThiefLevelRules.ThiefJob)
            return true;

        if (!_characters.ReadThiefLevelProgress(characterId, stamp, out int lastLevel, out bool sameStamp))
        {
            lastKey = string.Empty;
            return true;
        }

        if (!sameStamp || lastLevel <= 0)
        {
            _characters.SaveThiefLevelProgress(characterId, stamp, level);
            DnfLog.Info("event", $"event 43 thief baseline character={characterId} level={level} stamp={stamp}");
            return true;
        }

        int step = Math.Clamp(cfg.Step, 1, EventThiefLevelRules.MaxStep);
        int sent = 0;
        if (level > lastLevel)
        {
            for (int target = step; target <= level && target <= EventThiefLevelRules.MaxLevel; target += step)
            {
                if (target <= lastLevel)
                    continue;
                string claim = $"ev43thief:{characterId}:{stamp}:{target}";
                string subject = "暗夜使者升级活动 / 越战越勇";
                string bodyText = $"恭喜您暗夜使者达到 Lv.{target}（每升 {step} 级奖励），这是您的活动奖励，请查收！";
                if (cfg.Gold > 0)
                {
                    var goldMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = bodyText, Gold = cfg.Gold };
                    if (_characters.CreateSystemMail(characterId, claim + ":gold", goldMail)) sent++;
                }
                if (cfg.Cera > 0)
                {
                    var ceraMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = bodyText, Cera = cfg.Cera };
                    if (_characters.CreateSystemMail(characterId, claim + ":cera", ceraMail)) sent++;
                }
                if (cfg.RarityMask != 0)
                {
                    uint itemId = PickThiefLevelEquipment(cfg.RarityMask);
                    if (itemId == 0)
                    {
                        DnfLog.Warn("event", $"event 43 thief equipment pool empty character={characterId} target={target} mask=0x{cfg.RarityMask:X}");
                    }
                    else
                    {
                        ItemDefinition rule = ResolveItemDefinition(itemId);
                        if (!rule.Valid || (rule.Space != 0 && rule.Space != 1 && rule.Space != 7))
                        {
                            DnfLog.Warn("event", $"event 43 thief reward item invalid character={characterId} item={itemId}");
                        }
                        else
                        {
                            ItemCommerce commerce = ResolveItemCommerce(itemId);
                            var itemMail = new MailAttachment
                            {
                                Sender = "活动奖励",
                                Subject = subject,
                                Body = bodyText,
                                Item = new CharacterItem
                                {
                                    ItemKey = itemId,
                                    ItemCount = 1,
                                    SlotIndex = ushort.MaxValue,
                                    Space = rule.Space,
                                    Durability = commerce.Valid ? commerce.Durability : 0u,
                                },
                            };
                            if (_characters.CreateSystemMail(characterId, claim + ":item", itemMail))
                            {
                                sent++;
                                DnfLog.Info("event", $"event 43 thief reward mailed character={characterId} target={target} item={itemId} ok=1");
                            }
                        }
                    }
                }
            }
        }

        _characters.SaveThiefLevelProgress(characterId, stamp, level);
        if (sent > 0)
            DnfLog.Info("event", $"event 43 thief reward done character={characterId} level={level} fromLevel={lastLevel} job={job} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s259：活动 69「谁是幸运儿？」全服整点抽奖（由任意在线角色会话每秒心跳调用，内部全局互斥 + 每秒只跑一次）。
    /// 规则：按活动开启时间 stamp 起算，每隔 X 分钟的第 N、2N、3N… 分钟整点，从全服在线角色列表随机抽 Winners 人，
    /// 每人由系统邮件发 Gold 金币 + Cera 点券（source_key 幂等防重发）。
    /// 只有「整点当秒活动仍生效」才结算：GM 提前关闭/时段提前结束，到点不生效即不结算、不补抽；
    /// 若整点后超过 BoundaryGraceSeconds 才被触发（服务停摆/无人在线/整点前暂停）视为错过，只推进已结算序号、不补抽。
    /// 本轮整点进度持久化在 dnf_event_lucky_state，重启/多会话不会重复抽同一期。
    /// </summary>
    public bool TickLuckyDraw(IReadOnlyList<long>? onlineCharacterIds)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_luckyMutex)
        {
            if (now <= _luckyLastTickSecond)
                return true;
            _luckyLastTickSecond = now;

            if (!ActiveEventEffects(out EventEffects effects) || effects.LuckyDraw is not { IsUsable: true } cfg)
                return true;

            long stamp = _characters.ReadEventStartStamp(EventLuckyRules.EventId);
            if (stamp <= 0)
                return true;
            int intervalSec = Math.Clamp(cfg.IntervalMinutes, 1, EventLuckyRules.MaxIntervalMinutes) * 60;
            long elapsed = now - stamp;
            if (elapsed < intervalSec)
                return true;

            long period = elapsed / intervalSec;
            if (!_characters.ReadLuckyState(stamp, out long lastPeriod, out bool sameStamp))
            {
                _luckyLastTickSecond = 0; // 读库失败允许下一秒重试
                return false;
            }
            if (!sameStamp)
                lastPeriod = 0;
            if (period <= lastPeriod)
                return true;

            long boundary = stamp + period * intervalSec;
            long lateBy = now - boundary;
            if (period != lastPeriod + 1 || lateBy > EventLuckyRules.BoundaryGraceSeconds)
            {
                // 错过了某个整点（服务器离线 / 当秒无人在线 / 整点前暂停）：只推进序号，绝不事后补抽补发。
                if (!_characters.SaveLuckyState(stamp, period))
                {
                    _luckyLastTickSecond = 0;
                    return false;
                }
                DnfLog.Info("event", $"event 69 lucky skipped missed period={period} prev={lastPeriod} stamp={stamp} late={lateBy}s");
                return true;
            }

            // 先落盘本期已结算序号，再抽奖发邮件；即使发奖中断也不会对同一期重复抽。
            if (!_characters.SaveLuckyState(stamp, period))
            {
                _luckyLastTickSecond = 0;
                return false;
            }

            var pool = new List<long>();
            var seen = new HashSet<long>();
            if (onlineCharacterIds is not null)
            {
                foreach (long characterId in onlineCharacterIds)
                {
                    if (characterId > 0 && seen.Add(characterId))
                        pool.Add(characterId);
                }
            }

            int want = Math.Min(Math.Clamp(cfg.Winners, 1, EventLuckyRules.MaxWinners), pool.Count);
            var winners = new List<long>(want);
            for (int i = 0; i < want; i++)
            {
                int j = Random.Shared.Next(i, pool.Count);
                (pool[i], pool[j]) = (pool[j], pool[i]);
                winners.Add(pool[i]);
            }

            int goldMails = 0, ceraMails = 0;
            foreach (long characterId in winners)
            {
                string claim = $"ev69lucky:{characterId}:{stamp}:{period}";
                const string subject = "谁是幸运儿？";
                const string bodyText = "恭喜您在「谁是幸运儿？」活动中被抽中为幸运儿，这是您的活动奖励，请查收！";
                if (cfg.Gold > 0)
                {
                    var goldMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = bodyText, Gold = cfg.Gold };
                    if (_characters.CreateSystemMail(characterId, claim + ":gold", goldMail)) goldMails++;
                }
                if (cfg.Cera > 0)
                {
                    var ceraMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = bodyText, Cera = cfg.Cera };
                    if (_characters.CreateSystemMail(characterId, claim + ":cera", ceraMail)) ceraMails++;
                }
            }

            DnfLog.Info("event", $"event 69 lucky draw period={period} stamp={stamp} online={pool.Count} configuredWinners={cfg.Winners} winners={winners.Count} goldMails={goldMails} ceraMails={ceraMails}");
            return true;
        }
    }

    /// <summary>
    /// s259：活动 70「来自阿拉德的先辈们」全服整点发放 APC 人偶（任意在线角色会话每秒心跳调用，内部全局互斥 + 每秒只跑一次）。
    /// 规则：按活动开启时间 stamp 起算，每隔 X 分钟的第 N、2N、3N… 分钟整点，向当前全服在线角色逐人发系统邮件，
    /// 每封邮件发放配置的 1~10 种 APC 人偶，每种按各自 Count 数量（source_key 幂等防重发）。
    /// 整点当秒活动仍生效才结算：GM 提前关闭 / 时段提前结束，到点不生效即不结算、不补发；
    /// 若整点后超过 BoundaryGraceSeconds 才被触发（服务停摆/无人在线）视为错过，只推进序号、不补发。
    /// </summary>
    public bool TickApcDolls(IReadOnlyList<long>? onlineCharacterIds)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_apcDollMutex)
        {
            if (now <= _apcDollLastTickSecond)
                return true;
            _apcDollLastTickSecond = now;

            if (!ActiveEventEffects(out EventEffects effects) || effects.ApcDolls is not { IsUsable: true } cfg)
                return true;

            long stamp = _characters.ReadEventStartStamp(EventApcDollRules.EventId);
            if (stamp <= 0)
                return true;
            int intervalSec = Math.Clamp(cfg.IntervalMinutes, 1, EventApcDollRules.MaxIntervalMinutes) * 60;
            long elapsed = now - stamp;
            if (elapsed < intervalSec)
                return true;

            long period = elapsed / intervalSec;
            if (!_characters.ReadApcDollState(stamp, out long lastPeriod, out bool sameStamp))
            {
                _apcDollLastTickSecond = 0;
                return false;
            }
            if (!sameStamp)
                lastPeriod = 0;
            if (period <= lastPeriod)
                return true;

            long boundary = stamp + period * intervalSec;
            long lateBy = now - boundary;
            if (period != lastPeriod + 1 || lateBy > EventLuckyRules.BoundaryGraceSeconds)
            {
                if (!_characters.SaveApcDollState(stamp, period))
                {
                    _apcDollLastTickSecond = 0;
                    return false;
                }
                DnfLog.Info("event", $"event 70 apc skipped missed period={period} prev={lastPeriod} stamp={stamp} late={lateBy}s");
                return true;
            }

            // 先落盘本期已结算序号，再发邮件；即使发信中段服务中断，同一期也不会重复发。
            if (!_characters.SaveApcDollState(stamp, period))
            {
                _apcDollLastTickSecond = 0;
                return false;
            }

            var pool = new List<long>();
            var seen = new HashSet<long>();
            if (onlineCharacterIds is not null)
            {
                foreach (long characterId in onlineCharacterIds)
                {
                    if (characterId > 0 && seen.Add(characterId))
                        pool.Add(characterId);
                }
            }

            const string subject = "来自阿拉德的先辈们";
            const string bodyText = "来自阿拉德的先辈们为冒险家送来了支援人偶，这是您的活动奖励，请查收！";
            int players = 0, mails = 0, skippedItems = 0;
            foreach (long characterId in pool)
            {
                string claim = $"ev70apc:{characterId}:{stamp}:{period}";
                bool any = false;
                for (int slot = 0; slot < cfg.Items.Count; slot++)
                {
                    EventApcDollItem reward = cfg.Items[slot];
                    int count = Math.Clamp(reward.Count, 1, EventApcDollRules.MaxCount);
                    ItemDefinition rule = ResolveItemDefinition(reward.ItemId);
                    if (!rule.Valid || (rule.Space != 0 && rule.Space != 1 && rule.Space != 7))
                    {
                        skippedItems++;
                        DnfLog.Warn("event", $"event 70 apc reward item invalid character={characterId} item={reward.ItemId}");
                        continue;
                    }
                    ItemCommerce commerce = ResolveItemCommerce(reward.ItemId);
                    var itemMail = new MailAttachment
                    {
                        Sender = "活动奖励",
                        Subject = subject,
                        Body = bodyText,
                        Item = new CharacterItem
                        {
                            ItemKey = reward.ItemId,
                            ItemCount = (uint)count,
                            SlotIndex = ushort.MaxValue,
                            Space = rule.Space,
                            Durability = commerce.Valid ? commerce.Durability : 0u,
                        },
                    };
                    if (_characters.CreateSystemMail(characterId, claim + $":{slot + 1}", itemMail))
                    {
                        mails++;
                        any = true;
                    }
                }
                if (any)
                    players++;
            }

            DnfLog.Info("event", $"event 70 apc distribution period={period} stamp={stamp} online={pool.Count} kinds={cfg.Items.Count} players={players} mails={mails} skippedItems={skippedItems}");
            return true;
        }
    }

    /// <summary>
    /// s260：活动 71「COS装扮狂欢节」每秒心跳（每个在线角色每秒调用一次）：
    /// 仅在活动生效（含单独时间段放行）且配置可用时，为在线角色累计在线时长（stamp = 活动开启时间，GM 重新保存即清零）；
    /// 达到设定分钟数的当秒（必须活动仍生效）从 PVF [disguise] COS 消耗品池随机抽 K 种不同物品，
    /// 第 1~K 种按配置数量分别由系统邮件发放（source_key 幂等），并发完标记 rewarded=1（每角色本轮只发一次）。
    /// </summary>
    public bool TickCosParty(long characterId)
    {
        if (characterId <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.CosParty is not { IsUsable: true } cfg)
            return true;

        long stamp = _characters.ReadEventStartStamp(EventCosPartyRules.EventId);
        if (stamp <= 0)
            return true;
        if (!_characters.AdvanceCosPartyProgress(characterId, stamp, out int seconds, out bool rewarded))
            return false;
        if (rewarded)
            return true;

        long needSeconds = (long)cfg.OnlineMinutes * 60L;
        if (seconds < needSeconds)
            return true;

        // 可发放池：仅本服 PVF 的 [disguise] COS 消耗品，且服务端物品定义有效。
        var pool = new List<ushort>(EventCosPartyRules.PoolItemIds.Length);
        foreach (ushort id in EventCosPartyRules.PoolItemIds)
        {
            ItemDefinition def = ResolveItemDefinition(id);
            if (def.Valid && (def.Space == 0 || def.Space == 1 || def.Space == 7))
                pool.Add(id);
        }
        int want = Math.Min(cfg.Kinds, pool.Count);
        // 部分洗牌：前 want 个即随机抽出的 want 种不同 COS 消耗品。
        for (int i = 0; i < want; i++)
        {
            int j = Random.Shared.Next(i, pool.Count);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        const string subject = "COS装扮狂欢节";
        int sent = 0;
        for (int i = 0; i < want; i++)
        {
            ushort itemId = pool[i];
            ItemDefinition rule = ResolveItemDefinition(itemId);
            int count = Math.Clamp(cfg.Counts[i], 1, Math.Min(EventCosPartyRules.MaxCount, (int)Math.Max(1, rule.StackLimit)));
            ItemCommerce commerce = ResolveItemCommerce(itemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = subject,
                Body = $"恭喜您活动期间累计在线达到 {cfg.OnlineMinutes} 分钟，这是您的「COS装扮狂欢节」随机奖励，请查收！",
                Item = new CharacterItem
                {
                    ItemKey = itemId,
                    ItemCount = (uint)count,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = commerce.Valid ? commerce.Durability : 0u,
                },
            };
            bool mailed = _characters.CreateSystemMail(characterId, $"ev71cos:{characterId}:{stamp}:{i + 1}", mail);
            if (mailed)
                sent++;
            DnfLog.Info("event", $"event 71 cos reward mailed character={characterId} slot={i + 1} item={itemId} count={count} ok={(mailed ? 1u : 0u)}");
        }

        _characters.MarkCosPartyRewarded(characterId, stamp);
        DnfLog.Info("event", $"event 71 cos reward done character={characterId} minutes={cfg.OnlineMinutes} seconds={seconds} kinds={want} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s262：活动 76「赛丽亚的呵护」每秒心跳（每个在线角色每秒调用一次，传入角色当前城镇/区域）：
    /// 仅在活动生效（含单独时间段放行）、配置可用且角色当前位于赛丽亚的房间（艾尔文防线城镇 1 主区域 0）时累计在线秒数；
    /// 累计满 Minutes 分钟的当秒（必须活动仍生效且在房间内）赠送 黑/白/红/蓝/无/金 色小晶块各设定数量（系统邮件幂等），
    /// 并发完标记 rewarded=1（每角色本轮仅一次；stamp = 活动开启时间，GM 重新保存即清零）。
    /// </summary>
    public bool TickSeriaCare(long characterId, byte town, byte area)
    {
        if (characterId <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.SeriaCare is not { IsUsable: true } cfg)
            return true;
        if (!EventSeriaCareRules.IsSeriaRoom(town, area))
            return true;

        long stamp = _characters.ReadEventStartStamp(EventSeriaCareRules.EventId);
        if (stamp <= 0)
            return true;
        if (!_characters.AdvanceSeriaCareProgress(characterId, stamp, out int seconds, out bool rewarded))
            return false;
        if (rewarded)
            return true;

        long needSeconds = (long)cfg.Minutes * 60L;
        if (seconds < needSeconds)
            return true;

        const string subject = "赛丽亚的呵护";
        int sent = 0;
        for (int i = 0; i < EventSeriaCareRules.CubeItems.Length; i++)
        {
            (string color, ushort itemId) = EventSeriaCareRules.CubeItems[i];
            ItemDefinition rule = ResolveItemDefinition(itemId);
            if (!rule.Valid)
                continue;
            int count = Math.Clamp(cfg.Counts[i], 1, Math.Min(EventSeriaCareRules.MaxCount, (int)Math.Max(1, rule.StackLimit)));
            ItemCommerce commerce = ResolveItemCommerce(itemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = subject,
                Body = $"您在赛丽亚的房间累计在线满 {cfg.Minutes} 分钟，这是您的「赛丽亚的呵护」奖励：{color} ×{count}，请查收！",
                Item = new CharacterItem
                {
                    ItemKey = itemId,
                    ItemCount = (uint)count,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = commerce.Valid ? commerce.Durability : 0u,
                },
            };
            bool mailed = _characters.CreateSystemMail(characterId, $"ev76seria:{characterId}:{stamp}:{i + 1}", mail);
            if (mailed)
                sent++;
            DnfLog.Info("event", $"event 76 seria care mailed character={characterId} slot={i + 1} item={itemId} count={count} ok={(mailed ? 1u : 0u)}");
        }

        _characters.MarkSeriaCareRewarded(characterId, stamp);
        DnfLog.Info("event", $"event 76 seria care done character={characterId} minutes={cfg.Minutes} seconds={seconds} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s263：活动 56「为了变强」—— 玩家实际拾取入包一张/多张神器品质卡片后调用（单人拾取 / 组队拾取胜者）。
    /// 仅在本轮活动生效期间（设了单独时间段则只在时段内）触发；每获得 1 张神器卡片随机发 1 张强化券
    /// （+5/+7/+8 各 28.5% 合计 85.5%、+10 14.45%、+12 0.05%），系统邮件发放；
    /// 每名角色（按角色名统计）每个活动周期内最多触发 3 次（stamp = 活动开启时间，GM 重新保存即重置次数）。
    /// </summary>
    public bool NotifyPowerCardObtained(long characterId, uint itemId, int cardCount)
    {
        if (characterId <= 0 || cardCount <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.PowerCards is not { IsUsable: true } cfg)
            return true;
        if (!_stackableList.TryGetValue(itemId, out string? stackPath) ||
            stackPath.IndexOf("monsterCard/", StringComparison.OrdinalIgnoreCase) < 0)
            return true;
        ItemCommerce commerce = ResolveItemCommerce(itemId);
        if (!commerce.Valid || commerce.Rarity != 3)
            return true;

        long stamp = _characters.ReadEventStartStamp(EventPowerCardsRules.EventId);
        if (stamp <= 0)
            return true;
        string charName = _characters.ReadCharacterName(characterId);
        if (string.IsNullOrWhiteSpace(charName))
            return true;

        int allow = _characters.AdvancePowerCards(characterId, charName, stamp, cfg.MaxTriggers, cardCount, out int startOrdinal);
        if (allow <= 0)
            return true;

        const string subject = "为了变强";
        int sent = 0;
        for (int i = 0; i < allow; i++)
        {
            EventPowerCardsRules.TicketDef ticket = EventPowerCardsRules.RollTicket(cfg);
            ItemDefinition rule = ResolveItemDefinition(ticket.ItemId);
            if (!rule.Valid)
            {
                DnfLog.Warn("event", $"event 56 power ticket invalid item={ticket.ItemId} character={characterId}");
                continue;
            }
            ItemCommerce ticketCommerce = ResolveItemCommerce(ticket.ItemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = subject,
                Body = $"恭喜您获得神器卡片，这是您的「为了变强」奖励：+{ticket.UpgradeLevel} 装备强化券 ×1，请查收！",
                Item = new CharacterItem
                {
                    ItemKey = ticket.ItemId,
                    ItemCount = 1,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = ticketCommerce.Valid ? ticketCommerce.Durability : 0u,
                },
            };
            int ordinal = startOrdinal + i;
            bool mailed = _characters.CreateSystemMail(characterId, $"ev56power:{characterId}:{stamp}:{ordinal}", mail);
            if (mailed)
                sent++;
            DnfLog.Info("event", $"event 56 power reward character={characterId} name={charName} card={itemId} ordinal={ordinal} ticket=+{ticket.UpgradeLevel} item={ticket.ItemId} ok={(mailed ? 1u : 0u)}");
        }
        DnfLog.Info("event", $"event 56 power done character={characterId} name={charName} card={itemId}x{cardCount} granted={allow} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s263：活动 49「开始注重打扮」—— 玩家在点券商城成功购买高级时装后调用，传入本次购买件数。
    /// 仅本轮活动生效期间（设了单独时间段则只在时段内）累计，每满 2 件按 GM 手动填写的 7 项概率随机送 1 张装扮兑换券
    /// （普通 7天/30天/无期限、高级 7天/30天/无期限、稀有装扮兑换券），系统邮件发放。
    /// </summary>
    public bool NotifyHighAvatarPurchased(long characterId, int pieces)
    {
        if (characterId <= 0 || pieces <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.DressUp is not { IsUsable: true } cfg)
            return true;

        long stamp = _characters.ReadEventStartStamp(EventDressUpRules.EventId);
        if (stamp <= 0)
            return true;
        int allow = _characters.AdvanceDressUpProgress(characterId, stamp, pieces, out int startOrdinal);
        if (allow <= 0)
            return true;

        const string subject = "开始注重打扮";
        int sent = 0;
        for (int i = 0; i < allow; i++)
        {
            EventDressUpRules.DressTicket ticket = EventDressUpRules.RollTicket(cfg);
            ItemDefinition rule = ResolveItemDefinition(ticket.ItemId);
            if (!rule.Valid)
            {
                DnfLog.Warn("event", $"event 49 dress ticket invalid item={ticket.ItemId} character={characterId}");
                continue;
            }
            ItemCommerce ticketCommerce = ResolveItemCommerce(ticket.ItemId);
            var mail = new MailAttachment
            {
                Sender = "活动奖励",
                Subject = subject,
                Body = $"恭喜您每购买 2 件高级时装触发活动，这是您的「开始注重打扮」奖励：{ticket.Name} ×1，请查收！",
                Item = new CharacterItem
                {
                    ItemKey = ticket.ItemId,
                    ItemCount = 1,
                    SlotIndex = ushort.MaxValue,
                    Space = rule.Space,
                    Durability = ticketCommerce.Valid ? ticketCommerce.Durability : 0u,
                },
            };
            int ordinal = startOrdinal + i;
            bool mailed = _characters.CreateSystemMail(characterId, $"ev49dress:{characterId}:{stamp}:{ordinal}", mail);
            if (mailed)
                sent++;
            DnfLog.Info("event", $"event 49 dress reward character={characterId} ordinal={ordinal} ticket={ticket.Name} item={ticket.ItemId} ok={(mailed ? 1u : 0u)}");
        }
        DnfLog.Info("event", $"event 49 dress done character={characterId} pieces={pieces} granted={allow} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s260：活动 72「五罐朝贺」—— 地下城入图扣疲劳成功后调用，传入本次实际消耗的疲劳差值（roomUsed - roomPrevUsed）。
    /// 仅活动生效期间（含单独时间段）才累计；每累计满 FatiguePerReward 点发一轮：金/木/水/火/土 袖珍罐各 PotCount 个（系统邮件，可重复触发）。
    /// </summary>
    public bool TickFivePotsFatigue(long characterId, int fatigueDelta)
    {
        if (characterId <= 0 || fatigueDelta <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.FivePots is not { IsUsable: true } cfg)
            return true;

        long stamp = _characters.ReadEventStartStamp(EventFivePotsRules.EventId);
        if (stamp <= 0)
            return true;
        if (!_characters.AdvanceFivePotsProgress(characterId, stamp, fatigueDelta, out long consumed, out long rewardedUnits))
            return false;

        long dueUnits = consumed / cfg.FatiguePerReward;
        if (dueUnits <= rewardedUnits)
            return true;

        const string subject = "五罐朝贺";
        int sent = 0;
        for (long unit = rewardedUnits + 1; unit <= dueUnits; unit++)
        {
            foreach ((string color, ushort itemId) in EventFivePotsRules.PotItems)
            {
                ItemDefinition rule = ResolveItemDefinition(itemId);
                if (!rule.Valid)
                    continue;
                int count = Math.Clamp(cfg.PotCount, 1, Math.Min(EventFivePotsRules.MaxPotCount, (int)Math.Max(1, rule.StackLimit)));
                ItemCommerce commerce = ResolveItemCommerce(itemId);
                var mail = new MailAttachment
                {
                    Sender = "活动奖励",
                    Subject = subject,
                    Body = $"您活动期间每消耗 {cfg.FatiguePerReward} 点疲劳值的奖励（第 {unit} 轮）：{color}的袖珍罐 ×{count}，请查收！",
                    Item = new CharacterItem
                    {
                        ItemKey = itemId,
                        ItemCount = (uint)count,
                        SlotIndex = ushort.MaxValue,
                        Space = rule.Space,
                        Durability = commerce.Valid ? commerce.Durability : 0u,
                    },
                };
                bool mailed = _characters.CreateSystemMail(characterId, $"ev72pots:{characterId}:{stamp}:{unit}:{itemId}", mail);
                if (mailed)
                    sent++;
                DnfLog.Info("event", $"event 72 five pots mailed character={characterId} unit={unit} color={color} item={itemId} count={count} ok={(mailed ? 1u : 0u)}");
            }
        }

        _characters.MarkFivePotsUnits(characterId, stamp, dueUnits);
        DnfLog.Info("event", $"event 72 five pots done character={characterId} delta={fatigueDelta} consumed={consumed} fatiguePer={cfg.FatiguePerReward} potCount={cfg.PotCount} units={dueUnits - rewardedUnits} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s264：活动 52「炽星魔盒的挑衅」—— 开盒成功实际扣除魔锤后调用，传入本次实际消耗的魔锤数量。
    /// 仅活动生效期间（含单独时间段）才累计；每累计满 HammersPerReward 个魔锤发一轮 BoxCount 个炽星魔盒（系统邮件，可重复触发）。
    /// </summary>
    public bool TickAmazingBoxHammers(long characterId, int hammersConsumed)
    {
        if (characterId <= 0 || hammersConsumed <= 0)
            return true;
        if (!ActiveEventEffects(out EventEffects effects) || effects.AmazingBox is not { IsUsable: true } cfg)
            return true;

        long stamp = _characters.ReadEventStartStamp(EventAmazingBoxRules.EventId);
        if (stamp <= 0)
            return true;
        if (!_characters.AdvanceAmazingBoxProgress(characterId, stamp, hammersConsumed, out long consumed, out long rewardedUnits))
            return false;

        long dueUnits = consumed / cfg.HammersPerReward;
        if (dueUnits <= rewardedUnits)
            return true;

        ItemDefinition rule = ResolveItemDefinition(EventAmazingBoxRules.BoxItemId);
        if (!rule.Valid)
        {
            DnfLog.Warn("event", $"event 52 amazing box item invalid item={EventAmazingBoxRules.BoxItemId}");
            return true;
        }

        const string subject = "炽星魔盒的挑衅";
        int perUnit = Math.Clamp(cfg.BoxCount, 1, EventAmazingBoxRules.MaxBoxCount);
        int stackLimit = Math.Max(1, (int)Math.Min(EventAmazingBoxRules.MaxBoxCount, Math.Max(1u, rule.StackLimit)));
        ItemCommerce commerce = ResolveItemCommerce(EventAmazingBoxRules.BoxItemId);
        int sent = 0;
        for (long unit = rewardedUnits + 1; unit <= dueUnits; unit++)
        {
            int remaining = perUnit;
            int part = 0;
            while (remaining > 0)
            {
                int count = Math.Min(remaining, stackLimit);
                part++;
                var mail = new MailAttachment
                {
                    Sender = "活动奖励",
                    Subject = subject,
                    Body = $"您活动期间每消耗 {cfg.HammersPerReward} 个魔锤的奖励（第 {unit} 轮）：炽星魔盒 ×{count}，请查收！",
                    Item = new CharacterItem
                    {
                        ItemKey = EventAmazingBoxRules.BoxItemId,
                        ItemCount = (uint)count,
                        SlotIndex = ushort.MaxValue,
                        Space = rule.Space,
                        Durability = commerce.Valid ? commerce.Durability : 0u,
                    },
                };
                bool mailed = _characters.CreateSystemMail(characterId, $"ev52box:{characterId}:{stamp}:{unit}:{part}", mail);
                if (mailed)
                    sent++;
                remaining -= count;
                DnfLog.Info("event", $"event 52 amazing box mailed character={characterId} unit={unit} part={part} item={EventAmazingBoxRules.BoxItemId} count={count} ok={(mailed ? 1u : 0u)}");
            }
        }

        _characters.MarkAmazingBoxUnits(characterId, stamp, dueUnits);
        DnfLog.Info("event", $"event 52 amazing box done character={characterId} delta={hammersConsumed} consumed={consumed} hammerPer={cfg.HammersPerReward} boxCount={cfg.BoxCount} units={dueUnits - rewardedUnits} mails={sent} stamp={stamp}");
        return true;
    }

    /// <summary>
    /// s261：活动 73「勤劳的你」—— 玩家真实完成一个任务后调用（GM 一键完成不调用）。
    /// 仅活动生效期间（含单独时间段）按配置的任务类型（主线/支线/重复/成就/每日）累计完成数；
    /// 达到 NeedTasks 个时发放 Gold 金币 + Cera 点券（系统邮件，每角色本轮仅一次）。
    /// </summary>
    public void NotifyQuestCompleted(long characterId, byte questCategory)
    {
        if (characterId <= 0)
            return;
        int bit = questCategory switch
        {
            1 => EventDiligentRules.MainMask,
            2 => EventDiligentRules.SideMask,
            3 => EventDiligentRules.RepeatMask,
            4 => EventDiligentRules.AchievementMask,
            5 => EventDiligentRules.DailyMask,
            _ => 0,
        };
        if (bit == 0)
            return;
        if (!ActiveEventEffects(out EventEffects effects) || effects.Diligent is not { IsUsable: true } cfg)
            return;
        if ((cfg.TaskMask & bit) == 0)
            return;
        long stamp = _characters.ReadEventStartStamp(EventDiligentRules.EventId);
        if (stamp <= 0)
            return;
        if (!_characters.AdvanceDiligentProgress(characterId, stamp, out long completed, out bool alreadyRewarded))
            return;
        if (alreadyRewarded || completed < cfg.NeedTasks)
            return;

        const string subject = "勤劳的你";
        string body = $"恭喜您在「勤劳的你」活动期间累计完成 {completed} 个任务（{EventDiligentRules.MaskNames(cfg.TaskMask)}），这是您的活动奖励，请查收！";
        string claim = $"ev73diligent:{characterId}:{stamp}";
        bool goldOk = true, ceraOk = true;
        if (cfg.Gold > 0)
        {
            var goldMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = body, Gold = cfg.Gold };
            goldOk = _characters.CreateSystemMail(characterId, claim + ":gold", goldMail);
        }
        if (cfg.Cera > 0)
        {
            var ceraMail = new MailAttachment { Sender = "活动奖励", Subject = subject, Body = body, Cera = cfg.Cera };
            ceraOk = _characters.CreateSystemMail(characterId, claim + ":cera", ceraMail);
        }
        _characters.MarkDiligentRewarded(characterId, stamp);
        DnfLog.Info("event", $"event 73 diligent reward character={characterId} category={questCategory} completed={completed} need={cfg.NeedTasks} mask={cfg.TaskMask} gold={cfg.Gold} cera={cfg.Cera} goldMail={(goldOk ? 1u : 0u)} ceraMail={(ceraOk ? 1u : 0u)} stamp={stamp}");
    }

    /// <summary>活动 43：从 DropRules 装备池按品质掩码随机 1 件 1~60 级装备（CharacterEquipment、非配方/非神器/Weight&gt;0）。</summary>
    private uint PickThiefLevelEquipment(int rarityMask)
    {
        uint chosen = 0;
        lock (_dropMutex)
        {
            var candidates = new List<uint>();
            foreach (DropRules.Item item in _dropRules.Items.Values)
            {
                if (!item.CharacterEquipment || item.Recipe || item.Artifact || item.Weight == 0)
                    continue;
                if (item.MinLevel < EventThiefLevelRules.MinLevel || item.MinLevel > EventThiefLevelRules.MaxLevel)
                    continue;
                if (item.Rarity >= (uint)EventThiefLevelRules.RarityNames.Length)
                    continue;
                if ((rarityMask & (1 << (int)item.Rarity)) == 0)
                    continue;
                candidates.Add(item.Id);
            }
            if (candidates.Count > 0)
                chosen = candidates[_dropRandom.Next(candidates.Count)];
        }
        return chosen;
    }

    /// <summary>
    /// s234：查询指定活动当前是否「开启」（与 WebGM GetEvents 的 active 同口径：dnf_event_log 已勾选启用且时段 / 总开关放行）。
    /// forceRefresh=true 时无视 1 秒缓存立即重读活动表（管家保存路径用它保证活动开关变更后立刻生效）。
    /// 注：活动参数为 65535（系统默认率）时该活动仍在 Active 列表中，同样算开启。
    /// </summary>
    public bool IsEventActive(ushort eventId, bool forceRefresh = false)
    {
        lock (_eventMutex)
        {
            if (forceRefresh)
                _eventNextRead = 0;
            if (!RefreshEventsLocked())
                return false;
            List<EventState> active = _events.Active;
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i].Id == eventId)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// id=41 角色活动（原版 CCharacterDayEvent 1:1）：地下城房间扣疲劳成功后调用。
    /// 原版触发条件：事件开启且 get_charac_job() == (short)GetEventJob()（即当日指定职业），随后 _processCharacterDayEvent(prevFatigue, addFatigue)。
    /// </summary>
    public void NotifyCharacterDayFatigue(CharacterRecord character, int previousUsedFatigue, int usedFatigueAfter)
    {
        if (character is null || character.CharacterId <= 0 || usedFatigueAfter <= previousUsedFatigue)
            return;
        if (!ActiveEventEffects(out EventEffects dayEvents) || !dayEvents.CharacterDay)
            return;
        // s332：CharacterDayJob = 当日职业集合位图（bit0..5 ↔ 职业 0..5，bit6 = 全职业；-1/65535 = 全职业）。
        if (!CharacterDayRules.JobMatches(dayEvents.CharacterDayJob, character.Job))
            return;
        if (!CharacterDayRules.TryEvaluate(previousUsedFatigue, usedFatigueAfter, out CharacterDayRules.Reward reward))
            return;

        long characterId = character.CharacterId;
        var mail = new MailAttachment
        {
            Sender = CharacterDayRules.MailSender,
            Subject = reward.Subject,
            Body = reward.Body,
            Item = new CharacterItem { ItemKey = reward.ItemKey, ItemCount = reward.Count, SlotIndex = ushort.MaxValue },
        };
        // sourceKey 按角色+道具+当日已用疲劳（阈值点）幂等，与当日疲劳每日重置同构。
        string sourceKey = $"ev41cd:{characterId}:{reward.ItemKey}:{usedFatigueAfter}";
        bool mailed = _characters.CreateSystemMail(characterId, sourceKey, mail);
        bool ticketRecorded = !reward.CountsTicketEntry || _characters.AddCharacterDayTicketEntry(characterId, 1);
        DnfLog.Info(
            "event",
            $"character day reward job={character.Job} char={characterId} old={previousUsedFatigue} used={usedFatigueAfter} " +
            $"item={reward.ItemKey}x{reward.Count} mail={(mailed ? 1u : 0u)} ticketEntry={(ticketRecorded ? 1u : 0u)}");
    }

    // ---------------- 物品解析、技能集合、背包修复与消耗品冷却 ----------------

    public ItemDefinition ResolveItemDefinition(uint itemKey)
    {
        lock (_itemMutex)
        {
            if (_itemDefinitions.TryGetValue(itemKey, out ItemDefinition cached))
                return cached;

            var definition = new ItemDefinition();
            if (Pvf is not null)
            {
                if (_equipmentList.TryGetValue(itemKey, out string? eqPath))
                    definition = PvfScriptHelpers.ParseItemDefinition(Pvf.ReadText("equipment/" + eqPath), stackable: false);
                else if (_stackableList.TryGetValue(itemKey, out string? stPath))
                    definition = PvfScriptHelpers.ParseItemDefinition(Pvf.ReadText("stackable/" + stPath), stackable: true);
            }

            _itemDefinitions[itemKey] = definition;
            return definition;
        }
    }

    /// <summary>s195：读取物品脚本里的 [durability] 等通用属性（新建角色赠送装备类物品时给满耐久；读不到返回无效项）。</summary>
    public ItemCommerce ResolveItemCommerce(uint itemKey)
    {
        if (Pvf is null)
            return new ItemCommerce();
        if (_equipmentList.TryGetValue(itemKey, out string? eqPath))
            return PvfScriptHelpers.ReadItemCommerce(Pvf.ReadText("equipment/" + eqPath));
        if (_stackableList.TryGetValue(itemKey, out string? stPath))
            return PvfScriptHelpers.ReadItemCommerce(Pvf.ReadText("stackable/" + stPath));
        return new ItemCommerce();
    }

    public bool ResetSkillSet(CharacterRecord character, byte targetGrow, out List<CharacterSkill> skills)
    {
        skills = [];
        if (character is null)
            return false;

        byte awakening = targetGrow == character.GrowType ? character.AwakeningType : (byte)0;
        ushort key = CharacterGrowthAndSkillRules.CareerSkillKey(character.Job, targetGrow, awakening);
        if (!_careerSkills.TryGetValue(key, out List<CharacterSkill>? baseSkills) || baseSkills.Count == 0)
            return false;

        var merged = new List<CharacterSkill>(baseSkills);
        if (character.ExpertJob != 0)
        {
            List<CharacterSkill>? grants = BuildExpertPassiveSkills(character.Job, character.ExpertJob, character.ExpertExperience);
            if (grants is null || !CharacterGrowthAndSkillRules.MergeGrantedSkills(merged, grants, out _))
                return false;
        }

        skills = merged;
        return true;
    }

    /// <summary>
    /// 读取指定副职业 PVF 定义的最大经验值上限。
    /// </summary>
    public bool TryGetExpertMaxExperience(byte expertJob, out uint maxExperience)
    {
        maxExperience = 0;
        if (expertJob == 0 ||
            !_expertProduction.TryGetValue(expertJob, out ExpertProductionRules? rules) ||
            rules.ExperienceUpperBounds.Count == 0)
        {
            return false;
        }

        maxExperience = rules.ExperienceUpperBounds[^1];
        return true;
    }

    /// <summary>
    /// 按角色基础职业、副职业及副职业经验构建目标等级的副职被动技能授权列表。
    /// </summary>
    public List<CharacterSkill>? BuildExpertPassiveSkills(byte job, byte expertJob, uint expertExperience)
    {
        if (expertJob == 0 ||
            !_expertProduction.TryGetValue(expertJob, out ExpertProductionRules? rules) ||
            !_expertSkills.TryGetValue(CharacterGrowthAndSkillRules.CareerSkillKey(job, expertJob), out List<CharacterSkill>? expert))
        {
            return null;
        }

        uint level = rules.LevelAt(expertExperience);
        if (level == 0 || level > byte.MaxValue)
            return null;

        var grants = new List<CharacterSkill>(expert.Count);
        foreach (CharacterSkill rawSkill in expert)
        {
            CharacterSkill s = rawSkill;
            s.Level = (byte)level;
            grants.Add(s);
        }
        return grants;
    }

    public bool ResetSkillSet(CharacterRecord character, byte targetGrow, List<CharacterSkill> skills)
    {
        if (skills is null || !ResetSkillSet(character, targetGrow, out List<CharacterSkill> resolved))
            return false;
        skills.Clear();
        skills.AddRange(resolved);
        return true;
    }

    /// <summary>
    /// GM 转职专用：按显式 job + grow + awakening 获取整套技能（构建期已将低觉醒段技能累加）。
    /// </summary>
    public bool CareerSkillSet(byte job, byte grow, byte awakening, out List<CharacterSkill> skills)
    {
        skills = [];
        if (grow > 4 || awakening > 2 || (awakening > 0 && grow == 0))
            return false;

        ushort key = CharacterGrowthAndSkillRules.CareerSkillKey(job, grow, awakening);
        if (!_careerSkills.TryGetValue(key, out List<CharacterSkill>? found) || found.Count == 0)
            return false;

        skills = [.. found];
        return true;
    }

    public bool CareerSkillSet(byte job, byte grow, byte awakening, List<CharacterSkill> skills)
    {
        if (skills is null || !CareerSkillSet(job, grow, awakening, out List<CharacterSkill> resolved))
            return false;
        skills.Clear();
        skills.AddRange(resolved);
        return true;
    }

    public bool RepairInventorySlots(long characterId, List<CharacterItem> items)
    {
        if (items is null)
            return false;

        var occupied = new HashSet<uint>();
        var misplaced = new List<(int Index, ItemDefinition Definition)>();

        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            ItemDefinition definition = ResolveItemDefinition(item.ItemKey);
            bool quickSlot = definition.Space == 0 &&
                             (definition.Begin == 9 || definition.Begin == 41) &&
                             item.Space == 0 &&
                             item.SlotIndex is >= 3 and <= 8;

            if (!definition.Valid ||
                quickSlot ||
                item.Space == 2 ||
                item.Space == 3 ||
                (item.Space == definition.Space && item.SlotIndex >= definition.Begin && item.SlotIndex <= definition.End))
            {
                occupied.Add(((uint)item.Space << 16) | item.SlotIndex);
            }
            else
            {
                misplaced.Add((i, definition));
            }
        }

        var moves = new List<ItemPlacement>(misplaced.Count);
        foreach (var entry in misplaced)
        {
            CharacterItem item = items[entry.Index];
            ItemDefinition definition = entry.Definition;
            uint slot = definition.Begin;
            while (slot <= definition.End && occupied.Contains(((uint)definition.Space << 16) | slot))
                slot++;

            if (slot > definition.End)
                return false;

            occupied.Add(((uint)definition.Space << 16) | slot);
            moves.Add(new ItemPlacement
            {
                OldSpace = item.Space,
                NewSpace = definition.Space,
                OldSlot = item.SlotIndex,
                NewSlot = slot,
            });
        }

        if (!_characters.RelocateItems(characterId, moves))
            return false;

        for (int i = 0; i < moves.Count; i++)
        {
            CharacterItem item = items[misplaced[i].Index];
            DnfLog.Info("server", $"Citris inventory repair item={item.ItemKey} space={item.Space} slot={item.SlotIndex} -> space={moves[i].NewSpace} slot={moves[i].NewSlot}");
            item.Space = moves[i].NewSpace;
            item.SlotIndex = moves[i].NewSlot;
        }

        return true;
    }

    public bool ConsumeWithCooldown(
        long characterId,
        ushort slot,
        uint item,
        uint count,
        ulong group,
        ulong duration,
        ConsumableRule rule)
    {
        if (rule is null)
            return false;

        lock (_cooldownMutex)
        {
            ulong now = (ulong)Environment.TickCount64;
            if (!_consumableCooldowns.TryGetValue(characterId, out Dictionary<ulong, ConsumableCooldownEntry>? cooldowns))
            {
                cooldowns = [];
                _consumableCooldowns[characterId] = cooldowns;
            }

            if ((cooldowns.TryGetValue(group, out ConsumableCooldownEntry existing) && existing.Deadline > now) ||
                duration > ulong.MaxValue - now)
            {
                return false;
            }

            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!_characters.ConsumeTimedItem(characterId, slot, item, count, rule, nowSec))
                return false;

            if (duration > 0)
            {
                bool keepDeath = rule.CoolMaintenance is { Length: > 0 } && rule.CoolMaintenance[0] != 0;
                bool keepExit = rule.CoolMaintenance is { Length: > 1 } && rule.CoolMaintenance[1] != 0;
                bool keepRelog = rule.CoolMaintenance is { Length: > 2 } && rule.CoolMaintenance[2] != 0;
                cooldowns[group] = new ConsumableCooldownEntry(now + duration, keepDeath, keepExit, keepRelog);
            }
            else
            {
                cooldowns.Remove(group);
                if (cooldowns.Count == 0)
                    _consumableCooldowns.Remove(characterId);
            }
            return true;
        }
    }

    public void ResetConsumableCooldownsOnDeath(long characterId) =>
        ResetConsumableCooldowns(characterId, static entry => entry.MaintainOnDeath);

    public void ResetConsumableCooldownsOnDungeonExit(long characterId) =>
        ResetConsumableCooldowns(characterId, static entry => entry.MaintainOnDungeonExit);

    public void ResetConsumableCooldownsOnRelog(long characterId) =>
        ResetConsumableCooldowns(characterId, static entry => entry.MaintainOnRelog);

    private void ResetConsumableCooldowns(long characterId, Func<ConsumableCooldownEntry, bool> shouldKeep)
    {
        if (characterId <= 0)
            return;

        lock (_cooldownMutex)
        {
            if (!_consumableCooldowns.TryGetValue(characterId, out Dictionary<ulong, ConsumableCooldownEntry>? cooldowns))
                return;

            ulong now = (ulong)Environment.TickCount64;
            List<ulong>? removeKeys = null;
            foreach ((ulong group, ConsumableCooldownEntry entry) in cooldowns)
            {
                if (entry.Deadline <= now || !shouldKeep(entry))
                {
                    removeKeys ??= [];
                    removeKeys.Add(group);
                }
            }

            if (removeKeys is not null)
            {
                foreach (ulong group in removeKeys)
                    cooldowns.Remove(group);
            }

            if (cooldowns.Count == 0)
                _consumableCooldowns.Remove(characterId);
        }
    }

    // ---------------- 掉落与通关/高塔翻牌生成 ----------------

    [OverloadResolutionPriority(1)]
    public bool RollClearCards(
        uint level,
        uint difficulty,
        uint cleared,
        uint total,
        ReadOnlySpan<uint> kills,
        float rank,
        out ClearCards cards,
        uint members = 1,
        long account = 0)
    {
        cards = new ClearCards();
        var states = new List<PremiumState>();
        if (account <= 0 || !_characters.LoadPremiums(account, states))
            return false;

        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool premium = PremiumRules.PremiumActive(states, PremiumKind.BlackDiamond, nowSec);

        if (!ActiveEventEffects(out EventEffects events))
            return false;

        lock (_dropMutex)
        {
            _dropRules.EventDropRatio = events.ItemDropRatio;
            bool ready = _dropRulesReady &&
                         Pvf is not null &&
                         ClearRewardRules.GenerateClearCards(
                             _dropRules,
                             Pvf.ReadText("etc/itemdropinfo_clearreward.etc"),
                             level,
                             difficulty,
                             cleared,
                             total,
                             kills,
                             rank,
                             _dropRandom,
                             out cards,
                             members,
                             premium);

            if (ready)
            {
                cards.DoublePaidReward = events.DoubleGoldCardChance != 0 &&
                                         DungeonRandom.NextUInt32Inclusive(_dropRandom, 0, 9999) < events.DoubleGoldCardChance;
            }
            return ready;
        }
    }

    public bool RollClearCards(
        uint level,
        uint difficulty,
        uint cleared,
        uint total,
        IReadOnlyList<uint> kills,
        float rank,
        out ClearCards cards,
        uint members = 1,
        long account = 0)
    {
        cards = new ClearCards();
        if (kills is null || kills.Count < 4)
            return false;

        Span<uint> span = [kills[0], kills[1], kills[2], kills[3]];
        return RollClearCards(level, difficulty, cleared, total, span, rank, out cards, members, account);
    }

    public bool RollTowerCards(byte level, TowerRewardRules rules, out List<GeneratedDrop> cards)
    {
        cards = [];
        lock (_dropMutex)
        {
            if (level == 0 || !_dropRulesReady || Pvf is null || !_experienceParameters.Valid || rules is null || rules.Cards > 10)
                return false;

            return TowerRewardHelper.RollTowerCards(
                _dropRules,
                Pvf.ReadText("etc/itemdropinfo_clearreward.etc"),
                _experienceParameters.Rank[1],
                id => _equipmentList.ContainsKey(id),
                level,
                rules,
                _dropRandom,
                out cards);
        }
    }

    public bool RollTowerCards(byte level, TowerRewardRules rules, List<GeneratedDrop> cards)
    {
        if (cards is null)
            return false;
        cards.Clear();
        if (!RollTowerCards(level, rules, out List<GeneratedDrop> rolled))
            return false;
        cards.AddRange(rolled);
        return true;
    }

    public bool GenerateBuildingDrops(
        ushort mapId,
        ushort dungeonId,
        byte level,
        byte difficulty,
        List<BoundObjectDrop> drops,
        List<BuildingMonster> monsters,
        List<BuildingHellChoice> hell)
    {
        lock (_dropMutex)
        {
            if (!_dropRulesReady || Pvf is null || drops is null)
                return false;

            if (!PvfScriptHelpers.FindListPath(Pvf.ReadText("map/map.lst"), mapId, out string mapPath) ||
                !PvfScriptHelpers.FindListPath(Pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string dungeonPath))
            {
                return false;
            }

            return _dropRules.Buildings(
                DropRules.ReadDropSections(Pvf.ReadText("map/" + mapPath)),
                DropRules.ReadDropSections(Pvf.ReadText("dungeon/" + dungeonPath)),
                level,
                difficulty,
                _dropRandom,
                drops,
                monsters,
                hell);
        }
    }

    public List<GeneratedDrop> GenerateTowerDrops(ushort templateId, ushort dungeonId, byte kind, byte members = 1)
    {
        lock (_dropMutex)
        {
            var result = new List<GeneratedDrop>();
            if (!_dropRulesReady || Pvf is null)
                return result;

            if (!PvfScriptHelpers.FindListPath(Pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string dungeonPath))
                return result;

            var fields = QuestRules.ReadQuestFields(Pvf.ReadText("dungeon/" + dungeonPath));
            if (!QuestRules.QuestNumbers(fields, "[tower item drop]", out List<int> enabled) ||
                (enabled.Count > 0 && !(enabled.Count == 1 && enabled[0] == 1)))
            {
                return result;
            }

            if (kind > 8)
                return result;

            bool apc = kind >= 5;
            string entityPath;
            if (apc)
            {
                if (!PvfScriptHelpers.FindListPath(Pvf.ReadText("aicharacter/aicharacter.lst"), templateId, out string aiPath))
                    return result;
                entityPath = "aicharacter/" + PvfScriptHelpers.LowerPath(aiPath);
            }
            else
            {
                if (!_monsterListIndex.TryGetValue(templateId, out string? mobPath))
                    return result;
                entityPath = "monster/" + mobPath;
            }

            var table = DropRules.ReadDropSections(Pvf.ReadText(entityPath));
            var choices = DropRules.DropChoices(DropRules.DropNumbers(table, "[death tower item]"));
            var selected = new List<GeneratedDrop>();
            foreach (uint item in DropRules.SelectTowerDrops(choices, apc, _dropRandom))
                _dropRules.Add(item, apc ? "tower-apc" : "tower-monster", selected);

            // A66 抽取一次后为每个队员各自生成独立地面物品
            int copies = Math.Min((byte)4, members);
            foreach (GeneratedDrop drop in selected)
            {
                for (int member = 0; member < copies; member++)
                    result.Add(drop.Clone());
            }

            return result;
        }
    }

    public List<GeneratedDrop> GenerateMonsterDrops(
        ushort templateId,
        ushort dungeonId,
        byte level,
        byte dungeonLevel,
        byte kind,
        byte difficulty,
        byte randomCount,
        byte specificCount,
        uint members = 1,
        HellMonsterReward? hell = null)
    {
        if (!ActiveEventEffects(out EventEffects events))
            return [];

        lock (_dropMutex)
        {
            _dropRules.Monster.Ratio = events.ItemDropRatio;
            var result = new List<GeneratedDrop>();
            if (!_dropRulesReady || Pvf is null || kind > 8 || kind == 4 || difficulty > 3 ||
                level == 0 || dungeonLevel == 0 || members is < 1 or > 4)
            {
                return result;
            }

            bool apc = kind >= 5;
            byte role = apc ? (byte)(kind - 5) : kind;
            var scripts = apc ? _apcDropScripts : _monsterDropScripts;
            if (!scripts.TryGetValue(templateId, out Dictionary<string, List<string>>? script))
            {
                string path;
                if (apc)
                {
                    if (!PvfScriptHelpers.FindListPath(Pvf.ReadText("aicharacter/aicharacter.lst"), templateId, out string aiPath))
                        return result;
                    path = "aicharacter/" + PvfScriptHelpers.LowerPath(aiPath);
                }
                else
                {
                    if (!_monsterListIndex.TryGetValue(templateId, out string? mobPath))
                        return result;
                    path = "monster/" + mobPath;
                }

                script = DropRules.ReadDropSections(Pvf.ReadText(path));
                scripts[templateId] = script;
            }

            if (!_dungeonDropScripts.TryGetValue(dungeonId, out Dictionary<string, List<string>>? dungeonScript))
            {
                if (!PvfScriptHelpers.FindListPath(Pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string dgnPath))
                    return result;
                dungeonScript = DropRules.ReadDropSections(Pvf.ReadText("dungeon/" + dgnPath));
                _dungeonDropScripts[dungeonId] = dungeonScript;
            }

            for (uint i = 0; i < randomCount; i++)
            {
                _dropRules.Random(_dropRules.Monster, level, dungeonLevel, role, difficulty, members,
                    _dropRandom, result, "monster-common");
            }

            if (!_dropRules.Independent(script, difficulty, members, _dropRandom, result))
                DnfLog.Err("server", $"Citris independent-drop parse failed monster={templateId} kind={kind}");

            void RollList(List<double> values, string source, int offset, uint bound)
            {
                uint item = DropRules.SelectDrop(
                    DropRules.DropChoices(values, offset),
                    DungeonRandom.NextUInt32Inclusive(_dropRandom, 0, bound));
                _dropRules.Add(item, source, result);
            }

            List<double> specific = DropRules.DropNumbers(script, "[specific gen rate item]");
            void RollMonsterList(string tag)
            {
                if (specific.Count >= 3 && specific[0] > 0 && specific[0] <= uint.MaxValue)
                    RollList(specific, "monster-specific-rate", 1, (uint)specific[0] - 1);
                else
                    RollList(DropRules.DropNumbers(script, tag), tag, 0, 10000);
            }

            if (hell.HasValue)
            {
                List<double> isHell = DropRules.DropNumbers(script, "[hell monster]");
                bool excluded = isHell.Count > 0 && isHell[0] != 0;
                if (hell.Value.LastInGroup && !excluded)
                {
                    // s178：105度深渊召唤 10 图（洛兰/洛兰深处/格兰之森 8 图）走专属装备表；其余深渊图仍走原版 Roll。
                    if (HellSummonRules.IsSummonDungeon(dungeonId))
                        _hellDrops.RollSummon(_dropRules, dungeonId, difficulty, hell.Value.Difficulty, specificCount,
                            _dropRandom, result, events.ItemDropRatio, events.HellRarityBonusPercent);
                    else
                        _hellDrops.Roll(_dropRules, dungeonLevel, difficulty, hell.Value.Difficulty, specificCount,
                            _dropRandom, result, events.ItemDropRatio, events.HellRarityBonusPercent);
                }
            }
            else if (!apc)
            {
                for (uint i = 0; i < specificCount; i++)
                    RollMonsterList("[item]");
                if (kind == 1) RollMonsterList("[common champion drop item]");
                if (kind == 2) RollMonsterList("[super champion drop item]");
                if (kind == 3) RollMonsterList("[boss drop item]");
            }
            else if (specificCount != 0)
            {
                DnfLog.Warn("server", $"Citris APC specific equipment pool pending template={templateId} trials={specificCount}");
            }

            RollList(DropRules.DropNumbers(dungeonScript, "[dungeon drop]"), "dungeon", 0, 10000);
            _dropRules.WorldDrop(level, _dropRandom, result);

            uint worldChance = _dropRules.World.TryGetValue(level, out DropRules.WorldRow? worldRow) ? worldRow.Chance : 0u;
            DnfLog.Info("server", $"Citris drop trials monster={templateId} level={level} kind={kind} random={randomCount} specific={specificCount} worldChance={worldChance} worldDenominator=100000 results={result.Count}");
            foreach (GeneratedDrop drop in result)
            {
                DnfLog.Info("server", $"Citris drop source={drop.Source} monster={templateId} level={level} kind={kind} dungeon={dungeonId} difficulty={difficulty} item={drop.ItemId} addInfo={drop.AddInfo}");
            }

            return result;
        }
    }

    /// <summary>
    /// s178：105度深渊召唤 10 图深渊房必掉附加（每个深渊房仅一次，由 CombatHandler 在最后一波尾怪死亡时调用）：
    /// 6 个宇宙之眼 + 1 份设计图 + 1 张附魔卷轴 + 1 张卡片，候选均来自两份 xlsx 的 06-材料 / 08-其他 清单。
    /// </summary>
    public void AppendHellSummonBonusDrops(List<GeneratedDrop> output)
    {
        if (output is null || !_dropRulesReady)
            return;
        HellSummonDropsRules.AppendBonusDrops(_dropRules, _dropRandom, output);
    }

    // ---------------- 启动期 PVF 与静态目录全量加载 ----------------

    private void LoadStaticData()
    {
        Pvf = new PvfReader(_config.PvfPath);
        if (!Pvf.Ok)
        {
            DnfLog.Err("server", $"PVF load failed: {Pvf.Error} (path={_config.PvfPath})");
            throw new InvalidOperationException("PVF could not be loaded");
        }

        Pvf.StringPack = new ClientStringPack(_config.ClientDir);
        if (string.IsNullOrEmpty(Pvf.StringPack.ClientDir))
        {
            DnfLog.Info("server", "Citris client StringPack: client dir not found; PVF original text used");
        }
        else
        {
            DnfLog.Info(
                "server",
                $"Citris client StringPack dir={Pvf.StringPack.ClientDir} lang={Pvf.StringPack.Lang} " +
                $"cp={Pvf.StringPack.CodePage} stringpack={Pvf.StringPack.StringPackValue} enabled={Pvf.StringPack.Enabled}");
        }

        if (!_hellDrops.Load(Pvf.ReadText("etc/itemdropinfo_monster_hell.etc")))
            throw new InvalidOperationException("invalid Citris hell equipment drop table");

#if !VANILLA
        Abyss.Init(_config, Pvf);
        Qol.Init(_config);
#endif

        string guidPreview = Pvf.Guid.Length > 32 ? Pvf.Guid[..32] : Pvf.Guid;
        string fmtTag = Pvf.IsCitrisEncrypted ? "citris-encrypted" : "standard-guid";
        DnfLog.Info("server", $"PVF loaded: {Pvf.Count} entries (format={fmtTag} guid={guidPreview} d4={Pvf.D4})");

        if (Pvf.Find("etc/villageattacked.etc") is null)
            DnfLog.Info("server", "PVF has no village siege catalog; town siege sync disabled");

        _questCatalog.Clear();
        if (!QuestRules.ReadQuestCompletionMapping(Pvf.ReadText("quest/questmappingtable.tbl"), out _questCompletionMap))
            throw new InvalidOperationException("invalid Citris quest completion mapping table");

        // s216：约 1900 条任务脚本逐条 ReadText + ReadQuestFields 改为并行解析（同 s214/s215 口径），再按原顺序写入目录
        //（ReadQuestFields 只操作局部字典，已核对无线程共享状态；重复 id 仍后者覆盖，与串行一致）。
        var questJobs = new List<(ushort Id, string Path)>();
        foreach (var entry in PvfScriptHelpers.ParseItemList(Pvf.ReadText("quest/quest.lst")))
        {
            if (entry.Key < ushort.MaxValue)
                questJobs.Add(((ushort)entry.Key, "quest/" + PvfScriptHelpers.LowerPath(entry.Value)));
        }
        var questFields = new Dictionary<string, List<List<string>>>[questJobs.Count];
        Parallel.For(0, questJobs.Count, i =>
        {
            questFields[i] = QuestRules.ReadQuestFields(Pvf.ReadText(questJobs[i].Path));
        });
        for (int i = 0; i < questJobs.Count; i++)
            _questCatalog[questJobs[i].Id] = questFields[i];
        DnfLog.Info("server", $"PVF quest catalog loaded count={_questCatalog.Count}");

        _dailyQuestIds.Clear();
        foreach (var quest in _questCatalog)
        {
            List<string> jobChange = QuestRules.QuestValues(quest.Value, "[job change quest]");
            List<string> rewardType = QuestRules.QuestValues(quest.Value, "[reward type]");
            if (jobChange.Count == 1 && jobChange[0] == "1" &&
                rewardType.Count == 1 && rewardType[0] == "`[grow type]`")
            {
                List<string> job = QuestRules.QuestValues(quest.Value, "[job]");
                if (job.Count == 1 &&
                    QuestRules.QuestNumbers(quest.Value, "[level]", out List<int> levels) &&
                    levels.Count == 2 &&
                    levels[0] is > 0 and <= byte.MaxValue &&
                    QuestRules.QuestNumbers(quest.Value, "[reward int data]", out List<int> rewards) &&
                    rewards.Count == 1 &&
                    rewards[0] is > 0 and <= 4)
                {
                    for (byte i = 0; i < CareerJobTags.Length; i++)
                    {
                        if (job[0] == CareerJobTags[i] &&
                            !_characters.SetCareerStartLevel(i, (byte)rewards[0], (byte)levels[0]))
                        {
                            DnfLog.Warn("server", $"PVF conflicting career level quest={quest.Key} job={i} grow={rewards[0]} level={levels[0]}");
                        }
                    }
                }
            }

            List<string> grade = QuestRules.QuestValues(quest.Value, "[grade]");
            if (grade.Count > 0 && grade[0] is "`[daily]`" or "`[special daily]`")
                _dailyQuestIds.Add(quest.Key);
        }

        string dailyOverrides = string.Empty;
        string dailyPath = _config.DailyItemRulesPath;
        if (!string.IsNullOrEmpty(dailyPath) && !File.Exists(dailyPath))
        {
            string fallbackDaily = Path.Combine(RuntimeConfig.ServerExecutableDirectory(), "daily_items.etc");
            if (File.Exists(fallbackDaily))
                dailyPath = fallbackDaily;
        }

        if (!string.IsNullOrEmpty(dailyPath) &&
            File.Exists(dailyPath) &&
            TryReadExternalScriptFile(dailyPath, out string loadedDaily))
        {
            dailyOverrides = loadedDaily;
        }
        else
        {
            DnfLog.Warn("server", "Citris daily_items.etc missing; only PVF refill rules enabled");
        }

        if (!ExperienceAndFatigueRules.ReadDailyItemRules(
                Pvf.ReadText("etc/chn_server_limititemusageinfo.etc"),
                dailyOverrides,
                out _dailyItemRules))
        {
            _dailyItemRules.Clear();
            DnfLog.Err("server", "Citris daily item rule parse failed; refill disabled");
        }
        DnfLog.Info("server", $"Citris daily rules quests={_dailyQuestIds.Count} items={_dailyItemRules.Count} boundary=06:00+08:00");

        if (DungeonLoader.LoadTutorialDungeon(Pvf, out _tutorialDungeon))
        {
            DnfLog.Info("server", $"PVF tutorial loaded: dungeon={_tutorialDungeon.DungeonId} map={_tutorialDungeon.MapId} start={_tutorialDungeon.StartX},{_tutorialDungeon.StartY} monsters={_tutorialDungeon.Monsters.Count}");
        }
        else
        {
            DnfLog.Err("server", "PVF tutorial definition unavailable");
        }

        _dungeonIds.Clear();
        DungeonLoader.ParseDungeonIds(Pvf.ReadText("dungeon/dungeon.lst"), _dungeonIds);

        Span<byte> dimensionLimits = stackalloc byte[3];
        foreach (var entry in PvfScriptHelpers.ParseItemList(Pvf.ReadText("dungeon/dungeon.lst")))
        {
            var dgnFields = QuestRules.ReadQuestFields(Pvf.ReadText("dungeon/" + PvfScriptHelpers.LowerPath(entry.Value)));
            if (!QuestRules.QuestNumbers(dgnFields, "[dimension dungeon]", out List<int> dimension))
                throw new InvalidOperationException("invalid PVF dimension entry rule: " + entry.Value);

            if (dimension.Count == 0 || dimension[0] == 0)
                continue;
            if (dimension.Count != 2 || dimension[0] is < 1 or > 3 || dimension[1] is < 1 or > sbyte.MaxValue)
                throw new InvalidOperationException("unsupported PVF dimension entry rule: " + entry.Value);

            ref byte limit = ref dimensionLimits[dimension[0] - 1];
            if (limit != 0 && limit != dimension[1])
                throw new InvalidOperationException("conflicting PVF dimension entry limits: " + entry.Value);
            limit = (byte)dimension[1];
        }
        _characters.SetDimensionLimits(dimensionLimits);

        string serverParamScript = Pvf.ReadText("etc/serverparameter.etc");
        var serverParameters = QuestRules.ReadQuestFields(serverParamScript);
        bool legacyCitris = IsCitrisEditionPvf(Pvf);
        List<int> blacklistDecay;
        if (legacyCitris && !serverParameters.ContainsKey("[black list help parameter]"))
        {
            blacklistDecay = [0, 0];
            DnfLog.Info("server", "Citris PVF has no blacklist decay rule; decay disabled");
        }
        else if (!QuestRules.QuestNumbers(serverParameters, "[black list help parameter]", out blacklistDecay) ||
                 blacklistDecay.Count != 2 ||
                 blacklistDecay[0] < 0 ||
                 blacklistDecay[1] < 0)
        {
            throw new InvalidOperationException("invalid PVF blacklist decay parameters");
        }
        _characters.ConfigureBlacklistDecay((uint)blacklistDecay[0], (uint)blacklistDecay[1]);
        DnfLog.Info("server", $"PVF dungeon ids: {_dungeonIds.Count} (tutorial={_tutorialDungeon.DungeonId})");

        if (ExperienceAndFatigueRules.ParseExperienceParameters(serverParamScript, out _experienceParameters, out string experienceError))
        {
            DnfLog.Info("server", $"Citris PVF experience parameters ready clear={_experienceParameters.Clear:G} monster={_experienceParameters.Monster:G}");
            if (_experienceParameters.CofConfigured)
            {
                uint[] cof = _experienceParameters.Cof;
                CofRules.ConfigureFromPvf(cof);
                DnfLog.Info("server", $"Citris PVF COF increase={cof[0]} decrease={cof[1]} threshold={cof[2]} experienceDecrease={cof[3]}");
            }
        }
        else
        {
            DnfLog.Err("server", $"Citris PVF experience parameters unavailable: {experienceError}");
        }

        _tutorialRewards.Clear();
        if (DungeonLoader.ParseTutorialRewards(serverParamScript, _tutorialRewards))
        {
            foreach (TutorialRewardEntry entry in _tutorialRewards)
            {
                string suffix = entry.ItemId == 0 ? " (gold)" : string.Empty;
                DnfLog.Info("server", $"PVF tutorial reward: tutorial={entry.TutorialIndex} item={entry.ItemId} count={entry.Count}{suffix}");
            }
        }
        else
        {
            DnfLog.Warn("server", "[escalade tutorial reward] not parsed from etc/serverparameter.etc");
        }

        _monsterListIndex.Clear();
        DungeonLoader.ParseMonsterListIndex(Pvf.ReadText("monster/monster.lst"), _monsterListIndex);

        string rankSource = "PVF etc/ranksysteminfo.etc";
        _playResultRules = Pvf.ReadText("etc/ranksysteminfo.etc");
        if (Pvf.Find("etc/ranksysteminfo.etc") is null)
        {
            string rankPath = Path.Combine(Path.GetDirectoryName(_config.ChannelScriptPath) ?? string.Empty, "rank_system.etc");
            TryReadExternalScriptFile(rankPath, out _playResultRules);
            rankSource = "external reference rank_system.etc";
            DnfLog.Warn("server", "PVF etc/ranksysteminfo.etc missing; using external reference rank_system.etc");
        }

        if (!DungeonAndTowerPackets.BuildPlayResult(_playResultRules, 1, 0, 0, 1, out _, out _))
            throw new InvalidOperationException("missing/invalid play-result rules: " + rankSource);

        DnfLog.Info("server", $"play-result rules ready source={rankSource}");
        DnfLog.Info("server", $"PVF monster list: {_monsterListIndex.Count} entries");

        _stackableList = PvfScriptHelpers.ParseItemList(Pvf.ReadText("stackable/stackable.lst"));
        _equipmentList = PvfScriptHelpers.ParseItemList(Pvf.ReadText("equipment/equipment.lst"));
        _dropRulesReady = _dropRules.Load(Pvf);
        DnfLog.Info("server", $"PVF drop rules ready={(_dropRulesReady ? 1u : 0u)} items={_dropRules.Items.Count} worldLevels={_dropRules.World.Count}");
        DnfLog.Info("server", $"PVF stackable list: {_stackableList.Count} entries");

        string channelScriptText = _config.PreferDiskChannelScript ? string.Empty : Pvf.ReadText("etc/channel_info.etc");
        if (string.IsNullOrEmpty(channelScriptText) && !string.IsNullOrEmpty(_config.ChannelScriptPath))
        {
            bool opened = TryReadExternalScriptBytes(_config.ChannelScriptPath, out byte[] diskBytes, out string decodedText);
            DnfLog.Info("server", $"disk channel_info.etc open: err={(opened ? 0 : 2)} {_config.ChannelScriptPath}");
            if (opened && diskBytes.Length > 0)
            {
                channelScriptText = decodedText;
                DnfLog.Info("server", $"disk channel_info.etc read: {diskBytes.Length} bytes");
            }
        }
        if (string.IsNullOrEmpty(channelScriptText) && _config.PreferDiskChannelScript)
            channelScriptText = Pvf.ReadText("etc/channel_info.etc");

        string pvpPath = Path.Combine(Path.GetDirectoryName(_config.ChannelScriptPath) ?? string.Empty, "pvp_channels.etc");
        TryReadExternalScriptFile(pvpPath, out string pvpRules);

        if (!_channels.LoadScript(channelScriptText, out _channelScript, pvpRules))
            DnfLog.Err("server", "channel configuration missing/invalid; no builtin fallback used");

        DnfLog.Info("server", $"channel script: {_channelScript.Length} bytes, channels={_channels.ChannelIds.Count} (channel_info.etc)");
        if (!string.IsNullOrEmpty(pvpRules))
            DnfLog.Info("server", "Citris PvP local compatibility rules applied from pvp_channels.etc");

        _citrisChannelScript = [];
        if (!string.IsNullOrEmpty(_config.CitrisChannelScriptPath) && File.Exists(_config.CitrisChannelScriptPath))
        {
            try
            {
                _citrisChannelScript = File.ReadAllBytes(_config.CitrisChannelScriptPath);
            }
            catch
            {
                _citrisChannelScript = [];
            }
        }
        if (_citrisChannelScript.Length > 0)
        {
            string normalizedDisk = Encoding.UTF8.GetString(_citrisChannelScript).Replace("\r\n", "\n");
            if (string.Equals(normalizedDisk.TrimEnd('\n'), LegacyZeroBonusCitrisScript.TrimEnd('\n'), StringComparison.Ordinal))
            {
                // 旧版未修改的默认 channel_info_citris.etc（额外经验为 0%）平滑升级为 10%，不覆写玩家自定义配置
                _citrisChannelScript = Encoding.ASCII.GetBytes(BuiltinCitrisScript);
                try
                {
                    if (!string.IsNullOrEmpty(_config.CitrisChannelScriptPath))
                        File.WriteAllBytes(_config.CitrisChannelScriptPath, _citrisChannelScript);
                }
                catch
                {
                    // 磁盘只读时仅内存生效，不阻断启动
                }
            }
        }
        if (_citrisChannelScript.Length == 0)
            _citrisChannelScript = Encoding.ASCII.GetBytes(BuiltinCitrisScript);

        _characters.AutoRegisterOnLogin = _config.AutoRegisterOnLogin;
        if (!_characters.Open(_config.DatabasePath))
            throw new InvalidOperationException("character database unavailable");

        if (_config.SeedDefaultAccount && !_characters.EnsureDefaultAccount("test", "test"))
            DnfLog.Warn("server", "default local account 'test' could not be seeded");

        if (!ExperienceAndFatigueRules.ReadBurningFatigueRules(serverParamScript, out List<BurningFatigueRule> burningRules))
            throw new InvalidOperationException("invalid PVF burning fatigue rules");
        _characters.ConfigureBurningFatigue(burningRules);

        GuildRules guildRules = SocialAndGuildRules.ReadGuildRules(Pvf.ReadText("etc/guild.etc"));
        if (!guildRules.Valid)
            throw new InvalidOperationException("invalid PVF guild growth rules");
        _characters.ConfigureGuildGrowth(guildRules.ExperienceWeights);

        // Citris 版 PVF 通常是 12 列；SuperDOF ACT12 的同族 PVF 是 13 列。先按版本猜，不行再试另一种。
        string itemInfoText = Pvf.ReadText("etc/iteminfo.dat");
        int itemInfoWidth = legacyCitris ? 12 : 13;
        if (!AuctionCatalogRules.ReadAuctionCategories(itemInfoText, out _auctionCategories, itemInfoWidth) &&
            !AuctionCatalogRules.ReadAuctionCategories(itemInfoText, out _auctionCategories, itemInfoWidth == 12 ? 13 : 12))
        {
            throw new InvalidOperationException("invalid PVF auction categories");
        }

        _expertProduction.Clear();
        Dictionary<uint, string> expertJobs = PvfScriptHelpers.ParseItemList(Pvf.ReadText("character/expertjob.lst"));
        foreach (var job in expertJobs)
        {
            string text = Pvf.ReadText("character/" + PvfScriptHelpers.LowerPath(job.Value));
            if (job.Key is < 1 or > 4)
                continue;

            if (!ExpertJobRules.ReadExpertProductionRules(text, out ExpertProductionRules rules, crafting: job.Key != 3))
                throw new InvalidOperationException("invalid PVF expert production rules: " + job.Value);

            if (rules.GiveupCosts.Count == 0 ||
                (job.Key == 3 && (rules.Repairs.Count == 0 || rules.UpgradeCosts.Count == 0 || rules.InitialEndurance == 0)))
            {
                throw new InvalidOperationException("missing PVF expert management rules: " + job.Value);
            }

            DnfLog.Info("server", $"expert production job={job.Key} recipes={rules.Recipes.Count} rates={rules.Rates.Count}");

            if (job.Key == 3)
            {
                // ReadDisjointShopRules 内部已兼容累计权重 > 10000 仅打 Warn 不拒绝启动
                // ACT12 的同族 PVF 是 Citris 版，但这个文件用的是扩展格式：两种都试
                if (!DisjointShopRuleHelpers.ReadDisjointShopRules(text, out _disjointShop, legacyCitris, job.Value) &&
                    !DisjointShopRuleHelpers.ReadDisjointShopRules(text, out _disjointShop, !legacyCitris, job.Value))
                    throw new InvalidOperationException("invalid Citris disjoint shop rules: " + job.Value);
            }

            _expertProduction[job.Key] = rules;
        }

        // s215：过期规则同样要逐条读取 PVF（stackable + equipment 约 2.1 万条），改为并行解析后按原顺序汇总
        //（stackable 解析失败仍抛「invalid PVF item expiry rule」；重复 id 仍后者覆盖，结果与串行一致）。
        var expiryJobs = new List<(uint Id, string Path, bool Stackable)>(_stackableList.Count + _equipmentList.Count);
        foreach (var entry in _stackableList)
            expiryJobs.Add((entry.Key, "stackable/" + entry.Value, true));
        foreach (var entry in _equipmentList)
            expiryJobs.Add((entry.Key, "equipment/" + entry.Value, false));
        var expiryParsed = new ItemExpiryRule?[expiryJobs.Count];
        int invalidStackableExpiry = -1;
        Parallel.For(0, expiryJobs.Count, i =>
        {
            (uint _, string path, bool stackable) = expiryJobs[i];
            bool ok = ItemExpiryRules.ReadItemExpiry(Pvf.ReadText(path), out ItemExpiryRule rule);
            if (!ok)
            {
                if (stackable)
                    Interlocked.CompareExchange(ref invalidStackableExpiry, i, -1);
                return;
            }
            if (rule.Days != 0 || rule.Absolute != 0)
                expiryParsed[i] = rule;
        });
        if (invalidStackableExpiry >= 0)
            throw new InvalidOperationException("invalid PVF item expiry rule");
        var expiryRules = new Dictionary<uint, ItemExpiryRule>();
        for (int i = 0; i < expiryParsed.Length; i++)
        {
            if (expiryParsed[i] is ItemExpiryRule r)
                expiryRules[expiryJobs[i].Id] = r;
        }
        _characters.SetItemExpiryRules(expiryRules);

        string spText = Pvf.ReadText("etc/sptable.etc");
        string spSource = "Citris PVF";
        if (string.IsNullOrEmpty(spText))
        {
            spSource = "external reference sp_table.etc";
            if (!string.IsNullOrEmpty(_config.SkillPointTablePath) && File.Exists(_config.SkillPointTablePath))
            {
                try
                {
                    byte[] spBytes = File.ReadAllBytes(_config.SkillPointTablePath);
                    if (spBytes.Length < 4096)
                        spText = Encoding.UTF8.GetString(spBytes);
                }
                catch
                {
                    spText = string.Empty;
                }

                if (IsLegacyFlatThirtySpTable(spText) &&
                    TryReadEmbeddedDefaultConfigBytes("DefaultConfig/sp_table.etc", out byte[] upgradedSpBytes))
                {
                    // 旧版未修改的默认 sp_table.etc（全 30 SP/级，Lv.60 仅 1770）平滑升级为经典 60 级递增曲线（3481 SP），不覆写玩家自定义配置
                    spText = Encoding.UTF8.GetString(upgradedSpBytes);
                    try
                    {
                        File.WriteAllBytes(_config.SkillPointTablePath, upgradedSpBytes);
                    }
                    catch
                    {
                        // 磁盘只读时仅内存生效，不阻断启动
                    }
                    DnfLog.Info("server", $"upgraded legacy flat-30 sp_table.etc to classic Lv.60 curve path={_config.SkillPointTablePath}");
                }
            }
        }

        if (CharacterGrowthAndSkillRules.ParseSkillPointTable(spText, out List<uint> spTable))
        {
            _characters.SetSkillPointTable(spTable);
            DnfLog.Info("server", $"SP experience-progress rewards ready source={spSource} levels={spTable.Count - 1}");
        }
        else
        {
            DnfLog.Err("server", "SP table missing or invalid; SP awards disabled, existing balances retained");
        }

        if (_characters.GetMonsterRewardExp(1, out uint rewardProbe))
            DnfLog.Info("server", $"monster reward table ready level=1 exp={rewardProbe}");
        else
            DnfLog.Warn("server", "monster reward table unavailable; EXP remains disabled");

        _initialStats.Clear();
        _initialSkills.Clear();
        _careerSkills.Clear();
        _awakeningSkills.Clear();
        _expertSkills.Clear();

        foreach (var job in JobCatalogEntries)
        {
            string characterText = Pvf.ReadText(job.Path);
            if (!CharacterGrowthAndSkillRules.ParseInitialStats(characterText, out CharacterStats stats))
            {
                DnfLog.Err("server", $"PVF initial stats missing: job={job.Job} path={job.Path}");
                continue;
            }

            _initialStats[job.Job] = stats;

            foreach (var expert in expertJobs)
            {
                string expertScript = "[initial value]\n" + Pvf.ReadText("character/" + PvfScriptHelpers.LowerPath(expert.Value));
                List<CharacterSkill> expSkills = CharacterGrowthAndSkillRules.ParseInitialSkills(Pvf, expertScript, job.SkillList, panelOnly: true);
                int count = expSkills.Count;
                for (int i = 0; i < count; i++)
                {
                    CharacterSkill copy = expSkills[i];
                    copy.Tree = 1;
                    expSkills.Add(copy);
                }
                _expertSkills[CharacterGrowthAndSkillRules.CareerSkillKey(job.Job, (byte)expert.Key)] = expSkills;
            }

            for (byte grow = 0; grow < 5; grow++)
            {
                ushort baseCareerKey = CharacterGrowthAndSkillRules.CareerSkillKey(job.Job, grow);
                _careerSkills[baseCareerKey] = CharacterGrowthAndSkillRules.ParseCareerSkills(Pvf, characterText, job.SkillList, grow);

                if (grow != 0)
                {
                    for (byte awakening = 1; awakening <= 2; awakening++)
                    {
                        if (!CharacterGrowthAndSkillRules.ParseAwakeningSkills(
                                Pvf, characterText, job.SkillList, grow, awakening, out List<CharacterSkill> grants))
                        {
                            continue;
                        }

                        ushort prevKey = CharacterGrowthAndSkillRules.CareerSkillKey(job.Job, grow, (byte)(awakening - 1));
                        if (!_careerSkills.TryGetValue(prevKey, out List<CharacterSkill>? previous))
                            continue;

                        var combined = new List<CharacterSkill>(previous);
                        if (!CharacterGrowthAndSkillRules.MergeGrantedSkills(combined, grants, out _))
                            throw new InvalidOperationException("invalid awakening skill allocation");

                        ushort awkKey = CharacterGrowthAndSkillRules.CareerSkillKey(job.Job, grow, awakening);
                        _awakeningSkills[awkKey] = grants;
                        _careerSkills[awkKey] = combined;
                    }
                }

                if (CharacterGrowthAndSkillRules.ParseCharacterGrowth(characterText, grow, out List<int> growth))
                    _characters.SetCharacterGrowth(job.Job, grow, growth);
                else
                    DnfLog.Warn("server", $"PVF character growth unavailable job={job.Job} grow={grow}");
            }

            List<CharacterSkill> initialSkills = CharacterGrowthAndSkillRules.ParseInitialSkills(Pvf, characterText, job.SkillList);
            _initialSkills[job.Job] = initialSkills;
            if (_characters.Ok())
            {
                _characters.BackfillStats(job.Job, stats);
                _characters.BackfillSkills(job.Job, initialSkills);
            }

            DnfLog.Info("server", $"PVF initial stats loaded: job={job.Job} hp={stats.MaxHp} mp={stats.MaxMp} str={stats.Strength} vit={stats.Vitality} int={stats.Intelligence} spr={stats.Spirit}");
            DnfLog.Info("server", $"PVF initial skills loaded: job={job.Job} count={initialSkills.Count}");
        }
    }

    private static bool TryReadExternalScriptFile(string path, out string text) =>
        TryReadExternalScriptBytes(path, out _, out text);

    private static bool TryReadExternalScriptBytes(string path, out byte[] rawBytes, out string text)
    {
        rawBytes = [];
        text = string.Empty;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return false;

        try
        {
            rawBytes = File.ReadAllBytes(path);
            if (rawBytes.Length == 0)
                return true;

            if (ClientText.DecodeClientText(rawBytes, out string decoded))
                text = decoded;
            else
                text = Encoding.Latin1.GetString(rawBytes);

            return true;
        }
        catch
        {
            rawBytes = [];
            text = string.Empty;
            return false;
        }
    }

    internal static bool IsLegacyFlatThirtySpTable(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        string normalized = text.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length != 74 ||
            lines[0] != "// Original DNF Act 1 ~ Act 12 (Lv.60 cap) 1x SP curve: 30 SP per level-up." ||
            lines[1] != "// Distributed proportionally over EXP progress within each level bucket." ||
            lines[2] != "[sp table]" ||
            lines[3] != "1 0" ||
            lines[73] != "[/sp table]")
        {
            return false;
        }

        for (int level = 2; level <= 70; level++)
        {
            if (lines[level + 2] != $"{level} 30")
                return false;
        }

        return true;
    }

    private static bool TryReadEmbeddedDefaultConfigBytes(string resourceName, out byte[] rawBytes)
    {
        rawBytes = [];
        try
        {
            using Stream? stream = typeof(GameServices).Assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
                return false;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            rawBytes = ms.ToArray();
            return rawBytes.Length > 0;
        }
        catch
        {
            rawBytes = [];
            return false;
        }
    }
}
