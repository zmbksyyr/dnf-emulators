namespace Citris60.Server;

/// <summary>
/// s258：活动 29「层层阻力，寸步难行」配置（存 dnf_event_stubborn）。
/// 只保存正数（面板显示为减号）；每被其他玩家列入黑名单 1 次 = 累计 1 层（只增不减，解除拉黑 / 自动衰减都不扣），效果按累计被拉黑次数累加。
/// </summary>
public sealed class EventStubbornConfig
{
    public int HpRegen { get; set; }
    public int MpRegen { get; set; }
    public int Strength { get; set; }
    public int Intelligence { get; set; }
    public int Vitality { get; set; }
    public int Spirit { get; set; }
    public int Evasion { get; set; }
    /// <summary>商城消费点券手续费 + %（每层，最终费用 = 原价 + 原价 × 手续费%，总手续费封顶 100%）。</summary>
    public int MallCeraFeePercent { get; set; }
    /// <summary>各类交易手续费 + %（每层；拍卖行、玩家摆摊、玩家直接交易；总交易费率封顶 100%）。</summary>
    public int TradeFeePercent { get; set; }

    public bool HasAnyPenalty =>
        HpRegen > 0 || MpRegen > 0 || Strength > 0 || Intelligence > 0 || Vitality > 0 || Spirit > 0 ||
        Evasion > 0 || MallCeraFeePercent > 0 || TradeFeePercent > 0;

    public EventStubbornConfig Clone() => (EventStubbornConfig)MemberwiseClone();

    public string Signature() =>
        $"hpreg={HpRegen}|mpreg={MpRegen}|str={Strength}|int={Intelligence}|vit={Vitality}|spr={Spirit}|eva={Evasion}|mall={MallCeraFeePercent}|trade={TradeFeePercent}";
}

public static class EventStubbornRules
{
    public const int EventId = 29;
    public const int MaxStatInput = 65535;
    public const int MaxFeeInput = 100;
    public const string EventName = "层层阻力，寸步难行";

    private static readonly object Sync = new();
    private static EventStubbornConfig? _current;
    private static string _signature = string.Empty;
    private static long _revision;

    /// <summary>当前生效配置；活动关闭 / 不在生效快照（含单独时间段外）时为 null。</summary>
    public static EventStubbornConfig? Current => Volatile.Read(ref _current);

    /// <summary>配置或黑名单人数变化版本；在线会话据此重发角色面板。</summary>
    public static long Revision => Interlocked.Read(ref _revision);

    /// <summary>同步当前生效配置（null = 清空）。仅当配置内容变化时递增版本号。</summary>
    public static bool Apply(EventStubbornConfig? cfg)
    {
        EventStubbornConfig? copy = cfg?.Clone();
        string sig = copy?.Signature() ?? string.Empty;
        lock (Sync)
        {
            Volatile.Write(ref _current, copy);
            if (string.Equals(_signature, sig, StringComparison.Ordinal))
                return false;
            _signature = sig;
            Interlocked.Increment(ref _revision);
            return true;
        }
    }

    /// <summary>被拉黑 / 解除拉黑后调用：递增版本号，让在线会话下一秒重新读取黑名单人数并刷面板。</summary>
    public static void BumpBlacklistRevision() => Interlocked.Increment(ref _revision);

