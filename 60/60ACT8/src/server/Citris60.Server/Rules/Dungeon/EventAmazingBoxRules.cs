namespace Citris60.Server;

/// <summary>
/// s264：活动 52「炽星魔盒的挑衅」配置（存 dnf_event_amazing_box）。
/// 活动生效期间，玩家每实际消耗 HammersPerReward 个魔锤，获得 BoxCount 个炽星魔盒（系统邮件）。
/// 本服 ACT8 PVF：魔锤 = 201（[material]，stackable 1000000）；炽星魔盒 = 200（[random upgradable legacy]，stackable 10）。
/// </summary>
public sealed class EventAmazingBoxConfig
{
    public int HammersPerReward { get; set; }
    public int BoxCount { get; set; }

    public EventAmazingBoxConfig Clone() => new()
    {
        HammersPerReward = HammersPerReward,
        BoxCount = BoxCount,
    };

    public bool IsUsable =>
        HammersPerReward >= 1 && HammersPerReward <= EventAmazingBoxRules.MaxHammersPerReward &&
        BoxCount >= 1 && BoxCount <= EventAmazingBoxRules.MaxBoxCount;

    public string Signature() => $"hammers={HammersPerReward}|BoxCount={BoxCount}";
}

public static class EventAmazingBoxRules
{
    public const int EventId = 52;
    public const string EventName = "炽星魔盒的挑衅";
    public const int MaxHammersPerReward = 65535;
    public const int MaxBoxCount = 1000;

    /// <summary>魔锤物品 ID。</summary>
    public const ushort HammerItemId = 201;

    /// <summary>炽星魔盒物品 ID。</summary>
    public const ushort BoxItemId = 200;

    public static string FormatSummary(EventAmazingBoxConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（请填写每消耗多少个魔锤 1~65535，以及获得多少个炽星魔盒 1~1000）";
        return $"玩家每消耗 {cfg.HammersPerReward} 个魔锤，获得 {cfg.BoxCount} 个炽星魔盒（可重复触发）";
    }
}