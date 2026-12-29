using System.Globalization;
using System.Security.Cryptography;

namespace Citris60.Server;

/// <summary>
/// s263：活动 49「开始注重打扮」配置（存 dnf_event_dress_up）。
/// 活动生效期间，玩家每购买 2 件高级时装，随机赠送 1 张装扮兑换券：
/// 普通(7天/30天/无期限)、高级(7天/30天/无期限)、稀有装扮兑换券；
/// 7 项概率由 GM 手动填写，每项 0~1，合计必须为 1。
/// </summary>
public sealed class EventDressUpConfig
{
    /// <summary>7 项抽取概率（0~1），顺序同 EventDressUpRules.Tickets。</summary>
    public double[] Rates { get; set; } = new double[EventDressUpRules.Tickets.Length];

    public EventDressUpConfig Clone() => new() { Rates = [.. Rates] };

    public bool IsUsable => EventDressUpRules.IsValidRates(Rates);

    public string Signature() => $"rates={string.Join(",", Rates.Select(r => r.ToString("0.######", CultureInfo.InvariantCulture)))}";
}

public static class EventDressUpRules
{
    public const int EventId = 49;
    public const string EventName = "开始注重打扮";
    public const int PiecesPerReward = 2;
    public const double SumTolerance = 0.000001;

    public readonly record struct DressTicket(string Name, uint ItemId);

    /// <summary>七种兑换券（顺序即 GM 面板 7 个并排概率框的顺序）。</summary>
    public static readonly DressTicket[] Tickets =
    [
        new("普通装扮兑换券(7天)", 2681588),
        new("普通装扮兑换券(30天)", 2681589),
        new("普通装扮兑换券(无期限)", 2681590),
        new("高级装扮兑换券(7天)", 2681591),
        new("高级装扮兑换券(30天)", 2681592),
        new("高级装扮兑换券(无期限)", 2681593),
        new("稀有装扮兑换券", 2681594),
    ];

    public static bool IsValidRates(double[]? rates)
    {
        if (rates is null || rates.Length != Tickets.Length)
            return false;
        double sum = 0;
        for (int i = 0; i < rates.Length; i++)
        {
            double r = rates[i];
            if (double.IsNaN(r) || double.IsInfinity(r) || r < 0 || r > 1)
                return false;
            sum += r;
        }
        return Math.Abs(sum - 1.0) <= SumTolerance;
    }

    public static DressTicket RollTicket(EventDressUpConfig cfg)
    {
        double roll = RandomNumberGenerator.GetInt32(0, 1_000_000) / 1_000_000.0;
        double acc = 0;
        for (int i = 0; i < Tickets.Length; i++)
        {
            acc += cfg.Rates[i];
            if (roll < acc)
                return Tickets[i];
        }
        return Tickets[^1];
    }

    public static string FormatRates(double[] rates) =>
        string.Join(" / ", rates.Select(r => r.ToString("0.######", CultureInfo.InvariantCulture)));

    public static string FormatRate(int permille) =>
        (permille / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatSummary(EventDressUpConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（7 项概率须全部填写、每项 0~1 且合计为 1）";
        var parts = new List<string>(Tickets.Length);
        for (int i = 0; i < Tickets.Length; i++)
            parts.Add($"{Tickets[i].Name} {cfg.Rates[i].ToString("0.######", CultureInfo.InvariantCulture)}");
        return $"每购买 2 件高级时装，随机赠送 1 张装扮兑换券：{string.Join(" / ", parts)}（概率合计 1）";
    }
}