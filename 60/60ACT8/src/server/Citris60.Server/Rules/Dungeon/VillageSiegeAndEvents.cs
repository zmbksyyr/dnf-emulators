// ─────────────────────────────────────────────────────────────────────────────────────────────
// 【口径 s323/s324】60ACT8 客户端无怪物攻城：该玩法是 ACT9 外传《城镇保卫战》(2010-10-27) 才加入的，
// 本文件的 VillageSiege*（Policy / Rules / Runtime / RewardClock / Spawn / Fight）是 Citris60(ACT12) 移植，
// 真机 257/258 与旧号 238/239 两套协议号客户端都刷不出攻城怪（s321/s322）。定稿：
//   · 60ACT8 客户端无怪物攻城，本模块默认关闭（village_siege.ini：Enabled=0 / AlwaysOpen=0）；
//   · 关闭态零发包（ServerSession.syncVillageSiege 在 open=false 时直接返回，不发任何攻城通知）；
//   · 代码原样保留（若以后接 ACT9+ 客户端可直接复用）。
// 本文件 L665 起是 EventEffects / EventRuntime 等运营活动代码，与攻城无关，仍在用。
// ─────────────────────────────────────────────────────────────────────────────────────────────
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Citris60.Server;

/// <summary>
/// 怪物攻城星期掩码与分钟时间段窗口（对应 village_siege_rules.h: VillageSiegeWindow）。
/// </summary>
public struct VillageSiegeWindow
{
    public uint Days;
    public uint Start;
    public uint End;

    public VillageSiegeWindow(uint days = 127, uint start = 0, uint end = 0)
    {
        Days = days;
        Start = start;
        End = end;
    }

    public readonly bool Contains(uint day, uint minute)
    {
        if (day > 6 || minute >= 1440 || Days == 0 || Days > 127 ||
            Start >= 1440 || End >= 1440 || Start == End)
        {
            return false;
        }
        if (Start < End)
            return ((Days & (1u << (int)day)) != 0) && minute >= Start && minute < End;

        return (((Days & (1u << (int)day)) != 0) && minute >= Start) ||
               (((Days & (1u << (int)((day + 6) % 7))) != 0) && minute < End);
    }
}

/// <summary>
/// 怪物攻城开启策略与 village_siege.ini 配置加载（对应 village_siege_rules.h: VillageSiegePolicy）。
/// </summary>
public sealed class VillageSiegePolicy
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileStringW(
        string lpAppName, string lpKeyName, string lpDefault,
        StringBuilder lpReturnedString, uint nSize, string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileIntW(
        string lpAppName, string lpKeyName, int nDefault, string lpFileName);

    public bool Enabled { get; set; }
    public bool AlwaysOpen { get; set; }
    public bool Valid { get; set; } = true;
    public List<VillageSiegeWindow> Windows { get; } = [];

    public bool Open(DateTime local)
    {
        if (!Valid || !Enabled)
            return false;
        if (AlwaysOpen)
            return true;
        uint day = (uint)local.DayOfWeek;
        uint minute = (uint)(local.Hour * 60 + local.Minute);
        foreach (var window in Windows)
        {
            if (window.Contains(day, minute))
                return true;
        }
        return false;
    }

    public static VillageSiegePolicy Parse(bool enabled, bool always, string text)
    {
        var result = new VillageSiegePolicy
        {
            Enabled = enabled,
            AlwaysOpen = always,
        };

        foreach (string rawRow in (text ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(rawRow))
                continue;
            string normalized = rawRow.Replace(',', ' ');
            string[] parts = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 ||
                !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint days) ||
                !uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint start) ||
                !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint end) ||
                days == 0 || days > 127 || start >= 1440 || end >= 1440 || start == end)
            {
                result.Valid = false;
                break;
            }
            result.Windows.Add(new VillageSiegeWindow(days, start, end));
        }

        if (!always && result.Windows.Count == 0)
            result.Valid = false;

        return result;
    }

    // s324：policy 结果缓存 —— 启动后首次 Load 解析一次 village_siege.ini，之后各调用点（切区/登录/战斗/进图等每次 syncVillageSiege）
    // 直接命中缓存；只有 ini 的「修改时间或大小」变了（改 ini）才重新读盘解析，不再每次调用打 4 次 GetPrivateProfile*。
    private static readonly object CacheLock = new();
    private static string _cachePath = string.Empty;
    private static long _cacheStamp = -1;
    private static long _cacheLength = -1;
    private static VillageSiegePolicy? _cacheValue;

    public static VillageSiegePolicy Load(string databasePath)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? string.Empty;
        string path = Path.Combine(parent, "village_siege.ini");
        long stamp = -1;
        long length = -1;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                stamp = info.LastWriteTimeUtc.Ticks;
                length = info.Length;
            }
        }
        catch
        {
            // 读元数据失败按「文件不存在」处理（走解析分支，结果会是默认 Enabled=0 的关闭态）。
        }

        lock (CacheLock)
        {
            if (_cacheValue is not null && _cachePath == path && _cacheStamp == stamp && _cacheLength == length)
                return _cacheValue;
        }

        var sb = new StringBuilder(4096);
        uint count = GetPrivateProfileStringW("VillageSiege", "Windows", string.Empty, sb, 4096, path);
        string windows = sb.ToString();
        VillageSiegePolicy result;
        bool badChars = false;
        foreach (char c in windows)
        {
            if (c > 127)
            {
                badChars = true;
                break;
            }
        }

        if (badChars)
        {
            result = new VillageSiegePolicy { Valid = false };
        }
        else
        {
            result = Parse(
                GetPrivateProfileIntW("VillageSiege", "Enabled", 0, path) != 0,
                GetPrivateProfileIntW("VillageSiege", "AlwaysOpen", 0, path) != 0,
                windows);
            if (count >= 4095)
                result.Valid = false;
        }

        lock (CacheLock)
        {
            _cachePath = path;
            _cacheStamp = stamp;
            _cacheLength = length;
            _cacheValue = result;
        }
        return result;
    }
}

/// <summary>
/// 受袭城镇区域上限与刷新周期规则（对应 village_siege_rules.h: VillageSiegeAreaRule）。
/// </summary>
public struct VillageSiegeAreaRule
{
    public uint Town;
    public uint Area;
    public uint Maximum;
    public uint RegenSeconds;

    public VillageSiegeAreaRule(uint town = 0, uint area = 0, uint maximum = 0, uint regenSeconds = 0)
    {
        Town = town;
        Area = area;
        Maximum = maximum;
        RegenSeconds = regenSeconds;
    }
}

/// <summary>
/// 受袭城镇怪物刷新权重与关联副本规则（对应 village_siege_rules.h: VillageSiegeMonsterRule）。
/// </summary>
public struct VillageSiegeMonsterRule
{
    public uint Template;
    public uint X;
    public uint Y;
    public uint Z;
    public uint Weight;
    public uint Dungeon;
    public uint NativeParameter;

    public VillageSiegeMonsterRule(
        uint template = 0, uint x = 0, uint y = 0, uint z = 0,
        uint weight = 0, uint dungeon = 0, uint nativeParameter = 0)
    {
        Template = template;
        X = x;
        Y = y;
        Z = z;
        Weight = weight;
        Dungeon = dungeon;
        NativeParameter = nativeParameter;
    }
}

/// <summary>
/// 怪物攻城 PVF 脚本规则解析器（对应 village_siege_rules.h）。
/// </summary>
public static class VillageSiegeRules
{
    public static bool ReadVillageSiegeAreas(string script, out List<VillageSiegeAreaRule> result)
    {
        result = [];
        if (!DungeonScriptParser.QuestNumbers(DungeonScriptParser.ReadQuestFields(script), "[attacked map info]", out var values) ||
            values.Count == 0 || (values.Count % 4) != 0)
        {
            return false;
        }

        var parsed = new List<VillageSiegeAreaRule>(values.Count / 4);
        for (int i = 0; i < values.Count; i += 4)
        {
            if (values[i] < 0 || values[i] > 255 ||
                values[i + 1] < 0 || values[i + 1] > 255 ||
                values[i + 2] <= 0 || values[i + 2] > 255 ||
                values[i + 3] <= 0)
            {
                return false;
            }
            uint town = (uint)values[i];
            uint area = (uint)values[i + 1];
            foreach (var row in parsed)
            {
                if (row.Town == town && row.Area == area)
                    return false;
            }
            parsed.Add(new VillageSiegeAreaRule(town, area, (uint)values[i + 2], (uint)values[i + 3]));
        }

        result = parsed;
        return true;
    }

    public static bool ReadVillageSiegeMonsters(string script, out List<VillageSiegeMonsterRule> result)
    {
        result = [];
        if (!DungeonScriptParser.QuestNumbers(DungeonScriptParser.ReadQuestFields(script), "[attacked monster info]", out var values) ||
            values.Count == 0 || (values.Count % 7) != 0)
        {
            return false;
        }

        var parsed = new List<VillageSiegeMonsterRule>(values.Count / 7);
        uint total = 0;
        for (int i = 0; i < values.Count; i += 7)
        {
            for (int j = 0; j < 7; j++)
            {
                if (values[i + j] < 0)
                    return false;
            }
            if (values[i] == 0 || values[i] > 65535 ||
                values[i + 1] > 65535 || values[i + 2] > 65535 ||
                values[i + 4] > 10000 ||
                values[i + 5] == 0 || values[i + 5] > 65535)
            {
                return false;
            }

            total += (uint)values[i + 4];
            if (total > 10000)
                return false;

            parsed.Add(new VillageSiegeMonsterRule(
                (uint)values[i],
                (uint)values[i + 1],
                (uint)values[i + 2],
                (uint)values[i + 3],
                (uint)values[i + 4],
                (uint)values[i + 5],
                (uint)values[i + 6]));
        }

        if (total != 10000)
            return false;

        result = parsed;
        return true;
    }
}

/// <summary>
/// 怪物攻城胜场阶梯奖励里程碑（对应 village_siege_rewards.h: VillageSiegeMilestone）。
/// </summary>
public readonly record struct VillageSiegeMilestone(uint Wins, uint Item, uint Count, uint Entries);

/// <summary>
/// 怪物攻城阶梯奖励配置表与周期重置时钟（对应 village_siege_rewards.h: VillageSiegeRewardClock）。
/// </summary>
public static class VillageSiegeRewardClock
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileStringW(
        string lpAppName, string lpKeyName, string lpDefault,
        StringBuilder lpReturnedString, uint nSize, string lpFileName);

    public const long Interval = 24L * 60L * 60L;
    public const long BuffDuration = 6L * 60L * 60L;

    public static IReadOnlyList<VillageSiegeMilestone> Milestones { get; } =
    [
        new(1, 2680514, 1, 0),
        new(3, 2680541, 5, 0),
        new(5, 0, 0, 1),
        new(6, 2680515, 1, 0),
        new(7, 2680541, 5, 0),
        new(8, 2680516, 1, 0),
        new(10, 2680542, 1, 1),
        new(15, 0, 0, 1),
        new(25, 2680542, 2, 0),
        new(50, 2680542, 3, 0),
    ];

    public static long Start(long now, long anchor)
    {
        long delta = now - anchor;
        long cycles = delta >= 0 ? delta / Interval : (delta - Interval + 1) / Interval;
        return anchor + cycles * Interval;
    }

    public static long Parse(string text)
    {
        if (string.IsNullOrEmpty(text))
            return -1;

        string trimmed = text.TrimEnd(' ', '\t', '\r', '\n');
        string[] formats = ["yyyy-MM-dd HH:mm", "yyyy-M-d H:m", "yyyy-MM-dd H:mm", "yyyy-M-d HH:mm"];
        if (!DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime localDt))
            return -1;

        long stamp = new DateTimeOffset(DateTime.SpecifyKind(localDt, DateTimeKind.Local)).ToUnixTimeSeconds();
        return stamp < 0 ? -1 : stamp;
    }

    public static long Load(string databasePath)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? string.Empty;
        string path = Path.Combine(parent, "village_siege.ini");
        var sb = new StringBuilder(80);
        uint count = GetPrivateProfileStringW("VillageSiege", "RewardResetAnchor", "2026-09-28 06:00", sb, 80, path);
        if (count >= 79)
            return -1;
        string value = sb.ToString();
        foreach (char c in value)
        {
            if (c > 127)
                return -1;
        }
        return Parse(value);
    }
}

/// <summary>
/// 怪物攻城遭遇战占用句柄（对应 village_siege_runtime.h: VillageSiegeFight）。
/// 支持确定性释放（Dispose / Release）与 GC 弱引用自动回收双重保护。
/// </summary>
public sealed class VillageSiegeFight : IDisposable
{
    private int _refCount = 1;

    public ushort Uid { get; set; }
    public ushort Dungeon { get; set; }
    public uint AreaKey { get; set; }
    public string Identity { get; set; } = string.Empty;
    public long ClearedAt { get; set; }

    public bool IsExpired => Volatile.Read(ref _refCount) <= 0;

    public VillageSiegeFight Retain()
    {
        Interlocked.Increment(ref _refCount);
        return this;
    }

    public void Release()
    {
        Interlocked.Decrement(ref _refCount);
    }

    public void Dispose() => Release();
}

/// <summary>
/// 城镇地图上存活的攻城怪物实例（对应 village_siege_runtime.h: VillageSiegeSpawn）。
/// </summary>
public sealed class VillageSiegeSpawn
{
    public ushort Uid { get; set; }
    public ushort Template { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public byte State { get; set; }
    public uint MoveGroup { get; set; }
    public VillageSiegeMonsterRule Rule { get; set; }
    public WeakReference<VillageSiegeFight>? Fight { get; set; }

    public bool IsFightExpired =>
        Fight is null || !Fight.TryGetTarget(out var target) || target.IsExpired;

    public VillageSiegeSpawn Clone() => (VillageSiegeSpawn)MemberwiseClone();
}

/// <summary>
/// 全局共享怪物攻城区域游走、刷怪与战斗抢占运行时（对应 village_siege_runtime.h: VillageSiegeRuntime）。
/// </summary>
public sealed class VillageSiegeRuntime
{
    private sealed class AreaState
    {
        public VillageSiegeAreaRule Rule { get; set; }
        public List<VillageSiegeMonsterRule> Choices { get; set; } = [];
        public SortedDictionary<ushort, VillageSiegeSpawn> Spawns { get; } = new();
        public ulong NextSpawn { get; set; }
        public ulong NextMove { get; set; }
        public uint MoveTick { get; set; }
        public List<(int X, int Y, int Width, int Height)> Bounds { get; set; } = [];
    }

