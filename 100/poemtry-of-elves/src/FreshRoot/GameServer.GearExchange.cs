#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Work only on the caller's detached copy. A failure discards the entire move.
    internal static bool TryReturnSocketRunes(CharRow before, List<TalismanItem> bag, int holder, int? only, out ushort error)
    {
        error = 23;
        var slots = bag.Select(x => x.Slot).ToHashSet();
        if (holder is < 34 or > 36 || slots.Count != bag.Count) return false;
        int first = 320 + (holder - 34) * 3;
        var runes = bag.Where(x => x.Slot >= first && x.Slot < first + 3 && (only == null || x.Slot == only))
                       .OrderBy(x => x.Slot).ToArray();
        if (only.HasValue && runes.Length != 1 || runes.Any(x => !IsRune(x.Item))) return false;
        var root = JsonNode.Parse(before.StateJson)!.AsObject();
        error = 213;
        if (EpicLocked(root, 65536 + holder) || runes.Any(x => EpicLocked(root, TalismanSortLockBase + x.Slot))) return false;
        var free = Enumerable.Range(80, 240).Where(i =>
            !slots.Contains(i) && !EpicLocked(root, TalismanSortLockBase + i)).Take(runes.Length).ToArray();
        error = 203;
        if (free.Length != runes.Length) return false;
        for (int i = 0; i < runes.Length; i++)
            bag[bag.IndexOf(runes[i])] = runes[i] with { Slot = free[i] };
        error = 1;
        return true;
    }
}

public sealed partial class GameServer
{
    // Re-check the same row while holding _tradeGate, before touching any offered slots.
    private bool GearChangeAllowed(GameSession s, CharRow before) =>
        s.Selected == before && CurrentPlayer(s) && s.Phase == "Town" && !IsDuelChannel(s) &&
        s.SpecialRunKind == 0 && s.SpecialRunPartyId == 0 && s.DisassemblyShop == null &&
        s.VisitingMachine == null && !_tradeByChar.ContainsKey(before.Id);
}
