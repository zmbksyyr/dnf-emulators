namespace Citris60.Server;

/// <summary>
/// s259：活动 69「谁是幸运儿？」配置（存 dnf_event_lucky）。
/// 每隔 IntervalMinutes 分钟，从全服在线角色中随机抽取 Winners 位幸运儿（默认 0 人，最多 999 人），
/// 由系统邮件发放 Gold 金币 + Cera 点券。
/// 结算严格发生在活动开始后的第 N、2N、3N… 分钟整点；若在整点前关闭活动（或时段结束），该整点不结算。
/// </summary>
public sealed class EventLuckyConfig
{
    public int IntervalMinutes { get; set; }
    public int Winners { get; set; }
    public uint Gold { get; set; }
    public uint Cera { get; set; }

    public EventLuckyConfig Clone() => (EventLuckyConfig)MemberwiseClone();

    public bool HasAnyReward => Winners > 0 && (Gold > 0 || Cera > 0);
    public bool IsUsable => IntervalMinutes > 0 && HasAnyReward;

    public string Signature() => $"interval={IntervalMinutes}|winners={Winners}|gold={Gold}|cera={Cera}";
}

public static class EventLuckyRules
{
    public const int EventId = 69;
    public const string EventName = "谁是幸运儿？";
    public const int MaxWinners = 999;
    public const int MaxIntervalMinutes = 65535;
    public const uint MaxCurrency = 2000000000u;
    /// <summary>整点后的允许结算延迟（秒）：会话每秒心跳，正常 1 秒内命中；超过则视为错过该整点，不补抽。</summary>
    public const int BoundaryGraceSeconds = 10;

    public static string FormatSummary(EventLuckyConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
        {
            if (cfg.IntervalMinutes <= 0)
                return "配置不完整（未填写「每隔多少分钟」，开启前必须填写 1~65535 分钟）";
            if (cfg.Winners <= 0)
                return "配置不完整（抽取人数为 0，不会结算；请填写 1~999 人）";
            return "配置不完整（金币与点券均为 0，中奖也没有奖励可发）";
        }
        var parts = new List<string>
        {
            $"每隔 {cfg.IntervalMinutes} 分钟，从全服在线角色中随机抽取 {cfg.Winners} 位幸运儿",
        };
        var rewards = new List<string>();
        if (cfg.Gold > 0) rewards.Add($"{cfg.Gold} 金币");
        if (cfg.Cera > 0) rewards.Add($"{cfg.Cera} 点券");
        if (rewards.Count > 0)
            parts.Add("每人发送 " + string.Join(" + ", rewards));
        return string.Join("，", parts);
    }
}