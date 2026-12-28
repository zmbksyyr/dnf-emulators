namespace Citris60.Server;

/// <summary>
/// s181 时装分解奖励规则（CMD 215 DISJOINT_AVATAR）。
/// 稀有装扮（[grade] 3 / [rarity] 2）：
///   80% 20~30 宇宙之眼 + 3 灿烂的宇宙灵魂
///   15% 30~40 宇宙之眼 + 4 灿烂的宇宙灵魂
///    5% 40~50 宇宙之眼 + 4 灿烂的宇宙灵魂
/// 其他可分解装扮（[grade] 1/2）：
///   80% 10~20 宇宙之眼 + 1 灿烂的宇宙灵魂
///   15% 20~25 宇宙之眼 + 2 灿烂的宇宙灵魂
///    5% 25~30 宇宙之眼 + 3 灿烂的宇宙灵魂
/// </summary>
public static class AvatarDisjointRules
{
    public const uint UniverseEye = 3216;      // 宇宙之眼
    public const uint BrilliantSoul = 3260;    // 灿烂的宇宙灵魂

    /// <summary>档位掷点上限（10000 = 100.00%）。</summary>
    public const int RollScale = 10000;
    public const int Tier0Limit = 8000;        // 80%
    public const int Tier1Limit = 9500;        // 80% + 15%

    public readonly record struct AvatarDisjointReward(uint Eyes, uint Souls, int Tier);

    /// <summary>稀有装扮判定：PVF [grade] 3，或带 [rarity] 2 标记。</summary>
    public static bool IsRareAvatar(ItemCommerce info)
        => info.Grade == 3 || info.Rarity == 2;

    /// <summary>随机掷一次分解奖励（rng 需线程安全，调用方传 Random.Shared）。</summary>
    public static AvatarDisjointReward Roll(bool rare, Random rng)
    {
        int tierRoll = rng.Next(RollScale);
        int pick = rng.Next(11);
        return FromRolls(rare, tierRoll, pick);
    }

    /// <summary>
    /// 纯函数版（离线验证用）：tierRoll ∈ [0,9999]，pick ∈ [0,10]。
    /// 区间均为闭区间，pick 超过区间长度时按区间长度取模。
    /// </summary>
    public static AvatarDisjointReward FromRolls(bool rare, int tierRoll, int pick)
    {
        if (tierRoll < 0) tierRoll = 0;
        if (tierRoll >= RollScale) tierRoll = RollScale - 1;
        if (pick < 0) pick = 0;

        int tier = tierRoll < Tier0Limit ? 0 : (tierRoll < Tier1Limit ? 1 : 2);
        if (rare)
        {
            return tier switch
            {
                0 => new AvatarDisjointReward(20u + (uint)(pick % 11), 3u, 0),
                1 => new AvatarDisjointReward(30u + (uint)(pick % 11), 4u, 1),
                _ => new AvatarDisjointReward(40u + (uint)(pick % 11), 4u, 2),
            };
        }

        return tier switch
        {
            0 => new AvatarDisjointReward(10u + (uint)(pick % 11), 1u, 0),
            1 => new AvatarDisjointReward(20u + (uint)(pick % 6), 2u, 1),
            _ => new AvatarDisjointReward(25u + (uint)(pick % 6), 3u, 2),
        };
    }
}