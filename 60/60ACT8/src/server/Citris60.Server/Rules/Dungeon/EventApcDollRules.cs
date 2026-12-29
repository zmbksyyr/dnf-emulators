namespace Citris60.Server;

/// <summary>活动 70：单种 APC 人偶奖励（物品 ID + 数量）。</summary>
public sealed class EventApcDollItem
{
    public uint ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }

    public EventApcDollItem Clone() => (EventApcDollItem)MemberwiseClone();
}

/// <summary>
/// s259：活动 70「来自阿拉德的先辈们」配置（存 dnf_event_apc_dolls / dnf_event_apc_items）。
/// 每隔 IntervalMinutes 分钟，向全服在线玩家发放 Items 中的 APC 人偶消耗品（只能选 PVF stackable/professional/puppet 下的 APC 人偶），
/// 每种按各自 Count 数量由系统邮件发放。整点结算规则与活动 69 一致：整点当秒活动仍生效才结算，提前关闭/时段结束不补抽。
/// </summary>
public sealed class EventApcDollConfig
{
    public int IntervalMinutes { get; set; }
    public List<EventApcDollItem> Items { get; set; } = [];

    public EventApcDollConfig Clone()
    {
        var copy = new EventApcDollConfig { IntervalMinutes = IntervalMinutes };
        foreach (var it in Items)
            copy.Items.Add(it.Clone());
        return copy;
    }

    public bool IsUsable => IntervalMinutes > 0 && Items.Count > 0;

    public string Signature() =>
        $"interval={IntervalMinutes}|items=" + string.Join(",", Items.Select(i => $"{i.ItemId}x{i.Count}"));
}

public static class EventApcDollRules
{
    public const int EventId = 70;
    public const string EventName = "来自阿拉德的先辈们";
    public const int MaxKinds = 10;
    public const int MaxIntervalMinutes = 65535;
    public const int MaxCount = 1000;
    public const string PoolPathPrefix = "stackable/professional/puppet/";

    public static string FormatSummary(EventApcDollConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
        {
            if (cfg.IntervalMinutes <= 0 && cfg.Items.Count == 0)
                return "配置不完整（未填写「每隔多少分钟」，也未选择 APC 人偶）";
            if (cfg.IntervalMinutes <= 0)
                return "配置不完整（未填写「每隔多少分钟」，开启前必须填写 1~65535 分钟）";
            return "配置不完整（未选择任何 APC 人偶，开启前至少填 1 种）";
        }
        var parts = new List<string> { $"每隔 {cfg.IntervalMinutes} 分钟，向全服在线玩家发放 {cfg.Items.Count} 种 APC 人偶" };
        parts.Add(string.Join("、", cfg.Items.Select(i => $"{i.Name} ×{i.Count}")));
        return string.Join("：", parts);
    }
}