    private static readonly string[] SiegeMapFiles = ["hendon", "hendon_city", "hendon_auction", "westcoast", "westcoast_magic"];
    private static readonly uint[] SiegeMapKeys = [512, 513, 514, 768, 769];

    private readonly object _mutex = new();
    private readonly Dictionary<uint, AreaState> _areas = new();
    private readonly Dictionary<uint, (VillageSiegeAreaRule Rule, List<VillageSiegeMonsterRule> Choices)> _definitions = new();
    private readonly Dictionary<uint, List<(int X, int Y, int Width, int Height)>> _movementBounds = new();
    private readonly Random _random = new();
    private readonly ulong _instance;
    private bool _initialized;
    private bool _valid;
    private ushort _nextUid = 1;
    private ulong _nextFight = 1;

    public VillageSiegeRuntime()
    {
        Span<byte> seedBytes = stackalloc byte[8];
        Random.Shared.NextBytes(seedBytes);
        _instance = BinaryHelpers.RdU64(seedBytes);
    }

    public static uint Key(byte channel, byte town, byte area) =>
        ((uint)channel << 16) | ((uint)town << 8) | area;

    public void Defeated(VillageSiegeFight fight)
    {
        lock (_mutex)
        {
            if (!_areas.TryGetValue(fight.AreaKey, out var area))
                return;
            if (area.Spawns.TryGetValue(fight.Uid, out var spawn))
                spawn.State = 2;
        }
    }

    public bool Snapshot(
        PvfReader pvf,
        VillageSiegePolicy policy,
        DateTime local,
        uint key,
        ulong now,
        out List<VillageSiegeSpawn> output)
    {
        lock (_mutex)
        {
            output = [];
            if (!policy.Open(local))
            {
                _areas.Clear();
                return true;
            }
            if (!InitializeLocked(pvf))
                return false;

            uint mapKey = key & 65535u;
            if (!_definitions.TryGetValue(mapKey, out var definition))
                return true;

            if (!_areas.TryGetValue(key, out var area))
            {
                area = new AreaState();
                _areas[key] = area;
            }
            area.Rule = definition.Rule;
            area.Choices = definition.Choices;
            area.Bounds = _movementBounds[mapKey];

            TickLocked(area, now);
            foreach (var row in area.Spawns)
                output.Add(row.Value.Clone());
            return true;
        }
    }

    public VillageSiegeFight? Claim(uint key, ushort uid, ushort x, ushort y, out byte error)
    {
        lock (_mutex)
        {
            error = 99;
            if (!_areas.TryGetValue(key, out var area) ||
                !area.Spawns.TryGetValue(uid, out var spawn))
            {
                return null;
            }

            // 抢占前顺手回收已过期的陈旧遭遇引用
            if (spawn.State == 1 && spawn.IsFightExpired)
                spawn.State = 0;

            if (spawn.State != 0)
            {
                error = 19;
                return null;
            }

            if (Math.Abs((int)x - spawn.X) > 300 || Math.Abs((int)y - spawn.Y) > 300)
                return null;

            var fight = new VillageSiegeFight
            {
                Uid = uid,
                AreaKey = key,
                Dungeon = (ushort)spawn.Rule.Dungeon,
                Identity = $"{_instance}-{_nextFight++}",
            };
            spawn.State = 1;
            spawn.Fight = new WeakReference<VillageSiegeFight>(fight);
            error = 0;
            return fight;
        }
    }

    private bool InitializeLocked(PvfReader pvf)
    {
        if (_initialized)
            return _valid;
        _initialized = true;

        if (!VillageSiegeRules.ReadVillageSiegeAreas(pvf.ReadText("etc/villageattacked.etc"), out var rules))
            return false;

        foreach (var rule in rules)
        {
            uint key = (rule.Town << 8) | rule.Area;
            int idx = Array.IndexOf(SiegeMapKeys, key);
            if (idx < 0)
                return false;

            string script = pvf.ReadText($"map/hendonmyre/{SiegeMapFiles[idx]}.map");
            if (!VillageSiegeRules.ReadVillageSiegeMonsters(script, out var choices))
                return false;

            if (!DungeonScriptParser.QuestNumbers(DungeonScriptParser.ReadQuestFields(script), "[virtual movable area]", out var bounds) ||
                bounds.Count == 0 || (bounds.Count % 4) != 0)
            {
                return false;
            }

            var boundList = new List<(int X, int Y, int Width, int Height)>(bounds.Count / 4);
            for (int i = 0; i < bounds.Count; i += 4)
            {
                if (bounds[i] < 0 || bounds[i + 1] < 0 || bounds[i + 2] <= 0 || bounds[i + 3] <= 0 ||
                    (long)bounds[i] + bounds[i + 2] > 65535 || (long)bounds[i + 1] + bounds[i + 3] > 65535)
                {
                    return false;
                }
                boundList.Add((bounds[i], bounds[i + 1], bounds[i + 2], bounds[i + 3]));
            }

            _movementBounds[key] = boundList;
            _definitions[key] = (rule, choices);
        }

        _valid = true;
        return true;
    }

    private ushort AllocateUidLocked()
    {
        for (uint attempt = 0; attempt < 65535; attempt++)
        {
            ushort candidate = _nextUid++;
            if (_nextUid == 0)
                _nextUid = 1;

            bool used = false;
            foreach (var area in _areas.Values)
            {
                if (area.Spawns.ContainsKey(candidate))
                {
                    used = true;
                    break;
                }
            }
            if (!used)
                return candidate;
        }
        return 0;
    }

    private void TickLocked(AreaState area, ulong now)
    {
        List<ushort>? defeatedIds = null;
        foreach (var kv in area.Spawns)
        {
            if (kv.Value.State == 2)
            {
                defeatedIds ??= [];
                defeatedIds.Add(kv.Key);
            }
            else if (kv.Value.State == 1 && kv.Value.IsFightExpired)
            {
                kv.Value.State = 0;
            }
        }
        if (defeatedIds is not null)
        {
            foreach (ushort id in defeatedIds)
                area.Spawns.Remove(id);
        }

        if (now >= area.NextMove)
        {
            if (area.NextMove != 0)
            {
                foreach (var spawn in area.Spawns.Values)
                {
                    if (spawn.State != 0)
                        continue;
                    foreach (var b in area.Bounds)
                    {
                        if (spawn.X < b.X || spawn.X >= b.X + b.Width ||
                            spawn.Y < b.Y || spawn.Y >= b.Y + b.Height)
                        {
                            continue;
                        }
                        int dx = DungeonRandom.NextInt32Inclusive(_random, -100, 100);
                        int dy = DungeonRandom.NextInt32Inclusive(_random, -35, 35);
                        spawn.X = (ushort)Math.Max(b.X, Math.Min(b.X + b.Width - 1, spawn.X + dx));
                        spawn.Y = (ushort)Math.Max(b.Y, Math.Min(b.Y + b.Height - 1, spawn.Y + dy));
                        break;
                    }
                }
            }
            area.NextMove = now + 2000UL;
        }

        if (now < area.NextSpawn)
            return;
        area.NextSpawn = now + (ulong)area.Rule.RegenSeconds * 1000UL;
        if (area.Spawns.Count >= area.Rule.Maximum)
            return;

        int count = (int)area.Rule.Maximum - area.Spawns.Count;
        for (int i = 0; i < count; i++)
        {
            uint weight = DungeonRandom.NextUInt32Inclusive(_random, 0, 9999);
            foreach (var choice in area.Choices)
            {
                if (weight >= choice.Weight)
                {
                    weight -= choice.Weight;
                    continue;
                }
                ushort uid = AllocateUidLocked();
                if (uid == 0)
                    return;

                var spawn = new VillageSiegeSpawn
                {
                    Uid = uid,
                    Template = (ushort)choice.Template,
                    MoveGroup = (uint)(area.Spawns.Count % 3),
                    X = (ushort)choice.X,
                    Y = (ushort)choice.Y,
                    Rule = choice,
                };
                area.Spawns[uid] = spawn;
                break;
            }
        }
    }
}

/// <summary>
/// 运营活动全局激活效果汇总快照（对应 event_runtime.h: EventEffects）。
/// </summary>
public sealed class EventEffects
{
    public bool UnlimitedFatigue { get; set; }
    public bool BurningFatigue { get; set; }
    public ushort ClearExperiencePercent { get; set; }
    public double ItemDropRatio { get; set; } = 1;
    public double HellRarityBonusPercent { get; set; } = 1.5;
    public bool SuppressExperienceItem { get; set; }
    public ushort CoupleExperiencePercent { get; set; }
    /// <summary>s209：id=66 骑士源助力活动（原「成长礼包」改版）—— 仅作客户端活动横幅（noti 120）的生效标记；
    /// 具体玩法（商店门禁 / 击杀统计 / 播报 / 快照 / 开奖 / 邮件发奖）由 KnightDuel 引擎按 dnf_knight_duel 独立驱动。</summary>
    public bool KnightDuel { get; set; }
    public ushort FemaleGunnerPartyPercent { get; set; }
    public ushort DoubleGoldCardChance { get; set; }
    public bool EventMonsters { get; set; }
    public bool SeriaDecoration { get; set; }
    /// <summary>id=4 复活币每日赠送：每日可领的免费复活币上限（0=未启用，原版无活动时上限为 1）。</summary>
    public ushort FreeCoinDailyLimit { get; set; }
    /// <summary>id=24 组队经验：2 人及以上组队时的经验加成百分比。</summary>
    public ushort PartyExperiencePercent { get; set; }
    /// <summary>id=25 快速组队奖励经验：2 人及以上组队时的经验加成百分比。</summary>
    public ushort QuickPartyExperiencePercent { get; set; }
    /// <summary>id=53 与圣职者组队：队伍里有圣职者（职业 4）时的经验加成百分比。</summary>
    public ushort PriestPartyExperiencePercent { get; set; }
    /// <summary>id=38 免费创建公会：创建公会手续费为 0。</summary>
    public bool FreeGuildCreation { get; set; }
    /// <summary>id=2 最大疲劳值（自定义模拟）：全角色最大疲劳值加成，基准 156（黑钻 188）之上叠加。</summary>
    public ushort MaxFatigueBonus { get; set; }
    /// <summary>id=5 新建角色赠送物品（自定义模拟）：新建角色邮寄的复活币数量（另固定 10,000 金币）。</summary>
    public ushort NewCharacterGiftCoins { get; set; }
    /// <summary>s195：id=5 新建角色赠送物品 —— GM 在活动面板自选的物品（最多 3 种，名称+数量，存 dnf_event_gift_items）；为空时沿用旧默认（复活币×NewCharacterGiftCoins + 10,000 金币）。</summary>
    public List<EventGiftItem> NewCharacterGiftItems { get; set; } = [];
    /// <summary>id=6 引导频道（自定义模拟）：通关经验加成百分比。</summary>
    public ushort NoviceClearExpPercent { get; set; }
    /// <summary>s196：id=6 引导频道 —— GM 在活动面板固定的频道列表（1 个或多个，存 dnf_event_channels）；命中这些频道通关即 +NoviceClearExpPercent%（不限等级）。为空时沿用旧规则：Lv ≤ 18 新手全频道 +NoviceClearExpPercent%。</summary>
    public List<byte> GuideChannels { get; set; } = [];
    /// <summary>id=8 / 32（自定义模拟）：决斗场胜利固定额外胜点。</summary>
    public ushort PvpWinPointsFlat { get; set; }
    /// <summary>id=12 土罐改版（自定义模拟）：GM 指定道具每次开启的额外抽取次数（1~999，可填 99 / 199 等；多抽 = 开 1 个得 1+BoxExtraRolls 份，多抽出的走 GM 邮件）。</summary>
    public ushort BoxExtraRolls { get; set; }
    /// <summary>s199：id=12 土罐改版 —— GM 在活动面板填写的「道具名称关键词」清单（1~16 个，存 dnf_event_pot_keywords）：道具名称包含任一关键词即生效（填「土罐的袖珍罐」= 所有土罐的袖珍罐都生效；填「土罐的袖珍罐 (首饰)」= 只对那一件生效）；适用于魔盒 / 随机盒 / 袖珍罐等一切随机开启类消耗品；多抽出的奖励由 GM 邮件发送；为空时活动不作用于任何道具。</summary>
    public List<string> PotKeywords { get; set; } = [];
    /// <summary>s197 兼容：id=12 土罐改版 —— 旧版按物品 ID 配置的罐类清单（dnf_event_pot_items，1~16 个；WebGM 启动时已迁移成名称关键词，此后为空）。</summary>
    public List<ushort> PotItems { get; set; } = [];
    /// <summary>s201：id=13 点券狂欢活动（自定义模拟）—— 每日每个进入赛丽亚房间的角色由 GM 邮件发放的点券数额（0=未开启，1~9999999；s202 由 ushort 放宽为 int）。</summary>
    public int DailyCeraReward { get; set; }
    /// <summary>id=16 / 29（自定义模拟）：每次通关结算后邮件补发的黄金翻牌奖励张数。</summary>
    public ushort ExtraGoldCardMailCount { get; set; }
    /// <summary>id=17 商城奖励（自定义模拟）：点券商城消费返还点券百分比。</summary>
    public ushort ShopRebatePercent { get; set; }
    /// <summary>id=19 黄金卡牌活动（自定义模拟）：通关黄金翻牌免费。</summary>
    public bool FreeGoldCard { get; set; }
    /// <summary>id=30 势力战（自定义模拟）：决斗场胜利胜点加成百分比。</summary>
    public ushort PvpWinPointsPercent { get; set; }
    /// <summary>id=33 公会战（自定义模拟）：通关发放的公会经验加成百分比。</summary>
    public ushort GuildExpPercent { get; set; }
    /// <summary>id=39 塔胜点活动（自定义模拟）：亡者峡谷塔 APC 胜点加成百分比。</summary>
    public ushort TowerWinPointsPercent { get; set; }
    /// <summary>id=40 COF 指数活动（自定义模拟）：通关经验 COF 惩罚减免百分比。</summary>
    public ushort CofPenaltyReliefPercent { get; set; }
    /// <summary>id=41 角色活动（原版 1:1）：活动是否开启。</summary>
    public bool CharacterDay { get; set; }
    /// <summary>id=41 角色活动：当日职业集合位图（bit0..bit5 = 职业 0..5，bit6 = 全职业；-1/65535 = 全职业；s332）。</summary>
    public short CharacterDayJob { get; set; } = -1;
    /// <summary>id=42 禁止街头争霸（自定义模拟）：决斗场胜利决斗经验加成百分比。</summary>
    public ushort PvpExpPercent { get; set; }
    /// <summary>id=43 越战越勇（自定义模拟）：全职业通关经验加成百分比。</summary>
    public ushort ClearExpBonusPercent { get; set; }
    /// <summary>id=49 / 52 / 56..77（自定义模拟）：全服物品掉落率加成百分比（累加）。</summary>
    public ushort DropPercentBonus { get; set; }
    /// <summary>id=10 105度深渊召唤活动（s175）：洛兰 2 图 + 格兰之森 8 图共 10 张深渊图的开放总开关（仅 GM 活动面板可切）。</summary>
    public bool HellSummon { get; set; }
    /// <summary>s229：id=60 装备强化乐翻天（自定义模拟）—— 全服装备强化成功率 %（0..100 字面成功率：0 = 必定失败，100 = 必定成功）；-1 = 系统强化率（不干预，走原版成功率判定）。</summary>
    public int EnhanceSuccessPercent { get; set; } = -1;
    /// <summary>s232：id=59 天空套的合同旅途（自定义模拟）—— 全服装扮合成出稀有装扮（天空套）概率 %（0..100 字面成功率：0 = 永不出稀有，100 = 必中稀有）；-1 = 系统合成率（不干预，走原版 compoundavatar.etc 概率）。</summary>
    public int ComposeRarePercent { get; set; } = -1;
    /// <summary>s238：id=60 装备强化乐翻天 —— 免金币免材料（普通强化不扣金币、不扣炉岩炭等材料；材料槽可空；存 dnf_event_free_flags）。</summary>
    public bool EnhanceFreeCost { get; set; }
    /// <summary>s238：id=59 天空套的合同旅途 —— 免金币免材料（装扮合成不扣金币、不扣装扮合成器；存 dnf_event_free_flags）。</summary>
    public bool ComposeFreeCost { get; set; }
    /// <summary>s252：id=58 105度的宝库 —— 频道/地区/物品/怪物条件与掉落概率；null = 未配置/活动未生效。</summary>
    public EventVaultConfig? TreasureVault { get; set; }
    /// <summary>s253：id=29 累计在线有奖活动 —— 活动期间累计在线达到的分钟数（0 = 不触发发奖；参数留空按 0）。</summary>
    public ushort OnlineRewardMinutes { get; set; }
    /// <summary>s253：id=29 累计在线有奖活动 —— 六套奖励（dnf_event_online_rewards，slot 1..6，物品 + 数量；空 = 未配置）。</summary>
    public List<EventOnlineReward> OnlineRewards { get; set; } = [];
    /// <summary>s254：id=30 升级成长有礼活动 —— 职业过滤 / 6 组升至等级奖励 / 每升 N 级奖励 / 初次转职 / 一次觉醒奖励；null = 未配置/活动未生效。</summary>
    public EventGrowthConfig? GrowthReward { get; set; }
    /// <summary>s255：id=57 消费陷阱与拍卖行的保护费 —— 拍卖行押金/手续费、商城中售商品折扣或上涨；null = 未配置/活动未生效。</summary>
    public EventProtectionFeeConfig? ProtectionFee { get; set; }
    /// <summary>s256：id=16 一个人怕孤单 —— 组队累计通关配置；null = 未配置/活动未生效。</summary>
    public EventPartyClearConfig? PartyClear { get; set; }
    /// <summary>s257：id=24 师徒情深与恩断义绝 —— 形成师徒奖励 3 件装备 + 师父金币点券、解除双方各付金币；null = 未配置/活动未生效。</summary>
    public EventMentorConfig? MentorBond { get; set; }
    /// <summary>s258：id=29 层层阻力，寸步难行 —— 黑名单 7 项属性减益 + 商城/交易手续费；null = 未配置/活动未生效。</summary>
    public EventStubbornConfig? StubbornLayers { get; set; }
    /// <summary>s258：id=43 暗夜使者升级活动 / 越战越勇 —— 每升 N 级发金币/点券/随机装备；null = 未配置/活动未生效。</summary>
    public EventThiefLevelConfig? ThiefLevel { get; set; }
    /// <summary>s259：id=69 谁是幸运儿？ —— 每隔 N 分钟抽全服在线幸运儿发金币/点券；null = 未配置/活动未生效。</summary>
    public EventLuckyConfig? LuckyDraw { get; set; }
    /// <summary>s259：id=70 来自阿拉德的先辈们 —— 每隔 N 分钟给全服在线玩家发 APC 人偶；null = 未配置/活动未生效。</summary>
    public EventApcDollConfig? ApcDolls { get; set; }
    /// <summary>s260：id=71 COS装扮狂欢节 —— 活动期间累计在线达到 N 分钟后随机发 K 种 COS 消耗品；null = 未配置/活动未生效。</summary>
    public EventCosPartyConfig? CosParty { get; set; }
    /// <summary>s260：id=72 五罐朝贺 —— 每消耗 N 疲劳值发五色袖珍罐各 K 个（可重复触发）；null = 未配置/活动未生效。</summary>
    public EventFivePotsConfig? FivePots { get; set; }
    /// <summary>s264：id=52 炽星魔盒的挑衅 —— 每消耗 N 个魔锤获得 K 个炽星魔盒（可重复触发）；null = 未配置/活动未生效。</summary>
    public EventAmazingBoxConfig? AmazingBox { get; set; }
    /// <summary>s261：73# 勤劳的你 —— 累计完成指定类型任务 N 个发金币+点券；null = 未配置/活动未生效。</summary>
    public EventDiligentConfig? Diligent { get; set; }
    /// <summary>s262：76# 赛丽亚的呵护 —— 在赛丽亚房间累计在线 N 分钟发六色小晶块；null = 未配置/活动未生效。</summary>
    public EventSeriaCareConfig? SeriaCare { get; set; }
    /// <summary>s263：56# 为了变强 —— 每获得 1 张神器卡片按手动概率随机发强化券（每角色每周期最多手动次数）；null = 未配置/活动未生效。</summary>
    public EventPowerCardsConfig? PowerCards { get; set; }
    /// <summary>s263：49# 开始注重打扮 —— 每购买 2 件高级时装箱随机送 1 张装扮兑换券（7 项手动概率合计 1）；null = 未配置/活动未生效。</summary>
    public EventDressUpConfig? DressUp { get; set; }

