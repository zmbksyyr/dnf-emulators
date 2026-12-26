using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class DungeonRewards
{
    public sealed record WisdomPlan(byte NativeType, byte PillarType, List<(long Item, long Count)> Rewards);
    public sealed record WisdomPoolItem(long Id, int Weight);
    private static readonly Lazy<Dictionary<string, WisdomPoolItem[]>> WisdomPools = new(() =>
    {
        using var stream = PvfAssetCache.Open("FreshRoot.wisdom-pools.json");
        var pools = JsonSerializer.Deserialize<Dictionary<string, WisdomPoolItem[]>>(stream)!;
        foreach (var key in new[] { "1", "2", "3" })
        {
            var rows = pools[key];
            if (rows.Length == 0 || rows.Any(r => r.Id <= 0 || r.Weight <= 0) || rows.Select(r => r.Id).Distinct().Count() != rows.Length)
                throw new InvalidDataException("Invalid Wisdom pool " + key);
        }
        return pools;
    });
    private static readonly Lazy<JsonDocument> WisdomRules = new(() =>
    {
        using var stream = PvfAssetCache.Open("FreshRoot.wisdom-drops.json");
        return JsonDocument.Parse(stream);
    });

    // These are the workspace's configured compatibility rates, not recovered official rates.
    // Freeze this complete plan at admission; rendering, death and settlement reuse it.
    // epicPerTenThousand / mythicPerTenThousand 来自 GM 掉落管理（万分比）；为空时回退 wisdom-drops.json 默认值。
    public static WisdomPlan PrepareWisdom(byte difficulty, Func<long, long>? draw = null, bool luckyRing=false, bool watcher=false, bool potion=false,
        int? epicPerTenThousand = null, int? mythicPerTenThousand = null, int mythicBoost = 0)
    {
        var cfg = WisdomRules.Value.RootElement;
        int scale = cfg.GetProperty("scale").GetInt32();
        var rates = cfg.GetProperty("rates");
        int epic = ResolveWisdomWeight(rates.GetProperty("epicWeight").GetInt32(), epicPerTenThousand, scale);
        int mythic = ResolveWisdomWeight(rates.GetProperty("mythicWeight").GetInt32(), mythicPerTenThousand, scale);
        int gold = rates.GetProperty("goldPillarWeight").GetInt32();
        int companion = rates.TryGetProperty("rainbowEpicWeight", out var companionValue) ? companionValue.GetInt32() : epic;
        // A valid GM profile can already be at the pillar limit. Only increase
        // the event bonus as far as the configured gold and epic rates allow.
        if (mythicBoost > 0 && scale > gold && companion >= 0 && companion <= scale)
        {
            long limit = scale - gold - 1;
            if (companion > 0) limit = Math.Min(limit, (long)(epic - gold) * scale / companion);
            if (companion < scale) limit = Math.Min(limit, (long)(scale - epic) * scale / (scale - companion));
            mythic = (int)Math.Max(mythic, Math.Min(limit, (long)mythic * (1 + Math.Min(mythicBoost, 5))));
        }
        // Item 490708540 doubles only the base epic rate. Ring 1364 adds
        // five percentage points separately. Neither changes the mythic roll.
        if(scale<=0)throw new InvalidDataException("Invalid Wisdom scale");
        long ring=luckyRing?(long)scale*50000/1000000:0;
        int quantityWeight=(int)Math.Min(scale,epic+ring);
        if(potion || luckyRing)
        {
            long maximum=scale-mythic+(long)mythic*companion/scale;
            epic=(int)Math.Min(maximum,(potion?2L:1L)*epic+ring);
        }
        long normalEpic = (long)epic * scale - (long)gold * scale - (long)mythic * companion;
        long normalScale = (long)(scale - mythic - gold) * scale;
        if (scale <= 0 || epic <= 0 || epic > scale || mythic < 0 || gold < 0 || companion < 0 || companion > scale || normalScale <= 0 || normalEpic < 0 || normalEpic > normalScale)
            throw new InvalidDataException("Inconsistent Wisdom pillar and reward rates");
        long Next(long bound)
        {
            if (bound <= 0) throw new InvalidDataException("Empty Wisdom draw");
            long value = draw == null ? Random.Shared.NextInt64(bound) : draw(bound);
            return value >= 0 && value < bound ? value : throw new InvalidDataException("Wisdom draw outside bound");
        }
        long pillarRoll = Next(scale);
        bool rainbow = pillarRoll < mythic;
        byte pillar = rainbow ? (byte)6 : pillarRoll < mythic + gold ? (byte)3 : (byte)0;
        bool epicHit = rainbow ? Next(scale) < companion : pillar == 3 || Next(normalScale) < normalEpic;
        var rewards = new List<(long, long)>();
        void Pick(IEnumerable<WisdomPoolItem> rows)
        {
            var pool = rows.ToArray();
            long ticket = Next(pool.Sum(r => (long)r.Weight));
            foreach (var row in pool)
            {
                if (ticket < row.Weight) { rewards.Add((row.Id, 1)); return; }
                ticket -= row.Weight;
            }
            throw new InvalidDataException("Wisdom pool weight mismatch");
        }
        if (rainbow) Pick(WisdomPools.Value["3"]);
        if (epicHit)
        {
            var trials = cfg.GetProperty("epic").GetProperty("trials").EnumerateArray().ToArray();
            int total = trials.Sum(r => r.GetProperty("weight").GetInt32());
            long ticket = Next(total);
            int attempts = 0;
            foreach (var trial in trials)
            {
                int weight = trial.GetProperty("weight").GetInt32();
                if (ticket < weight) { attempts = trial.GetProperty("attempts").GetInt32(); break; }
                ticket -= weight;
            }
            int quantity = WisdomEpicCount(attempts, (double)quantityWeight / scale, Next(1L << 53) / (double)(1L << 53));
            // Pool 1 contains tradable products, separate from standard epic drops.
            var pool = WisdomPools.Value["2"];
            for (int i = 0; i < quantity; i++) Pick(pool);
        }
        foreach (var material in cfg.GetProperty("materials").EnumerateArray())
        {
            if (material.TryGetProperty("condition", out var condition) && condition.GetString() != "always" && !rainbow) continue;
            if (Next(scale) >= material.GetProperty("weight").GetInt32()) continue;
            var range = material.GetProperty("quantities")[difficulty == 0 ? 0 : 1];
            int minimum = range.GetProperty("minimum").GetInt32(), maximum = range.GetProperty("maximum").GetInt32();
            long item = material.GetProperty("itemId").GetInt64();
            rewards.Add((watcher && item == 10313633 ? 490022671 : item, minimum + Next(maximum - minimum + 1)));
        }
        return new WisdomPlan(rainbow ? (byte)6 : epicHit ? (byte)3 : (byte)0, pillar, rewards);
    }

    private static int ResolveWisdomWeight(int fallback, int? perTenThousand, int scale)
    {
        if (!perTenThousand.HasValue) return fallback;
        int weight = perTenThousand.Value;
        if (weight < 0 || weight > 10_000) throw new InvalidDataException("Invalid Wisdom rate: 万分比需在 0~10000 之间");
        return checked((int)((long)weight * scale / 10_000));
    }

    // GM 保存前校验史诗/神话万分比组合，保持与 PrepareWisdom 完全一致的前置条件（金色柱子固定 10%）。
    public static void ValidateWisdomRates(int epicPerTenThousand, int mythicPerTenThousand)
    {
        var cfg = WisdomRules.Value.RootElement;
        int scale = cfg.GetProperty("scale").GetInt32();
        var rates = cfg.GetProperty("rates");
        int epic = ResolveWisdomWeight(0, epicPerTenThousand, scale);
        int mythic = ResolveWisdomWeight(0, mythicPerTenThousand, scale);
        int gold = rates.GetProperty("goldPillarWeight").GetInt32();
        int companion = rates.TryGetProperty("rainbowEpicWeight", out var companionValue) ? companionValue.GetInt32() : epic;
        long normalEpic = (long)epic * scale - (long)gold * scale - (long)mythic * companion;
        long normalScale = (long)(scale - mythic - gold) * scale;
        if (scale <= 0 || epic <= 0 || epic > scale || mythic < 0 || gold < 0 || companion < 0 || companion > scale || normalScale <= 0 || normalEpic < 0 || normalEpic > normalScale)
            throw new InvalidDataException("史诗/神话概率组合无效（金色柱子固定 10%，请提高史诗概率或降低神话概率）");
    }

    // 终末的引导：每局保底 1 件史诗，另按可配的万分比概率额外判定 1 件神话。
    public static List<long> RollEndGuideEquipment(int mythicPerTenThousand, Func<int, int>? draw = null)
    {
        if (mythicPerTenThousand < 0 || mythicPerTenThousand > 10_000)
            throw new InvalidDataException("EndGuide 神话概率需在 0~10000 之间");
        var items = new List<long> { RollWisdomEquipment(false) };
        int roll = draw == null ? Random.Shared.Next(10_000) : draw(10_000);
        if (roll < 0 || roll >= 10_000) throw new InvalidDataException("EndGuide mythic draw outside bound");
        if (roll < mythicPerTenThousand) items.Add(RollWisdomEquipment(true));
        return items;
    }

    public static long RollWisdomEquipment(bool mythic)
    {
        var pool = WisdomPools.Value[mythic ? "3" : "2"];
        long total = pool.Sum(r => (long)r.Weight);
        long ticket = Random.Shared.NextInt64(total);
        foreach (var row in pool)
        {
            if (ticket < row.Weight) return row.Id;
            ticket -= row.Weight;
        }
        return pool[^1].Id;
    }

    // A positive conditional binomial, calibrated so P(at least one epic) stays configured.
    public static int WisdomEpicCount(int attempts, double hitProbability, double roll)
    {
        if (attempts < 1 || attempts > 64 || hitProbability <= 0 || hitProbability > 1 || roll < 0 || roll >= 1)
            throw new ArgumentOutOfRangeException();
        if (hitProbability == 1) return attempts;
        double miss = Math.Pow(1 - hitProbability, 1.0 / attempts);
        double probability = 1 - hitProbability, target = roll * hitProbability;
        for (int count = 1; count < attempts; count++)
        {
            probability *= (attempts - count + 1.0) / count * (1 - miss) / miss;
            if (target < probability) return count;
            target -= probability;
        }
        return attempts;
    }
}
