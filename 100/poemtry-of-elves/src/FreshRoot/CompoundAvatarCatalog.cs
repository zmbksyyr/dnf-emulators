using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// C2S 99 普通/黄金/巨匠/稀有克隆装扮合成器请求，固定 22 字节。
public sealed class CompoundAvatarRequest
{
    public ushort Source { get; init; }
    public ushort First { get; init; }
    public uint FirstTemplate { get; init; }
    public ushort Second { get; init; }
    public uint SecondTemplate { get; init; }
    public uint Product { get; init; }
    public ushort Ability { get; init; }
    public byte RandomStyle { get; init; }
    public byte Kind { get; init; }

    public static bool TryParse(byte[] body, out CompoundAvatarRequest? request, out string error)
    {
        request = null;
        error = "";
        if (body.Length != 22)
        {
            error = $"请求长度不对: {body.Length}";
            return false;
        }
        var req = new CompoundAvatarRequest
        {
            Source = BitConverter.ToUInt16(body, 0),
            First = BitConverter.ToUInt16(body, 2),
            FirstTemplate = BitConverter.ToUInt32(body, 4),
            Second = BitConverter.ToUInt16(body, 8),
            SecondTemplate = BitConverter.ToUInt32(body, 10),
            Product = BitConverter.ToUInt32(body, 14),
            Ability = BitConverter.ToUInt16(body, 18),
            RandomStyle = body[20],
            Kind = body[21]
        };
        if (req.First > 479 || req.Second > 479 || req.First == req.Second || req.RandomStyle > 1)
        {
            error = $"槽位或标志不合法: first={req.First} second={req.Second} randomStyle={req.RandomStyle}";
            return false;
        }
        request = req;
        return true;
    }
}

public sealed record CompoundAvatarPool(int BaseRate, int AdvancedRate, (long Id, int Weight)[] Rare, long[] Ordinary);

public sealed class CompoundAvatarPlan
{
    public required long SourceItemId { get; init; }
    public required int SourceSlot { get; init; }
    public required List<(int Slot, long ItemId, ushort Ability)> Products { get; init; }
    public required List<(int Slot, long ItemId, long Count)> Inventory { get; init; }
    public required List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> Avatars { get; init; }
}

// 普通装扮合成池来自 PVF etc/compoundavatar.etc 对应的 16 个职业表。
public static class CompoundAvatarCatalog
{
    // 与参考端一致：普通合成器与追忆不同（追忆用独立表，这里不支持），黄金是 1，巨匠/稀有克隆/钻石是 5。
    public static int? SourceKind(long itemId) => itemId switch
    {
        21 => 0,
        899 => 1,
        490704046 or 490709241 or 10007495 => 5,
        _ => null
    };

    private static readonly Lazy<Dictionary<int, Dictionary<int, CompoundAvatarPool>>> Jobs = new(Load);

    private static Dictionary<int, Dictionary<int, CompoundAvatarPool>> Load()
    {
        using var stream = typeof(CompoundAvatarCatalog).Assembly
            .GetManifestResourceStream("FreshRoot.compound-avatar.json")
            ?? throw new InvalidDataException("缺少嵌入资源 compound-avatar.json");
        using var doc = JsonDocument.Parse(stream);
        var jobs = new Dictionary<int, Dictionary<int, CompoundAvatarPool>>();
        foreach (var jobProp in doc.RootElement.GetProperty("jobs").EnumerateObject())
        {
            var parts = new Dictionary<int, CompoundAvatarPool>();
            foreach (var partProp in jobProp.Value.EnumerateObject())
            {
                var v = partProp.Value;
                var rare = new List<(long Id, int Weight)>();
                foreach (var pair in v.GetProperty("rare").EnumerateArray())
                    rare.Add((pair[0].GetInt64(), pair[1].GetInt32()));
                var ordinary = v.GetProperty("ordinary").EnumerateArray().Select(x => x.GetInt64()).ToArray();
                parts[int.Parse(partProp.Name)] = new CompoundAvatarPool(
                    v.GetProperty("base").GetInt32(),
                    v.GetProperty("adv").GetInt32(),
                    rare.ToArray(),
                    ordinary);
            }
            jobs[int.Parse(jobProp.Name)] = parts;
        }
        return jobs;
    }

