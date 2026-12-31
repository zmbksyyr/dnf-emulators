// DNF100CN-Perfect · FreshRoot f1a95c5ee4787c09cfabbfff4e4ba9382382cd46
using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalCompanionRoster
{
    // CompanionTemplates.cs. Requires the matching aicharacter.lst and AIC files.
    public static uint Template(int id,int level)
    {
        if (level is < 1 or > 100) return 0;
        int tier = Tier(level);
        uint basic = TierTemplate(id, tier);
        if (basic == 0) return 0;
        ReadOnlySpan<int> min = Levels;
        System.ReadOnlySpan<int> max = [29, 44, 59, 74, 89, 99, 100, 100, 100];
        int delta = level - min[tier - 1];
        if (delta < 0 || level > max[tier - 1]) return 0;
        if (delta == 0) return basic;

        // One AIC per attainable level and outfit pair. No inference that a
        // client's map load overrides the level in the AIC with the N29 byte.
        System.ReadOnlySpan<int> prior = [0, 28, 57, 86, 115, 144, 168, 178, 178];
        var profile = Profile(id);
        int branch = Math.Max((int)profile.Grow, 1) - 1;
        int baseId = profile.Job * 5000 + (profile.Job == 0 ? 3100 : 2100);
        return checked((uint)(baseId + branch * 178 + prior[tier - 1] + delta - 1));
    }

    public static uint TierTemplate(int id, int tier)
    {
        if (id < 1 || id > Count || tier is < 1 or > 9) return 0;
        var profile = Profile(id);
        // Reject a missing or renumbered career instead of choosing another job.
        uint start = (id, profile.Job, profile.Grow) switch
        {
            (1, 0, 3) => 4632u, // 狂战士
            (2, 1, 1) => 9600u, // 气功师
            (3, 2, 2) => 14616u, // 枪炮师
            (4, 3, 1) => 19600u, // 元素师
            (5, 11, 2) => 59616u, // 暗殿骑士
            (6, 14, 1) => 74600u, // 圣骑士
            (7, 0, 1) => 4600u, // 剑魂
            (8, 0, 2) => 4616u, // 鬼泣
            (9, 0, 4) => 4648u, // 阿修罗
            (10, 0, 5) => 4664u, // 剑影
            (11, 1, 2) => 9616u, // 散打
            (12, 1, 3) => 9632u, // 街霸
            (13, 1, 4) => 9648u, // 柔道家
            (14, 2, 1) => 14600u, // 漫游枪手
            (15, 2, 3) => 14632u, // 机械师
            (16, 2, 4) => 14648u, // 弹药专家
            (17, 2, 5) => 14664u, // 合金战士
            (18, 3, 2) => 19616u, // 召唤师
            (19, 3, 3) => 19632u, // 战斗法师
            (20, 3, 4) => 19648u, // 魔道学者
            (21, 3, 5) => 19664u, // 小魔女
            (22, 4, 1) => 24600u, // 圣骑士
            (23, 4, 2) => 24616u, // 蓝拳圣使
            (24, 4, 3) => 24632u, // 驱魔师
            (25, 4, 4) => 24648u, // 复仇者
            (26, 5, 1) => 29600u, // 漫游枪手
            (27, 5, 2) => 29616u, // 枪炮师
            (28, 5, 3) => 29632u, // 机械师
            (29, 5, 4) => 29648u, // 弹药专家
            (30, 6, 1) => 34600u, // 刺客
            (31, 6, 2) => 34616u, // 死灵术士
            (32, 6, 3) => 34632u, // 忍者
            (33, 6, 4) => 34648u, // 影舞者
            (34, 7, 1) => 39600u, // 气功师
            (35, 7, 2) => 39616u, // 散打
            (36, 7, 3) => 39632u, // 街霸
            (37, 7, 4) => 39648u, // 柔道家
            (38, 8, 1) => 44600u, // 元素爆破师
            (39, 8, 2) => 44616u, // 冰结师
            (40, 8, 3) => 44632u, // 血法师
            (41, 8, 4) => 44648u, // 逐风者
            (42, 8, 5) => 44664u, // 次元行者
            (43, 9, 0) => 49600u, // 黑暗武士
            (44, 10, 0) => 54600u, // 缔造者
            (45, 11, 1) => 59600u, // 驭剑士
            (46, 11, 3) => 59632u, // 契魔者
            (47, 11, 4) => 59648u, // 流浪武士
            (48, 11, 5) => 59664u, // 刃影
            (49, 12, 1) => 64600u, // 精灵骑士
            (50, 12, 2) => 64616u, // 混沌魔灵
            (51, 12, 3) => 64632u, // 帕拉丁
            (52, 12, 4) => 64648u, // 龙骑士
            (53, 13, 1) => 69600u, // 征战者
            (54, 13, 2) => 69616u, // 决战者
            (55, 13, 3) => 69632u, // 狩猎者
            (56, 13, 4) => 69648u, // 暗枪士
            (57, 14, 2) => 74616u, // 异端审判者
            (58, 14, 3) => 74632u, // 巫女
            (59, 14, 4) => 74648u, // 诱魔者
            (60, 15, 1) => 79600u, // 暗刃
            (61, 15, 2) => 79616u, // 特工
            (62, 15, 3) => 79632u, // 战线佣兵
            (63, 15, 4) => 79648u, // 源能专家
            _ => 0u
        };
        return start == 0 ? 0 : start + (uint)(tier - 1);
    }
}