    public EventEffects Clone()
    {
        var copy = (EventEffects)MemberwiseClone();
        copy.NewCharacterGiftItems = [.. NewCharacterGiftItems];
        copy.GuideChannels = [.. GuideChannels];
        copy.PotKeywords = [.. PotKeywords];
        copy.PotItems = [.. PotItems];
        copy.TreasureVault = TreasureVault?.Clone();
        copy.OnlineRewards = [.. OnlineRewards];
        copy.GrowthReward = GrowthReward?.Clone();
        copy.ProtectionFee = ProtectionFee?.Clone();
        copy.PartyClear = PartyClear?.Clone();
        copy.MentorBond = MentorBond?.Clone();
        copy.StubbornLayers = StubbornLayers?.Clone();
        copy.ThiefLevel = ThiefLevel?.Clone();
        copy.LuckyDraw = LuckyDraw?.Clone();
        copy.ApcDolls = ApcDolls?.Clone();
        copy.CosParty = CosParty?.Clone();
        copy.FivePots = FivePots?.Clone();
        copy.AmazingBox = AmazingBox?.Clone();
        copy.Diligent = Diligent?.Clone();
        copy.SeriaCare = SeriaCare?.Clone();
        copy.PowerCards = PowerCards?.Clone();
        copy.DressUp = DressUp?.Clone();
        return copy;
    }
}

/// <summary>s195：id=5 新建角色赠送物品的自选条目（GM 后台配置，存 dnf_event_gift_items；最多 3 种）。</summary>
public readonly record struct EventGiftItem(ushort ItemId, ushort Count);

/// <summary>s253：id=29 累计在线有奖活动奖励条目（GM 后台配置，存 dnf_event_online_rewards；最多 6 套，slot 1..6）。</summary>
public readonly record struct EventOnlineReward(int Slot, ushort ItemId, ushort Count);

/// <summary>
/// 运营活动管理器与生效快照构建器（对应 event_runtime.h: EventRuntime）。
/// </summary>
public sealed class EventRuntime
{
    public enum Effect
    {
        UnlimitedFatigue,
        BurningFatigue,
        ClearExperience,
        ItemDrop,
        SuppressExperienceItem,
        CoupleExperience,
        // s209：66# 原 GrowthGift（成长礼包）→ 骑士源助力活动（KnightDuel）。
        KnightDuel,
        FemaleGunnerParty,
        DoubleGoldCard,
        EventMonsters,
        SeriaDecoration,
        FreeCoinDaily,
        PartyExperience,
        QuickPartyExperience,
        PriestPartyExperience,
        FreeGuildCreation,
        // —— 以下为 34 项原「仅客户端展示」活动的自定义模拟效果（数值为模拟端自定，非原版） ——
        MaxFatigueBonus,
        NewCharacterGift,
        NoviceClearExp,
        PvpWinPointsFlat,
        BoxExtraRoll,
        // s201：13# 原 FreeCoinBonus（继续投币：复活币上限加成）→ 改为「点券狂欢活动」每日进入赛丽亚房间发点券邮件。
        DailyCeraMail,
        ExtraGoldCardMail,
        ShopRebate,
        FreeGoldCard,
        PvpWinPointsPercent,
        GuildExperience,
        TowerWinPoints,
        CofRelief,
        CharacterDay,
        PvpExperience,
        ClearExpBonus,
        DropBonus,
        // s263：56#「冒险者集结·全服寻宝」→「为了变强」—— 每获得 1 张神器品质卡片按手动概率随机发强化券（每角色每周期最多手动次数；配置存 dnf_event_power_cards）。
        PowerCards,
        // s263：49#「星陨宝藏·掉率狂欢」→「开始注重打扮」—— 每购买 2 件高级时装按 7 项手动概率随机送 1 张装扮兑换券（配置存 dnf_event_dress_up）。
        DressUp,
        // s175：10# 105度深渊召唤活动（8+2 十张图深渊开关）。
        HellSummon,
        // s211：64# 副本夺宝（所有副本·不含深渊 的六品质装备爆率）/ 65# 深渊燃魂（所有副本深渊模式 的六品质装备爆率）。
        // 爆率存 dnf_event_quality_rates，不走活动参数（Seeds：EventQualityRateRules）。
        NormalQualityRates,
        HellQualityRates,
        // s229：60# 「暗夜寻珍·深渊馈赠」→「装备强化乐翻天」（全服装备强化成功率覆盖，参数 0..100 / 65535 = 系统强化率；Seeds：EventEnhanceRateRules）。
        EnhanceSuccessRate,
        // s232：59# 「远古兽潮·秘藏现世」→「天空套的合同旅途」（全服装扮合成出稀有装扮（天空套）概率覆盖，参数 0..100 / 65535 = 系统合成率；Seeds：EventComposeRateRules）。
        ComposeRareRate,
        // s244：58# 「苍穹之上·云端觅宝」→「105度的宝库」—— 按频道/地区/怪物类别/深渊难度筛选，概率额外掉落配置物品（Seeds：EventVaultRules）。
        TreasureVault,
        // s252：67# 「月夜酒馆·寻宝派对」→「天界的神力」—— 14 项角色面板属性赋能，按频道生效（配置存 dnf_event_god_stats，Seeds：EventGodStatsRules）。
        DivinePower,
        // s253：29# 「网吧卡牌活动」→「累计在线有奖活动」—— 活动期间累计在线达到设定分钟数，按 6 套奖励发系统邮件（配置存 dnf_event_online_rewards）。
        OnlineReward,
        // s254：30# 「势力战活动」→「升级成长有礼活动」—— 职业过滤 + 升至等级/每升 N 级/初次转职/一次觉醒发系统邮件（配置存 dnf_event_growth + dnf_event_growth_milestones）。
        GrowthReward,
        // s255：57# 「黄金时代·秘宝猎场」→「消费陷阱与拍卖行的保护费」—— 拍卖行押金/手续费、商城中售商品折扣或上涨（配置存 dnf_event_protection_fee）。
        ProtectionFee,
        // s256：16# 「多送一张黄金卡牌」→「一个人怕孤单」—— 与好友/公会成员组队累计通关指定地区副本（配置存 dnf_event_party_clear）。
        PartyClear,
        // s257：24# 「组队经验」→「师徒情深与恩断义绝」—— 形成师徒发奖励、解除师徒双方各付金币（配置存 dnf_event_mentor）。
        MentorBond,
        // s258：29# 「累计在线有奖活动」→「层层阻力，寸步难行」—— 被拉黑 7 项属性减益 + 商城/交易手续费（配置存 dnf_event_stubborn）。
        StubbornLayers,
        // s258：43# 改为「暗夜使者升级活动 / 越战越勇」—— 暗夜使者每升 N 级发金币/点券/随机 1~60 级装备（配置存 dnf_event_thief_level）。
        ThiefLevel,
        // s259：69# 改为「谁是幸运儿？」—— 每隔 N 分钟从全服在线角色抽幸运儿发金币/点券（配置存 dnf_event_lucky）。
        LuckyDraw,
        // s259：70# 改为「来自阿拉德的先辈们」—— 每隔 N 分钟给全服在线玩家发 APC 人偶消耗品（配置存 dnf_event_apc_dolls / dnf_event_apc_items）。
        ApcDolls,
        // s260：71# 改为「COS装扮狂欢节」—— 活动期间累计在线达到 N 分钟，随机发 K 种 COS 消耗品（配置存 dnf_event_cos_party / dnf_event_cos_counts）。
        CosParty,
        // s260：72# 改为「五罐朝贺」—— 每消耗 N 疲劳值发金/木/水/火/土袖珍罐各 K 个（配置存 dnf_event_five_pots / five_pots_progress）。
        FivePots,
        // s264：52# 改为「炽星魔盒的挑衅」—— 每消耗 N 个魔锤获得 K 个炽星魔盒（配置存 dnf_event_amazing_box / amazing_box_progress）。
        AmazingBox,
        // s261：73# 改为「勤劳的你」—— 累计完成指定类型任务 N 个发金币+点券（配置存 dnf_event_diligent / diligent_progress）。
        Diligent,
        // s262：76# 改为「赛丽亚的呵护」—— 在赛丽亚房间累计在线 N 分钟发六色小晶块（配置存 dnf_event_seria_care / seria_care_progress）。
        SeriaCare,
    }