    public static int[] Rates(CompoundAvatarPool pool, int kind, int advanced)
    {
        // 与参考端一致：PVF 基础稀有率 + 高级时装件数 * 上级稀有率，单位为万分之一。
        if (advanced is < 0 or > 2 || kind is not (0 or 1 or 5) || pool.BaseRate > 10000 || pool.AdvancedRate > 10000
            || pool.Rare.Length != 3 || pool.Rare.Select(r => r.Weight).OrderBy(w => w).SequenceEqual(new[] { 200, 300, 500 }) == false)
            throw new InvalidDataException("合成概率表配置不合法");
        int rate = pool.BaseRate + advanced * pool.AdvancedRate;
        if (kind == 1) rate += 200; // 黄金合成器额外 +2%
        var rates = new int[pool.Rare.Length];
        for (int i = 0; i < pool.Rare.Length; i++)
        {
            int weight = pool.Rare[i].Weight;
            rates[i] = checked(rate * weight / 100) + (kind == 5 ? weight switch { 500 => 4000, 300 => 2800, 200 => 2200, _ => 0 } : 0);
        }
        if (rates.Sum() > 100000) throw new InvalidDataException("合成概率超过 100%");
        return rates;
    }

    public static bool TryPlan(CharRow row, CompoundAvatarRequest request, int roll, int styleRoll,
        out CompoundAvatarPlan? plan, out string error)
    {
        plan = null;
        error = "";
        if (row.Job < 0 || row.Job >= AbsoluteAvatarCatalog.JobNames.Length)
        {
            error = $"角色职业编号不合法: {row.Job}";
            return false;
        }
        if (roll is < 0 or >= 100000 || styleRoll is < 0 or >= 100000)
        {
            error = "随机数超出范围";
            return false;
        }
        if (request.Ability >= 255 || request.Product is 0 or uint.MaxValue)
        {
            error = $"请求字段不合法: product={request.Product} ability={request.Ability}";
            return false;
        }
        if (request.RandomStyle != (request.Product == 1 ? 1 : 0))
        {
            error = $"随机款式标志不匹配: product={request.Product} randomStyle={request.RandomStyle}";
            return false;
        }

        var inventory = CharStore.GetInventory(row);
        var source = inventory.FirstOrDefault(i => i.Slot == request.Source);
        if (source.Item2 <= 0 || source.Item3 <= 0)
        {
            error = $"背包槽位 {request.Source} 没有合成器";
            return false;
        }
        int? sourceKind = SourceKind(source.Item2);
        if (sourceKind == null)
        {
            error = $"物品 {source.Item2} 不是支持的装扮合成器";
            return false;
        }
        if (sourceKind.Value != request.Kind)
        {
            error = $"合成器类型不匹配: 实际 {sourceKind.Value} 请求 {request.Kind}";
            return false;
        }

        var avatars = CharStore.GetAvatarInventory(row);
        var firstIndex = avatars.FindIndex(a => a.Slot == request.First);
        var secondIndex = avatars.FindIndex(a => a.Slot == request.Second);
        if (firstIndex < 0 || secondIndex < 0)
        {
            error = $"装扮栏槽位不存在: first={request.First} second={request.Second}";
            return false;
        }
        var first = avatars[firstIndex];
        var second = avatars[secondIndex];
        if (first.ItemId != request.FirstTemplate || second.ItemId != request.SecondTemplate)
        {
            error = "材料时装与服务端记录不匹配";
            return false;
        }
        if (first.Count != 1 || second.Count != 1 || first.Period != 3 || second.Period != 3)
        {
            error = "材料必须是永久且单件的时装";
            return false;
        }
        if (!AbsoluteAvatarCatalog.TryGetInput(first.ItemId, out int firstGrade, out int firstMask)
            || !AbsoluteAvatarCatalog.TryGetInput(second.ItemId, out int secondGrade, out int secondMask))
        {
            error = "材料包含不能用于合成的时装";
            return false;
        }
        if ((firstMask & (1 << row.Job)) == 0 || (secondMask & (1 << row.Job)) == 0)
        {
            error = "材料时装不是本职可交易装扮";
            return false;
        }
        if (firstGrade is not (1 or 2) || secondGrade is not (1 or 2))
        {
            error = "材料时装等级不合法";
            return false;
        }
        int firstPart = GiftCatalog.AvatarSlot(first.ItemId);
        int secondPart = GiftCatalog.AvatarSlot(second.ItemId);
        if (firstPart < 0 || firstPart > 7 || firstPart != secondPart)
        {
            error = $"两个材料必须是同一部位: first={firstPart} second={secondPart}";
            return false;
        }
        if (!Jobs.Value.TryGetValue(row.Job, out var parts) || !parts.TryGetValue(firstPart, out var pool))
        {
            error = $"缺少职业 {row.Job} 部位 {firstPart} 的普通合成表";
            return false;
        }

        long ordinaryId;
        if (request.Product == 1)
        {
            int styleIndex = (int)((long)styleRoll * pool.Ordinary.Length / 100000);
            ordinaryId = pool.Ordinary[styleIndex];
        }
        else
        {
            if (!pool.Ordinary.Contains(request.Product))
            {
                error = $"目标款式 {request.Product} 不在该职业/部位的款式列表中";
                return false;
            }
            ordinaryId = request.Product;
        }

        int advanced = (firstGrade == 2 ? 1 : 0) + (secondGrade == 2 ? 1 : 0);
        int[] rates;
        try { rates = Rates(pool, request.Kind, advanced); }
        catch (Exception ex) { error = ex.Message; return false; }
        int rareIndex = -1;
        int threshold = 0;
        for (int i = 0; i < rates.Length; i++)
        {
            threshold += rates[i];
            if (roll < threshold) { rareIndex = i; break; }
        }

        // 先移除两件材料，再在空槽位依次放入普通结果和（可选的）稀有结果。
        var newAvatars = new List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)>(avatars);
        int removeFirst = newAvatars.FindIndex(a => a.Slot == first.Slot);
        if (removeFirst >= 0) newAvatars.RemoveAt(removeFirst);
        int removeSecond = newAvatars.FindIndex(a => a.Slot == second.Slot);
        if (removeSecond >= 0) newAvatars.RemoveAt(removeSecond);

