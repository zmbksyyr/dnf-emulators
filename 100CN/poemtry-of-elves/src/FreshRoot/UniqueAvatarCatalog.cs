using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// C2S 1787 神器装扮升级/合成请求，固定 45 字节（前 13 字节不透明前缀 + 8 个 I32）。
public sealed record UniqueAvatarRequest(
    int Mode, int Material, int First, int Second, int Target, uint Product, int Ability, int Season)
{
    public UniqueAvatarRequest Normalize() => Mode switch
    {
        0 => this with { First = -1, Second = -1 },
        2 => this with { Target = -1 },
        _ => this
    };

    public static bool TryParse(byte[] body, out UniqueAvatarRequest? request, out string error)
    {
        request = null;
        error = "";
        if (body.Length != 45)
        {
            error = $"请求长度不对: {body.Length}";
            return false;
        }
        int mode = BitConverter.ToInt32(body, 13);
        int material = BitConverter.ToInt32(body, 17);
        int first = BitConverter.ToInt32(body, 21);
        int second = BitConverter.ToInt32(body, 25);
        int target = BitConverter.ToInt32(body, 29);
        uint product = BitConverter.ToUInt32(body, 33);
        int ability = BitConverter.ToInt32(body, 37);
        int season = BitConverter.ToInt32(body, 41);
        if (mode is < 0 or > 2
            || material is < -1 or > 479
            || first is < -1 or > 479
            || second is < -1 or > 479
            || target is < -1 or > 479
            || product is 0 or uint.MaxValue
            || ability is < 0 or >= 255
            || season is < 1 or > 100)
        {
            error = $"请求字段越界: mode={mode} material={material} first={first} second={second} target={target} product={product} ability={ability} season={season}";
            return false;
        }
        request = new UniqueAvatarRequest(mode, material, first, second, target, product, ability, season);
        return true;
    }
}

public sealed record UniqueAvatarReward(long ItemId, long Count, int Weight);

public sealed class UniqueAvatarSeason
{
    public required HashSet<long> Targets { get; init; }
    // 职业编号 -> 部位 0..7 -> [普通产物, 克隆产物]
    public required Dictionary<int, Dictionary<int, long[]>> Products { get; init; }
}

public sealed class UniqueAvatarPlan
{
    public required bool Upgraded { get; init; }
    // 回执结果字段：升级成功为神器装扮 ID，升级失败为失败奖励物品 ID。
    public required uint Product { get; init; }
    // 回执数值字段：升级成功为能力编号，升级失败为奖励数量。
    public required uint Value { get; init; }
    public required int Gauge { get; init; }
    public required List<(int Slot, long ItemId, long Count)> Inventory { get; init; }
    public required List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> Avatars { get; init; }
    // 升级成功（110 规则）继承目标稀有装扮的插槽 hex；直接合成建立无孔初始 detail。
    public Dictionary<int, string> InitialSockets { get; init; } = new();
}

// 神器装扮规则来自 PVF etc/chn_compounduniqueavatar.etc 生成的嵌入资源 unique-avatar.json。
public static class UniqueAvatarCatalog
{
    private sealed record Meta(
        long Material,
        int UpgradeCount,
        int CompoundCount,
        int Gauge,
        int[] Rates,
        UniqueAvatarReward[] MysticFail,
        UniqueAvatarReward[] AvatarFail,
        HashSet<long> Clones,
        Dictionary<int, UniqueAvatarSeason> Seasons);

    private static readonly Lazy<Meta> Catalog = new(Load);

