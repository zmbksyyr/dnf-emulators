using System;
using System.Collections.Generic;
using System.Linq;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Remove every bag-slot record (seal/durability/craft/change-ability/sort lock)
    // belonging to a slot that has been emptied by a player trade.
    public static string TradeClearBagRecords(string state, int slot)
    {
        var row = new CharRow(0, "", 0, "", 1, 0, state);
        if (GetUnsealed(row).ContainsKey(slot)) state = WithoutUnsealed(state, slot);
        if (GetDurability(row).ContainsKey(slot)) state = WithoutDurability(state, slot);
        var craft = GetCraftState(row);
        if (craft.Remove(slot)) state = WithCraftState(state, craft);
        if (GetChangeAbility(row).ContainsKey(slot)) state = WithoutChangeAbility(state, slot);
        if (StateHasSortLock(state, slot)) state = WithSortLock(state, slot, false);
        return state;
    }

    // Copy all per-slot item records of donorSlot (from donorState) onto destSlot
    // of destState. Existing destSlot records are replaced.
    public static string TradeCopyBagRecordsFrom(string destState, int destSlot, string donorState, int donorSlot)
    {
        destState = TradeClearBagRecords(destState, destSlot);
        var donor = new CharRow(0, "", 0, "", 1, 0, donorState);
        var unsealed = GetUnsealed(donor);
        if (unsealed.TryGetValue(donorSlot, out var u))
            destState = WithUnsealed(destState, destSlot, u.Count, u.Ids, u.W1, u.W2);
        var dur = GetDurability(donor);
        if (dur.TryGetValue(donorSlot, out int d)) destState = WithDurability(destState, destSlot, d);
        var craft = GetCraftState(donor);
        if (craft.TryGetValue(donorSlot, out var c))
        {
            var destCraft = GetCraftState(new CharRow(0, "", 0, "", 1, 0, destState));
            destCraft[destSlot] = c;
            destState = WithCraftState(destState, destCraft);
        }
        var ability = GetChangeAbility(donor);
        if (ability.TryGetValue(donorSlot, out var ca))
            destState = WithChangeAbility(destState, destSlot, ca.Item, ca.Packed);
        if (StateHasSortLock(donorState, donorSlot)) destState = WithSortLock(destState, destSlot, true);
        return destState;
    }

    // Build the post-trade state for one participant: new inventory + gold, plus
    // clearing records of emptied own slots and copying records of received items
    // from the donor's original state.
    public static string BuildPlayerTradeState(CharRow owner, CharRow donor,
        List<(int Slot, long ItemId, long Count)> inventory, int gold,
        IReadOnlyList<int> removedSlots, IReadOnlyList<(int SourceSlot, int DestSlot)> receivedSlots)
    {
        string state = WithGold(WithInventory(owner.StateJson, inventory), gold);
        foreach (int slot in removedSlots) state = TradeClearBagRecords(state, slot);
        foreach (var (sourceSlot, destSlot) in receivedSlots)
            state = TradeCopyBagRecordsFrom(state, destSlot, donor.StateJson, sourceSlot);
        return state;
    }

    // Atomically commit both characters' post-trade state; any mismatch rolls
    // the whole trade back (no partial item duplication/loss).
    public (CharRow First, CharRow Second)? CommitPlayerTrade(CharRow expectedFirst, string nextFirst, CharRow expectedSecond, string nextSecond)
    {
        try
        {
            if (!PostgresUp) return null; // Never cross storage backends during trade.
            using var connection = new NpgsqlConnection(_cfg.ConnectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            nextFirst=EnsureMythOptions(nextFirst);
            nextSecond=EnsureMythOptions(nextSecond);
            if (UpdateTradeRow(connection, tx, expectedFirst, nextFirst) != 1 ||
                UpdateTradeRow(connection, tx, expectedSecond, nextSecond) != 1)
            {
                tx.Rollback();
                return null;
            }
            tx.Commit();
            return (expectedFirst with { StateJson = nextFirst }, expectedSecond with { StateJson = nextSecond });
        }
        catch (Exception ex)
        {
            _log.Write("DIAG trade persistence rejected: " + ex.Message);
            return null;
        }
    }

    private static int UpdateTradeRow(NpgsqlConnection connection, NpgsqlTransaction tx, CharRow expected, string next)
    {
        using var command = new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous", connection, tx);
        command.Parameters.AddWithValue("next", next);
        command.Parameters.AddWithValue("id", expected.Id);
        command.Parameters.AddWithValue("account", expected.AccountId);
        command.Parameters.AddWithValue("previous", expected.StateJson);
        return command.ExecuteNonQuery();
    }
}
