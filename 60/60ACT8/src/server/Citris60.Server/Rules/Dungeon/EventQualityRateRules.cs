namespace Citris60.Server;

/// <summary>
/// s211：GM 活动 64「副本夺宝」/ 65「深渊燃魂」—— 六个装备品质（普通/高级/稀有/神器/史诗/勇者）爆率覆盖。
///   · 64 副本夺宝：开启后所有副本（不含深渊）普通掉落（怪物/建筑掉落、通关翻牌的装备品质判定）按 GM 填写的六品质爆率出品质；
///   · 65 深渊赐福：开启后所有副本的深渊模式掉落（含 8+2 格兰之森 / 洛兰 / 洛兰深处 深渊赐福 RollSummon）按 GM 填写的六品质爆率出品质；
/// 单位：万分比（0..10000），六档合计必须 = 10000（= 100%）。
/// 两个静态覆盖数组由 GameServices.RefreshEventsLocked 每秒按活动是否生效刷新；null = 不覆盖（走 PVF 原表 / 内辅四档）。
/// </summary>
public static class EventQualityRateRules
{
    /// <summary>64 号活动「副本夺宝」：普通（非深渊）副本装备品质爆率。</summary>
    public const int EventNormalDrops = 64;
    /// <summary>65 号活动「深渊燃魂」：深渊模式装备品质爆率。</summary>
    public const int EventHellDrops = 65;

    public const int QualityCount = 6;
    /// <summary>万分比合计 100% = 10000。</summary>
    public const int TotalBp = 10000;

    public static readonly string[] QualityNames = ["普通", "高级", "稀有", "神器", "史诗", "勇者"];

    /// <summary>活动 64 生效时的普通掉落品质累计阈值（0..10000，6 段，语义同 DropRateTable.Rarity 行）；null = 不覆盖。</summary>
    public static volatile uint[]? NormalThresholds;

    /// <summary>活动 65 生效时的深渊掉落品质累计阈值（6 段；优先于内辅四档 HellRateOverride.Thresholds）；null = 不覆盖。</summary>
    public static volatile uint[]? HellThresholds;

    public static bool IsQualityRateEvent(int eventType) => eventType is EventNormalDrops or EventHellDrops;

    /// <summary>六档爆率是否合法：长度 6、每档 0..10000、合计 = 10000（100%）。</summary>
    public static bool ValidRates(int[]? rates)
    {
        if (rates is null || rates.Length != QualityCount)
            return false;
        long sum = 0;
        for (int i = 0; i < QualityCount; i++)
        {
            if (rates[i] < 0 || rates[i] > TotalBp)
                return false;
            sum += rates[i];
        }
        return sum == TotalBp;
    }

    /// <summary>把六档万分比转成累计阈值（普通: [0, r0]；高级: (r0, r0+r1]；……；勇者: (…, 10000]）。</summary>
    public static uint[]? BuildThresholds(int[]? rates)
    {
        if (!ValidRates(rates))
            return null;
        var t = new uint[QualityCount];
        uint acc = 0;
        for (int i = 0; i < QualityCount; i++)
        {
            acc += (uint)rates![i];
            t[i] = acc;
        }
        return t;
    }

    /// <summary>百分数文本（如 "12.5"）→ 万分比整数；非法返回 -1。</summary>
    public static int ParsePercentBp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return -1;
        string s = text.Trim().TrimEnd('%', '％').Trim();
        if (!decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal pct))
            return -1;
        if (pct < 0m || pct > 100m)
            return -1;
        decimal bp = pct * 100m;
        if (bp != decimal.Truncate(bp))
            return -1;
        return (int)bp;
    }

    public static string FormatPercent(int bp) =>
        (bp % 100 == 0) ? (bp / 100).ToString() : (bp / 100m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>刷新两份覆盖阈值（由活动快照刷新线程调用；值未变不刷日志）。</summary>
    public static void Apply(uint[]? normal, uint[]? hell)
    {
        if (!Same(NormalThresholds, normal))
        {
            NormalThresholds = normal;
            if (normal is null)
                DnfLog.Info("event", "quality override [64 副本夺宝] off -> 使用 PVF 原版品质表");
            else
                DnfLog.Info("event", $"quality override [64 副本夺宝] on thresholds=[{string.Join(",", normal)}]");
        }
        if (!Same(HellThresholds, hell))
        {
            HellThresholds = hell;
            if (hell is null)
                DnfLog.Info("event", "quality override [65 深渊赐福] off -> 使用内辅四档 / 原版深渊表");
            else
                DnfLog.Info("event", $"quality override [65 深渊赐福] on thresholds=[{string.Join(",", hell)}]");
        }
    }

    private static bool Same(uint[]? a, uint[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}