    private static Meta Load()
    {
        using var stream = typeof(UniqueAvatarCatalog).Assembly
            .GetManifestResourceStream("FreshRoot.unique-avatar.json")
            ?? throw new InvalidDataException("缺少嵌入资源 unique-avatar.json");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        long material = root.GetProperty("material").GetInt64();
        int upgradeCount = root.GetProperty("upgradeCost").GetInt32();
        int compoundCount = root.GetProperty("compoundCost").GetInt32();
        int gauge = root.GetProperty("gauge").GetInt32();
        int[] rates = root.GetProperty("rates").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        if (material <= 0 || upgradeCount <= 0 || compoundCount <= 0 || gauge is < 1 or > 1000
            || rates.Length != 4 || rates.Any(r => r is < 0 or > 100))
            throw new InvalidDataException("神器装扮规则表配置不合法");

        UniqueAvatarReward[] Rewards(string name)
        {
            var rows = new List<UniqueAvatarReward>();
            foreach (var row in root.GetProperty(name).EnumerateArray())
            {
                long id = row[0].GetInt64();
                long count = row[1].GetInt64();
                int weight = row[2].GetInt32();
                if (id <= 0 || count <= 0 || weight <= 0)
                    throw new InvalidDataException($"神器装扮失败奖励配置不合法: {name}");
                rows.Add(new UniqueAvatarReward(id, count, weight));
            }
            if (rows.Count == 0 || rows.Sum(r => (long)r.Weight) != 10000)
                throw new InvalidDataException($"神器装扮失败奖励权重合计异常: {name}");
            return rows.ToArray();
        }

        var clones = new HashSet<long>();
        foreach (var v in root.GetProperty("clones").EnumerateArray()) clones.Add(v.GetInt64());

        var seasons = new Dictionary<int, UniqueAvatarSeason>();
        foreach (var seasonProp in root.GetProperty("seasons").EnumerateObject())
        {
            int number = int.Parse(seasonProp.Name);
            var season = seasonProp.Value;
            var targets = new HashSet<long>();
            foreach (var t in season.GetProperty("targets").EnumerateArray()) targets.Add(t.GetInt64());
            var products = new Dictionary<int, Dictionary<int, long[]>>();
            foreach (var jobProp in season.GetProperty("products").EnumerateObject())
            {
                int job = int.Parse(jobProp.Name);
                if (job is < 0 or > 15) continue;
                var partMap = new Dictionary<int, long[]>();
                foreach (var partProp in jobProp.Value.EnumerateObject())
                {
                    int part = int.Parse(partProp.Name);
                    if (part is < 0 or > 7) continue;
                    var pair = partProp.Value.EnumerateArray().Select(x => x.GetInt64()).ToArray();
                    if (pair.Length != 2 || pair[0] <= 0 || pair[1] <= 0)
                        throw new InvalidDataException($"神器装扮产物配置不合法: season={number} job={job} part={part}");
                    partMap[part] = pair;
                }
                products[job] = partMap;
            }
            seasons[number] = new UniqueAvatarSeason { Targets = targets, Products = products };
        }
        if (seasons.Count == 0 || seasons.Values.Any(s => s.Products.Count == 0))
            throw new InvalidDataException("神器装扮赛季表为空");

        return new Meta(material, upgradeCount, compoundCount, gauge, rates,
            Rewards("mysticFail"), Rewards("avatarFail"), clones, seasons);
    }

    public static bool IsClone(long itemId) => Catalog.Value.Clones.Contains(itemId);

    private static bool TryFindProduct(UniqueAvatarSeason season, int job, uint productId,
        out int part, out bool isClone)
    {
        part = -1;
        isClone = false;
        if (!season.Products.TryGetValue(job, out var parts)) return false;
        int matches = 0;
        foreach (var kv in parts)
        {
            var pair = kv.Value;
            for (int clone = 0; clone < 2; clone++)
            {
                if (pair[clone] != productId) continue;
                matches++;
                part = kv.Key;
                isClone = clone == 1;
            }
        }
        return matches == 1;
    }

