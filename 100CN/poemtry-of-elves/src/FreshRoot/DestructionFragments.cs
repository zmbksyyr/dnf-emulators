using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    public const long DestructionFragment = 10164800;

    // PVF 3473 is an exchange (3 in, 4 out), 3476 a map reward (3 out).
    // The parent and map paths close children without running their own C34.
    private static string SetFragmentTotal(CharRow row, long total)
    {
        var inv = GetInventory(row);
        long held = inv.Where(i => i.ItemId == DestructionFragment).Sum(i => i.Count);
        if (total <= held) return row.StateJson;
        int at = inv.FindIndex(i => i.ItemId == DestructionFragment);
        if (at >= 0)
        {
            var stack = inv[at];
            inv[at] = (stack.Slot, stack.ItemId, stack.Count + (total - held));
        }
        else
        {
            var range = CategoryRange(DestructionFragment);
            int end = Math.Min(range.End, range.Start + 23 + GetExpansionExtraSlots(row));
            int slot = FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), range.Start, end);
            if (slot < 0) return null;
            inv.Add((slot, DestructionFragment, total));
        }
        return WithInventory(row.StateJson, inv);
    }

    private static string SettleFragmentChildren(CharRow row, List<uint> newlyDone)
    {
        long total = QuestCollectionDrops.Held(row, DestructionFragment);
        if (newlyDone.Contains(3473u) && newlyDone.Contains(3458u))
        {
            if (total < 3) return null;
            total = total - 3 + 4;
        }
        if (newlyDone.Contains(3476u)) total += 3;
        return SetFragmentTotal(row, total);
    }

    // Reconcile pre-fix saves only from the recorded chain, never from level or NPC proximity.
    public CharRow RepairDestructionFragments(CharRow row)
    {
        if (row == null || !GetAcceptedQuests(row).Contains(3509u)) return row;
        var done = GetCompletedQuests(row).ToHashSet();
        if (done.Contains(3509u) || !done.Contains(3508u)) return row;
        long expected = 0;
        foreach (uint id in new uint[]{3449,3456,3460,3472,3473,3476,3483})
        {
            if (!done.Contains(id)) continue;
            expected += QuestRewards.Resolve(row,id,0xffff).Items
                .Where(i=>i.Item==DestructionFragment).Sum(i=>i.Count);
            if (id == 3473) expected -= 3;
        }
        long held = QuestCollectionDrops.Held(row, DestructionFragment);
        if (expected <= held || expected > 10) return row;
        var state = SetFragmentTotal(row,expected);
        var saved = state == null ? null : CommitCharacterState(row,state);
        _log.Write($"DIAG fragments3509 char={row.Id} held={held} earned={expected} saved={saved!=null}");
        return saved ?? row;
    }
}

public sealed partial class GameServer
{
    private async Task SyncFragmentChangesAsync(Stream stream, GameSession s, CharRow updated)
    {
        var before = GetFragmentCount(s.Selected);
        ApplyTicketRow(s, updated);
        if (before == GetFragmentCount(updated)) return;
        foreach (var item in CharStore.GetInventory(updated).Where(i=>i.ItemId==CharStore.DestructionFragment))
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count),"fragment-reward14");
        static long GetFragmentCount(CharRow row) => QuestCollectionDrops.Held(row,CharStore.DestructionFragment);
    }
}
