#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Single-choice package resolution for C1850. No purchase or currency grant is implied.</summary>
public static class Cn115CeraChoice
{
    public sealed record Choice(ushort Slot, PvfSelectionTable.Candidate Reward);

    public static byte[] Success(Choice choice)
    {
        // The pinned result reader consumes one byte, one word and the chosen item ID.
        byte[] reply = [1, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(2), choice.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), choice.Reward.Item);
        return reply;
    }

    public static Choice Resolve(uint selected, IReadOnlyList<InventoryItemRecord> items,
        Cn115ShopInventory delivery, PvfEmblemListCatalog? emblems)
    {
        // [SERVER_POLICY] 1850 carries no box slot. Only an unambiguous selection from
        // one owned single-choice box may be applied; never infer a cash purchase.
        if (selected is 0 or > int.MaxValue || delivery.Stackable(selected) is null)
            throw new InvalidDataException("A stackable choice is required");
        Choice? single = null;
        foreach (var stack in items)
        {
            if (stack.Address.Space != 0 || stack.Address.Slot < 2 || stack.State.Length != 212
                || stack.Sockets.Length != 0 || stack.Auxiliary.Length != 0 || stack.Fusion is { Length: > 0 }
                || BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(2)) != stack.Item
                || BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(6)) == 0 || stack.Item == selected) continue;
            var script = delivery.Stackable(stack.Item);
            if (script is null || !script.Sections.TryGetProperty("[booster selection num]", out _)
                || !script.Sections.TryGetProperty("[stackable]", out var groups)
                || !groups.EnumerateArray().Any(row => row.EnumerateArray().Any(v => v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetUInt32(out uint id) && id == selected))) continue;
            if (PvfStackableInventoryRules.Read(script).Type != "[booster selection]") continue;
            var table = new PvfSelectionTable(script, emblems);
            if (table.SelectionCount != 1) continue;
            foreach (var (a, b) in table.Categories)
            {
                if (table.RequiredCount(a, b) != 1 || !table.Candidates(a, b).Any(x => x.Item == selected)) continue;
                if (single is not null) throw new InvalidDataException("More than one source for this choice; open the specific box instead");
                var rewards = table.Resolve(a, b, [selected], 1);
                if (rewards.Length != 1 || rewards[0].Item != selected || rewards[0].Count == 0 || rewards[0].Avatar
                    || rewards[0].EquipmentGrade.HasValue || rewards[0].Reinforcement.HasValue || rewards[0].Refinement.HasValue)
                    throw new InvalidDataException("Choice requires a different interaction");
                single = new Choice((ushort)stack.Address.Slot, rewards[0]);
            }
        }
        return single ?? throw new InvalidDataException("No matching owned selection package");
    }
}
