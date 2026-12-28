namespace Citris60.Server;

/// <summary>
/// s229：GM 活动 60「装备强化乐翻天」（原「暗夜寻珍·深渊馈赠」掉率加成改版）—— 全服装备强化成功率覆盖。
///   · 参数 = 强化成功率 %（字面百分比 0..100，整数）：0 = 必定失败，100 = 必定成功；
///   · 参数 65535（ushort.MaxValue，默认值）= 系统强化率（不干预，按原版强化成功率判定）；
///   · 只作用于凯丽普通装备强化（mode=0 且非强化必成券、非 GM 必成 / 增幅）；
///   · s231 优先级：GM 每次在 WebGM 保存/调整活动 60（含取消勾选）→ 全服清空内辅管家 巅峰模式 模块4 的强化成功率。
///   · s234：活动 60 开启期间管家模块4 锁定 —— 管家修改无法保存也不生效，全服只按活动 60 生效（参数 65535 时走系统率）；
///     仅当活动 60 关闭后，管家模块4 才可重新保存并生效。
/// </summary>
public static class EventEnhanceRateRules
{
    /// <summary>60 号活动「装备强化乐翻天」。</summary>
    public const ushort EventId = 60;

    /// <summary>参数哨兵：65535 = 系统强化率（不干预，走原版强化成功率）。</summary>
    public const ushort SystemRate = ushort.MaxValue;

    /// <summary>字面成功率上限（100% = 必定成功）。</summary>
    public const int MaxPercent = 100;

    /// <summary>参数是否为「系统强化率」哨兵（-1 未设置 / 65535 显式系统强化率）。</summary>
    public static bool IsSystemRate(int parameter1) => parameter1 < 0 || parameter1 == SystemRate;
}