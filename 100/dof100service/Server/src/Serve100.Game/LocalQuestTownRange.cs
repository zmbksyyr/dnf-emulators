using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

/// <summary>Latch arrival only from an owned saved town position, never from a client progress increment.</summary>
public static class LocalQuestTownRange
{
    private const int MaximumActive = 20;
    private const int MaximumHashLength = 128;
    private const int MaximumReceiptLength = 192;
    private const string ReceiptPrefix = "town-range:";

    public static bool InRange(LocalCharacter c, LocalQuestDefinition q) =>
        c is not null && Supported(q) && LocalQuestNpcVisibility.Allows(c,q) && LocalQuestChildNpcRanges.Qualified(c,q) && Contains(q, c.Town, c.Area, c.X, c.Y,c);

    public static bool HasArrival(LocalActiveQuest active, LocalQuestDefinition q)
    {
        if (!Matches(active, q) || active.Remaining[0] != 0) return false;
        foreach (string receipt in active.Receipts)
        {
            if (receipt is null || receipt.Length > MaximumReceiptLength
                || !receipt.StartsWith(ReceiptPrefix, StringComparison.Ordinal)) continue;
            string[] fields = receipt.Split(':');
            if (fields.Length != 7 || !string.Equals(fields[2], q.Hash, StringComparison.Ordinal)
                || !CanonicalNumber(fields[1], out ushort id) || id != q.Id
                || !CanonicalNumber(fields[3], out ushort town) || !CanonicalNumber(fields[4], out ushort area)
                || !CanonicalNumber(fields[5], out ushort x) || !CanonicalNumber(fields[6], out ushort y)) continue;
            if (Contains(q, town, area, x, y)) return true;
        }
        return false;
    }

    /// <summary>Freeze only matching active objectives; unrelated missing or old resource definitions do not block motion.</summary>
    public static ImmutableArray<LocalQuestDefinition> Eligible(LocalCharacter c, ILocalQuestCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(catalog);
        var active = c.Gameplay.Quests.Active;
        if (active.Count > MaximumActive) return [];
        var eligible = ImmutableArray.CreateBuilder<LocalQuestDefinition>();
        foreach (var (id, objective) in active.OrderBy(pair => pair.Key))
            if (catalog.Get(id) is { } definition && definition.Id == id && Matches(objective, definition))
                eligible.Add(definition);
        return eligible.ToImmutable();
    }

    /// <summary>Preserve the destination profile and record at most one canonical arrival per active range objective.</summary>
    public static LocalCharacter Advance(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions, ILocalTownRoutes? towns = null) =>
        AdvanceCore(previous, destination, definitions, q => InRange(destination, q)
            && (q.Subtype != 0 || towns?.HasNpc(destination,LocalQuestNpcVisibility.CurrentTarget(destination,q)) == true));

    /// <summary>Storage rechecks the exact frozen geometry after fencing the original profile.
    /// Game has already qualified the NPC in the immutable current scene; this does not grant scene permission.</summary>
    public static LocalCharacter RevalidateSavedDestination(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions) =>
        AdvanceCore(previous, destination, definitions, q => InRange(destination,q));