    public readonly record struct Definition(ushort Id, Effect Kind, ushort DefaultParameter);

    /// <summary>
    /// 活动目录条目（GM 活动开关面板与服务端日志共用）。
    /// 名称来自 ACT8 客户端 noti 120 处理器登记到 dnf.str 的「活动开始 / 活动已结束」横幅文案（0x43ad1e 起 33 组 eventId→strLow/strHigh）。
    /// </summary>
    public readonly record struct CatalogEntry(
        ushort Id,
        string Name,
        bool ServerEffect,
        string EffectText,
        ushort DefaultParameter,
        string ParameterText);

    /// <summary>
    /// ACT8 客户端 noti 120 处理器里登记的全部 event id（原版客户端表就是这 51 个；
    /// 9、11、14、18 等空号在 ACT8 客户端表里不存在，也不在原版 event_runtime 定义表中，属于历史版本遗留空号，并非遗漏）。
    /// </summary>
    private static readonly ushort[] ClientHandlerIds =
    [
        1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 13, 15, 16, 17, 19, 24, 25, 29, 30, 32, 33, 36, 38, 39, 40,
        41, 42, 43, 49, 52, 53, 54, 56, 57, 58, 59, 60, 64, 65, 66, 67, 69, 70, 71, 72, 73, 74, 75, 76, 77,
    ];

    private static readonly Definition[] Definitions =
    [
#if VANILLA
        // 发布版 V：仅 ACT8 原版活动效果定义（10=网吧无限疲劳值、13=继续投币）
        new(1, Effect.UnlimitedFatigue, 0),
        new(2, Effect.MaxFatigueBonus, 156),
        new(3, Effect.ClearExperience, 100),
        new(4, Effect.FreeCoinDaily, 3),
        new(5, Effect.NewCharacterGift, 3),
        new(6, Effect.NoviceClearExp, 20),
        new(7, Effect.ItemDrop, 1),
        new(8, Effect.PvpWinPointsFlat, 2),
        new(10, Effect.UnlimitedFatigue, 0),
        new(13, Effect.FreeCoinDaily, 1),
        new(15, Effect.BurningFatigue, 0),
        new(17, Effect.ShopRebate, 5),
        new(19, Effect.FreeGoldCard, 0),
        new(25, Effect.QuickPartyExperience, 20),
        new(32, Effect.PvpWinPointsFlat, 1),
        new(33, Effect.GuildExperience, 50),
        new(36, Effect.EventMonsters, 0),
        new(38, Effect.FreeGuildCreation, 0),
        new(39, Effect.TowerWinPoints, 50),
        new(40, Effect.CofRelief, 50),
        new(41, Effect.CharacterDay, CharacterDayRules.JobUnspecified),
        new(42, Effect.PvpExperience, 50),
        new(53, Effect.PriestPartyExperience, 20),
#else
        new(1, Effect.UnlimitedFatigue, 0),
        new(2, Effect.MaxFatigueBonus, 156),
        new(3, Effect.ClearExperience, 100),
        new(4, Effect.FreeCoinDaily, 3),
        new(5, Effect.NewCharacterGift, 3),
        new(6, Effect.NoviceClearExp, 20),
        new(7, Effect.ItemDrop, 1),
        new(8, Effect.PvpWinPointsFlat, 2),
        // s175：活动 10# 由「网吧无限疲劳值」改为「105度深渊召唤活动」（8+2 十张图深渊开关，见 HellSummonRules）。
        new(10, Effect.HellSummon, 0),
        new(12, Effect.BoxExtraRoll, 1),
        new(13, Effect.DailyCeraMail, EventCeraPartyRules.DefaultDailyCera),
        new(15, Effect.BurningFatigue, 0),
        // s256：16# 改为「一个人怕孤单」—— 不再邮件补发黄金卡牌；配置存 dnf_event_party_clear，不走活动参数。
        new(16, Effect.PartyClear, 0),
        new(17, Effect.ShopRebate, 5),
        new(19, Effect.FreeGoldCard, 0),
        // s257：24# 改为「师徒情深与恩断义绝」—— 不再加成组队经验；配置存 dnf_event_mentor，不走活动参数。
        new(24, Effect.MentorBond, 0),
        new(25, Effect.QuickPartyExperience, 20),
        // s258：29# 「累计在线有奖活动」→「层层阻力，寸步难行」—— 配置存 dnf_event_stubborn，不走活动参数。
        new(29, Effect.StubbornLayers, 0),
        // s254：30# 「势力战活动」→「升级成长有礼活动」—— 不走活动参数（0），配置存 dnf_event_growth / dnf_event_growth_milestones。
        new(30, Effect.GrowthReward, 0),
        new(32, Effect.PvpWinPointsFlat, 1),
        new(33, Effect.GuildExperience, 50),
        new(36, Effect.EventMonsters, 0),
        new(38, Effect.FreeGuildCreation, 0),
        new(39, Effect.TowerWinPoints, 50),
        new(40, Effect.CofRelief, 50),
        new(41, Effect.CharacterDay, CharacterDayRules.JobUnspecified),
        new(42, Effect.PvpExperience, 50),
        new(43, Effect.ClearExpBonus, 30),
        // s263：49# 改为「开始注重打扮」—— 不再是全服掉率加成；配置走 dnf_event_dress_up，不走活动参数（0）。
        new(49, Effect.DressUp, 0),
        // s264：52# 改为「炽星魔盒的挑衅」—— 不再是全服掉率加成；配置走 dnf_event_amazing_box，不走活动参数（0）。
        new(52, Effect.AmazingBox, 0),
        new(53, Effect.PriestPartyExperience, 20),
        new(54, Effect.FemaleGunnerParty, 20),
        // s263：56# 改为「为了变强」—— 不再是全服掉率加成；配置走 dnf_event_power_cards，不走活动参数（0）。
        new(56, Effect.PowerCards, 0),
        // s255：57# 改为「消费陷阱与拍卖行的保护费」—— 不再加成掉率；配置走 dnf_event_protection_fee，不走活动参数（0）。
        new(57, Effect.ProtectionFee, 0),
        // s244：58# 改为「105度的宝库」—— 不再是全服掉率加成，改为按频道/地区/怪物筛选的概率额外掉落。
        new(58, Effect.TreasureVault, 100),
        // s232：59# 「远古兽潮·秘藏现世」→「天空套的合同旅途」—— 不再是掉率加成，改为全服装扮合成（天空套/稀有装扮）成功率覆盖（参数 0..100；65535 = 系统合成率不干预）。
        new(59, Effect.ComposeRareRate, EventComposeRateRules.SystemRate),
        // s229：60# 「暗夜寻珍·深渊馈赠」→「装备强化乐翻天」—— 不再是掉率加成，改为全服装备强化成功率覆盖（参数 0..100；65535 = 系统强化率不干预）。
        new(60, Effect.EnhanceSuccessRate, EventEnhanceRateRules.SystemRate),
        // s211：64# 副本夺宝 / 65# 深渊燃魂 —— 不再是掉率加成，改为六品质装备爆率调整（无参数）。
        new(64, Effect.NormalQualityRates, 0),
        new(65, Effect.HellQualityRates, 0),
        new(66, Effect.KnightDuel, 0),
        // s252：67# 改为「天界的神力」—— 14 项角色面板属性赋能（不走活动参数、不再加成掉率；配置存 dnf_event_god_stats）。
        new(67, Effect.DivinePower, 0),
        // s259：69# 改为「谁是幸运儿？」—— 不再是掉率加成；配置走 dnf_event_lucky，不走活动参数（0）。
        new(69, Effect.LuckyDraw, 0),
        // s259：70# 改为「来自阿拉德的先辈们」—— 不再是掉率加成；配置走 dnf_event_apc_dolls / dnf_event_apc_items，不走活动参数（0）。
        new(70, Effect.ApcDolls, 0),
        new(71, Effect.CosParty, 0),
        // s260：72# 改为「五罐朝贺」—— 配置走 dnf_event_five_pots，不走活动参数（0）。
        new(72, Effect.FivePots, 0),
        new(73, Effect.Diligent, 0),
        new(74, Effect.DoubleGoldCard, 10000),
        new(75, Effect.CoupleExperience, 20),
        new(76, Effect.SeriaCare, 0),
        new(77, Effect.DropBonus, 5),
        new(102, Effect.SuppressExperienceItem, 0),
#endif
    ];

#if VANILLA
    /// <summary>发布版 V：ACT8 原版游戏活动目录（23 项，名称/说明取自客户端官方横幅文案）。</summary>
    public static readonly CatalogEntry[] Catalog = BuildVanillaCatalog();