    public static bool TryPlan(CharRow row, UniqueAvatarRequest raw, int roll, int rewardRoll,
        out UniqueAvatarPlan? plan, out string error)
    {
        plan = null;
        error = "";
        if (row.Job is < 0 or > 15)
        {
            error = $"角色职业编号不合法: {row.Job}";
            return false;
        }
        if (roll is < 0 or >= 10000 || rewardRoll is < 0 or >= 10000)
        {
            error = $"随机数超出范围: roll={roll} rewardRoll={rewardRoll}";
            return false;
        }
        if (raw.Ability is < 0 or >= 255)
        {
            error = $"能力编号不合法: {raw.Ability}";
            return false;
        }

        var req = raw.Normalize();
        var meta = Catalog.Value;
        int beforeGauge = CharStore.GetUniqueAvatarGauge(row);
        if (beforeGauge < 0 || beforeGauge > meta.Gauge)
        {
            error = $"保底计数超出范围: {beforeGauge}/{meta.Gauge}";
            return false;
        }

        var inventory = CharStore.GetInventory(row);
        var avatars = CharStore.GetAvatarInventory(row);

        int FindAvatarIndex(int slot) => avatars.FindIndex(a => a.Slot == slot);
        bool ValidateAvatar(int slot, int grade, string label,
            out int index,
            out (int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) avatar,
            out string why)
        {
            avatar = default;
            index = FindAvatarIndex(slot);
            why = "";
            if (index < 0)
            {
                why = $"{label}装扮槽位不存在: {slot}";
                return false;
            }
            avatar = avatars[index];
            if (avatar.Count != 1 || avatar.Period != 3)
            {
                why = $"{label}必须是永久且单件的时装";
                return false;
            }
            if (!AbsoluteAvatarCatalog.TryGetInput(avatar.ItemId, out int actualGrade, out int jobMask)
                || actualGrade != grade
                || (jobMask & (1 << row.Job)) == 0)
            {
                why = $"{label}时装等级、可交易属性或职业不匹配: item={avatar.ItemId} grade={grade}";
                return false;
            }
            int part = GiftCatalog.AvatarSlot(avatar.ItemId);
            if (part is < 0 or > 7)
            {
                why = $"{label}不是可用的装扮部位: item={avatar.ItemId} part={part}";
                return false;
            }
            return true;
        }

        int primaryIndex, secondIndex = -1, firstIndex = -1;
        (int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) primary = default;
        (int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) second = default;

        if (req.Mode == 2)
        {
            if (req.First == req.Second
                || !ValidateAvatar(req.First, 3, "第一件稀有", out primaryIndex, out primary, out error)
                || !ValidateAvatar(req.Second, 3, "第二件稀有", out secondIndex, out second, out error))
                return false;
            int primaryPart = GiftCatalog.AvatarSlot(primary.ItemId);
            int secondPart = GiftCatalog.AvatarSlot(second.ItemId);
            if (primaryPart < 0 || primaryPart > 7 || primaryPart != secondPart)
            {
                error = $"合成神器装扮需要两件同部位稀有装扮: {primaryPart} vs {secondPart}";
                return false;
            }
        }
        else
        {
            if (!ValidateAvatar(req.Target, 3, "目标稀有", out primaryIndex, out primary, out error))
                return false;
            if (req.Mode == 1)
            {
                if (req.Material != -1)
                {
                    error = "高级装扮升级模式不能指定次元玄晶槽位";
                    return false;
                }
                if (req.First == req.Second
                    || !ValidateAvatar(req.First, 2, "第一件高级", out firstIndex, out second, out error))
                    return false;
                if (!ValidateAvatar(req.Second, 2, "第二件高级", out secondIndex, out var secondAvatar, out error))
                    return false;
                second = secondAvatar;
            }
        }

        if (!meta.Seasons.TryGetValue(req.Season, out var season)
            || !TryFindProduct(season, row.Job, req.Product, out int productPart, out bool productClone))
        {
            error = $"目标产物不在职业 {row.Job} 的赛季 {req.Season} 产物表中: product={req.Product}";
            return false;
        }
        int primaryPartIndex = GiftCatalog.AvatarSlot(primary.ItemId);
        if (productPart != primaryPartIndex)
        {
            error = $"产物部位与目标稀有装扮不一致: product={productPart} target={primaryPartIndex}";
            return false;
        }

        long[] rareInputs = req.Mode == 2
            ? new[] { primary.ItemId, second.ItemId }
            : new[] { primary.ItemId };
        bool inputClone = rareInputs.Any(IsClone);
        if (productClone != inputClone)
        {
            error = $"产物克隆属性与材料不一致: productClone={productClone} inputClone={inputClone}";
            return false;
        }
        if (season.Targets.Count > 0 && rareInputs.Any(id => !season.Targets.Contains(id)))
        {
            error = "目标稀有装扮不在该赛季的指定材料列表中";
            return false;
        }

        long crystalCost = req.Mode == 2 ? meta.CompoundCount : meta.UpgradeCount;
        int crystalIndex = -1;
        if (req.Mode != 1)
        {
            if (req.Material < 0)
            {
                error = "缺少次元玄晶背包槽位";
                return false;
            }
            crystalIndex = inventory.FindIndex(i => i.Slot == req.Material);
            if (crystalIndex < 0)
            {
                error = $"背包槽位 {req.Material} 没有次元玄晶";
                return false;
            }
            var crystal = inventory[crystalIndex];
            if (crystal.ItemId != meta.Material || crystal.Count < crystalCost)
            {
                error = $"次元玄晶数量不足或物品不匹配: slot={req.Material} item={crystal.ItemId} count={crystal.Count} need={crystalCost}";
                return false;
            }
        }

        int rate = req.Mode == 2 ? 100 : meta.Rates[req.Mode * 2 + (beforeGauge == meta.Gauge ? 1 : 0)];
        if (rate is < 0 or > 100)
        {
            error = $"神器装扮概率超出范围: {rate}";
            return false;
        }
        bool success = roll < rate * 100;

        var newInventory = new List<(int Slot, long ItemId, long Count)>(inventory);
        var newAvatars = new List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)>(avatars);
        var initialSockets = new Dictionary<int, string>();

