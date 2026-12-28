namespace Citris60.Server;

/// <summary>
/// 2026-12-20 phase13 「上帝模式」角色面板属性赋能（OP·105度游戏管家）：
///   30 项面板属性 = 角色面板 29 项 + 城镇移动速度(%)，索引顺序与内辅 act8qol.dll「上帝模式」页完全一致。
///   bonus[i] 为有符号调整量：正=增加，负=减少；单位 = 面板显示单位（百分比属性以 1% 为单位）。
///
/// 支持状态（2026-12-20 真机 god_probe 逐字段实测 ACT8 客户端 83 字节 USERINFO 属性块）：
///   0 = 服务端属性块直写生效（面板值 = 原始基础 + 装备 + 调整量）
///   1 = 随 力量/智力 自动换算（客户端公式：物理攻击≈力量/武器系数、魔法攻击≈智力；不能单独直写）
///   2 = ACT8 客户端按装备/职业公式本地计算，不读取服务端属性块对应字段（服务端写入不生效，UI 置灰）
/// </summary>
public static class QolGodStats
{
    public const int Count = 30;

    // 索引（与 UI 行序一致：左列 0..14，右列 15..29）
    public const int HP = 0, MP = 1, STR = 2, INT = 3, VIT = 4, SPR = 5, PATK = 6, MATK = 7, PDEF = 8, MDEF = 9;
    public const int PCRI = 10, MCRI = 11, ASPD = 12, CSPD = 13, MSPD = 14, HIT = 15, EVA = 16, HPREG = 17, MPREG = 18, STIFF = 19;
    public const int HARD = 20, FPOW = 21, IPOW = 22, LPOW = 23, DPOW = 24, FRES = 25, IRES = 26, LRES = 27, DRES = 28, TOWNSPD = 29;

    public static readonly string[] Names =
    {
        "HP", "MP", "力量", "智力", "体力", "精神", "物理攻击", "魔法攻击", "物理防御", "魔法防御",
        "物理暴击", "魔法暴击", "攻击速度", "施放速度", "移动速度", "命中率", "回避率", "HP恢复量", "MP恢复量", "僵直度",
        "硬直", "火属性强化", "冰属性强化", "光属性强化", "暗属性强化", "火属性抗性", "冰属性抗性", "光属性抗性", "暗属性抗性", "城镇移动速度",
    };

    /// <summary>面板带 % 单位的属性（内辅 UI 在输入框后显示 %）。</summary>
    public static readonly bool[] IsPercent =
    {
        false, false, false, false, false, false, false, false, false, false,
        true, true, true, true, true, true, true, false, false, false,
        false, false, false, false, false, false, false, false, false, true,
    };

    /// <summary>ACT8 客户端按装备公式本地计算的属性（服务端属性块不生效，值仍持久化保存，待客户端注入阶段接入）。</summary>
    public static readonly bool[] ClientLocal =
    {
        false, false, false, false, false, false, false, false, true, true,
        true, true, true, true, true, true, false, false, false, true,
        false, true, true, true, true, false, false, false, false, true,
    };

    /// <summary>
    /// 阈值规则：Kind 0 = 结果不能为负（下限 0，上限 Cap）；Kind 1 = 有符号（调整量范围 -Cap..+Cap）。
    /// 所有数值均为面板单位。
    /// </summary>
    public static readonly byte[] LimitKind =
    {
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 0, 0, 0,
        0, 0, 0, 0, 0, 1, 1, 1, 1, 1,
    };

    public static readonly int[] LimitCap =
    {
        999999, 999999, 3276, 3276, 3276, 3276, 999999, 999999, 999999, 999999,
        1000, 1000, 1000, 1000, 1000, 1000, 327, 1966, 1966, 999999,
        3276, 999999, 999999, 999999, 999999, 3276, 3276, 3276, 3276, 1000,
    };

    /// <summary>调整量绝对值硬上限。</summary>
    public const int MaxAbsValue = 999999;