    private static CatalogEntry[] BuildVanillaCatalog()
    {
        var list = new CatalogEntry[Edition.VanillaActivities.Length];
        for (int i = 0; i < list.Length; i++)
        {
            var a = Edition.VanillaActivities[i];
            list[i] = new CatalogEntry(a.Id, a.Name, true, a.Desc, a.DefaultParameter, a.ParamText);
        }
        return list;
    }
#else
    /// <summary>全部活动（51 个客户端登记 id + 102 抑制经验道具）的目录：名称、服务端效果、默认参数。</summary>
    public static readonly CatalogEntry[] Catalog =
    [
        new(1, "无限疲劳值", true, "进副本不消耗疲劳值，经验照常结算", 0, ""),
        new(2, "最大疲劳值", true, "自定义模拟：全角色最大疲劳值 +参数（默认 156；黑钻角色在 188 基础上叠加），关闭后回落基准", 156, "疲劳上限加成 1-300"),
        new(3, "加倍经验值", true, "击杀 / 通关经验 +参数%（默认 100%）", 100, "经验加成 %"),
        new(4, "复活币每日赠送", true, "每日免费复活币可领至 参数 个（默认 3；未开启时上限为 1）", 3, "每日上限 1-10"),
        new(5, "新建角色赠送物品", true, "自定义模拟：新建角色邮寄 GM 在右侧自选的物品（最多 3 种，填物品名称 + 数量，可从目录下拉直接选）；未配置自选物品时沿用旧默认：复活币×参数（默认 3）+ 10,000 金币", 3, "物品自选（名称 + 数量，最多 3 种）；全部留空 = 旧默认 复活币×参数（1-10）+ 10,000 金币"),
        new(6, "引导频道", true, "自定义模拟：在 GM 指定的频道（1 个或多个，如 06 拍卖行频道 / 06,23,24）内通关经验 +参数%（默认 20%，不限等级）；未指定频道时沿用旧规则：Lv ≤ 18 的新手角色全频道 +参数%", 20, "经验加成 %"),
        new(7, "物品掉落率提升", true, "掉落判定概率 ×参数（默认 1，即 1 倍）", 1, "掉率倍率"),
        new(8, "PVP 排名", true, "自定义模拟：决斗场胜利额外 +参数 胜点（默认 2）", 2, "胜利胜点 1-20"),
        // s175：10# 不再是「网吧无限疲劳值」（无限疲劳只保留 1#）。改为 105度深渊召唤活动：
        // 唯一开关 —— 开启后洛兰/洛兰深处 + 格兰之森 8 图共 10 张图可进深渊派对（每次进入扣 20 万金币，管家免门票也不豁免）；
        // 关闭后这 10 张图的深渊派对一律拒绝进入。原 40 张深渊图不受影响。
        new(10, "105度深渊召唤活动", true, "105度深渊召唤：开启后【洛兰】【洛兰深处】+【格兰之森】8 图共 10 张地下城开放深渊派对，每次进入消耗 200,000 金币（管家免门票模式同样扣除）；关闭则这 10 张图无法进入深渊派对（仅 GM 可开关）", 0, ""),
        new(12, "土罐改版", true, "自定义模拟：开启 GM 在右侧填写的道具（按名称关键词匹配，1~16 个：填「土罐的袖珍罐」= 所有名称含「土罐的袖珍罐」的道具都生效；填「土罐的袖珍罐 (首饰)」= 只对那一件生效）或任意「有随机性开启的消耗品」（袖珍罐 / 魔盒 / 随机盒 等）时，每次开启额外多抽 参数 次（默认 1，范围 1~999，可填 99 / 199 等）；主奖励照旧直接进背包并弹窗，多抽出来的奖励由 GM 邮件发送（邮件内容：感谢参与<道具名>额外多抽 N 次活动，这是你抽取到的奖品，请查收！）；只扣 1 个道具；未填关键词时不作用于任何道具", 1, "额外抽取次数 1-999"),
        new(13, "点券狂欢活动", true, "自定义模拟：活动期间，每天每个在角色选择界面点「游戏开始」进入赛丽亚房间的角色，由 GM 邮件发放 参数 点券（默认 1000，范围 1~9999999）；没进游戏的角色不发，同一角色同一天只发一次；邮件领取时点券直接充入账号点券", 1000, "每日点券 1-9999999"),
        new(15, "疯狂疲劳值（燃烧疲劳）", true, "累计疲劳触发阶段经验加成（[burning fatigue event param]）", 0, ""),
        new(16, "一个人怕孤单", true, "一个人怕孤单：设置独立时间段；玩家与不少于 N 名游戏好友（已添加好友）或公会成员累计组队通关指定地区（可填 全地区，或 天空之城、格兰之森 等多个地区）副本 X 次后，系统邮件一次性赠送指定物品 Y 个；每次符合条件的通关额外奖励金币（默认 0）与点券（默认 0）；单人 、好友/公会成员不足 N 名、地区不符、未在活动时间内通关均不计数；GM 每次保存/调整（含取消勾选）都会刷新活动时间并重置累计进度。", 0, "组队累计通关配置（独立配置区）"),
        new(17, "商城奖励", true, "自定义模拟：点券商城消费按 参数% 返还点券（默认 5%）", 5, "返还比例 %"),
        new(19, "黄金卡牌活动", true, "自定义模拟：通关结算的黄金翻牌免费（费用 0）", 0, ""),
        new(24, "师徒情深与恩断义绝", true,
            "形成师徒：徒弟获得三个装备自选奖励（只能选装备、不能留空）；师父获得设定金币 + 点券。解除师徒：活动生效期间师徒双方各自向系统支付设定金币，任一方金币不足则无法解除；时间段外发生的不奖励、不收费，活动开始前已是师徒的不补发奖励。",
            0, "无参数（配置在下方）"),
        new(25, "快速组队奖励经验", true, "2 人及以上组队时经验 +参数%（默认 20%，不区分组队来源）", 20, "经验加成 %"),
        new(29, "层层阻力，寸步难行", true, "层层阻力，寸步难行：开启后（可设单独时间段，只在该时段内生效）—— 玩家每被其他玩家列入黑名单 1 次 = 累计 1 层（按累计被拉黑次数计算，只增不减；解除拉黑 / 自动衰减都不扣层数），按层数叠加惩罚：HP恢复量、MP恢复量、力量、智力、体力、精神、回避率 7 项属性各按「配置值×层数」向下扣减（最低扣到 0，回避率可扣为负）；商城消费点券手续费 +配置%×层数（在原价基础上额外收取，凑整向上）、各类交易手续费（拍卖行、玩家摆摊、玩家间直接交易）原费率 +配置%×层数（总费率封顶 100%）；填 0 表示该项不惩罚；活动关闭或时段外全部恢复原状，在线角色约 1 秒内自动重新下发角色面板。", 0, ""),
        new(30, "升级成长有礼活动", true, "升级成长有礼活动：开启后按 GM 的设置对命中职业过滤的角色发放成长奖励 —— 职业过滤框可填 全职业 / 鬼剑士 / 神枪手 / 圣职者 / 剑魂 / 阿修罗 / 剑圣 等（可填多个，逗号分隔；填入有效职业后灯亮生效，留空不生效）；活动可设单独时间段（年月日时至年月日时）；6 组「升至 X 级赠送奖励」+ 1 组「每升 N 级赠送奖励」+「完成初次转职奖励」+「完成一次觉醒奖励」；奖励由系统邮件发放（物品名称 + 数量，留空或 0 = 0 参数不发放）；活动期间角色达到目标等级 / 已转职 / 已觉醒且本轮未领过即补发一次；GM 每次保存/调整（含取消勾选）都会刷新活动时间并重置本轮领取记录；关闭活动后停止核对与发奖（配置保留，下次勾选沿用）。【s255 修正】必须是本轮活动生效期间实际达成（升级跨过目标等级、由未转职变为已转职、由未觉醒变为已觉醒）才发奖；活动生效前已经达到的等级 / 已完成的转职或觉醒不会补发，角色在本轮首次核对时只记录当前基线状态。", 0, ""),
        new(32, "武侠剧·实战格斗家的规则活动", true, "自定义模拟：决斗场胜利额外 +参数 胜点（默认 1）", 1, "胜利胜点 1-20"),
        new(33, "公会战活动", true, "自定义模拟：通关发放的公会经验 +参数%（默认 50%）", 50, "公会经验加成 %"),
        new(36, "黄金哥布林", true, "副本房间乱入活动怪物（黄金哥布林）", 0, ""),
        new(38, "免费创建公会", true, "创建公会手续费为 0 金币", 0, ""),
        new(39, "死亡/迷妄之塔胜点活动", true, "自定义模拟：亡者峡谷塔 APC 胜点 +参数%（默认 50%）", 50, "胜点加成 %"),
        new(40, "COF 指数活动", true, "自定义模拟：通关经验的 COF 指数惩罚减免 参数%（默认 50%）", 50, "减免 %"),
        new(41, "角色活动", true, "该角色进入地下城每消耗 30 点疲劳时邮件发奖：30/60/90 点各发 精力充沛饮料×2/×4/×6，120 点发 无限挑战活动抽奖券×1，同日跨 156 点发 无限挑战 - 疲劳恢复剂×1。当日职业 0-6：0鬼剑士 1格斗家 2神枪手 3魔法师 4圣职者 5暗夜使者 6全职业（含转职及一次觉醒的职业，例如剑魂、剑圣）；允许填 1/2 等多数字组合。", CharacterDayRules.JobUnspecified, "当日职业 0-6：0鬼剑士 1格斗家 2神枪手 3魔法师 4圣职者 5暗夜使者 6全职业（含转职及一次觉醒的职业，例如剑魂、剑圣）；允许填 1/2 等多数字组合"),
        new(42, "禁止街头争霸活动", true, "自定义模拟：决斗场胜利的决斗经验 +参数%（默认 50%）", 50, "决斗经验加成 %"),
        new(43, "暗夜使者升级活动 / 越战越勇", true, "暗夜使者升级活动 / 越战越勇：开启后，暗夜使者（职业 6，含转职 / 一次觉醒职业）每升 N 级由系统邮件发放一次「设定金币 + 点券 + 随机 1 件 1~60 级指定品质装备」—— 品质可填 全（六档全部）或 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者（可填多个，如 普通/高级/神器，逗号或斜杠分隔；留空 = 只发金币点券不发装备）；档位为 N、2N、3N…（不超过 60 级），必须是本轮活动生效期间实际升级跨过的档位才发奖（首次核对只记录当前等级基线，不补发旧等级；GM 每次保存/调整（含取消勾选）都会刷新活动时间并重置基线）；金币 / 点券填 0 = 不发该项；关闭活动后停止核对与发奖（配置保留，下次勾选沿用）。", 0, ""),
        // 以下 15 个 id 在 ACT8 客户端 noti 120 登记表里存在、但 dnf.str 没有官方横幅文案（原版「未识别活动」）。
        // s154：不再叫「未识别活动（xx）」并照抄同一句掉率说明，改为互不重复的掉率主题名；数值语义不变（DropBonus，独立开关、互相累加）。
        new(49, "开始注重打扮", true, "开始注重打扮：开启后（可设单独时间段，只在该时段内生效）—— 玩家每购买 2 件高级时装（点券商城购买高级装扮，成功率校验通过的入包件数累计，2 件折算 1 次），随机赠送 1 张装扮兑换券：普通装扮兑换券(7天 / 30天 / 无期限)、高级装扮兑换券(7天 / 30天 / 无期限)、稀有装扮兑换券；7 项概率由 GM 在面板手动填写（最多 3 位小数、合计必须为 1），系统邮件发放；仅在本轮活动生效期间实际购买才累计，活动开始前 / 时段外购买的不计入；GM 每次保存/调整活动（含取消勾选）会刷新活动时间并重置本轮购买件数。", 0, ""),
        new(52, "炽星魔盒的挑衅", true, "自定义模拟：炽星魔盒的挑衅 —— 玩家每消耗设定数量的魔锤，获得设定数量的炽星魔盒（系统邮件，可重复触发）", 0, "每消耗魔锤数 / 炽星魔盒数"),
        new(53, "与圣职者组队", true, "队伍中有圣职者（职业 4）时经验 +参数%（默认 20%）", 20, "经验加成 %"),
        // s158：ACT8 客户端没有女枪手（job 5 无法创建），本活动并非 ACT8 客户端 dnf.str/NOTI120 文案，而是 Citris 服务端模拟活动；
        // 改判为 ACT8 实际存在的女性职业（格斗家 1 / 魔法师 3 / 暗夜使者 6），名称同步改为「女性职业组队活动」。
        new(54, "女性职业组队活动", true, "队伍中有女性职业（格斗家 1 / 魔法师 3 / 暗夜使者 6）时经验 +参数%（默认 20%；ACT8 无女枪手，s158 由「女枪手组队活动」改判）", 20, "经验加成 %"),
        new(56, "为了变强", true, "为了变强：开启后（可设单独时间段，只在该时段内生效）—— 玩家每获得 1 张神器品质的卡片（怪物卡片，PVF [rarity] 3，任意副本地面拾取入包），随机获得 1 张强化券（+5 / +7 / +8 / +10 / +12 装备强化券，5 项概率由 GM 在面板手动填写、最多 3 位小数且合计必须为 1），系统邮件发放；每名角色（按角色名统计）每个活动周期内最多触发次数也由 GM 手动填写；一次拾取多张卡片时按剩余次数依次触发；仅在本轮活动生效期间实际拾取入包才触发，活动开始前/时段外获得的不计入；GM 每次保存/调整活动（含取消勾选）会刷新活动时间并重置本轮次数；关闭活动后停止触发。", 0, ""),
        new(57, "消费陷阱与拍卖行的保护费", true, "消费陷阱与拍卖行的保护费：开启后（可设单独时间段，只在该时段内生效）—— ①拍卖行上架押金按 GM 设置的金币收取（留空 = 系统默认 10,000 金币；填 0 = 免押金；押金按上架时的数值记录，未成交/到期按该笔记录退还，撤单不返还押金，成交随货款返还）；②拍卖行成交手续费按 GM 设置的 % 收取（留空 = 系统默认：普通 5%、有拍卖行优惠券 3%；0~100 字面生效，0 = 免手续费；按上架时的费率记录结算）；③商城中售商品按 GM 设置的「X 折」或「上涨 X%」结算（二选一；留空 = 系统原价；折扣范围 1~10 折，上涨 0~1000%）；活动关闭或时段外全部恢复系统默认。注：商城调价仅改变服务端实际扣费，客户端商品面板的标价仍显示 PVF 原价，购买时聊天栏会提示实付金额。", 0, ""),
        new(58, "105度的宝库", true, "105度的宝库：开启后按 GM 配置的频道（全频道 或 指定频道，互斥）、副本范围（全地下城 或 指定地区，互斥）、掉落物品（最多 5 件）、掉落概率（0~100%），以及怪物条件（普通怪/精英怪/将领/领主，留空=全部普通怪不含深渊；深渊难度，留空=全部深渊）—— 击杀命中的怪物时，每个已配置物品独立按设定概率额外掉落；未配置物品 / 未选频道 / 未选地区 / 概率 0% 时不生效。", 100, "掉落概率 %（0~100）"),
        new(59, "天空套的合同旅途", true, "天空套的合同旅途：开启后全服装扮合成（时装合成器 / 远古合成器的随机合成，不含 GM 一次性必中）合成出稀有装扮（天空套）的概率按 GM 设置的百分比判定 —— 中间列指针（滑块）+ 方框设 0~100 整数：0% = 永不出稀有（只出普通装扮），100% = 必中稀有（同部位天空套）；默认 / 留空 = 系统合成率（不干预，按原版 compoundavatar.etc 概率判定）；关闭后同样恢复系统合成率。活动 59 开启期间内辅管家巅峰模式 模块5 锁定：管家合成必中率无法保存也不生效（GM 每次保存/调整本活动（含取消勾选）同时清空全服所有角色的管家 模块5 合成必中率，内辅自动取消勾选），全服只按本活动判定；活动 59 关闭后管家 模块5 才可重新设置并生效。", EventComposeRateRules.SystemRate, "天空套合成率 %（0~100，留空 = 系统合成率）"),
        new(60, "装备强化乐翻天", true, "装备强化乐翻天：开启后全服装备强化（凯丽普通强化，不含强化必成券 / 增幅）的成功率按 GM 设置的百分比判定 —— 右侧列指针（滑块）+ 方框设 0~100 整数：0% = 必定失败，100% = 必定成功；默认 / 留空 = 系统强化率（不干预，按原版成功率判定）；关闭后同样恢复系统强化率。活动 60 开启期间内辅管家巅峰模式 模块4 锁定：管家强化成功率无法保存也不生效（GM 每次保存/调整本活动（含取消勾选）同时清空全服所有角色的管家 模块4 强化成功率，内辅自动取消勾选），全服只按本活动判定；活动 60 关闭后管家 模块4 才可重新设置并生效。", EventEnhanceRateRules.SystemRate, "强化成功率 %（0~100，留空 = 系统强化率）"),
        // s211：64#/65# 由「掉率加成」改为六品质装备爆率调整（GM 在右侧六品质下方分别填百分比，六档合计 = 100%）。
        new(64, "副本夺宝", true, "副本夺宝：开启后可按 GM 设置的六品质爆率调整【地下城所有副本（不含深渊）】的装备掉落品质 —— 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者（右侧六个品质下方分别填入百分比，六档合计必须 = 100%）；怪物掉落与通关翻牌的装备品质均按此爆率判定；关闭后恢复 PVF 原版品质表。注意：深渊副本 / 深渊派对 / 深渊赐福的掉落不受本活动影响（由 65 深渊赐福 控制）。", 0, ""),
        new(65, "深渊赐福", true, "深渊赐福：开启后可按 GM 设置的六品质爆率调整【地下城所有副本深渊模式】的装备掉落品质 —— 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者（右侧六个品质下方分别填入百分比，六档合计必须 = 100%）；适用于全部深渊派对掉落，含 8+2 格兰之森 / 洛兰 / 洛兰深处；优先级高于内辅四档深渊爆率；关闭后恢复内辅四档 / 原版深渊爆率。注意：普通（非深渊）副本掉落不受本活动影响（由 64 副本夺宝 控制）。", 0, ""),
        new(66, "骑士源助力活动", true, "s209：骑士源助力（原「成长礼包」改版，由 WebGM 右侧专属面板配置）—— 设置活动时段（10 分钟~2 小时）与 8 位骑士各 2 个据点频道（共 16 个、互不重复）；活动期间在游侠凯莉商店以 50,000 金币出售 8 枚骑士币（购买后不可交易/不可出售，单角色上限 999 枚）；开窗至结束前 60 秒可买，同时按据点频道统计怪物击杀（深渊 APC 计入、不按等级加权、每角色每小时上限 3,600）；窗口内每 10 分钟（短场次自适应）全服播报一次胜率排行；结束前 60 秒快照并停售，结束时刻按击杀排名（前 4 涨、后 4 扣，胜率区间 10%~20%）加权抽取获胜骑士，清空全部骑士币，并按快照向持有获胜骑士币的角色邮件发放奖励（每枚 6×47,500 = 285,000 金币）", 0, ""),
        new(67, "天界的神力", true, "天界的神力：开启后按 GM 设置的 14 项角色面板属性赋能（HP / MP / 力量 / 智力 / 体力 / 精神 / 回避率 / HP恢复量 / MP恢复量 / 硬直 / 火·冰·光·暗属性抗性）对角色生效 —— 每项属性下方单独填可生效频道（留空 = 全频道生效，多个频道用逗号或斜杠分隔，如 06,23），仅当角色当前所在频道命中时该项生效；修改保存后在线角色立即重发角色面板，离线角色下次登录生效；关闭后全部属性调整立即失效（不再影响物品掉落率）。活动 67 开启期间内辅管家「上帝模式」属性赋能锁定：无法保存也不生效（GM 每次保存/调整本活动（含取消勾选）同时清空全服所有角色的管家属性调整，内辅读到锁定后自动清空并提示），全服只按本活动判定；活动关闭后管家才可重新设置并生效。", 0, ""),
        new(69, "谁是幸运儿？", true, "谁是幸运儿？：开启后，每隔 GM 设定的分钟数（如 30 分钟），在该间隔的整数倍整点时刻（如开启后的第 30、60、90… 分钟）从全服当前在线角色中随机抽取 GM 设定人数的幸运儿（默认 0 人 = 不结算；最多 999 人），每人由系统邮件发放设定金币与点券；整点抽取严格在活动开启后到点且活动仍生效时执行 —— 若活动在第 28 分钟被 GM 关闭或时段提前结束，则第 30 分钟不结算、不补抽；若是到期当秒服务器未运行/无人触发导致错过整点，也视为错过不补抽。关闭活动后停止抽取与发奖（配置保留，重新勾选开启后按新的开启时间重新起算）。", 0, ""),
        new(70, "来自阿拉德的先辈们", true, "来自阿拉德的先辈们：开启后，每隔 GM 设定的分钟数（如 30 分钟），在该间隔的整数倍整点时刻（如开启后的第 30、60、90… 分钟）向全服当前在线玩家发放 GM 选择的 APC 人偶消耗品（只能选本服 PVF 中的 APC 人偶，如 阿甘左 / G.S.D / 德利拉 等；可填 1~10 种，每种分别设置数量 1~1000 个），由系统邮件发放；整点当秒活动仍生效才结算 —— 若提前被 GM 关闭或时段提前结束，到点不结算、不补抽；关闭活动后停止发放（配置保留，重新勾选开启后按新的开启时间重新起算）。", 0, ""),
        new(71, "COS装扮狂欢节", true, "COS装扮狂欢节：开启后（可设单独时间段，只在该时段内生效）—— 玩家在活动生效期间累计在线达到 GM 设定的分钟数（1~65535 分钟），从本服 PVF 的 17 种 COS 类消耗品（[disguise]：COS变装玩具 5 种、哥布林 / 圣诞 / 牛头怪 / 婚纱 COS 12 种）中随机抽取 GM 设定的 N 种（1~10 种）不同物品，第 1~N 种分别按 GM 设定的各自数量（1~100 个）由系统邮件发放；每个角色本轮仅发一次，必须在活动生效期间实际累计达到设定分钟数才发放（活动开始前 / 时段外在线不计入，时段结束仍未达到则不发）；GM 每次保存/调整活动会刷新活动时间并重置本轮累计进度；关闭活动后停止累计与发奖（配置保留，下次勾选沿用）。", 0, ""),
        new(72, "五罐朝贺", true, "五罐朝贺：开启后（可设单独时间段，只在该时段内生效）—— 玩家每消耗 GM 设定的疲劳值（1~65535 点），获得 金罐、木罐、水罐、火罐、土罐 的袖珍罐（本服 PVF 五色齐全的首饰类事件袖珍罐：土罐 7195 / 火罐 7196 / 木罐 7197 / 水罐 7198 / 金罐 7199）各 GM 设定数量（1~1000 个），由系统邮件发放；可重复触发（每消耗满 X 点发一轮）；仅活动生效期间实际消耗的疲劳值才计入（活动开始前 / 时段外 / 关闭后消耗的不算），必须在活动生效期间消耗满 X 点才发奖；GM 每次保存/调整活动会刷新活动时间并重置本轮累计消耗进度；关闭活动后停止累计与发奖（配置保留，下次勾选沿用）。", 0, ""),
        new(73, "勤劳的你", true, "勤劳的你：开启后（可设单独时间段，只在该时段内生效）—— 玩家在活动生效期间累计完成 GM 设定的任务数（1~65535 个），其中任务类型可选 主线 / 支线 / 重复 / 成就 / 每日（可多选，只统计勾选的类型），即可获得 GM 设定的金币 + 点券（至少一项大于 0），由系统邮件发放；每个角色本轮仅发一次，必须在活动生效期间实际完成任务达到设定数量才发放（活动开始前 / 时段外完成的不计入，时段结束仍未达到则不发）；GM 一键完成任务不计入；GM 每次保存/调整活动会刷新活动时间并重置本轮累计进度；关闭活动后停止累计与发奖（配置保留，下次勾选沿用）。", 0, ""),
        new(74, "双倍金币卡", true, "通关结算黄金翻牌双倍概率 = 参数/10000（默认 10000 = 必触发）", 10000, "触发概率（万分比）"),
        new(75, "情侣经验活动", true, "队伍男女搭配时经验 +参数%（默认 20%）", 20, "经验加成 %"),
        new(76, "赛丽亚的呵护", true, "赛丽亚的呵护：开启后（可设单独时间段，只在该时段内生效）—— 玩家在赛丽亚的房间（本服 PVF 对应艾尔文防线城镇 1 / 区域 0，Seria 所在城镇）累计在线满 GM 设定的分钟数（1~65535 分钟），赠送 黑、白、红、蓝、无、金 色小晶块各 GM 设定数量（分别 1~1000 个；黑 3033 / 白 3034 / 红 3035 / 蓝 3036 / 无 3037 / 金 3262），由系统邮件发放；每个角色本轮仅发一次，必须在活动生效期间实际在赛丽亚的房间累计在线满设定分钟数才发放（活动开始前 / 时段外 / 不在赛丽亚房间的在线时间均不计入，时段结束仍未达到则不发）；GM 每次保存/调整活动会刷新活动时间并重置本轮累计进度；关闭活动后停止累计与发奖（配置保留，下次勾选沿用）。", 0, ""),
        new(77, "阿拉德嘉年华·全民夺宝", true, "自定义模拟：嘉年华全民夺宝 —— 全服物品掉落率 +参数%（默认 5%；同类掉率加成独立开关、数值累加，合计封顶 +300%）", 5, "掉率加成 %"),
        new(102, "抑制经验道具", true, "通关结算时抑制经验道具加成（1.5 倍等）", 0, ""),
    ];
#endif

