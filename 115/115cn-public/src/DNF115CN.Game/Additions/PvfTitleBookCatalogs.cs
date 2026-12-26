using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record TitleDefinitionCn115(int ItemId, string? CustomAnimation);

public interface ITitleCatalogCn115
{
    bool Available { get; }

    TitleDefinitionCn115? Find(int itemId);
}

public sealed class PvfTitleCatalogCn115(Func<int, PvfContentRecord?> equipment) : ITitleCatalogCn115
{
    public const string EquipmentTypeSection = "[equipment type]";

    public const string TitleTypeToken = "[title name]";

    public const string CustomAnimationSection = "[custom animation]";

    public const int PvfProbeItem = 100330003;

    private readonly Dictionary<int, TitleDefinitionCn115?> cache = new();

    private readonly object gate = new();

    public bool Available
    {
        get
        {
            try
            {
                return equipment(PvfProbeItem) != null;
            }
            catch
            {
                return false;
            }
        }
    }

    public TitleDefinitionCn115? Find(int itemId)
    {
        if (itemId <= 0)
        {
            return null;
        }
        lock (gate)
        {
            if (cache.TryGetValue(itemId, out TitleDefinitionCn115? cached))
            {
                return cached;
            }
            TitleDefinitionCn115? parsed = Read(itemId);
            cache[itemId] = parsed;
            return parsed;
        }
    }

    private TitleDefinitionCn115? Read(int itemId)
    {
        PvfContentRecord? record = equipment(itemId);
        if (record == null)
        {
            return null;
        }
        if (!Strings(Section(record.Sections, EquipmentTypeSection)).Any(s => string.Equals(s, TitleTypeToken, StringComparison.Ordinal)))
        {
            return null;
        }
        string? animation = Strings(Section(record.Sections, CustomAnimationSection)).FirstOrDefault();
        return new TitleDefinitionCn115(itemId, string.IsNullOrWhiteSpace(animation) ? null : animation);
    }

    private static JsonElement? Section(JsonElement sections, string name)
    {
        if (sections.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return sections.TryGetProperty(name, out JsonElement value) ? value : null;
    }

    private static IEnumerable<string> Strings(JsonElement? section)
    {
        if (!section.HasValue)
        {
            yield break;
        }
        JsonElement value = section.GetValueOrDefault();
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                yield return value.GetString() ?? string.Empty;
                break;
            case JsonValueKind.Number:
                yield return value.GetRawText();
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    foreach (string s in Strings(item))
                    {
                        yield return s;
                    }
                }
                break;
            default:
                yield return value.GetRawText();
                break;
        }
    }
}

public sealed record TitleCollectionEntryCn115(int Category, int Index, int GroupId, int ItemId);

public interface ITitleCollectionSlotReservation : IDisposable
{
    int Category { get; }

    int Index { get; }

    void Commit();
}

public sealed class PvfTitleCollectionCatalog
{
    private sealed class PendingReservation((int Category, int Index) slot)
    {
        public (int Category, int Index) Slot { get; } = slot;

        public int References { get; set; } = 1;

        public bool Committed { get; set; }
    }

    private sealed class SlotReservation(PvfTitleCollectionCatalog? owner, uint itemId, (int Category, int Index) slot) : ITitleCollectionSlotReservation
    {
        private PvfTitleCollectionCatalog? catalog = owner;

        public int Category => slot.Category;

        public int Index => slot.Index;

