namespace Citris60.Server;

/// <summary>
/// s252：GM 活动 67「天界的神力」配置 —— 14 项角色面板属性赋能（与内辅「上帝模式」共用 QolGodStats 索引、换算与上限）。
///   Values[index]   = 有符号调整量（面板单位；回避率 1 = 1%）
///   Channels[index] = 该项属性可生效的频道列表；留空 = 全频道生效
/// 数据存 dnf_event_god_stats（WebGM 写入；服务端随活动快照读取后交给 EventGodStatsRules 应用）。
/// </summary>
public sealed class EventGodConfig
{
    public const int EventId = 67;
    public const int MaxChannelsPerStat = 64;

    /// <summary>与内辅「上帝模式」截图完全一致的 14 项及左右两列顺序（左列 7 项 + 右列 7 项）。</summary>
    public static readonly int[] UiOrder =
    [
        QolGodStats.HP, QolGodStats.MP, QolGodStats.STR, QolGodStats.INT,
        QolGodStats.VIT, QolGodStats.SPR, QolGodStats.EVA,
        QolGodStats.HPREG, QolGodStats.MPREG, QolGodStats.HARD,
        QolGodStats.FRES, QolGodStats.IRES, QolGodStats.LRES, QolGodStats.DRES,
    ];

    public int[] Values { get; set; } = new int[QolGodStats.Count];

    public List<byte>[] Channels { get; set; } = CreateChannelLists();

    private static List<byte>[] CreateChannelLists()
    {
        var lists = new List<byte>[QolGodStats.Count];
        for (int i = 0; i < lists.Length; i++) lists[i] = [];
        return lists;
    }

    public static bool IsAllowed(int index) => Array.IndexOf(UiOrder, index) >= 0;

    public EventGodConfig Clone()
    {
        var copy = new EventGodConfig { Values = new int[QolGodStats.Count], Channels = CreateChannelLists() };
        for (int i = 0; i < QolGodStats.Count; i++)
        {
            copy.Values[i] = Values is not null && i < Values.Length
                ? Math.Clamp(Values[i], -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue)
                : 0;
            if (Channels is not null && i < Channels.Length && Channels[i] is not null)
                copy.Channels[i] = [.. Channels[i]];
        }
        return copy;
    }

    /// <summary>是否有任意一项配置为非 0。</summary>
    public bool HasAnyValue
    {
        get
        {
            foreach (int i in UiOrder)
                if (Values is not null && i < Values.Length && Values[i] != 0) return true;
            return false;
        }
    }

    /// <summary>
    /// 计算指定频道可获得的 30 项调整量数组；无任何生效项返回 null。
    /// 留空频道 = 全频道；填了频道则仅列入这些频道的项生效。
    /// </summary>
    public int[]? BuildBonusForChannel(byte channelId)
    {
        int[]? bonus = null;
        foreach (int i in UiOrder)
        {
            int value = Values is not null && i < Values.Length
                ? Math.Clamp(Values[i], -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue)
                : 0;
            if (value == 0) continue;
            List<byte>? channels = Channels is not null && i < Channels.Length ? Channels[i] : null;
            if (channels is { Count: > 0 } && !channels.Contains(channelId)) continue;
            bonus ??= new int[QolGodStats.Count];
            bonus[i] = value;
        }
        return bonus;
    }

    public string Signature()
    {
        var sb = new System.Text.StringBuilder();
        foreach (int i in UiOrder)
        {
            int value = Values is not null && i < Values.Length ? Values[i] : 0;
            sb.Append(i).Append(':').Append(value).Append('[');
            if (Channels is not null && i < Channels.Length && Channels[i] is not null)
                sb.Append(string.Join(",", Channels[i]));
            sb.Append("];");
        }
        return sb.ToString();
    }
}

/// <summary>
/// 活动 67「天界的神力」运行态（与 EventQualityRateRules 相同的静态热更新模式）：
///   CharacterStore.ReadEventRuntimeCore 每次读取活动快照时调用 Apply（活动未勾选/未放行时传 null）。
///   QolSettings.EffectiveStats / PatchGodExtras 按角色当前频道合并本活动的调整量（并与内辅上帝模式叠加）。
/// </summary>
public static class EventGodStatsRules
{
    private static readonly object Gate = new();
    private static EventGodConfig? _active;
    private static string _signature = string.Empty;
    private static long _revision;

    /// <summary>配置版本号：活动 67 开关 / 任意属性数值 / 频道变化时递增；会话层据此即时重发角色面板。</summary>
    public static long Revision => Interlocked.Read(ref _revision);

    public static EventGodConfig? Active => Volatile.Read(ref _active);

    /// <summary>活动 67「天界的神力」当前是否生效（已勾选且在总开关/时段放行内；即使 14 项全 0 也视为生效 → 内辅管家上帝模式属性锁定）。</summary>
    public static bool IsActive => Volatile.Read(ref _active) is not null;

    public static int[]? BuildBonusForChannel(byte channelId) => Active?.BuildBonusForChannel(channelId);

    /// <summary>应用当前活动 67 配置（null = 活动 67 未生效）。返回配置是否发生变化。</summary>
    public static bool Apply(EventGodConfig? cfg)
    {
        EventGodConfig? next = cfg?.Clone();
        string signature = next?.Signature() ?? string.Empty;
        lock (Gate)
        {
            if (string.Equals(signature, _signature, StringComparison.Ordinal)) return false;
            _signature = signature;
            Volatile.Write(ref _active, next);
            Interlocked.Increment(ref _revision);
            return true;
        }
    }

    public static string FormatSummary(EventGodConfig cfg)
    {
        var parts = new List<string>();
        foreach (int idx in EventGodConfig.UiOrder)
        {
            int value = cfg.Values is not null && idx < cfg.Values.Length ? cfg.Values[idx] : 0;
            if (value == 0) continue;
            List<byte>? channels = cfg.Channels is not null && idx < cfg.Channels.Length ? cfg.Channels[idx] : null;
            string chText = channels is { Count: > 0 }
                ? string.Join("/", channels.Select(c => $"{c:00}"))
                : "全频道";
            string unit = QolGodStats.IsPercent[idx] ? "%" : string.Empty;
            parts.Add($"{QolGodStats.Names[idx]} {(value > 0 ? "+" : "")}{value}{unit}（{chText}）");
        }
        return parts.Count == 0
            ? "天界的神力=未配置（14 项全 0，开启也不会改变面板）"
            : "天界的神力=" + string.Join("、", parts);
    }
}