    public EventEffects Effects { get; private set; } = new();
    public List<EventState> Active { get; private set; } = [];
    public List<ushort> Unsupported { get; private set; } = [];
    public List<ushort> ClientOnly { get; private set; } = [];

    public static bool HasClientHandler(ushort id) => Array.IndexOf(ClientHandlerIds, id) >= 0;

    public static Definition? Find(ushort id)
    {
        foreach (var definition in Definitions)
        {
            if (definition.Id == id)
                return definition;
        }
        return null;
    }

    public static CatalogEntry? FindCatalogEntry(ushort id)
    {
        foreach (var entry in Catalog)
        {
            if (entry.Id == id)
                return entry;
        }
        return null;
    }

    public static bool SupportsParameter(ushort id)
    {
        var definition = Find(id);
        if (definition is null)
            return false;
        return definition.Value.Kind is Effect.ClearExperience or Effect.ItemDrop or Effect.CoupleExperience or
            Effect.FemaleGunnerParty or Effect.DoubleGoldCard or Effect.FreeCoinDaily or Effect.PartyExperience or
            Effect.QuickPartyExperience or Effect.PriestPartyExperience or
            Effect.MaxFatigueBonus or Effect.NewCharacterGift or Effect.NoviceClearExp or Effect.PvpWinPointsFlat or
            Effect.BoxExtraRoll or Effect.DailyCeraMail or Effect.ExtraGoldCardMail or Effect.ShopRebate or
            Effect.PvpWinPointsPercent or Effect.GuildExperience or Effect.TowerWinPoints or Effect.CofRelief or
            Effect.CharacterDay or Effect.PvpExperience or Effect.DropBonus or
            Effect.EnhanceSuccessRate or Effect.ComposeRareRate or Effect.TreasureVault or Effect.MentorBond;
        // s258：29#（层层阻力）与 43#（暗夜使者升级）改走专属配置表，不再是参数型活动。
        // s259：69#（谁是幸运儿？）与 70#（来自阿拉德的先辈们）也改走专属配置表，不再是参数型活动。
    }