    /// <summary>
    /// 面板单位的「原始基础值」数组（与 Names 对齐），用于 UI 计算合法阈值。
    /// 例：力量 = Strength/10（189）；回避率/物理攻击等无服务端基础字段 = 0。
    /// </summary>
    public static int[] BasePanelValues(CharacterStats s)
    {
        var b = new int[Count];
        b[HP] = (int)(s.MaxHp / 10);
        b[MP] = (int)(s.MaxMp / 10);
        b[STR] = s.Strength / 10;
        b[INT] = s.Intelligence / 10;
        b[VIT] = s.Vitality / 10;
        b[SPR] = s.Spirit / 10;
        b[HPREG] = (int)Math.Round(s.HpRegen * 0.06);
        b[MPREG] = (int)Math.Round(s.MpRegen * 0.06);
        b[HARD] = s.HitRecovery / 10;
        b[FRES] = s.FireResistance / 10;
        b[IRES] = s.WaterResistance / 10;
        b[LRES] = s.LightResistance / 10;
        b[DRES] = s.DarkResistance / 10;
        return b;
    }

    /// <summary>
    /// 游戏数值合法性校验（不设人为阈值，只看游戏数值规则）：
    ///   Kind 0（不能为负的属性）：结果 = 基础 + 调整量 必须 ≥ 0，且不超过该属性在游戏属性块里的数值上限；
    ///   Kind 1（可为负的百分比 / 抗性）：调整量须落在该属性可表示的范围 ±Cap 内。
    /// 返回 null 表示通过，否则返回中文原因（"xxx：…… 无法修改 —— 原因"）。
    /// </summary>
    public static string? Validate(int index, int bonus, int baseValue)
    {
        if (index < 0 || index >= Count) return null;
        int b = Math.Clamp(bonus, -MaxAbsValue, MaxAbsValue);
        if (LimitKind[index] == 0)
        {
            int basePos = Math.Max(baseValue, 0);
            int cap = LimitCap[index];
            int lo = Math.Min(basePos, cap);
            int hi = Math.Max(cap - basePos, 0);
            if (b < -lo)
                return $"{Names[index]}：减少 {Math.Abs(b)} 无法修改 —— {Names[index]}不能为负数（当前基础 {baseValue}，最多可减少 {lo}）";
            if (b > hi)
                return $"{Names[index]}：增加 {b} 无法修改 —— 超出游戏数值上限 {cap}（当前基础 {baseValue}，最多可增加 {hi}）";
        }
        else
        {
            int cap = LimitCap[index];
            if (b < -cap || b > cap)
                return $"{Names[index]}：{(b < 0 ? "减少 " + Math.Abs(b) : "增加 " + b)} 无法修改 —— 超出游戏数值范围（该属性允许 -{cap} ~ +{cap}）";
        }
        return null;
    }

    /// <summary>原始属性 + 调整量（全部为 0 时直接返回原对象，不分配）。</summary>
    public static CharacterStats Apply(CharacterStats src, int[]? bonus)
    {
        if (bonus is null || bonus.Length < Count) return src;
        bool any = false;
        for (int i = 0; i < Count; i++) if (bonus[i] != 0) { any = true; break; }
        if (!any) return src;

        CharacterStats s = src.Clone();

        // ---- 83 字节属性块里直接对应的字段（均已真机实测面板联动）----
        // 0 HP / 1 MP：u32，内部 = 面板 ×10
        s.MaxHp = ClampU32((long)s.MaxHp + (long)ClampBonus(bonus[HP]) * 10L, 1);
        s.MaxMp = ClampU32((long)s.MaxMp + (long)ClampBonus(bonus[MP]) * 10L, 1);
        // 2 力量 / 3 智力 / 4 体力 / 5 精神：i16，内部 = 面板 ×10
        s.Strength = ClampI16((long)s.Strength + (long)ClampBonus(bonus[STR]) * 10L, 0);
        s.Intelligence = ClampI16((long)s.Intelligence + (long)ClampBonus(bonus[INT]) * 10L, 0);
        s.Vitality = ClampI16((long)s.Vitality + (long)ClampBonus(bonus[VIT]) * 10L, 0);
        s.Spirit = ClampI16((long)s.Spirit + (long)ClampBonus(bonus[SPR]) * 10L, 0);
        // 17 HP恢复量 / 18 MP恢复量：i16，实测面板 = 原始值 × 0.06 + 装备 → 原始增量 = 调整量 × 50 / 3
        s.HpRegen = ClampI16((long)s.HpRegen + BonusToRegenRaw(bonus[HPREG]), 0);
        s.MpRegen = ClampI16((long)s.MpRegen + BonusToRegenRaw(bonus[MPREG]), 0);
        // 20 硬直：i16（HitRecovery），内部 = 面板 ×10
        s.HitRecovery = ClampI16((long)s.HitRecovery + (long)ClampBonus(bonus[HARD]) * 10L, 0);
        // 25..28 属性抗性：i16，内部 = 面板 ×10（DB 里 220 = 面板 22）
        s.FireResistance = ClampI16((long)s.FireResistance + (long)ClampBonus(bonus[FRES]) * 10L, null);
        s.WaterResistance = ClampI16((long)s.WaterResistance + (long)ClampBonus(bonus[IRES]) * 10L, null);
        s.LightResistance = ClampI16((long)s.LightResistance + (long)ClampBonus(bonus[LRES]) * 10L, null);
        s.DarkResistance = ClampI16((long)s.DarkResistance + (long)ClampBonus(bonus[DRES]) * 10L, null);

        return s;
    }