    /// <summary>按累计被拉黑次数（total_point，只增不减）累加后的 7 项属性减益；没有减益时返回 null。</summary>
    public static int[]? BuildStatBonus(EventStubbornConfig? cfg, uint blacklistPoints)
    {
#if VANILLA
        return null;
#else
        if (cfg is null || blacklistPoints == 0 || !cfg.HasAnyPenalty)
            return null;
        int[] bonus = new int[QolGodStats.Count];
        long stacks = Math.Min(blacklistPoints, 10000u);
        void Set(int index, int perLayer, int cap)
        {
            if (perLayer <= 0) return;
            long total = Math.Min(cap, (long)perLayer * stacks);
            if (total > 0) bonus[index] = -(int)total;
        }
        Set(QolGodStats.STR, cfg.Strength, QolGodStats.LimitCap[QolGodStats.STR]);
        Set(QolGodStats.INT, cfg.Intelligence, QolGodStats.LimitCap[QolGodStats.INT]);
        Set(QolGodStats.VIT, cfg.Vitality, QolGodStats.LimitCap[QolGodStats.VIT]);
        Set(QolGodStats.SPR, cfg.Spirit, QolGodStats.LimitCap[QolGodStats.SPR]);
        Set(QolGodStats.EVA, cfg.Evasion, QolGodStats.LimitCap[QolGodStats.EVA]);
        Set(QolGodStats.HPREG, cfg.HpRegen, QolGodStats.LimitCap[QolGodStats.HPREG]);
        Set(QolGodStats.MPREG, cfg.MpRegen, QolGodStats.LimitCap[QolGodStats.MPREG]);
        for (int i = 0; i < bonus.Length; i++)
            if (bonus[i] != 0) return bonus;
        return null;
#endif
    }

    public static CharacterStats ApplyStats(CharacterStats src, uint blacklistPoints)
    {
#if VANILLA
        _ = blacklistPoints;
        return src;
#else
        int[]? bonus = BuildStatBonus(Current, blacklistPoints);
        return bonus is null ? src : QolGodStats.Apply(src, bonus);
#endif
    }

    public static bool PatchExtras(byte[] raw, uint blacklistPoints)
    {
#if VANILLA
        _ = raw; _ = blacklistPoints;
        return false;
#else
        int[]? bonus = BuildStatBonus(Current, blacklistPoints);
        return bonus is not null && QolGodStats.ExtraPatch(raw, bonus);
#endif
    }

    /// <summary>当前配置按黑名单人数累加后的手续费加成 %（0..100）。</summary>
    public static int StackedFeePercent(int configuredPerLayer, uint blacklistPoints)
    {
        if (configuredPerLayer <= 0 || blacklistPoints == 0)
            return 0;
        long stacks = Math.Min(blacklistPoints, 10000u);
        long total = (long)configuredPerLayer * stacks;
        return (int)Math.Clamp(total, 0, 100);
    }

    /// <summary>活动 29 交易手续费加成 %（用于拍卖行、摆摊、玩家交易）。</summary>
    public static int TradeFeeExtraPercent(uint blacklistPoints)
        => StackedFeePercent(Current?.TradeFeePercent ?? 0, blacklistPoints);

    /// <summary>商城消费点券手续费：在原价基础上额外收取 ceil(原价 × 手续费% / 100) 点券。</summary>
    public static uint MallCeraWithFee(uint baseCera, uint blacklistPoints)
    {
        if (baseCera == 0)
            return 0;
        int pct = StackedFeePercent(Current?.MallCeraFeePercent ?? 0, blacklistPoints);
        if (pct <= 0)
            return baseCera;
        ulong fee = ((ulong)baseCera * (ulong)pct + 99UL) / 100UL;
        ulong total = (ulong)baseCera + fee;
        return total > uint.MaxValue ? uint.MaxValue : (uint)total;
    }

    public static string FormatSummary(EventStubbornConfig? cfg)
    {
        if (cfg is null)
            return "未生效";
        if (!cfg.HasAnyPenalty)
            return "已启用但未配置任何惩罚";
        var parts = new List<string>();
        void Add(string name, int v, string unit = "")
        {
            if (v > 0) parts.Add($"{name} -{v}{unit}/层");
        }
        Add("HP恢复量", cfg.HpRegen);
        Add("MP恢复量", cfg.MpRegen);
        Add("力量", cfg.Strength);
        Add("智力", cfg.Intelligence);
        Add("体力", cfg.Vitality);
        Add("精神", cfg.Spirit);
        Add("回避率", cfg.Evasion, "%");
        if (cfg.MallCeraFeePercent > 0) parts.Add($"商城点券手续费 +{cfg.MallCeraFeePercent}%/层");
        if (cfg.TradeFeePercent > 0) parts.Add($"交易手续费 +{cfg.TradeFeePercent}%/层");
        return string.Join(" · ", parts) + "（每被其他玩家拉黑 1 次叠 1 层，按累计被拉黑次数计算，只增不减）";
    }
}