    public bool Replace(IReadOnlyList<EventState> records, IReadOnlyList<EventGiftItem>? newCharGift = null, IReadOnlyList<byte>? guideChannels = null, IReadOnlyList<string>? potKeywords = null, IReadOnlyList<ushort>? potItems = null, bool enhanceFreeCost = false, bool composeFreeCost = false, EventVaultConfig? vault = null, IReadOnlyList<EventOnlineReward>? onlineRewards = null, EventGrowthConfig? growth = null, EventProtectionFeeConfig? protectionFee = null, EventPartyClearConfig? partyClear = null, EventMentorConfig? mentorBond = null, EventStubbornConfig? stubbornLayers = null, EventThiefLevelConfig? thiefLevel = null, EventLuckyConfig? luckyDraw = null, EventApcDollConfig? apcDolls = null, EventCosPartyConfig? cosParty = null, EventFivePotsConfig? fivePots = null, EventAmazingBoxConfig? amazingBox = null, EventDiligentConfig? diligent = null, EventSeriaCareConfig? seriaCare = null, EventPowerCardsConfig? powerCards = null, EventDressUpConfig? dressUp = null)
    {
        var nextEffects = new EventEffects();
        var nextActive = new List<EventState>();
        var nextUnsupported = new List<ushort>();
        var nextClientOnly = new List<ushort>();
        bool hasEnhanceEvent = false, hasComposeEvent = false;   // s238：活动 60 / 59 是否在生效快照内（决定免金币免材料是否跟快照走）

        ushort previous = 0;
        foreach (var ev in records)
        {
#if VANILLA
            bool vanillaKnown = false;
            for (int ci = 0; ci < Catalog.Length; ci++)
                if (Catalog[ci].Id == ev.Id) { vanillaKnown = true; break; }
            if (!vanillaKnown) return false;
#endif
            // s202：id=13 点券狂欢活动的参数放宽到 int（1~9,999,999），其它活动仍守 16 位参数上限。
            int parameterLimit = ev.Id == 13 ? EventCeraPartyRules.MaxDailyCera : ushort.MaxValue;
            if (ev.Id == 0 || ev.Id <= previous || ev.Parameter1 < -1 || ev.Parameter1 > parameterLimit)
                return false;
            previous = ev.Id;

            var found = Find(ev.Id);
            if (found is null)
            {
                if (HasClientHandler(ev.Id))
                {
                    nextActive.Add(new EventState { Id = ev.Id, Parameter1 = -1, Parameter2 = 0 });
                    nextClientOnly.Add(ev.Id);
                }
                else
                {
                    nextUnsupported.Add(ev.Id);
                }
                continue;
            }

            var definition = found.Value;
            int paramValue = ev.Parameter1 < 0 ? definition.DefaultParameter : ev.Parameter1;
            ushort value = paramValue > ushort.MaxValue ? ushort.MaxValue : (ushort)paramValue;
            switch (definition.Kind)
            {
                case Effect.UnlimitedFatigue:
                    nextEffects.UnlimitedFatigue = true;
                    break;
                case Effect.HellSummon:
                    // s175：10# 105度深渊召唤活动 —— 开启即放开 10 张图的深渊入口（每次进入扣 20 万金币由入图处处理）。
                    nextEffects.HellSummon = true;
                    break;
                case Effect.BurningFatigue:
                    nextEffects.BurningFatigue = true;
                    break;
                case Effect.ClearExperience:
                    nextEffects.ClearExperiencePercent = value;
                    break;
                case Effect.ItemDrop:
                    nextEffects.ItemDropRatio = value;
                    break;
                case Effect.SuppressExperienceItem:
                    nextEffects.SuppressExperienceItem = true;
                    break;
                case Effect.CoupleExperience:
                    nextEffects.CoupleExperiencePercent = value;
                    break;
                case Effect.KnightDuel:
                    // s209：66# 骑士源助力活动 —— 仅置活动横幅标记（玩法由 KnightDuel 引擎独立驱动）。
                    nextEffects.KnightDuel = true;
                    break;
                case Effect.FemaleGunnerParty:
                    nextEffects.FemaleGunnerPartyPercent = value;
                    break;
                case Effect.DoubleGoldCard:
                    if (value > 10000) return false;
                    nextEffects.DoubleGoldCardChance = value;
                    break;
                case Effect.EventMonsters:
                    nextEffects.EventMonsters = true;
                    break;
                case Effect.SeriaDecoration:
                    nextEffects.SeriaDecoration = true;
                    break;
                case Effect.FreeCoinDaily:
                    if (value < 1 || value > 10) return false;
                    nextEffects.FreeCoinDailyLimit = value;
                    break;
                case Effect.PartyExperience:
                    if (value > 200) return false;
                    nextEffects.PartyExperiencePercent = value;
                    break;
                case Effect.QuickPartyExperience:
                    if (value > 200) return false;
                    nextEffects.QuickPartyExperiencePercent = value;
                    break;
                case Effect.PriestPartyExperience:
                    if (value > 200) return false;
                    nextEffects.PriestPartyExperiencePercent = value;
                    break;
                case Effect.FreeGuildCreation:
                    nextEffects.FreeGuildCreation = true;
                    break;
                // —— 34 项原「仅客户端展示」活动的自定义模拟效果 ——
                case Effect.MaxFatigueBonus:
                    if (value < 1 || value > 300) return false;
                    nextEffects.MaxFatigueBonus = value;
                    break;
                case Effect.NewCharacterGift:
                    if (value < 1 || value > 10) return false;
                    nextEffects.NewCharacterGiftCoins = value;
                    break;
                case Effect.NoviceClearExp:
                    if (value < 1 || value > 200) return false;
                    nextEffects.NoviceClearExpPercent = value;
                    break;
                case Effect.PvpWinPointsFlat:
                    if (value < 1 || value > 20) return false;
                    nextEffects.PvpWinPointsFlat = (ushort)Math.Min(100, nextEffects.PvpWinPointsFlat + value);
                    break;
                case Effect.BoxExtraRoll:
                    // s199：id=12 土罐改版 —— 参数=开启 GM 关键词匹配道具（含魔盒 / 随机盒 / 袖珍罐等随机开启类消耗品）时的额外多抽次数（s200：上限 3 → 999，可填 99 / 199 等）；
                    // 主奖励进背包，多抽出的奖励走 GM 邮件；作用对象由 PotKeywords（dnf_event_pot_keywords）+ 旧 PotItems 决定。
                    if (value < 1 || value > 999) return false;
                    nextEffects.BoxExtraRolls = value;
                    break;
                case Effect.DailyCeraMail:
                    // s201：id=13 点券狂欢活动 —— 参数 = 每个进入赛丽亚房间的角色每天由 GM 邮件发放的点券数（默认 1000）；s202：上限 65535 → 9,999,999。
                    if (paramValue < 1 || paramValue > EventCeraPartyRules.MaxDailyCera) return false;
                    nextEffects.DailyCeraReward = paramValue;
                    break;
                case Effect.ExtraGoldCardMail:
                    if (value < 1 || value > 5) return false;
                    nextEffects.ExtraGoldCardMailCount = (ushort)Math.Min(10, nextEffects.ExtraGoldCardMailCount + value);
                    break;
                case Effect.ShopRebate:
                    if (value < 1 || value > 100) return false;
                    nextEffects.ShopRebatePercent = value;
                    break;
                case Effect.FreeGoldCard:
                    nextEffects.FreeGoldCard = true;
                    break;
                case Effect.PvpWinPointsPercent:
                    if (value < 1 || value > 200) return false;
                    nextEffects.PvpWinPointsPercent = value;
                    break;
                case Effect.GuildExperience:
                    if (value < 1 || value > 200) return false;
                    nextEffects.GuildExpPercent = value;
                    break;
                case Effect.TowerWinPoints:
                    if (value < 1 || value > 200) return false;
                    nextEffects.TowerWinPointsPercent = value;
                    break;
                case Effect.CofRelief:
                    if (value < 1 || value > 100) return false;
                    nextEffects.CofPenaltyReliefPercent = value;
                    break;
                case Effect.CharacterDay:
                    // s332：参数 = 当日职业集合位图（bit0..bit5 ↔ 职业 0..5，bit6 = 全职业；65535 = 默认全职业）。
                    // GM 面板填 0-6 单值或 "1/2" 多数字组合（前端编码为位图：如 1/2 → 2|4=6，6 → 64）。
                    if (value != CharacterDayRules.JobUnspecified && value > CharacterDayRules.JobMaskMax)
                        return false;
                    nextEffects.CharacterDay = true;
                    nextEffects.CharacterDayJob = value == CharacterDayRules.JobUnspecified ? (short)-1 : (short)value;
                    break;
                case Effect.PvpExperience:
                    if (value < 1 || value > 200) return false;
                    nextEffects.PvpExpPercent = value;
                    break;
                case Effect.ClearExpBonus:
                    // s258：43# 原「全职业通关经验 +30%」已移除，改走 Effect.ThiefLevel（暗夜使者升级发奖，不走参数）。
                    break;
                case Effect.DropBonus:
                    if (value < 1 || value > 100) return false;
                    nextEffects.DropPercentBonus = (ushort)Math.Min(300, nextEffects.DropPercentBonus + value);
                    break;
                // s229：60# 装备强化乐翻天 —— 参数 = 全服装备强化成功率 %（0..100 字面成功率：0 = 必定失败，100 = 必定成功）；
                // 65535（默认 / 未设置）= 系统强化率（不干预，走原版成功率判定）；其它 >100 的值为非法参数。
                case Effect.EnhanceSuccessRate:
                    hasEnhanceEvent = true;   // s238：活动 60 在快照内（含系统率）→ 免金币免材料也按事件配置走
                    if (value == EventEnhanceRateRules.SystemRate)
                    {
                        nextEffects.EnhanceSuccessPercent = -1;
                        break;
                    }
                    if (value > EventEnhanceRateRules.MaxPercent) return false;
                    nextEffects.EnhanceSuccessPercent = value;
                    break;
                // s232：59# 天空套的合同旅途 —— 参数 = 全服装扮合成出稀有装扮（天空套）的概率 %（0..100 字面成功率：0 = 永不出稀有，100 = 必中稀有）；
                // 65535（默认 / 未设置）= 系统合成率（不干预，走原版 compoundavatar.etc 概率）；其它 >100 的值为非法参数。
                case Effect.ComposeRareRate:
                    hasComposeEvent = true;   // s238：活动 59 在快照内（含系统率）→ 免金币免材料也按事件配置走
                    if (value == EventComposeRateRules.SystemRate)
                    {
                        nextEffects.ComposeRarePercent = -1;
                        break;
                    }
                    if (value > EventComposeRateRules.MaxPercent) return false;
                    nextEffects.ComposeRarePercent = value;
                    break;
                // s211：64# 副本夺宝 / 65# 深渊燃魂 —— 六品质爆率存 dnf_event_quality_rates（不走参数）；
                // 只要活动出现在生效快照里，CharacterStore.ReadEventRuntimeCore 就会读表并覆盖品质阈值，这里无需其它效果位。
                case Effect.NormalQualityRates:
                case Effect.HellQualityRates:
                    break;
                // s244：58# 105度的宝库 —— 参数 = 掉落概率 0..100 整数；范围/物品/怪物条件存 dnf_event_vault。
                case Effect.TreasureVault:
                    if (value > 100) return false;
                    nextEffects.TreasureVault = vault?.Clone() ?? new EventVaultConfig();
                    nextEffects.TreasureVault.Probability = value;
                    break;
                // s252：67# 天界的神力 —— 14 项属性与频道存 dnf_event_god_stats（不走参数）；活动出现在生效快照里时由 ReadEventRuntimeCore 读表并 Apply。
                case Effect.DivinePower:
                    break;
                // s258：29# 原「累计在线有奖活动」已替换为「层层阻力，寸步难行」（Effect.StubbornLayers），不再读取分钟数与旧在线奖励。
                case Effect.OnlineReward:
                    break;
                // s254：30# 升级成长有礼活动 —— 配置（职业过滤 / 6 组升至等级奖励 / 每升 N 级 / 初次转职 / 一次觉醒）存 dnf_event_growth + dnf_event_growth_milestones；不走参数。
                case Effect.GrowthReward:
                    nextEffects.GrowthReward = growth?.Clone() ?? new EventGrowthConfig();
                    break;
                // s255：57# 消费陷阱与拍卖行的保护费 —— 配置（拍卖行押金/手续费、商城中售商品折扣或上涨）存 dnf_event_protection_fee；不走参数。
                case Effect.ProtectionFee:
                    nextEffects.ProtectionFee = protectionFee?.Clone() ?? new EventProtectionFeeConfig();
                    break;
                // s256：16# 一个人怕孤单 —— 配置（好友/公会人数、地区、目标次数、物品、金币、点券）存 dnf_event_party_clear；不走参数。
                // s315-A：Apply 不在 Replace 里做（Replace 是纯计算）——由完整快照读取入口 CharacterStore.ReadEventRuntimeCore 统一 Apply，
                //        避免 DungeonState 的「疲劳部分快照」Replace 把静态 Current 抹成 null。
                case Effect.PartyClear:
                    nextEffects.PartyClear = partyClear?.Clone();
                    break;
                // s257：24# 师徒情深与恩断义绝 —— 配置（徒弟 3 件装备、师父金币/点券、解约双方各付金币）存 dnf_event_mentor；不走参数。
                case Effect.MentorBond:
                    nextEffects.MentorBond = mentorBond?.Clone();
                    break;
                // s258：29# 层层阻力，寸步难行 —— 配置（7 项属性每层扣减 + 商城点券手续费 + 交易手续费）存 dnf_event_stubborn；不走参数。
                case Effect.StubbornLayers:
                    nextEffects.StubbornLayers = stubbornLayers?.Clone();
                    break;
                // s258：43# 暗夜使者升级活动 / 越战越勇 —— 配置（每升 N 级金币/点券/随机装备品质）存 dnf_event_thief_level；不走参数。
                case Effect.ThiefLevel:
                    nextEffects.ThiefLevel = thiefLevel?.Clone();
                    break;
                // s259：69# 谁是幸运儿？ —— 配置（每隔 N 分钟 / 抽 N 人 / 金币 / 点券）存 dnf_event_lucky；不走参数。
                case Effect.LuckyDraw:
                    nextEffects.LuckyDraw = luckyDraw?.Clone();
                    break;
                // s259：70# 来自阿拉德的先辈们 —— 配置（每隔 N 分钟 / APC 人偶清单与数量）存 dnf_event_apc_dolls / dnf_event_apc_items；不走参数。
                case Effect.ApcDolls:
                    nextEffects.ApcDolls = apcDolls?.Clone();
                    break;
                // s260：71# COS装扮狂欢节 —— 配置（累计在线分钟数 / 随机种数 / 各自数量）存 dnf_event_cos_party + dnf_event_cos_counts；不走参数。
                case Effect.CosParty:
                    nextEffects.CosParty = cosParty?.Clone();
                    break;
                // s260：72# 五罐朝贺 —— 配置（每消耗 N 疲劳值 / 五色袖珍罐各 K 个）存 dnf_event_five_pots；不走参数。
                case Effect.FivePots:
                    nextEffects.FivePots = fivePots?.Clone();
                    break;
                // s264：52# 炽星魔盒的挑衅 —— 配置（每消耗 N 个魔锤 / 获得 K 个炽星魔盒）存 dnf_event_amazing_box；不走参数。
                case Effect.AmazingBox:
                    nextEffects.AmazingBox = amazingBox?.Clone();
                    break;
                // s261：73# 勤劳的你 —— 配置存 dnf_event_diligent；不走参数。
                case Effect.Diligent:
                    nextEffects.Diligent = diligent?.Clone();
                    break;
                // s262：76# 赛丽亚的呵护 —— 配置存 dnf_event_seria_care；不走参数。
                case Effect.SeriaCare:
                    nextEffects.SeriaCare = seriaCare?.Clone();
                    break;
                // s263：56# 为了变强 —— 配置存 dnf_event_power_cards（5 项概率千分比 + 每角色上限）；不走参数。
                case Effect.PowerCards:
                    nextEffects.PowerCards = powerCards?.Clone();
                    break;
                // s263：49# 开始注重打扮 —— 配置存 dnf_event_dress_up（7 项概率千分比）；不走参数。
                case Effect.DressUp:
                    nextEffects.DressUp = dressUp?.Clone();
                    break;
            }

            nextActive.Add(new EventState { Id = ev.Id, Parameter1 = -1, Parameter2 = 0 });
        }

        // s315-A：原来这里有 3 行全局静态 Apply（16/24/29）；挪到 CharacterStore.ReadEventRuntimeCore 里、Replace 成功后再统一 Apply。
        // 原因：Replace 还被「疲劳等局部快照」直接调用（参数只传 5 个、配置全是默认 null），在本函数里 Apply 会把全服 Current 误清空，
        // 导致活动 24 结师徒当场漏发奖、活动 16 组队通关偶发不计数（s315-A 实锤：16:48 一次接受师徒被清空窗口吃掉奖励，16:55 重试成功）。

        // s238：活动 60 / 59 的「免金币免材料」复选框（dnf_event_free_flags）：仅当对应活动在生效快照内才置位
        if (hasEnhanceEvent) nextEffects.EnhanceFreeCost = enhanceFreeCost;
        if (hasComposeEvent) nextEffects.ComposeFreeCost = composeFreeCost;
        if (nextEffects.DropPercentBonus > 0)
            nextEffects.ItemDropRatio *= 1.0 + nextEffects.DropPercentBonus / 100.0;

        // s195：id=5 自选物品（最多 3 种）——仅当活动 5 生效（NewCharacterGiftCoins > 0）时采用；清单为空则保留旧默认。
        if (nextEffects.NewCharacterGiftCoins > 0 && newCharGift is { Count: > 0 })
        {
            foreach (EventGiftItem gift in newCharGift)
            {
                if (nextEffects.NewCharacterGiftItems.Count >= 3)
                    break;
                if (gift.ItemId == 0 || gift.Count == 0)
                    continue;
                nextEffects.NewCharacterGiftItems.Add(gift);
            }
        }

        // s196：id=6 引导频道 —— 仅当活动 6 生效（NoviceClearExpPercent > 0）且 GM 配置了频道时采用；
        // 去重、升序、最多 64 个；列表为空时沿用旧规则（Lv ≤ 18 新手全频道）。
        if (nextEffects.NoviceClearExpPercent > 0 && guideChannels is { Count: > 0 })
        {
            foreach (byte ch in guideChannels)
            {
                if (ch == 0)
                    continue;
                if (nextEffects.GuideChannels.Count >= 64)
                    break;
                if (!nextEffects.GuideChannels.Contains(ch))
                    nextEffects.GuideChannels.Add(ch);
            }
            nextEffects.GuideChannels.Sort();
        }

        // s199：id=12 土罐改版 —— 仅当活动 12 生效（BoxExtraRolls > 0）时采用：
        //  · potKeywords（dnf_event_pot_keywords）：GM 填写的道具名称关键词（子串匹配，去空/去重，最多 16 个，单个 ≤ 64 字）；
        //  · potItems（dnf_event_pot_items）：s197 旧版按物品 ID 配置的罐类清单（WebGM 已迁移成关键词后为空，保留兼容）。
        if (nextEffects.BoxExtraRolls > 0)
        {
            if (potKeywords is { Count: > 0 })
            {
                foreach (string rawKeyword in potKeywords)
                {
                    string keyword = EventPotKeywordRules.NormalizeKeyword(rawKeyword);
                    if (keyword.Length == 0)
                        continue;
                    if (nextEffects.PotKeywords.Count >= EventPotKeywordRules.MaxKeywords)
                        break;
                    if (!nextEffects.PotKeywords.Exists(k => string.Equals(EventPotKeywordRules.Normalize(k), keyword, StringComparison.Ordinal)))
                        nextEffects.PotKeywords.Add(keyword);
                }
            }
            if (potItems is { Count: > 0 })
            {
                foreach (ushort potId in potItems)
                {
                    if (potId == 0)
                        continue;
                    if (nextEffects.PotItems.Count >= 16)
                        break;
                    if (!nextEffects.PotItems.Contains(potId))
                        nextEffects.PotItems.Add(potId);
                }
            }
        }

        Effects = nextEffects;
        Active = nextActive;
        Unsupported = nextUnsupported;
        ClientOnly = nextClientOnly;
        return true;
    }
}

/// <summary>
/// 运营活动怪物乱入条目（对应 event_monsters.h: EventMonsterRow）。
/// </summary>
public struct EventMonsterRow
{
    public ushort Monster;
    public byte Count;
    public byte RandomDrops;
    public byte SpecificDrops;
    public uint Weight;
}

/// <summary>
/// 运营活动怪物乱入抽取配置（对应 event_monsters.h: EventMonsterRules）。
/// </summary>
public sealed class EventMonsterRules
{
    public ushort Attempts { get; set; }
    public ushort Chance { get; set; }
    public uint TotalWeight { get; set; }
    public List<EventMonsterRow> Rows { get; } = [];
}

/// <summary>
/// 运营活动怪物解析与地下城房间分配器（对应 event_monsters.h）。
/// </summary>
public static class EventMonsterPlanner
{
    public static bool ReadEventMonsterRules(IReadOnlyList<int> values, out EventMonsterRules output)
    {
        output = new EventMonsterRules();
        if (values.Count == 0)
            return true;
        if (values.Count < 7 || ((values.Count - 2) % 5) != 0 ||
            values[0] < 0 || values[0] > byte.MaxValue ||
            values[1] < 0 || values[1] > 10000)
        {
            return false;
        }

        var rules = new EventMonsterRules
        {
            Attempts = (ushort)values[0],
            Chance = (ushort)values[1],
        };

        for (int i = 2; i < values.Count; i += 5)
        {
            if (values[i] <= 0 || values[i] > ushort.MaxValue ||
                values[i + 1] < 1 || values[i + 1] > byte.MaxValue ||
                values[i + 2] <= 0 ||
                values[i + 3] < 0 || values[i + 3] > byte.MaxValue ||
                values[i + 4] < 0 || values[i + 4] > byte.MaxValue ||
                (ulong)rules.TotalWeight + (ulong)values[i + 2] > uint.MaxValue)
            {
                return false;
            }

            var row = new EventMonsterRow
            {
                Monster = (ushort)values[i],
                Count = (byte)values[i + 1],
                Weight = (uint)values[i + 2],
                RandomDrops = (byte)values[i + 3],
                SpecificDrops = (byte)values[i + 4],
            };
            rules.Rows.Add(row);
            rules.TotalWeight += row.Weight;
        }

        output = rules;
        return true;
    }

