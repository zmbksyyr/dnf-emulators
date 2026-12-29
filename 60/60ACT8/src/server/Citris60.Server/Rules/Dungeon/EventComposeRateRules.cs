namespace Citris60.Server;

/// <summary>
/// s232：GM 活动 59「天空套的合同旅途」（原「远古兽潮·秘藏现世」掉率加成改版）—— 全服装扮合成（天空套 / 稀有装扮）成功率覆盖。
///   · 参数 = 合成出稀有装扮（天空套）的概率 %（字面百分比 0..100，整数）：0 = 永不出稀有（强制普通池），100 = 必中稀有；
///   · 参数 65535（ushort.MaxValue，默认值）= 系统合成率（不干预，按原版 compoundavatar.etc 概率判定）；
///   · 只作用于装扮合成器 / 远古合成器的「随机合成」（request.Random）普通合成，不含 GM 一次性必中（guaranteedRare）；
///   · 优先级：GM 每次在 WebGM 保存/调整活动 59（含取消勾选）→ 全服清空内辅管家 巅峰模式 模块5 的合成必中率。
///   · s234：活动 59 开启期间管家模块5 锁定 —— 管家修改无法保存也不生效，全服只按活动 59 生效（参数 65535 时走系统率）；
///     仅当活动 59 关闭后，管家模块5 才可重新保存并生效。
///   语义与活动 60「装备强化乐翻天」（EventEnhanceRateRules）一致：0..100 字面百分比 / 65535 = 系统率 / 每次 GM 调整清空对应管家模块。
/// </summary>
public static class EventComposeRateRules
{
    /// <summary>59 号活动「天空套的合同旅途」。</summary>
    public const ushort EventId = 59;

    /// <summary>参数哨兵：65535 = 系统合成率（不干预，走原版装扮合成概率）。</summary>
    public const ushort SystemRate = ushort.MaxValue;

    /// <summary>字面成功率上限（100% = 必中稀有）。</summary>
    public const int MaxPercent = 100;

    /// <summary>参数是否为「系统合成率」哨兵（-1 未设置 / 65535 显式系统合成率）。</summary>
    public static bool IsSystemRate(int parameter1) => parameter1 < 0 || parameter1 == SystemRate;
}