        var occupied = newAvatars.Select(a => a.Slot).ToHashSet();
        var outputSlots = new List<int>();
        int needed = rareIndex >= 0 ? 2 : 1;
        for (int slot = 0; slot <= 479 && outputSlots.Count < needed; slot++)
        {
            if (!occupied.Contains(slot)) outputSlots.Add(slot);
        }
        if (outputSlots.Count < needed)
        {
            error = "装扮栏已满，没有空位放合成结果";
            return false;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var products = new List<(int Slot, long ItemId, ushort Ability)>();
        int productIndex = 0;
        newAvatars.Add((outputSlots[productIndex], ordinaryId, 3, now, 1, request.Ability));
        products.Add((outputSlots[productIndex], ordinaryId, request.Ability));
        productIndex++;
        if (rareIndex >= 0)
        {
            long rareId = pool.Rare[rareIndex].Id;
            newAvatars.Add((outputSlots[productIndex], rareId, 3, now, 1, request.Ability));
            products.Add((outputSlots[productIndex], rareId, request.Ability));
        }

        var newInventory = new List<(int Slot, long ItemId, long Count)>(inventory);
        int sourceIndex = newInventory.FindIndex(i => i.Slot == request.Source);
        if (source.Item3 <= 1) newInventory.RemoveAt(sourceIndex);
        else newInventory[sourceIndex] = (source.Slot, source.Item2, source.Item3 - 1);

        plan = new CompoundAvatarPlan
        {
            SourceItemId = source.Item2,
            SourceSlot = request.Source,
            Products = products,
            Inventory = newInventory,
            Avatars = newAvatars
        };
        return true;
    }
}