    public static SortedDictionary<ushort, EventMonsterRow> PlanEventMonsters(
        EventMonsterRules rules,
        IReadOnlyList<ushort> rooms,
        Random random)
    {
        var plan = new SortedDictionary<ushort, EventMonsterRow>();
        if (rooms.Count == 0 || rules.TotalWeight == 0)
            return plan;

        for (uint i = 0; i < rules.Attempts; i++)
        {
            if (DungeonRandom.NextUInt32Inclusive(random, 0, 9999) >= rules.Chance)
                continue;

            uint weight = DungeonRandom.NextUInt32Inclusive(random, 0, rules.TotalWeight - 1);
            EventMonsterRow? selected = null;
            foreach (var row in rules.Rows)
            {
                if (weight < row.Weight)
                {
                    selected = row;
                    break;
                }
                weight -= row.Weight;
            }

            ushort room = rooms[DungeonRandom.NextInt32Inclusive(random, 0, rooms.Count - 1)];
            if (selected.HasValue)
            {
                // 原生 A66 在抽到重复房间时直接跳过，不覆盖也不重新抽取。
                plan.TryAdd(room, selected.Value);
            }
        }
        return plan;
    }
}

/// <summary>
/// 活动地下城耗票通关固定奖励发放规则（对应 event_dungeon_reward.h）。
/// </summary>
public static class EventDungeonRewardRules
{
    public delegate bool TryMakeItemRewardGrantDelegate(uint itemId, uint count, out QuestItemGrant grant);
    public delegate StoreItemResult StoreCardRewardDelegate(
        long characterId,
        List<QuestItemGrant> grants,
        uint gold,
        uint cost,
        out uint balance,
        List<CharacterItem> delivered);

    public static bool ReadEventDungeonClearRewardItems(
        string script,
        out bool isEventDungeon,
        out List<(uint ItemId, uint Count)> rewardItems)
    {
        isEventDungeon = false;
        rewardItems = [];

        var fields = DungeonScriptParser.ReadQuestFields(script);
        if (!DungeonScriptParser.QuestNumbers(fields, "[event dungeon]", out var eventFlag) ||
            eventFlag.Count > 1)
        {
            return false;
        }
        if (eventFlag.Count == 0 || eventFlag[0] == 0)
            return true;

        isEventDungeon = true;
        if (!DungeonScriptParser.QuestNumbers(fields, "[clear reward item]", out var items) ||
            (items.Count % 2) != 0)
        {
            return false;
        }

        for (int i = 0; i < items.Count; i += 2)
        {
            if (items[i] <= 0 || items[i + 1] <= 0)
            {
                rewardItems.Clear();
                return false;
            }
            rewardItems.Add(((uint)items[i], (uint)items[i + 1]));
        }
        return true;
    }

    public static bool GrantEventDungeonClearReward(
        long character,
        string script,
        bool ticketConsumed,
        ref bool awarded,
        List<CharacterItem> delivered,
        ref uint gold,
        TryMakeItemRewardGrantDelegate makeGrant,
        StoreCardRewardDelegate storeCardReward)
    {
        delivered.Clear();
        if (awarded || !ticketConsumed)
            return true;

        if (!ReadEventDungeonClearRewardItems(script, out bool isEventDungeon, out var items))
            return false;
        if (!isEventDungeon)
            return true;

        var grants = new List<QuestItemGrant>(items.Count);
        foreach (var (itemId, count) in items)
        {
            if (!makeGrant(itemId, count, out var grant))
                return false;
            grants.Add(grant);
        }

        if (grants.Count > 0)
        {
            if (storeCardReward(character, grants, 0, 0, out uint balance, delivered) != StoreItemResult.Ok)
                return false;
            gold = balance;
        }

        awarded = true;
        return true;
    }
}

/// <summary>
/// s177：GM 活动总开关 + 时间段启用状态（dnf_event_master 单行表 id=1）。
/// 语义：enabled=总开关（默认关）；下方 dnf_event_log 的勾选只是备选，总开关按下才生效。
/// 设了 start_time/end_time 时段时只在 [start,end) 内生效，超出结束时间即活动结束并自动回关（enabled 写 0）；
/// 未设时段时保持上一次总开关状态（长期生效直到手动关闭）。
/// </summary>
public sealed class EventMasterState
{
    public bool Enabled { get; set; }
    public long StartTime { get; set; }
    public long EndTime { get; set; }

    public bool HasWindow => StartTime > 0 && EndTime > StartTime;

    /// <summary>总开关开着且时段已过 → 需要自动回关。</summary>
    public bool WindowEndedAt(long now) => Enabled && HasWindow && now >= EndTime;

    /// <summary>指定时刻总开关是否放行活动（需 enabled，且落在时段内或未设时段）。</summary>
    public bool ActiveAt(long now) =>
        Enabled && (!HasWindow || (now >= StartTime && now < EndTime));

    /// <summary>off=总开关关闭；waiting=已开启但时段未到；on=生效中；ended=时段已结束（自动回关）。</summary>
    public string PhaseAt(long now)
    {
        if (HasWindow && now >= EndTime) return "ended";
        if (!Enabled) return "off";
        if (!HasWindow) return "on";
        if (now < StartTime) return "waiting";
        return "on";
    }
}

/// <summary>
/// s208：单个活动的「单独时间段开关」（dnf_event_windows，一行一个活动）。
/// 语义：GM 在 WebGM「活动开关」页给某个活动（目前用于 12 土罐改版）设了独立时段（enabled=1 且 end&gt;start）后，
/// 该活动只按自己的时段判定 —— now∈[start,end) 即生效（即使活动总开关 dnf_event_master 关闭也生效），时段外 / 已结束不生效；
/// 没有设独立时段（或表/行不存在）：沿用活动总开关的判定。清空该行即恢复为跟随总开关。
/// </summary>
public sealed class EventWindowState
{
    public int EventType { get; set; }
    public bool Enabled { get; set; }
    public long StartTime { get; set; }
    public long EndTime { get; set; }

    public bool HasWindow => StartTime > 0 && EndTime > StartTime;

    /// <summary>是否设了独立时间段（启用 且 时段合法）。</summary>
    public bool OwnWindowActive => Enabled && HasWindow;

    /// <summary>指定时刻该活动是否落在自己的独立时段内。</summary>
    public bool ActiveAt(long now) => OwnWindowActive && now >= StartTime && now < EndTime;

    /// <summary>off=未启用独立时段；waiting=时段未到；on=时段内生效；ended=时段已结束。</summary>
    public string PhaseAt(long now)
    {
        if (!OwnWindowActive) return "off";
        if (now >= EndTime) return "ended";
        if (now < StartTime) return "waiting";
        return "on";
    }
}

/// <summary>
/// 数据库运营活动快照与无限疲劳活动读取查询（对应 data/event_snapshot.h 与 data/fatigue_event.h）。
/// </summary>
public static class EventSnapshotStore
{
    public static bool ReadEventRuntime(
        SqliteConnection? db,
        long now,
        EventRuntime result,
        SqliteTransaction? transaction = null)
    {
        if (db is null || now < 0)
            return false;

        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText =
            "SELECT event_type,parameter1,parameter2 FROM dnf_event_log " +
            "WHERE start_time<=@now AND end_time=0 ORDER BY event_type;";
        cmd.Parameters.AddWithValue("@now", now);

        var records = new List<EventState>();
        try
        {
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                long p1 = reader.GetInt64(1);
                long p2 = reader.GetInt64(2);
                if (id < 1 || id > ushort.MaxValue ||
                    p1 < -1 || p1 > ushort.MaxValue ||
                    p2 < 0 || p2 > ushort.MaxValue)
                {
                    return false;
                }
                records.Add(new EventState
                {
                    Id = (ushort)id,
                    Parameter1 = (int)p1,
                    Parameter2 = (ushort)p2,
                });
            }
        }
        catch
        {
            return false;
        }

        return result.Replace(records);
    }

    public static bool ReadUnlimitedFatigueEvent(
        SqliteConnection? db,
        out bool active,
        SqliteTransaction? transaction = null)
    {
        active = false;
        var runtime = new EventRuntime();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!ReadEventRuntime(db, now, runtime, transaction))
            return false;
        active = runtime.Effects.UnlimitedFatigue;
        return true;
    }
}
