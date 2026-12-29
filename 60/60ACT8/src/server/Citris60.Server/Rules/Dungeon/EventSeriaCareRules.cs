namespace Citris60.Server;

/// <summary>
/// s262：活动 76「赛丽亚的呵护」配置（存 dnf_event_seria_care）。
/// 活动生效期间，玩家在赛丽亚的房间（本服 PVF 对应艾尔文防线城镇 1 / 区域 0，Seria 所在城镇）累计在线满 Minutes 分钟，
/// 赠送 黑/白/红/蓝/无/金 色小晶块各 Counts[i] 个（系统邮件发放）；每角色本轮仅一次，必须在活动生效期间实际在房间内累计满才发放。
/// </summary>
public sealed class EventSeriaCareConfig
{
    public int Minutes { get; set; }
    /// <summary>六色小晶块数量，顺序：黑、白、红、蓝、无、金。</summary>
    public List<int> Counts { get; set; } = [];

    public EventSeriaCareConfig Clone() => new()
    {
        Minutes = Minutes,
        Counts = [.. Counts],
    };

    public bool IsUsable =>
        Minutes >= 1 && Minutes <= EventSeriaCareRules.MaxMinutes &&
        Counts.Count == EventSeriaCareRules.CubeItems.Length &&
        Counts.All(c => c >= 1 && c <= EventSeriaCareRules.MaxCount);

    public string Signature() => $"minutes={Minutes}|counts={string.Join(",", Counts)}";
}

public static class EventSeriaCareRules
{
    public const int EventId = 76;
    public const string EventName = "赛丽亚的呵护";
    public const int MaxMinutes = 65535;
    public const int MaxCount = 1000;

    /// <summary>赛丽亚房间定位：艾尔文防线（城镇 1）主区域（区域 0）。</summary>
    public const byte SeriaTown = 1;
    public const byte SeriaArea = 0;

    /// <summary>六色小晶块：黑 3033 / 白 3034 / 红 3035 / 蓝 3036 / 无 3037 / 金 3262。</summary>
    public static readonly (string Name, ushort ItemId)[] CubeItems =
    [
        ("黑色小晶块", 3033),
        ("白色小晶块", 3034),
        ("红色小晶块", 3035),
        ("蓝色小晶块", 3036),
        ("无色小晶块", 3037),
        ("金色小晶块", 3262),
    ];

    public static bool IsSeriaRoom(byte town, byte area) => town == SeriaTown && area == SeriaArea;

    public static string FormatSummary(EventSeriaCareConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.IsUsable)
            return "配置不完整（请填写累计在线分钟数 1~65535，并填写黑/白/红/蓝/无/金 6 种小晶块各自数量 1~1000）";
        return $"在赛丽亚的房间累计在线满 {cfg.Minutes} 分钟，赠送 黑/白/红/蓝/无/金色小晶块 分别 " +
               $"{string.Join(" / ", cfg.Counts)} 个（每角色本轮一次）";
    }
}