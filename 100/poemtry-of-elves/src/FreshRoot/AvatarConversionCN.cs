#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreshRoot;

// [change avatar] 道具（如稀有克隆装扮升级券 490710134）：
// 从 PVF stackable 的 [action type] / [stackable action limit indexes] /
// etc/changeavatarreference.etc 读取 源装扮ID -> 目标装扮ID，并缓存目标装扮的
// 品级、部位、是否克隆、职业与等级要求。规则以 110 参考实现 LocalAvatarConversionCatalog 为准。
public static class AvatarConversionCatalog
{
    public const int CacheSchemaVersion = 1;

    public sealed record SourceDef(long Ticket, int MinimumLevel, string[] UsableJobs,
        Dictionary<long, long> Replacements, bool AllowsGradeUpgrade);
    public sealed record AvatarDef(int Grade, int WornSlot, bool IsClone, int MinimumLevel,
        string[] UsableJobs, bool HasExpiration);
    public sealed record Payload(Dictionary<long, SourceDef> Sources, Dictionary<long, AvatarDef> Avatars);

    private static readonly object Gate = new();
    private static Payload? _payload;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var data = EnsurePayload();
        return data.Sources.Count;
    }

    public static void ResetForTests()
    {
        lock (Gate) _payload = null;
        _lastBuildReport = "";
    }

    public static bool TryGetSource(long ticketId, out SourceDef definition)
    {
        var data = EnsurePayload();
        return data.Sources.TryGetValue(ticketId, out definition!);
    }

    public static bool TryGetAvatar(long avatarId, out AvatarDef definition)
    {
        var data = EnsurePayload();
        return data.Avatars.TryGetValue(avatarId, out definition!);
    }

    private static Payload EnsurePayload()
    {
        lock (Gate)
        {
            if (_payload != null) return _payload;
            Payload? cached = PvfModuleCache.LoadOrBuild<Payload>("avatar-conversion", CacheSchemaVersion, BuildFromPvf);
            _payload = cached ?? new Payload(new(), new());
            return _payload;
        }
    }

    private static Payload? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryGetList("list/stackable.lst", out var stackable) || stackable.Count == 0)
        {
            _lastBuildReport = "list/stackable.lst missing";
            return null;
        }
        if (!PvfResources.TryGetList("list/equipment.lst", out var equipment) || equipment.Count == 0)
        {
            _lastBuildReport = "list/equipment.lst missing";
            return null;
        }

        Dictionary<int, Dictionary<long, long>> references = new();
        if (PvfResources.TryRead("etc/changeavatarreference.etc", out string referenceText) && referenceText.Length > 0)
            references = ParseReferenceTable(referenceText);

        var entries = stackable.ToArray();
        var sources = new ConcurrentDictionary<long, SourceDef>();
        int sourceFailures = 0;
        Parallel.For(0, entries.Length, i =>
        {
            var kv = entries[i];
            if (kv.Key == 0) return;
            if (!PvfResources.TryRead(kv.Value, out string text)) return;
            if (!text.Contains("[change avatar]", StringComparison.Ordinal)
                && !text.Contains("[action type etc reference]", StringComparison.Ordinal)) return;
            try
            {
                var definition = ParseSource(kv.Key, text, references);
                if (definition != null && definition.Replacements.Count > 0) sources[kv.Key] = definition;
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
            {
                System.Threading.Interlocked.Increment(ref sourceFailures);
            }
        });

        var avatarIds = new HashSet<long>();
        foreach (var source in sources.Values)
        {
            foreach (var kv in source.Replacements)
            {
                avatarIds.Add(kv.Key);
                avatarIds.Add(kv.Value);
            }
        }

        var avatars = new ConcurrentDictionary<long, AvatarDef>();
        var equipmentEntries = equipment.ToDictionary(kv => kv.Key, kv => kv.Value);
        Parallel.ForEach(avatarIds, id =>
        {
            if (id <= 0 || id > uint.MaxValue) return;
            if (!equipmentEntries.TryGetValue((uint)id, out string? path) || string.IsNullOrEmpty(path)) return;
            if (!PvfResources.TryRead(path, out string text)) return;
            try
            {
                var definition = ParseAvatar(text);
                if (definition != null) avatars[id] = definition;
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException) { }
        });

        _lastBuildReport = $"sources={sources.Count} avatars={avatars.Count} failed={sourceFailures}";
        if (sources.Count == 0) return null;
        return new Payload(new Dictionary<long, SourceDef>(sources), new Dictionary<long, AvatarDef>(avatars));
    }

    // Values may contain bracketed quoted strings, so delimit only a tag at line start.
    private static string Section(string text, string tag)
    {
        var m = Regex.Match(text, @"(?m)^\[" + Regex.Escape(tag) + @"\]\s*\r?\n(.*?)(?=^\[|\z)",
            RegexOptions.Singleline | RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string[] Jobs(string text)
    {
        string raw = Section(text, "usable job");
        return Regex.Matches(raw, "`([^`]+)`").Select(m => m.Groups[1].Value.Trim())
            .Where(x => x.Length > 0).ToArray();
    }

    private static int IntSection(string text, string tag, int fallback)
    {
        string raw = Section(text, tag);
        return int.TryParse(raw, out int value) ? value : fallback;
    }

    private static SourceDef? ParseSource(uint id, string text, IReadOnlyDictionary<int, Dictionary<long, long>> references)
    {
        string action = Section(text, "action type");
        Dictionary<long, long> mappings;
        bool allowsGradeUpgrade = false;
        bool hasReference = Regex.IsMatch(text, @"(?m)^\[action type etc reference\]");
        if (hasReference)
        {
            string referenceType = Section(text, "type").Trim();
            string referenceGroup = Section(text, "group").Trim();
            if (referenceType != "`[change avatar]`" || !int.TryParse(referenceGroup, out int group) || group <= 0)
                return null;
            if (!references.TryGetValue(group, out var referenced)) return null;
            mappings = referenced;
            allowsGradeUpgrade = true;
        }
        else
        {
            const string prefix = "`[change avatar]`";
            if (!action.StartsWith(prefix, StringComparison.Ordinal)) return null;
            long[] values = Regex.Matches(action[prefix.Length..], @"[+-]?\d+")
                .Select(m => long.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (values.Length == 0 || values.Length % 4 != 0) return null;
            string limitText = Section(text, "stackable action limit indexes");
            HashSet<long>? limits = limitText.Length == 0
                ? null
                : Regex.Matches(limitText, @"\d+").Select(m => long.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
            mappings = new Dictionary<long, long>();
            for (int i = 0; i < values.Length; i += 4)
            {
                if (values[i] <= 0 || values[i + 1] <= 0 || values[i + 2] != 0 || values[i + 3] != 5) continue;
                if (limits != null && !limits.Contains(values[i])) continue;
                mappings[values[i]] = values[i + 1];
            }
        }
        if (mappings.Count == 0) return null;
        return new SourceDef(id, IntSection(text, "minimum level", 0), Jobs(text),
            new Dictionary<long, long>(mappings), allowsGradeUpgrade);
    }

    private static Dictionary<int, Dictionary<long, long>> ParseReferenceTable(string text)
    {
        var result = new Dictionary<int, Dictionary<long, long>>();
        string normalized = text.Replace("\r\n", "\n");
        // 原版 110CN etc/changeavatarreference.etc 第 6 组缺少 [/group] 闭合标记，按 [group] 切块解析。
        foreach (string part in Regex.Split(normalized, @"(?m)^\[group\]\s*$").Skip(1))
        {
            var actionMatch = Regex.Match(part, @"\[action type\]\s*([^\r\n]+)");
            var indexMatch = Regex.Match(part, @"\[group index\]\s*(\d+)");
            var listMatch = Regex.Match(part, @"(?s)\[change list\]\s*(.*?)\[/change list\]");
            if (!actionMatch.Success || actionMatch.Groups[1].Value.Trim() != "`[change avatar]`"
                || !indexMatch.Success || !listMatch.Success) continue;
            if (!int.TryParse(indexMatch.Groups[1].Value, out int groupIndex) || groupIndex <= 0) continue;
            long[] values = Regex.Matches(listMatch.Groups[1].Value, @"[+-]?\d+")
                .Select(m => long.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (values.Length == 0 || values.Length % 4 != 0) continue;
            var limMatch = Regex.Match(part, @"(?s)\[stackable action limit indexes\]\s*(.*?)\[/stackable action limit indexes\]");
            HashSet<long>? limits = limMatch.Success && !string.IsNullOrWhiteSpace(limMatch.Groups[1].Value)
                ? Regex.Matches(limMatch.Groups[1].Value, @"\d+").Select(m => long.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToHashSet()
                : null;
            var map = new Dictionary<long, long>();
            for (int i = 0; i < values.Length; i += 4)
            {
                if (values[i] <= 0 || values[i + 1] <= 0 || values[i + 2] != 0 || values[i + 3] != 5) continue;
                if (limits == null || limits.Contains(values[i])) map[values[i]] = values[i + 1];
            }
            if (map.Count > 0) result[groupIndex] = map;
        }
        return result;
    }

    private static AvatarDef? ParseAvatar(string text)
    {
        string equipType = Section(text, "equipment type").Trim();
        var typeMatch = Regex.Match(equipType, @"^`\[([^\]]+) avatar\]`(?:\s+\d+)?$");
        if (!typeMatch.Success) return null;
        string[] parts = { "hat", "hair", "face", "coat", "pants", "shoes", "breast", "waist", "skin", "aurora", "weapon" };
        int wornSlot = Array.IndexOf(parts, typeMatch.Groups[1].Value);
        if (wornSlot < 0) return null;
        int grade = IntSection(text, "grade", -1);
        if (grade < 0) return null;
        bool isClone = Regex.IsMatch(Section(text, "item category"), @"(?:^|\s)`clear avatar`(?:\s|$)");
        bool hasExpiration = Section(text, "expiration date").Length > 0
            || Section(text, "usable period") is { Length: > 0 } life && life != "0"
            || Section(text, "daily delete item").Length > 0
            || Section(text, "weekly delete item").Length > 0;
        return new AvatarDef(grade, wornSlot, isClone, IntSection(text, "minimum level", 0), Jobs(text), hasExpiration);
    }
}

public sealed partial class CharStore
{
    internal sealed record AvatarConversionResult(CharRow Row, int TargetSlot, long NewItem, long Remaining);

    internal AvatarConversionResult? ConvertAvatar(CharRow expected, int sourceSlot, long ticketItem, int targetSlot,
        out string reason)
    {
        reason = "请选择可升级的稀有装扮并确认升级券仍在背包中。";
        if (expected == null || sourceSlot < 3 || sourceSlot > 374 || targetSlot < 0 || targetSlot > ushort.MaxValue)
            return null;
        if (!AvatarConversionCatalog.TryGetSource(ticketItem, out var sourceDef)) return null;
        if (expected.Level < sourceDef.MinimumLevel || !EnchantCatalog.JobAllowed(sourceDef.UsableJobs, expected.Job))
        {
            reason = "角色职业或等级不满足升级券使用条件。";
            return null;
        }
        var inventory = GetInventory(expected);
        if (inventory.Count(i => i.Slot == sourceSlot) != 1
            || !inventory.Any(i => i.Slot == sourceSlot && i.ItemId == ticketItem && i.Count > 0)) return null;
        var sourceStack = inventory.First(i => i.Slot == sourceSlot);
        var outfits = GetAvatarInventory(expected);
        if (outfits.Count(i => i.Slot == targetSlot) != 1) return null;
        var target = outfits.First(i => i.Slot == targetSlot);
        reason = "请选择背包中未加锁的无期限稀有装扮。";
        if (target.ItemId <= 0 || target.Count != 1 || target.Period != 3
            || Packets.AvatarExpiry(target.Period, target.PurchasedAt, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue == uint.MaxValue)
            return null;
        if (!sourceDef.Replacements.TryGetValue(target.ItemId, out long replacement)) return null;
        if (!AvatarConversionCatalog.TryGetAvatar(target.ItemId, out var input)
            || !AvatarConversionCatalog.TryGetAvatar(replacement, out var output)) return null;
        if (input.Grade is not (3 or 4) || input.WornSlot is < 0 or > 7 || output.WornSlot != input.WornSlot)
            return null;
        if (output.Grade != input.Grade
            && !(sourceDef.AllowsGradeUpgrade && input.Grade == 3 && output.Grade == 4))
            return null;
        if (output.HasExpiration) return null;
        if (expected.Level < output.MinimumLevel || !EnchantCatalog.JobAllowed(output.UsableJobs, expected.Job))
        {
            reason = "角色职业或等级无法使用转换后的装扮。";
            return null;
        }
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        var avatarLocks = root["avatar_locks"];
        if (!GearSlotsOpen(expected, AvatarSortLockBase + targetSlot)
            || avatarLocks != null && (avatarLocks is not JsonObject locks || locks.ContainsKey(targetSlot.ToString())))
            return null;
        if (inventory.Select(i => i.Slot).Distinct().Count() != inventory.Count)
            return null;
        if (!EpicSpend(root, inventory, sourceSlot, ticketItem, 1)) return null;
        string state = WithInventory(root.ToJsonString(), inventory);
        root = JsonNode.Parse(state)!.AsObject();
        if (root["avatar_inventory"] is not JsonArray cells || cells.Count != outfits.Count) return null;
        JsonArray? cell = null;
        int matches = 0;
        foreach (var node in cells)
        {
            if (node is JsonArray row && row.Count >= 1 && row[0] is not null
                && row[0]!.GetValue<int>() == targetSlot)
            {
                cell = row;
                matches++;
            }
        }
        if (matches != 1 || cell == null || cell.Count < 6
            || cell[1]?.GetValue<long>() != target.ItemId
            || cell[2]?.GetValue<int>() != target.Period
            || cell[3]?.GetValue<long>() != target.PurchasedAt
            || cell[4]?.GetValue<long>() != target.Count
            || cell[5]?.GetValue<int>() != target.Ability) return null;
        // 仅替换模板，保留原实例的期限、能力(Ability)、徽章孔/镶嵌、染色和身份标识。
        while (cell.Count < 7) cell.Add("");
        cell[1] = replacement;
        var tints = AvatarTints(expected);
        if (tints.TryGetValue(targetSlot, out var tint) && tint != null)
        {
            if (tint.Item != target.ItemId || tint.Period != target.Period || tint.Started != target.PurchasedAt)
                return null;
            tints[targetSlot] = tint with { Item = replacement };
        }
        state = WriteTints(root.ToJsonString(), tints);
        root = JsonNode.Parse(state)!.AsObject();
        if (root[SkillSwitchKey] is JsonObject skillSwitch && skillSwitch["slots"] is JsonObject slots)
        {
            foreach (var (_, value) in slots)
            {
                if (value is not JsonObject entry) continue;
                if (entry["list"]?.GetValue<int>() == 1
                    && entry["slot"]?.GetValue<int>() == targetSlot
                    && entry["item"]?.GetValue<long>() == target.ItemId)
                    entry["item"] = replacement;
            }
        }
        state = root.ToJsonString();
        var preview = expected with { StateJson = state };
        var updated = GetAvatarInventory(preview);
        if (updated.Count(i => i.Slot == targetSlot) != 1) return null;
        var after = updated.First(i => i.Slot == targetSlot);
        if (after.ItemId != replacement || after.Period != target.Period
            || after.PurchasedAt != target.PurchasedAt || after.Count != 1 || after.Ability != target.Ability)
            return null;
        byte[]? oldSockets = GetAvatarBagSocket(expected, targetSlot);
        byte[]? newSockets = GetAvatarBagSocket(preview, targetSlot);
        if ((oldSockets == null) != (newSockets == null)
            || oldSockets != null && newSockets != null && !oldSockets.AsSpan().SequenceEqual(newSockets))
            return null;
        if (!GetInventory(preview).OrderBy(i => i.Slot).SequenceEqual(inventory.OrderBy(i => i.Slot)))
            return null;
        var saved = CommitCharacterState(expected, state);
        if (saved == null) return null;
        return new AvatarConversionResult(saved, targetSlot, replacement, sourceStack.Count - 1);
    }
}