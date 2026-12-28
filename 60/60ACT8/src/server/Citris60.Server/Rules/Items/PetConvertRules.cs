namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s182 宠物转化（内辅「宠物转化」页签入口）；2026-12-23 s184 按用户口径调整档位映射：
///   「稀有替代史诗，高级替代稀有」→ 稀有品质（PVF [rarity] 2）走史诗档；高级（[rarity] 1）及以下走其他档。
///   （客户端对 [creature] 类物品有单独配色：rarity 2 显示紫色，其余显示金色，金色不代表史诗，见 §148。）
///   史诗档（[rarity] ≥ 2，即稀有）宠物蛋（名称含「宠物蛋」）：
///       80% 10~12 灿烂的宇宙灵魂 / 20% 13~15
///   史诗档宠物（名称不含「宠物蛋」，即已孵化宠物 / 不带蛋字的形态）：
///       80% 8~10 / 20% 11~13   （= 蛋档 -2，逻辑相同）
///   其他档（[rarity] < 2，即高级及以下）宠物蛋：
///       80% 5~7 / 20% 8~10
///   其他档宠物（名称不含「宠物蛋」）：
///       80% 3~5 / 20% 6~8     （= 蛋档 -2）
/// 注：ACT8 现存 PVF 的 83 只宠物只有 [rarity] 1（高级）与 2（稀有），s184 起稀有=史诗档、高级=其他档。
/// </summary>
public static class PetConvertRules
{
    public const uint BrilliantSoul = 3260;   // 灿烂的宇宙灵魂

    /// <summary>档位掷点上限（10000 = 100.00%）。</summary>
    public const int RollScale = 10000;
    public const int Tier0Limit = 8000;       // 80% 低档 / 20% 高档

    public readonly record struct PetConvertReward(uint Souls, int Tier);

    /// <summary>史诗档判定（s184 用户口径「稀有替代史诗」）：PVF [rarity] ≥ 2（2=稀有按史诗档，1=高级按其他档）。</summary>
    public static bool IsEpicRarity(uint rarity) => rarity >= 2;

    /// <summary>宠物蛋判定：名称包含「宠物蛋」（含「宠物蛋 (xxx)」与「(宠物蛋) xxx」两种写法）。</summary>
    public static bool IsEggName(string name) => name.Contains("宠物蛋", StringComparison.Ordinal);

    /// <summary>随机掷一次转化奖励（rng 需线程安全，调用方传 Random.Shared）。</summary>
    public static PetConvertReward Roll(bool epic, bool egg, Random rng)
    {
        int tierRoll = rng.Next(RollScale);
        int pick = rng.Next(11);
        return FromRolls(epic, egg, tierRoll, pick);
    }

    /// <summary>
    /// 纯函数版（离线验证用）：tierRoll ∈ [0,9999]，pick ∈ [0,10]。
    /// 区间均为闭区间，pick 超过区间长度时按区间长度取模。
    /// </summary>
    public static PetConvertReward FromRolls(bool epic, bool egg, int tierRoll, int pick)
    {
        if (tierRoll < 0) tierRoll = 0;
        if (tierRoll >= RollScale) tierRoll = RollScale - 1;
        if (pick < 0) pick = 0;

        int tier = tierRoll < Tier0Limit ? 0 : 1;
        if (epic)
        {
            if (egg)
                return tier == 0
                    ? new PetConvertReward(10u + (uint)(pick % 3), 0)
                    : new PetConvertReward(13u + (uint)(pick % 3), 1);
            return tier == 0
                ? new PetConvertReward(8u + (uint)(pick % 3), 0)
                : new PetConvertReward(11u + (uint)(pick % 3), 1);
        }

        if (egg)
            return tier == 0
                ? new PetConvertReward(5u + (uint)(pick % 3), 0)
                : new PetConvertReward(8u + (uint)(pick % 3), 1);
        return tier == 0
            ? new PetConvertReward(3u + (uint)(pick % 3), 0)
            : new PetConvertReward(6u + (uint)(pick % 3), 1);
    }
}