        public void Commit()
        {
            Interlocked.Exchange(ref catalog, null)?.FinishReservation(itemId, commit: true);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref catalog, null)?.FinishReservation(itemId, commit: false);
        }
    }

    public const string Script = "etc/titlebook.etc";

    private static readonly string[] CategoryNames = { "general", "specific", "pvp", "despair", "event" };

    private readonly Dictionary<uint, (int Category, int Index)> map = new();

    private readonly object resolveGate = new();

    private readonly Dictionary<int, int> sizes = new();

    private readonly List<TitleCollectionEntryCn115> entries = new();

    private readonly List<(int Category, int Index)> wildcards = new();

    private readonly HashSet<(int Category, int Index)> occupied = new();

    private readonly Dictionary<uint, PendingReservation> pendingReservations = new();

    public int Count
    {
        get
        {
            lock (resolveGate)
            {
                return map.Count;
            }
        }
    }

    public IReadOnlyList<TitleCollectionEntryCn115> Entries => entries;

    public bool TryGet(uint itemId, out int category, out int index)
    {
        lock (resolveGate)
        {
            if ((pendingReservations.TryGetValue(itemId, out PendingReservation? pending) && !pending.Committed)
                || !map.TryGetValue(itemId, out (int Category, int Index) slot))
            {
                category = -1;
                index = -1;
                return false;
            }
            (category, index) = slot;
            return true;
        }
    }

    public bool CanResolve(uint itemId)
    {
        if (itemId == 0)
        {
            return false;
        }
        lock (resolveGate)
        {
            if (map.ContainsKey(itemId))
            {
                return true;
            }
            return wildcards.Any(w => !occupied.Contains(w));
        }
    }

    public ITitleCollectionSlotReservation? TryReserve(uint itemId)
    {
        if (itemId == 0)
        {
            return null;
        }
        lock (resolveGate)
        {
            if (map.TryGetValue(itemId, out (int Category, int Index) existingSlot))
            {
                if (pendingReservations.TryGetValue(itemId, out PendingReservation? pending))
                {
                    pending.References++;
                    return new SlotReservation(this, itemId, existingSlot);
                }
                return new SlotReservation(null, itemId, existingSlot);
            }
            foreach (var wildcard in wildcards)
            {
                if (!occupied.Contains(wildcard))
                {
                    occupied.Add(wildcard);
                    map[itemId] = wildcard;
                    pendingReservations[itemId] = new PendingReservation(wildcard);
                    return new SlotReservation(this, itemId, wildcard);
                }
            }
            return null;
        }
    }

    public bool TryRestore(uint itemId, int category, int index)
    {
        if (itemId == 0 || category < 0 || index < 0)
        {
            return false;
        }
        lock (resolveGate)
        {
            var slot = (category, index);
            if (map.TryGetValue(itemId, out (int Category, int Index) existing))
            {
                return existing.Category == slot.category && existing.Index == slot.index;
            }
            if (!wildcards.Contains(slot) || occupied.Contains(slot))
            {
                return false;
            }
            map[itemId] = slot;
            occupied.Add(slot);
            return true;
        }
    }

    public int Size(int category)
    {
        lock (resolveGate)
        {
            return sizes.TryGetValue(category, out int value) ? value : 0;
        }
    }

    public static PvfTitleCollectionCatalog FromContent(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("scripts", out JsonElement scripts)
            || scripts.ValueKind != JsonValueKind.Object
            || !scripts.TryGetProperty(Script, out JsonElement script))
        {
            throw new InvalidDataException("Missing title book script etc/titlebook.etc");
        }
        return new PvfTitleCollectionCatalog(script);
    }

    private PvfTitleCollectionCatalog(JsonElement script)
    {
        if (script.ValueKind != JsonValueKind.Object
            || !script.TryGetProperty("tokens", out JsonElement tokens)
            || tokens.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        string? currentSection = null;
        int category = -1;
        var numbers = new List<long>();
        foreach (JsonElement item in tokens.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2)
            {
                continue;
            }
            JsonElement payload = item[1];
            if (payload.ValueKind == JsonValueKind.String)
            {
                string tokenText = payload.GetString() ?? string.Empty;
                if (tokenText.StartsWith('[') && tokenText.EndsWith(']') && tokenText.Length >= 2)
                {
                    if (currentSection == "title collection info")
                    {
                        Flush(numbers, category);
                        numbers.Clear();
                    }
                    currentSection = tokenText.Substring(1, tokenText.Length - 2);
                    if (currentSection == "title collection info")
                    {
                        category = -1;
                    }
                }
                else if (currentSection == "title collection info")
                {
                    string catName = tokenText.Trim('`').Trim();
                    category = Array.IndexOf(CategoryNames, catName);
                }
            }
            else if (payload.ValueKind == JsonValueKind.Number
                && payload.TryGetInt64(out long number)
                && currentSection == "title collection info")
            {
                numbers.Add(number);
            }
        }
        if (currentSection == "title collection info" && numbers.Count > 0)
        {
            Flush(numbers, category);
        }
    }

    private void Flush(List<long> numbers, int category)
    {
        if (category < 0 || numbers.Count < 2)
        {
            return;
        }
        if (numbers[0] > 0 && numbers[0] <= 100000)
        {
            sizes[category] = (int)numbers[0];
        }
        int cursor = 1;
        while (cursor + 1 < numbers.Count)
        {
            long slotIndex = numbers[cursor];
            long flag = numbers[cursor + 1];
            cursor += 2;
            if (slotIndex < 0 || slotIndex > 4096)
            {
                break;
            }
            if (flag < 0)
            {
                continue;
            }
            if (cursor + 1 >= numbers.Count)
            {
                break;
            }
            long groupId = numbers[cursor];
            long itemCount = numbers[cursor + 1];
            cursor += 2;
            if (itemCount < 0 || cursor + itemCount > numbers.Count)
            {
                break;
            }
            for (int i = 0; i < (int)itemCount; i++)
            {
                long itemId = numbers[cursor + i];
                if (itemId == -1)
                {
                    wildcards.Add((category, (int)slotIndex));
                }
                else if (itemId > 0 && itemId <= uint.MaxValue && !map.ContainsKey((uint)itemId))
                {
                    map[(uint)itemId] = (category, (int)slotIndex);
                    occupied.Add((category, (int)slotIndex));
                    if (groupId > 0 && groupId <= int.MaxValue)
                    {
                        entries.Add(new TitleCollectionEntryCn115(category, (int)slotIndex, (int)groupId, (int)itemId));
                    }
                }
            }
            cursor += (int)itemCount;
        }
    }

    private void FinishReservation(uint itemId, bool commit)
    {
        lock (resolveGate)
        {
            if (!pendingReservations.TryGetValue(itemId, out PendingReservation? pending))
            {
                return;
            }
            if (commit)
            {
                pending.Committed = true;
            }
            pending.References--;
            if (pending.References <= 0)
            {
                pendingReservations.Remove(itemId);
                if (!pending.Committed)
                {
                    map.Remove(itemId);
                    occupied.Remove(pending.Slot);
                }
            }
        }
    }
}
