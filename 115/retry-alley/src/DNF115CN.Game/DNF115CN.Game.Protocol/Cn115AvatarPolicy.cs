#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Collections.Generic;
using System.Text;
using DNF115CN.Pvf;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Shared inventory validation for local single-player avatar conversions.</summary>
public static class Cn115AvatarPolicyValidation
{
    public static InventoryItemRecord RequireSource(Cn115Inventory inventory, Cn115ShopInventory delivery,
        CharacterRecord character, long instance)
    {
        if (!character.TutorialCompleted) throw new InvalidDataException("Complete the introduction first");
        var row = inventory.Items(character).SingleOrDefault(x => x.Instance == instance && x.Address.Space == 1)
            ?? throw new InvalidDataException("Avatar is not owned in this character's bag");
        var range = delivery.Destination(row.Item);
        if (row.State.Length != 212 || row.Sockets.Length != 0 || row.Auxiliary.Length != 0
            || row.Fusion is { Length: > 0 } || range.Space != 1 || row.Address.Slot < range.First || row.Address.Slot > range.Last
            || inventory.Shape(row.Item) != TownEquipmentCn115.Shape.Avatar
            || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != row.Item
            || (!inventory.ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(56)) is not (0 or uint.MaxValue)))
            throw new InvalidDataException("Require a permanent plain avatar in its inventory range");
        var record = inventory.Equipment(row.Item) ?? throw new InvalidDataException("Missing source PVF");
        if (record.Sections.TryGetProperty("[impossible compound]", out _))
            throw new InvalidDataException("This avatar forbids conversion");
        return row;
    }
}

