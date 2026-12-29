namespace Citris60.Server;

/// <summary>
/// s260：活动 71「COS装扮狂欢节」配置（存 dnf_event_cos_party / dnf_event_cos_counts）。
/// 活动生效期间玩家累计在线达到 OnlineMinutes 分钟，从全服 COS 消耗品池（PVF [disguise] 类型，17 种）随机抽 Kinds 种不同物品发放，
/// 第 1~K 种分别按 Counts[0..Kinds-1] 数量由系统邮件发放（每角色本轮仅发一次）。
/// </summary>
public sealed class EventCosPartyConfig
{
    public int OnlineMinutes { get; set; }
    public int Kinds { get; set; }
    public List<int> Counts { get; set; } = [];

    public EventCosPartyConfig Clone() => new()
    {
        OnlineMinutes = OnlineMinutes,
        Kinds = Kinds,
        Counts = [.. Counts],
    };

    public bool IsUsable =>
        OnlineMinutes > 0 &&
        Kinds >= 1 && Kinds <= EventCosPartyRules.MaxKinds &&
        Counts.Count >= Kinds &&
        Counts.Take(Kinds).All(c => c >= 1 && c <= EventCosPartyRules.MaxCount);

    public string Signature() =>
        $"minutes={OnlineMinutes}|kinds={Kinds}|counts=" + string.Join(",", Counts.Take(Math.Max(0, Math.Min(Kinds, EventCosPartyRules.MaxKinds))));
}

public static class EventCosPartyRules
{
    public const int EventId = 71;
    public const string EventName = "COS装扮狂欢节";
    public const int MaxMinutes = 65535;
    public const int MaxKinds = 10;
    public const int MaxCount = 100;
    public const int BoundaryGraceSeconds = 5;

    /// <summary>本服 ACT8 PVF 中 [disguise] 类型 COS 消耗品（17 种，stackable/event 下）：COS变装玩具 5 种 + 哥布林/圣诞/牛头怪/婚纱 COS 12 种。</summary>
    public static readonly ushort[] PoolItemIds =
    [
        7432, 7433, 7434, 7435, 7436,       // COS变装玩具 (凯丽 / 莎兰 / 风振 / G.S.D / 歌兰蒂斯)
        7457, 7458, 7459, 7460, 7461, 7462, // 哥布林 COS 装扮 6 种
        7494, 7495, 7496,                   // 圣诞哥布林 COSPLAY 3 种
        7552,                                // 助威牛头怪 COSPLAY
        7578, 7579,                          // 婚纱哥布林 / 婚纱路易丝 COSPLAY
    ];

    public static string FormatSummary(EventCosPartyConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
        {
            if (cfg.OnlineMinutes <= 0)
                return "配置不完整（未填写累计在线分钟数，开启前必须填写 1~65535 分钟）";
            if (cfg.Kinds <= 0)
                return "配置不完整（未填写随机发放的 COS 消耗品「种」数，开启前必须填写 1~10 种）";
            return "配置不完整（每种数量 1~100 必须全部填写）";
        }
        var counts = string.Join(" / ", cfg.Counts.Take(cfg.Kinds).Select((c, i) => $"第{i + 1}种 {c} 个"));
        return $"活动期间累计在线 {cfg.OnlineMinutes} 分钟，随机发放 COS 类消耗品 {cfg.Kinds} 种（从 {PoolItemIds.Length} 种 COS 消耗品中随机抽取），数量分别为：{counts}";
    }
}