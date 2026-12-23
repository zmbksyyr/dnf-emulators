using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 成长加速作战活动地下城（400002101-104）通关奖励：
// 按各图预览列表 [difficulty dropitem list] 随机掉落，数量按权重档位随机。
// 参考 110 版本通关奖励“权重池 + 数量档位”的思路；V34 PVF 没有给这 4 个活动图配权重，
// 这里按道具稀有度给出权重档位（概率/数量都可在下表调整）。
public static class GrowthDungeonRewards
{
    public sealed record Tier(uint Count, int Weight);
    public sealed record Rule(uint Item, int ChancePercent, Tier[] Tiers);

    private static readonly Dictionary<uint, Rule[]> Pools = new()
    {
        // 毁灭之地：预览列表 10317419 黑夜残息 / 490023251 黑夜圣痕 / 490026028 光芒圣痕神器护石神秘礼盒 / 490026029 圣痕护石神秘礼盒 / 490026030 稀有符文神秘礼盒
        [400002101] =
        [
            new(10317419, 100, [new(10, 35), new(20, 40), new(30, 25)]),
            new(490023251, 75, [new(5, 45), new(10, 35), new(20, 20)]),
            new(490026028, 15, [new(1, 100)]),
            new(490026029, 25, [new(1, 100)]),
            new(490026030, 40, [new(1, 100)]),
        ],
        // 混沌将至：10319615 绝望矿石 / 490023247 浓烈的绝望矿石 / 10319635 恐怖之瞳 / 490023248 绯红恐怖之瞳
        [400002102] =
        [
            new(10319615, 100, [new(20, 40), new(30, 35), new(50, 25)]),
            new(490023247, 70, [new(5, 50), new(10, 35), new(15, 15)]),
            new(10319635, 10, [new(1, 70), new(2, 30)]),
            new(490023248, 20, [new(1, 60), new(2, 30), new(3, 10)]),
        ],
        // 无形之痕：490025851 金光细沙 / 10316031 紫英花瓣 / 10316032 精巧的紫英花瓣
        // 攻略口径：金光细沙必定掉落，对应材料爆率低；每天两图共10次+每日任务50个约得180~190个细沙 → 单次期望约14个。
        [400002103] =
        [
            new(490025851, 100, [new(10, 45), new(15, 35), new(20, 20)]),
            new(10316031, 30, [new(5, 60), new(10, 40)]),
            new(10316032, 10, [new(1, 70), new(2, 30)]),
        ],
        // 混沌再临：490025851 金光细沙 / 490021192 混沌灵念 / 490021193 哀嚎的混沌灵念
        [400002104] =
        [
            new(490025851, 100, [new(10, 45), new(15, 35), new(20, 20)]),
            new(490021192, 30, [new(5, 60), new(10, 40)]),
            new(490021193, 10, [new(1, 70), new(2, 30)]),
        ],
    };

    public static bool Contains(uint dungeonId) => Pools.ContainsKey(dungeonId);

    // 依次判定每种道具的掉落概率；掉落时按权重选一个数量档位。
    public static List<(uint Item, uint Count)> Roll(uint dungeonId, Random? random = null)
    {
        random ??= Random.Shared;
        var result = new List<(uint Item, uint Count)>();
        if (!Pools.TryGetValue(dungeonId, out var rules)) return result;
        foreach (var rule in rules)
        {
            if (rule.ChancePercent < 100 && random.Next(100) >= rule.ChancePercent) continue;
            int total = rule.Tiers.Sum(t => t.Weight);
            if (total <= 0) continue;
            int roll = random.Next(total);
            uint count = rule.Tiers[^1].Count;
            foreach (var tier in rule.Tiers)
            {
                if (roll < tier.Weight) { count = tier.Count; break; }
                roll -= tier.Weight;
            }
            if (count > 0) result.Add((rule.Item, count));
        }
        return result;
    }
}