/// <summary>Explicit local conversion rules sourced from the pinned PVF.</summary>
public sealed class Cn115AvatarPolicy(SqliteInventoryStore store, Cn115Inventory inventory,
    Cn115ShopInventory delivery, PvfGameContent live)
{
    public const uint Material = 490706388;
    public const string Policy = "[SERVER_POLICY] 独特升级消耗一件同部位装扮和12个PVF材料，确定性发放所选产物。职业转换消耗一件同部位同品质装扮和1个材料，产物须满足当前职业。原生界面协议尚未绑定。";
    public sealed record Candidate(uint Item, string Name, string Type, int Grade);
    private readonly JsonElement unique = PvfDocuments.Sections(live.Documents.Tokens("etc/chn_compounduniqueavatar.etc"));
    private static string Normalize(string s) => s.Replace("[", "").Replace("]", "").Replace(" ", "").ToLowerInvariant();
    private static int Grade(PvfContentRecord item) => PvfAvatarRecastCatalog.Number(item, "[grade]");

    public IReadOnlyList<InventoryItemRecord> Owned(CharacterRecord role) => inventory.Items(role).Where(x => x.Address.Space == 1).ToArray();
    public Candidate[] Candidates(CharacterRecord role, long instance, string mode)
    {
        var source = Cn115AvatarPolicyValidation.RequireSource(inventory, delivery, role, instance);
        var src = inventory.Equipment(source.Item) ?? throw new InvalidDataException("Missing source PVF");
        var srcRule = inventory.Rule(source.Item) ?? throw new InvalidDataException("Invalid avatar rule");
        var job = inventory.JobToken(role) ?? throw new InvalidDataException("Unknown character profession");
        var ids = new HashSet<uint>();
        if (mode == "unique")
        {
            if (!unique.TryGetProperty(srcRule.Type, out var rows)) return Array.Empty<Candidate>();
            foreach (var row in rows.EnumerateArray())
            {
                bool active = false;
                foreach (var value in row.EnumerateArray())
                {
                    if (value.ValueKind == JsonValueKind.String) active = Normalize(value.GetString() ?? "") == Normalize(job);
                    else if (active && value.TryGetUInt32(out var id)) ids.Add(id);
                }
            }
        }
        else if (mode == "class")
        {
            foreach (var entry in live.Documents.Index("equipment"))
            {
                var path = entry.Value.Replace('\\', '/');
                if (path.Contains("/avatar/", StringComparison.OrdinalIgnoreCase)
                    && Normalize(path).Contains("/" + Normalize(job) + "/avatar/", StringComparison.Ordinal) && entry.Key > 0)
                    ids.Add((uint)entry.Key);
            }
        }
        else throw new InvalidDataException("Mode must be unique or class");
        var result = new List<Candidate>();
        foreach (uint id in ids.Order())
        {
            if (id == source.Item) continue;
            var item = inventory.Equipment(id);
            var rule = inventory.Rule(id);
            if (item is null || rule is null || rule.Type != srcRule.Type || inventory.Shape(id) != TownEquipmentCn115.Shape.Avatar
                || !PvfEquipmentRules.MeetsBaseRequirements(rule, role.Level, job, rule.Type)
                || delivery.Destination(id).Space != 1) continue;
            if (mode == "unique" && Cn115UniqueAvatars.UniqueTypeRaw(item) < 0) continue;
            if (mode == "class" && Grade(item) != Grade(src)) continue;
            result.Add(new Candidate(id, item.Sections.TryGetProperty("[name]", out var name) ? name.ToString() : id.ToString(), rule.Type, Grade(item)));
        }
        return result.ToArray();
    }

    public InventoryUseResult Execute(CharacterRecord role, string requestId, long instance, uint target, string mode)
    {
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 80 || requestId.Any(char.IsControl))
            throw new InvalidDataException("RequestId must contain 1-80 printable characters");
        byte[] identity = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { instance, target, mode }));
        string key = "avatar-policy:" + requestId;
        var cached = store.FindUse(role.AccountId, role.Id, key, identity);
        if (cached != null) return cached;
        var source = Cn115AvatarPolicyValidation.RequireSource(inventory, delivery, role, instance);
        if (!Candidates(role, instance, mode).Any(x => x.Item == target)) throw new InvalidDataException("Target is outside the PVF policy catalog");
        uint cost = mode == "unique" ? 12u : 1u;
        var before = store.List(role.AccountId, role.Id);
        var consumed = new List<InventoryItemRecord> { source };
        ulong supplied = 0;
        foreach (var material in before.Where(x => x.Item == Material && x.Address.Space == 0).OrderBy(x => x.Address.Slot))
        {
            if (material.State.Length != 212 || material.Sockets.Length != 0 || material.Auxiliary.Length != 0
                || material.Fusion is { Length: > 0 } || BinaryPrimitives.ReadUInt32LittleEndian(material.State.AsSpan(2)) != Material)
                throw new InvalidDataException("Invalid material state");
            supplied += BinaryPrimitives.ReadUInt32LittleEndian(material.State.AsSpan(6));
            consumed.Add(material);
            if (supplied >= cost) break;
        }
        if (supplied < cost) throw new InvalidDataException("Insufficient conversion material");
        var rewards = new List<(uint Item, uint Count)> { (target, 1u) };
        if (supplied > cost) rewards.Add((Material, checked((uint)(supplied - cost))));
        var removed = consumed.Select(x => x.Instance).ToHashSet();
        var plan = delivery.Plan(before.Where(x => !removed.Contains(x.Instance)).ToArray(), rewards)
            ?? throw new InvalidDataException("Insufficient inventory capacity");
        return store.DisjointOnce(role.AccountId, role.Id, key, identity, consumed, plan.NewItems, plan.Updates,
            checked((uint)store.Gold(role.AccountId, role.Id)), new byte[] { 1 }, requireUnreferencedSources: true,
            responseForRewards: grants => JsonSerializer.SerializeToUtf8Bytes(new { ok = true, mode, target, material = Material, cost,
                grants = grants.Select(x => new { x.Instance, x.Item, x.Address.Space, x.Address.Slot }) }))
            ?? throw new InvalidDataException("Inventory changed during avatar conversion");
    }
}
