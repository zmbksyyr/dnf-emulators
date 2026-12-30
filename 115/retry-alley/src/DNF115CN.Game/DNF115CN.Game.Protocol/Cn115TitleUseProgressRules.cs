using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Explicit server policy: one accepted operation invocation, not native input2 or consumed quantity.</summary>
public sealed class Cn115TitleUseRule
{
    public const string Policy = "successful-invocation-v1";
    public int QuestId { get; }
    public int RewardItem { get; }
    public int Category { get; }
    public int Index { get; }
    public int Required { get; }
    public int MinimumLevel { get; }
    public int MaximumLevel { get; }
    public string Hash { get; }
    public IReadOnlySet<uint> Targets { get; }

    internal Cn115TitleUseRule(TitleCollectionEntryCn115 entry, int required,
        int minimumLevel, int maximumLevel, IEnumerable<uint> targets, PvfContentRecord record)
    {
        QuestId = entry.QuestId; RewardItem = entry.ItemId; Category = entry.Category; Index = entry.Index;
        Required = required; MinimumLevel = minimumLevel; MaximumLevel = maximumLevel;
        Targets = targets.ToFrozenSet();
        Hash = Digest(JsonSerializer.Serialize(new { policy = Policy, entry, required, minimumLevel,
            maximumLevel, targets = Targets.Order().ToArray(), record.Path, record.Sha256,
            sections = record.Sections.GetRawText() }));
    }

    internal static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    internal bool Matches(InventoryUseCommitFact fact) => Targets.Contains(fact.VerifiedSource.Item)
        && fact.ActorLevelBeforeEffect >= MinimumLevel && fact.ActorLevelBeforeEffect <= MaximumLevel;
}

/// <summary>Immutable PVF snapshot. An omitted or empty enable list enables no quests.</summary>
public sealed class Cn115TitleUseRuleset
{
    public IReadOnlyList<Cn115TitleUseRule> Rules { get; }
    public string Hash { get; }
    private Cn115TitleUseRuleset(IEnumerable<Cn115TitleUseRule> rules)
    {
        var rows = rules.OrderBy(r => r.QuestId).ToArray();
        Rules = Array.AsReadOnly(rows);
        Hash = Cn115TitleUseRule.Digest(Cn115TitleUseRule.Policy + "\n" + string.Join("\n", rows.Select(r => r.Hash)));
    }

    public static Cn115TitleUseRuleset Compile(PvfTitleCollectionCatalog catalog, PvfContentStore quests,
        IEnumerable<int>? enabledQuestIds = null)
        => Compile(catalog.Entries, id => quests.FindQuest(id), enabledQuestIds);

