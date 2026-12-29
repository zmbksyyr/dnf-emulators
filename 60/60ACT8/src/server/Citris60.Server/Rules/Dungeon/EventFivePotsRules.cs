namespace Citris60.Server;

/// <summary>
/// s260：活动 72「五罐朝贺」配置（存 dnf_event_five_pots）。
/// 活动生效期间，玩家每消耗 FatiguePerReward 点疲劳值，发放 金/木/水/火/土 五色袖珍罐各 PotCount 个（可重复触发，每消耗满 X 点发一轮）。
/// 本服 ACT8 PVF 中五色齐全的袖珍罐为「首饰」类事件版（[etc]，stackable 1000）：
/// 土罐 7195 / 火罐 7196 / 木罐 7197 / 水罐 7198 / 金罐 7199。
/// </summary>
public sealed class EventFivePotsConfig
{
    public int FatiguePerReward { get; set; }
    public int PotCount { get; set; }

    public EventFivePotsConfig Clone() => new()
    {
        FatiguePerReward = FatiguePerReward,
        PotCount = PotCount,
    };

    public bool IsUsable =>
        FatiguePerReward >= 1 && FatiguePerReward <= EventFivePotsRules.MaxFatiguePerReward &&
        PotCount >= 1 && PotCount <= EventFivePotsRules.MaxPotCount;

    public string Signature() => $"fatigue={FatiguePerReward}|PotCount={PotCount}";
}

public static class EventFivePotsRules
{
    public const int EventId = 72;
    public const string EventName = "五罐朝贺";
    public const int MaxFatiguePerReward = 65535;
    public const int MaxPotCount = 1000;

    /// <summary>五色袖珍罐（首饰类事件版）：按 土 / 火 / 木 / 水 / 金 顺序，ID 7195..7199。</summary>
    public static readonly (string Color, ushort ItemId)[] PotItems =
    [
        ("土罐", 7195),
        ("火罐", 7196),
        ("木罐", 7197),
        ("水罐", 7198),
        ("金罐", 7199),
    ];

    public static string FormatSummary(EventFivePotsConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（请填写每消耗多少疲劳值 1~65535，以及每种袖珍罐数量 1~1000）";
        return $"玩家每消耗 {cfg.FatiguePerReward} 疲劳值，获得 金罐、木罐、水罐、火罐、土罐 的袖珍罐（首饰）各 {cfg.PotCount} 个（可重复触发）";
    }
}