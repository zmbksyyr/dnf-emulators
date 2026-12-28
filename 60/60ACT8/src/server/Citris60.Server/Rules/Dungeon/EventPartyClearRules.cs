using System.Text;

namespace Citris60.Server;

/// <summary>s256：GM 活动 16「一个人怕孤单」配置（WebGM 写入 dnf_event_party_clear，服务端通关结算读取）。</summary>
public sealed class EventPartyClearConfig
{
    public const int EventId = 16;
    public const int MaxCompanions = 3;
    public const int MaxTargetClears = 9999;
    public const uint MaxGoldPerClear = 2_000_000_000u;
    public const uint MaxCeraPerClear = 2_000_000_000u;
    public const int MaxRewardCount = 65535;

    /// <summary>至少要与多少名游戏好友或公会成员同队才算一次「有效组队通关」（1..3）。</summary>
    public int MinCompanions { get; set; } = 1;
    /// <summary>地区过滤（「全地区」= 任意地区；或 天空之城、格兰之森 … 可多个）。</summary>
    public List<string> Regions { get; set; } = [];
    public bool AllRegions { get; set; }
    /// <summary>累计组队通关指定地区副本次数目标（1..9999）。</summary>
    public int TargetClears { get; set; } = 1;
    /// <summary>达到目标次数后一次性赠送的物品（系统邮件发放）。</summary>
    public ushort RewardItemId { get; set; }
    public int RewardItemCount { get; set; } = 1;
    /// <summary>每次符合条件的通关额外奖励金币（默认 0）。</summary>
    public uint GoldPerClear { get; set; }
    /// <summary>每次符合条件的通关额外奖励点券（默认 0）。</summary>
    public uint CeraPerClear { get; set; }
    /// <summary>配置版本戳（保存/调整活动时刷新；进度按 stamp 重置）。</summary>
    public long Stamp { get; set; }

    public bool HasOneTimeReward => RewardItemId > 0 && RewardItemCount > 0;
    public bool HasPerClearReward => GoldPerClear > 0 || CeraPerClear > 0;
    public bool IsUsable => MinCompanions >= 1 && TargetClears >= 1 && (AllRegions || Regions.Count > 0) && (HasOneTimeReward || HasPerClearReward);

    public EventPartyClearConfig Clone() => new()
    {
        MinCompanions = MinCompanions,
        Regions = [.. Regions],
        AllRegions = AllRegions,
        TargetClears = TargetClears,
        RewardItemId = RewardItemId,
        RewardItemCount = RewardItemCount,
        GoldPerClear = GoldPerClear,
        CeraPerClear = CeraPerClear,
        Stamp = Stamp,
    };

    public string Signature() =>
        $"comp={MinCompanions}|all={(AllRegions ? 1 : 0)}|reg={string.Join(",", Regions)}|target={TargetClears}" +
        $"|item={RewardItemId}x{RewardItemCount}|gold={GoldPerClear}|cera={CeraPerClear}|stamp={Stamp}";
}

/// <summary>s256：活动 16「一个人怕孤单」规则助手：地区拆分/校验/匹配、摘要文本。</summary>
public static class EventPartyClearRules
{
    public const int EventId = EventPartyClearConfig.EventId;
    public const string AllRegionsName = "全地区";

    private static readonly object ApplyLock = new();
    private static EventPartyClearConfig? _current;

    /// <summary>当前生效配置（null = 活动未勾选 / 不在单独时间段内 / 未配置）。由活动快照刷新写入。</summary>
    public static EventPartyClearConfig? Current
    {
        get { lock (ApplyLock) return _current; }
    }

    public static void Apply(EventPartyClearConfig? cfg)
    {
        lock (ApplyLock)
            _current = cfg is { IsUsable: true } ? cfg.Clone() : null;
    }

    public static List<string> SplitRegions(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        string[] parts = text.Split([',', '，', ';', '；', '、', '/', '\\', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in parts)
        {
            string token = raw.Trim();
            if (token.Length == 0)
                continue;
            if (token is "全部" or "所有地区" or "全部地区")
                token = AllRegionsName;
            token = EventVaultRules.CanonicalRegion(token);
            if (token.Length == 0 || result.Exists(x => string.Equals(x, token, StringComparison.Ordinal)))
                continue;
            result.Add(token);
            if (result.Count >= 32)
                break;
        }
        return result;
    }

    public static bool ContainsAllRegions(IReadOnlyList<string> tokens)
    {
        foreach (string t in tokens)
            if (string.Equals(t, AllRegionsName, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>校验地区 tokens；返回未知地区列表（空 = 全部合法；「全地区」合法）。</summary>
    public static List<string> UnknownRegions(IReadOnlyList<string> tokens)
    {
        var unknown = new List<string>();
        foreach (string token in tokens)
        {
            if (string.Equals(token, AllRegionsName, StringComparison.Ordinal))
                continue;
            if (!EventVaultRules.IsKnownRegion(token) && !unknown.Exists(x => string.Equals(x, token, StringComparison.Ordinal)))
                unknown.Add(token);
        }
        return unknown;
    }

    public static bool MatchesRegion(EventPartyClearConfig? cfg, string actualRegion)
    {
        if (cfg is null)
            return false;
        if (cfg.AllRegions || ContainsAllRegions(cfg.Regions))
            return true;
        string actual = (actualRegion ?? string.Empty).Trim();
        if (actual.Length == 0)
            return false;
        foreach (string r in cfg.Regions)
        {
            if (EventVaultRules.RegionMatches(r, actual) || string.Equals(r, actual, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static string FormatSummary(EventPartyClearConfig? cfg, Func<ushort, string> itemName)
    {
        if (cfg is null)
            return "未配置";
        string regions = cfg.AllRegions ? AllRegionsName : (cfg.Regions.Count > 0 ? string.Join("、", cfg.Regions) : "未填地区（不生效）");
        string item = cfg.HasOneTimeReward ? $"{itemName(cfg.RewardItemId)}×{cfg.RewardItemCount}" : "未配置物品";
        var sb = new StringBuilder();
        sb.Append($"与不少于 {Math.Clamp(cfg.MinCompanions, 1, EventPartyClearConfig.MaxCompanions)} 名游戏好友或公会成员组队通关 {regions} 副本累计 {Math.Clamp(cfg.TargetClears, 1, EventPartyClearConfig.MaxTargetClears)} 次 → 赠送 {item}");
        if (cfg.HasPerClearReward)
        {
            sb.Append("；每次通关奖励：");
            var per = new List<string>();
            if (cfg.GoldPerClear > 0) per.Add($"{cfg.GoldPerClear} 金币");
            if (cfg.CeraPerClear > 0) per.Add($"{cfg.CeraPerClear} 点券");
            sb.Append(string.Join(" + ", per));
        }
        else
        {
            sb.Append("；每次通关奖励：0 金币 + 0 点券");
        }
        return sb.ToString();
    }
}