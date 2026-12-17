using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// C2S 1113 完美装扮合成器（绝对绑定合成器）请求。
// 请求体固定 144 字节，只有 13..(24+数量*6) 是有效字段，其余是不透明填充。
public sealed class AbsoluteAvatarRequest
{
    public ushort Source { get; init; }
    public uint Product { get; init; }
    public ushort Ability { get; init; }
    public (ushort Slot, uint TemplateId)[] Inputs { get; init; } = Array.Empty<(ushort, uint)>();

    public static bool TryParse(byte[] body, out AbsoluteAvatarRequest? request, out string error)
    {
        request = null;
        error = "";
        if (body.Length != 144)
        {
            error = $"请求长度不对: {body.Length}";
            return false;
        }
        ushort source = BitConverter.ToUInt16(body, 13);
        byte flag = body[15];
        uint product = BitConverter.ToUInt32(body, 16);
        ushort ability = BitConverter.ToUInt16(body, 20);
        ushort count = BitConverter.ToUInt16(body, 22);
        if (flag != 0 || count is < 1 or > 8 || ability >= 255 || product is 0 or uint.MaxValue)
        {
            error = $"字段不合法: flag={flag} count={count} ability={ability} product={product}";
            return false;
        }
        var inputs = new (ushort Slot, uint TemplateId)[count];
        var seenSlots = new HashSet<ushort>();
        for (int i = 0; i < count; i++)
        {
            int off = 24 + i * 6;
            ushort slot = BitConverter.ToUInt16(body, off);
            uint templateId = BitConverter.ToUInt32(body, off + 2);
            if (slot > 479 || templateId is 0 or uint.MaxValue || !seenSlots.Add(slot))
            {
                error = $"材料槽位不合法: index={i} slot={slot} template={templateId}";
                return false;
            }
            inputs[i] = (slot, templateId);
        }
        request = new AbsoluteAvatarRequest { Source = source, Product = product, Ability = ability, Inputs = inputs };
        return true;
    }
}

public sealed record AbsoluteAvatarSource(int Group, int Count, int Grade);

public sealed class AbsoluteAvatarPlan
{
    public required long SourceItemId { get; init; }
    public required int SourceSlot { get; init; }
    public required long ProductItemId { get; init; }
    public required int OutputSlot { get; init; }
    public required int Ability { get; init; }
    public required List<(int Slot, long ItemId, long Count)> Inventory { get; init; }
    public required List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> Avatars { get; init; }
}

// 完美装扮合成器 / 梦想装扮合成器的配方目录，由 PVF 的
// etc/chn_absolute_bind_cube.etc 与对应时装脚本预生成后嵌入程序集。
public static class AbsoluteAvatarCatalog
{
    // 与服务端职业编号一致的 16 个职业名（含缔造者）。
    public static readonly string[] JobNames =
    {
        "swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief", "at fighter",
        "at mage", "demonic swordman", "creator mage", "at swordman", "knight", "demonic lancer",
        "at priest", "gun blader"
    };

    private sealed record Meta(
        Dictionary<long, AbsoluteAvatarSource> Sources,
        Dictionary<int, Dictionary<string, HashSet<long>>> Products,
        Dictionary<long, int> InputJobMasks);

    private static readonly Lazy<Meta> Catalog = new(Load);

    private static Meta Load()
    {
        using var file = typeof(AbsoluteAvatarCatalog).Assembly
            .GetManifestResourceStream("FreshRoot.absolute-avatar-cube.json.gz")
            ?? throw new InvalidDataException("缺少嵌入资源 absolute-avatar-cube.json.gz");
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gzip);
        var root = doc.RootElement;

        var sources = new Dictionary<long, AbsoluteAvatarSource>();
        foreach (var prop in root.GetProperty("sources").EnumerateObject())
        {
            long id = long.Parse(prop.Name);
            var v = prop.Value;
            sources[id] = new AbsoluteAvatarSource(
                v.GetProperty("group").GetInt32(),
                v.GetProperty("count").GetInt32(),
                v.GetProperty("grade").GetInt32());
        }

        var products = new Dictionary<int, Dictionary<string, HashSet<long>>>();
        foreach (var groupProp in root.GetProperty("groups").EnumerateObject())
        {
            int group = int.Parse(groupProp.Name);
            var jobMap = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            foreach (var jobProp in groupProp.Value.EnumerateObject())
            {
                var ids = new HashSet<long>();
                foreach (var partProp in jobProp.Value.EnumerateObject())
                    ids.Add(partProp.Value.GetInt64());
                jobMap[jobProp.Name] = ids;
            }
            products[group] = jobMap;
        }

        var inputs = new Dictionary<long, int>();
        foreach (var prop in root.GetProperty("inputs").EnumerateObject())
            inputs[long.Parse(prop.Name)] = prop.Value.GetInt32();