    public static Cn115TitleUseRuleset Compile(IEnumerable<TitleCollectionEntryCn115> entries,
        Func<int, PvfContentRecord?> findQuest, IEnumerable<int>? enabledQuestIds = null)
    {
        ArgumentNullException.ThrowIfNull(entries); ArgumentNullException.ThrowIfNull(findQuest);
        var enabled = (enabledQuestIds ?? Array.Empty<int>()).ToArray();
        if (enabled.Any(id => id <= 0) || enabled.Distinct().Count() != enabled.Length)
            throw new InvalidDataException("Title use enable list has invalid or duplicate quest IDs");
        var selected = entries.Where(e => enabled.Contains(e.QuestId)).ToArray();
        if (selected.Length != enabled.Length || selected.Select(e => e.QuestId).Distinct().Count() != enabled.Length)
            throw new InvalidDataException("Enabled title use quest must have exactly one titlebook entry");
        var result = new List<Cn115TitleUseRule>();
        foreach (var entry in selected)
        {
            var record = findQuest(entry.QuestId) ?? throw new InvalidDataException("Enabled title use quest is missing");
            if (record.Id != entry.QuestId || string.IsNullOrWhiteSpace(record.Path)
                || record.Sha256.Length != 64 || record.Sha256.Any(c => !Uri.IsHexDigit(c))
                || entry.ItemId <= 0 || entry.Category is < 0 or >= PvfTitleCollectionCatalog.EventCategory
                || Cn115TitleMoveCandidateStore.BookSlot(entry.Category, entry.Index) < 0
                || record.Sections.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid title use PVF identity");
            string[] allowed = ["[grade]", "[type]", "[sub type]", "[check count]", "[level]", "[int data]",
                "[reward type]", "[reward int data]", "[reward selection int data]", "[condition data]",
                "[condition message]", "[limit showing msg]"];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in record.Sections.EnumerateObject())
                if (!seen.Add(property.Name) || !allowed.Contains(property.Name))
                    throw new InvalidDataException("Unsupported or duplicate title use qualification: " + property.Name);
            RequireString(record.Sections, "[grade]", "[title]");
            RequireString(record.Sections, "[type]", "[use item]");
            RequireString(record.Sections, "[reward type]", "[item]");
            int[] subtype = Integers(record.Sections, "[sub type]", optional: true);
            int[] count = Integers(record.Sections, "[check count]", optional: true);
            int[] level = Integers(record.Sections, "[level]");
            int[] data = Integers(record.Sections, "[int data]");
            int[] reward = Integers(record.Sections, "[reward int data]");
            int[] selection = Integers(record.Sections, "[reward selection int data]", optional: true);
            var condition = Cells(record.Sections, "[condition data]", true);
            var message = Cells(record.Sections, "[condition message]", true);
            int[] showing = Integers(record.Sections, "[limit showing msg]", optional: true);
            if (subtype.Length > 1 || (subtype.Length == 1 && subtype[0] != 0)
                || count.Length > 1 || (count.Length == 1 && count[0] is < 1 or > ushort.MaxValue)
                || level.Length != 2 || level[0] is < 1 or > 150
                || (level[1] < level[0]) || (level[1] > 150 && level[1] != 10000)
                || data.Length < 3 || data[0] < 1 || data.Length != 1L + 2L * data[0]
                || reward.Length != 2 || reward[0] != entry.ItemId || reward[1] != 1 || selection.Length != 0
                || (condition.Length != 0 && (condition.Length != 2 || condition[0].ValueKind != JsonValueKind.Number
                    || !condition[0].TryGetInt32(out int conditionMode) || conditionMode != 0 || condition[1].ValueKind != JsonValueKind.String))
                || (message.Length != 0 && (message.Length != 1 || message[0].ValueKind != JsonValueKind.String))
                || showing.Length > 1 || (showing.Length == 1 && showing[0] <= 0))
                throw new InvalidDataException("Unsupported title use PVF shape");
            var targets = new HashSet<uint>();
            for (int i = 1; i < data.Length; i += 2)
                if (data[i] <= 0 || data[i + 1] != 1 || !targets.Add((uint)data[i]))
                    throw new InvalidDataException("Unsupported title use item predicate");
            result.Add(new Cn115TitleUseRule(entry, count.Length == 0 ? 1 : count[0], level[0],
                level[1] == 10000 ? int.MaxValue : level[1], targets, record));
        }
        if (result.Select(r => (r.Category, r.Index)).Distinct().Count() != result.Count)
            throw new InvalidDataException("Enabled title use quests share a titlebook destination");
        if (result.Select(r => r.RewardItem).Distinct().Count() != result.Count)
            throw new InvalidDataException("Enabled title use quests share a canonical reward instance");
        return new Cn115TitleUseRuleset(result);
    }

    private static JsonElement[] Cells(JsonElement sections, string name, bool optional)
    {
        if (!sections.TryGetProperty(name, out var rows))
            return optional ? Array.Empty<JsonElement>() : throw new InvalidDataException("Missing PVF section " + name);
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 || rows[0].ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unsupported PVF rows " + name);
        return rows[0].EnumerateArray().ToArray();
    }
    private static int[] Integers(JsonElement sections, string name, bool optional = false)
        => Cells(sections, name, optional).Select(c => c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int n)
            ? n : throw new InvalidDataException("Invalid PVF integer " + name)).ToArray();
    private static void RequireString(JsonElement sections, string name, string expected)
    {
        var cells = Cells(sections, name, false);
        if (cells.Length != 1 || cells[0].ValueKind != JsonValueKind.String || cells[0].GetString() != expected)
            throw new InvalidDataException("Unsupported PVF value " + name);
    }
}