    /// <summary>
    /// 83 字节属性块扩展字段表（index → 字节偏移/类型/换算倍率）：目前仅 回避率 = 偏移 50 的 u16（0.01% 单位，实测 1400 → +14.0%）。
    /// </summary>
    public static readonly (int Off, char Type, int Scale)[] Extra =
    {
        (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0),
        (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (50, 'w', 100), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0),
        (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0), (0, ' ', 0),
    };

    /// <summary>把 bonus[] 里映射到 83 字节块扩展区的属性写进 raw（长度 83）。返回是否有写入。</summary>
    public static bool ExtraPatch(byte[] raw, int[]? bonus)
    {
        if (bonus is null || bonus.Length < Count || raw.Length < 83) return false;
        bool any = false;
        for (int i = 0; i < Count; i++)
        {
            var e = Extra[i];
            if (e.Type == ' ') continue;
            int b = ClampBonus(bonus[i]);
            if (b == 0) continue;
            long val = (long)b * e.Scale;
            if (e.Type == 'w' && e.Off >= 0 && e.Off + 2 <= 83)
            {
                short cur = (short)(raw[e.Off] | (raw[e.Off + 1] << 8));
                short nv = (short)Math.Clamp(cur + val, short.MinValue, short.MaxValue);
                raw[e.Off] = (byte)(nv & 0xFF); raw[e.Off + 1] = (byte)((nv >> 8) & 0xFF);
                any = true;
            }
            else if (e.Type == 'd' && e.Off >= 0 && e.Off + 4 <= 83)
            {
                int cur = raw[e.Off] | (raw[e.Off + 1] << 8) | (raw[e.Off + 2] << 16) | (raw[e.Off + 3] << 24);
                int nv = (int)Math.Clamp(cur + val, int.MinValue, int.MaxValue);
                raw[e.Off] = (byte)(nv & 0xFF); raw[e.Off + 1] = (byte)((nv >> 8) & 0xFF);
                raw[e.Off + 2] = (byte)((nv >> 16) & 0xFF); raw[e.Off + 3] = (byte)((nv >> 24) & 0xFF);
                any = true;
            }
        }
        return any;
    }

    private static long BonusToRegenRaw(int bonus)
    {
        // 面板 +N → 原始值 +N/0.06 = N*50/3（四舍五入）
        long b = ClampBonus(bonus);
        return (long)Math.Round(b * 50.0 / 3.0, MidpointRounding.AwayFromZero);
    }

    private static int ClampBonus(int v) => Math.Clamp(v, -MaxAbsValue, MaxAbsValue);

    private static uint ClampU32(long v, uint min)
    {
        if (v < min) v = min;
        if (v > uint.MaxValue) v = uint.MaxValue;
        return (uint)v;
    }

    private static short ClampI16(long v, int? min)
    {
        long lo = min ?? short.MinValue;
        if (v < lo) v = lo;
        if (v > short.MaxValue) v = short.MaxValue;
        return (short)v;
    }
}