        return new Meta(sources, products, inputs);
    }

    public static bool TryGetSource(long itemId, out AbsoluteAvatarSource? source)
        => Catalog.Value.Sources.TryGetValue(itemId, out source);

    // 普通装扮合成的材料校验复用同一份“可交易装扮 等级/职业”表。
    public static bool TryGetInput(long itemId, out int grade, out int jobMask)
    {
        if (Catalog.Value.InputJobMasks.TryGetValue(itemId, out int packed))
        {
            grade = packed >> 16;
            jobMask = packed & 0xFFFF;
            return true;
        }
        grade = 0;
        jobMask = 0;
        return false;
    }

    // 校验源材料、职业、目标部位与 4/8 个高级时装的等级/可交易/职业限制。
    public static bool TryPlan(CharRow row, AbsoluteAvatarRequest request, out AbsoluteAvatarPlan? plan, out string error)
    {
        plan = null;
        error = "";
        var meta = Catalog.Value;
        if (row.Job < 0 || row.Job >= JobNames.Length)
        {
            error = $"角色职业编号不合法: {row.Job}";
            return false;
        }
        string jobName = JobNames[row.Job];

        var inventory = CharStore.GetInventory(row);
        var sourceItem = inventory.FirstOrDefault(i => i.Slot == request.Source);
        if (sourceItem.Item2 <= 0 || sourceItem.Item3 <= 0)
        {
            error = $"背包槽位 {request.Source} 没有合成器";
            return false;
        }
        if (!meta.Sources.TryGetValue(sourceItem.Item2, out var sourceDef))
        {
            error = $"物品 {sourceItem.Item2} 不是完美/梦想装扮合成器";
            return false;
        }
        if (sourceDef.Count != request.Inputs.Length)
        {
            error = $"合成器需要 {sourceDef.Count} 个时装，请求给了 {request.Inputs.Length} 个";
            return false;
        }
        if (!meta.Products.TryGetValue(sourceDef.Group, out var groupJobs)
            || !groupJobs.TryGetValue(jobName, out var allowedProducts)
            || !allowedProducts.Contains(request.Product))
        {
            error = $"目标时装 {request.Product} 不在该合成器的职业/部位表里 (group={sourceDef.Group} job={jobName})";
            return false;
        }

        var avatars = CharStore.GetAvatarInventory(row);
        var remaining = new List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)>(avatars);
        var usedSlots = new HashSet<int>();
        foreach (var input in request.Inputs)
        {
            int idx = remaining.FindIndex(a => a.Slot == input.Slot);
            if (idx < 0)
            {
                error = $"装扮栏槽位 {input.Slot} 没有时装";
                return false;
            }
            var av = remaining[idx];
            if (av.ItemId != input.TemplateId)
            {
                error = $"装扮栏槽位 {input.Slot} 物品不匹配: 实际 {av.ItemId} 请求 {input.TemplateId}";
                return false;
            }
            if (av.Count != 1 || av.Period != 3)
            {
                error = $"材料时装必须是永久且单件: slot={input.Slot} count={av.Count} period={av.Period}";
                return false;
            }
            if (!meta.InputJobMasks.TryGetValue(av.ItemId, out int packed))
            {
                error = $"时装 {av.ItemId} 不能作为装扮合成材料";
                return false;
            }
            int inputGrade = packed >> 16;
            int jobMask = packed & 0xFFFF;
            if ((jobMask & (1 << row.Job)) == 0)
            {
                error = $"时装 {av.ItemId} 不是本职可交易装扮";
                return false;
            }
            if (inputGrade != sourceDef.Grade)
            {
                error = $"时装 {av.ItemId} 等级为 {inputGrade}，合成器要求 {sourceDef.Grade}";
                return false;
            }
            if (!usedSlots.Add(av.Slot))
            {
                error = $"材料重复使用槽位 {av.Slot}";
                return false;
            }
            remaining.RemoveAt(idx);
        }

        // 源合成器扣 1 个，数量归零后移除该槽位。
        var newInventory = new List<(int Slot, long ItemId, long Count)>(inventory);
        int sourceIndex = newInventory.FindIndex(i => i.Slot == request.Source);
        if (sourceItem.Item3 <= 1)
            newInventory.RemoveAt(sourceIndex);
        else
            newInventory[sourceIndex] = (sourceItem.Slot, sourceItem.Item2, sourceItem.Item3 - 1);

        int outputSlot = -1;
        var occupied = remaining.Select(a => a.Slot).ToHashSet();
        for (int slot = 0; slot <= 479; slot++)
        {
            if (!occupied.Contains(slot)) { outputSlot = slot; break; }
        }
        if (outputSlot < 0)
        {
            error = "装扮栏已满，没有空位放合成结果";
            return false;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        remaining.Add((outputSlot, request.Product, 3, now, 1, request.Ability));
        plan = new AbsoluteAvatarPlan
        {
            SourceItemId = sourceItem.Item2,
            SourceSlot = request.Source,
            ProductItemId = request.Product,
            OutputSlot = outputSlot,
            Ability = request.Ability,
            Inventory = newInventory,
            Avatars = remaining
        };
        return true;
    }
}
