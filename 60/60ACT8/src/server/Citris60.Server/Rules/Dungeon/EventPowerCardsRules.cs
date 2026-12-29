using System.Globalization;
using System.Security.Cryptography;

namespace Citris60.Server;

/// <summary>
/// s263：活动 56「为了变强」配置（存 dnf_event_power_cards）。
/// 活动生效期间（设了单独时间段则只在时段内），玩家每获得 1 张神器品质的卡片（PVF 怪物卡片，Rarity == 3），
/// 随机获得 1 张强化券：+5 / +7 / +8 / +10 / +12，5 项概率由 GM 手动填写（最多 3 位小数、合计为 1）；
/// 每名角色（按角色名统计）每个活动周期内最多触发 MaxTriggers 次（手动填写）。
/// </summary>
public sealed class EventPowerCardsConfig
{
    /// <summary>强化券抽取概率，单位千分比（0~1000，合计 1000），顺序：+5、+7、+8、+10、+12。</summary>
    public int[] RatesPermille { get; set; } = new int[EventPowerCardsRules.Tickets.Length];
    public int MaxTriggers { get; set; }

    public EventPowerCardsConfig Clone() => new()
    {
        RatesPermille = [.. RatesPermille],
        MaxTriggers = MaxTriggers,
    };

    public bool IsUsable => EventPowerCardsRules.IsValidConfig(this);

    public string Signature() =>
        $"rates={string.Join(",", RatesPermille)}|max={MaxTriggers}";
}

public static class EventPowerCardsRules
{
    public const int EventId = 56;
    public const string EventName = "为了变强";
    public const int MaxTriggersLimit = 9999;

    public readonly record struct TicketDef(int UpgradeLevel, uint ItemId);

    /// <summary>顺序即 5 个并排概率框的顺序：+5、+7、+8、+10、+12。</summary>
    public static readonly TicketDef[] Tickets =
    [
        new(5, 2681587),  // +5 装备强化券
        new(7, 7273),     // +7 装备强化券
        new(8, 2681543),  // +8 装备强化券
        new(10, 7274),    // +10 装备强化券
        new(12, 7275),    // +12 装备强化券
    ];

    public static bool IsValidConfig(EventPowerCardsConfig? cfg)
    {
        if (cfg is null || cfg.MaxTriggers < 1 || cfg.MaxTriggers > MaxTriggersLimit)
            return false;
        if (cfg.RatesPermille is null || cfg.RatesPermille.Length != Tickets.Length)
            return false;
        int sum = 0;
        foreach (int r in cfg.RatesPermille)
        {
            if (r < 0 || r > 1000)
                return false;
            sum += r;
        }
        return sum == 1000;
    }

    public static TicketDef RollTicket(EventPowerCardsConfig cfg)
    {
        int roll = RandomNumberGenerator.GetInt32(0, 1000);
        int acc = 0;
        for (int i = 0; i < Tickets.Length; i++)
        {
            acc += cfg.RatesPermille[i];
            if (roll < acc)
                return Tickets[i];
        }
        return Tickets[^1];
    }

    public static string FormatRate(int permille) =>
        (permille / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatSummary(EventPowerCardsConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（5 项概率须全部填写、最多 3 位小数且合计为 1，并填写每角色最多触发次数 1~9999）";
        var parts = new List<string>(Tickets.Length);
        for (int i = 0; i < Tickets.Length; i++)
            parts.Add($"+{Tickets[i].UpgradeLevel} {FormatRate(cfg.RatesPermille[i])}");
        return $"每获得 1 张神器品质卡片，随机获得 1 张强化券：{string.Join(" / ", parts)}（概率合计 1）；每名角色（按角色名）每周期最多触发 {cfg.MaxTriggers} 次";
    }
}