    private static LocalCharacter AdvanceCore(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions, Func<LocalQuestDefinition, bool> inRange)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(definitions);
        if (previous.Id != destination.Id || definitions.Count > MaximumActive
            || previous.Gameplay.Quests.Active.Count > MaximumActive
            || destination.Gameplay.Quests.Active.Count > MaximumActive) return destination;
        var active = destination.Gameplay.Quests.Active;
        foreach (var definition in definitions)
        {
            if (!Supported(definition) || !active.TryGetValue(definition.Id, out var objective)
                || !Matches(objective, definition) || HasArrival(objective, definition)
                || !inRange(definition)) continue;
            if (previous.Gameplay.Quests.Active.TryGetValue(definition.Id, out var oldObjective)
                && (!Matches(oldObjective, definition) || HasArrival(oldObjective, definition))) continue;
            string receipt = Receipt(definition, destination);
            // Ordinal membership preserves canonical hash/number spelling even if a legacy set used another comparer.
            var receipts = objective.Receipts.WithComparer(StringComparer.Ordinal).Add(receipt);
            active = active.SetItem(definition.Id, objective with { Remaining = [0], Receipts = receipts });
        }
        return ReferenceEquals(active, destination.Gameplay.Quests.Active) ? destination
            : destination with { Gameplay = destination.Gameplay with
                { Quests = destination.Gameplay.Quests with { Active = active } } };
    }

    private static bool Supported(LocalQuestDefinition? q) => q is not null
        && q.UnsupportedReason is null && q.Id is > 0 and < 30000
        && q.Kind == LocalQuestKind.ReachRange && SafeHash(q.Hash)
        && (SupportedNpcObjective(q) || q.Subtype == 1 && !q.Data.IsDefault && q.Data.Length == 6
            && q.Data[0] is > 0 and <= byte.MaxValue && q.Data[1] is >= 0 and <= byte.MaxValue
            && q.Data[2] is >= 0 and <= short.MaxValue && q.Data[3] is >= 0 and <= short.MaxValue
            && q.Data[4] > 0 && q.Data[5] > 0);
    public static bool SupportedNpcObjective(LocalQuestDefinition? q) => q is not null
        && q.UnsupportedReason is null && q.Kind == LocalQuestKind.ReachRange
        && q.Subtype == 0 && !q.Data.IsDefault && q.Data.Length == 3 && q.Data[0] > 0 && q.Data[1] > 0 && q.Data[2] > 0
        && SafeHash(q.Hash) && q.NpcRangeTarget is { } target && target.NpcId == (uint)q.Data[0]
        && target.Town is >0 and <=byte.MaxValue && target.Area<=byte.MaxValue
        && (q.Grade=="sub"?LocalQuestChildNpcRanges.Supported(q)
            :q.Grade=="mission"?LocalQuestNpcVisibility.Dock(q)
            :q.Grade is "epic" or "episode" && q.Parent==0 && (target.Visibility is null
                ?target.NpcId is not (100000091 or 100000374):LocalQuestNpcVisibility.Supported(q)))
        && target.X <= short.MaxValue && target.Y <= short.MaxValue && SafeHash(target.ResourceHash);
    private static bool Matches(LocalActiveQuest? active, LocalQuestDefinition? q) => Supported(q) && active is not null
        && string.Equals(active.ObjectiveHash, q!.Hash, StringComparison.Ordinal)
        && !active.Remaining.IsDefault && active.Remaining.Length == 1 && active.Remaining[0] <= 1
        && active.Receipts is not null;
    private static bool Contains(LocalQuestDefinition q, ushort town, ushort area, ushort x, ushort y,LocalCharacter? current=null)
    {
        if (x > short.MaxValue || y > short.MaxValue) return false;
        if (q.Subtype == 0 && q.NpcRangeTarget is { } npc)
        {
            bool Near(ushort zone,ushort px,ushort py)=>area==zone
                && Math.Abs((long)x-px) <= (long)q.Data[1]+40 && Math.Abs((long)y-py) <= (long)q.Data[2]+40;
            if(town!=npc.Town)return false;
            // A saved arrival remains valid after a phase change. New arrivals use only the current placement.
            if(current is null&&npc.Visibility is {Phases.IsEmpty:false} policy)
                return policy.Phases.Any(p=>Near(p.Area,p.X,p.Y));
            if(current is not null)npc=LocalQuestNpcVisibility.CurrentTarget(current,q);
            return Near(npc.Area,npc.X,npc.Y);
        }
        return town == q.Data[0] && area == q.Data[1]
            && x >= q.Data[2] && y >= q.Data[3]
            && x < (long)q.Data[2] + q.Data[4] && y < (long)q.Data[3] + q.Data[5];
    }
    private static bool SafeHash(string? hash) => !string.IsNullOrEmpty(hash) && hash.Length <= MaximumHashLength
        && hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '-' or '_' or '.');
    private static bool CanonicalNumber(string text, out ushort value) =>
        ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
        && string.Equals(text, value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    private static string Receipt(LocalQuestDefinition q, LocalCharacter c) => string.Create(CultureInfo.InvariantCulture,
        $"{ReceiptPrefix}{q.Id}:{q.Hash}:{c.Town}:{c.Area}:{c.X}:{c.Y}");
}