        if (req.Mode != 1)
        {
            var crystal = newInventory[crystalIndex];
            if (crystal.Count <= crystalCost) newInventory.RemoveAt(crystalIndex);
            else newInventory[crystalIndex] = (crystal.Slot, crystal.ItemId, crystal.Count - crystalCost);
        }

        void RemoveAvatarSlot(int slot)
        {
            int at = newAvatars.FindIndex(a => a.Slot == slot);
            if (at >= 0) newAvatars.RemoveAt(at);
        }

        if (req.Mode == 2)
        {
            RemoveAvatarSlot(req.First);
            RemoveAvatarSlot(req.Second);
        }
        else if (success)
        {
            RemoveAvatarSlot(req.Target);
            if (req.Mode == 1)
            {
                RemoveAvatarSlot(req.First);
                RemoveAvatarSlot(req.Second);
            }
        }
        else if (req.Mode == 1)
        {
            RemoveAvatarSlot(req.First);
            RemoveAvatarSlot(req.Second);
        }

        bool upgraded;
        uint resultProduct, resultValue;
        if (success)
        {
            var used = newAvatars.Select(a => a.Slot).ToHashSet();
            int freeSlot = Enumerable.Range(0, 480).FirstOrDefault(s => !used.Contains(s), -1);
            if (freeSlot < 0)
            {
                error = "装扮栏已满，没有空位放神器装扮";
                return false;
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            newAvatars.Add((freeSlot, req.Product, 3, now, 1, req.Ability));
            // 110 LocalAvatarConversion/LocalUniqueAvatar：升级保留目标稀有的插槽与徽章，直接合成使用产物初始 detail。
            if (req.Mode != 2 && CharStore.GetAvatarBagSocket(row, primary.Slot) is { Length: > 0 } inherited)
                initialSockets[freeSlot] = Convert.ToHexString(inherited);
            upgraded = true;
            resultProduct = req.Product;
            resultValue = (uint)req.Ability;
        }
        else
        {
            var pool = req.Mode == 0 ? meta.MysticFail : meta.AvatarFail;
            long total = pool.Sum(r => (long)r.Weight);
            if (rewardRoll < 0 || rewardRoll >= total)
            {
                error = "失败奖励随机数超出池范围";
                return false;
            }
            int cursor = rewardRoll;
            UniqueAvatarReward? chosen = null;
            foreach (var reward in pool)
            {
                if (cursor < reward.Weight) { chosen = reward; break; }
                cursor -= reward.Weight;
            }
            if (chosen == null)
            {
                error = "失败奖励池抽取失败";
                return false;
            }
            int stackIndex = newInventory.FindIndex(i => i.ItemId == chosen.ItemId);
            if (stackIndex >= 0)
            {
                var old = newInventory[stackIndex];
                newInventory[stackIndex] = (old.Slot, old.ItemId, checked(old.Count + chosen.Count));
            }
            else
            {
                var range = CharStore.CategoryRange(chosen.ItemId);
                int freeSlot = CharStore.FirstFreeSlot(newInventory.Select(i => i.Slot).ToHashSet(), range.Start, range.End);
                if (freeSlot < 0)
                {
                    error = $"背包没有空位领取失败奖励: {chosen.ItemId}";
                    return false;
                }
                newInventory.Add((freeSlot, chosen.ItemId, chosen.Count));
            }
            upgraded = false;
            resultProduct = checked((uint)chosen.ItemId);
            resultValue = checked((uint)chosen.Count);
        }

        int nextGauge = req.Mode == 2
            ? beforeGauge
            : (success || beforeGauge == meta.Gauge ? 0 : beforeGauge + 1);
        plan = new UniqueAvatarPlan
        {
            Upgraded = upgraded,
            Product = resultProduct,
            Value = resultValue,
            Gauge = nextGauge,
            Inventory = newInventory,
            Avatars = newAvatars,
            InitialSockets = initialSockets
        };
        return true;
    }
}
