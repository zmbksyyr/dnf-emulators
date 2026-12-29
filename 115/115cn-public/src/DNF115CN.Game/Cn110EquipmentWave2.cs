using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110EquipmentWave2
{
    // Native 16de8e0: five six-byte socket descriptors; only their item DWORD indicates occupancy.
    public static bool EmptyAvatarAttachments(InventoryItemRecord item)
    {
        ReadOnlySpan<byte> sockets = item.Sockets;
        ReadOnlySpan<byte> extra = item.Auxiliary;
        if (!extra.IsEmpty && extra.Length != 4) return false;
        if (sockets.IsEmpty) return true;
        if (sockets.Length != 30) return false;
        for (int offset = 2; offset < 30; offset += 6)
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(sockets[offset..]) != 0) return false;
        return true;
    }
    private static readonly PvfPackageResultFlags ArmoryOrigin = new(false, true);
    public static byte[] MarkArmory(byte[] instance) => ArmoryOrigin.Apply(instance, true);

    internal readonly record struct ActivePrimerRow(
        short Slot,
        PrimerTransformCn115.Entry Entry,
        PvfContentRecord Definition,
        PvfEquipmentRules.Rule Rule);

    internal static bool IsUsablePrimerInstance(InventoryItemRecord item, DateTimeOffset now, bool permanent) =>
        item.State.Length == 212
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item
        && item.State[13] == 0
        && item.State[109] == 0
        && !Cn110InventorySortLocks.Locked(item.State)
        && !Cn115ItemExpiration.IsExpired(item.State, null, now, permanent);

    // Stage 2: resolve explicit worn-to-worn primer moves (both pure cycles and open directed chains whose head changes).
    internal static HashSet<short> PlanWornPrimerMoves(
        IReadOnlyDictionary<short, ActivePrimerRow> activeRows,
        CharacterRecord character,
        Cn115Inventory inventory,
        IReadOnlyDictionary<ItemAddress, InventoryItemRecord> owned,
        DateTimeOffset now,
        bool permanent,
        Func<PvfEquipmentRules.Rule, bool> eligible,
        ISet<long> claimed,
        ICollection<EquipmentRelocation> moves)
    {
        var edges = new Dictionary<short, (short Destination, InventoryItemRecord Source)>();
        for (short dst = PrimerTransformCn115.CrystalFirstSlot;
             dst < PrimerTransformCn115.CrystalFirstSlot + PrimerTransformCn115.CrystalCount;
             dst++)
        {
            if (!activeRows.TryGetValue(dst, out var row)) continue;
            var entry = row.Entry;
            if (owned.GetValueOrDefault(new ItemAddress(3, dst))?.Item == entry.Item) continue;
            if (entry.Space != 3 || entry.Slot == dst || entry.Slot < 38 || entry.Slot > 48) continue;
            short src = entry.Slot;
            if (!activeRows.ContainsKey(src)) continue;
            if (!owned.TryGetValue(new ItemAddress(3, src), out var source) || source.Item != entry.Item) continue;
            if (!IsUsablePrimerInstance(source, now, permanent)
                || inventory.Rule(source.Item)?.Type != "[primer]"
                || !inventory.CanPlace(character, source, new ItemAddress(3, dst))) continue;

            edges.TryAdd(src, (dst, source));
        }

        var assignedDestinations = new HashSet<short>();
        if (edges.Count == 0) return assignedDestinations;

        var inDestinations = new HashSet<short>(edges.Values.Select(e => e.Destination));
        var visitedSources = new HashSet<short>();

        // Open directed chains u_1 -> u_2 -> ... -> u_m (in-degree 0 at head u_1).
        foreach (short head in edges.Keys.OrderBy(k => k))
        {
            if (inDestinations.Contains(head) || visitedSources.Contains(head)) continue;
            var chain = new List<(short SourceSlot, short DestinationSlot, InventoryItemRecord Source)>();
            short cursor = head;
            while (edges.TryGetValue(cursor, out var edge) && visitedSources.Add(cursor))
            {
                chain.Add((cursor, edge.Destination, edge.Source));
                cursor = edge.Destination;
            }
            if (chain.Count == 0) continue;

            InventoryItemRecord headWorn = owned[new ItemAddress(3, head)];
            if (activeRows[head].Entry.Item == headWorn.Item) continue;

            foreach (var step in chain)
            {
                if (!eligible(activeRows[step.DestinationSlot].Rule))
                    throw new InvalidDataException("Character cannot equip the selected oath/crystal");
            }
            foreach (var step in chain)
            {
                if (!claimed.Add(step.Source.Instance))
                    throw new InvalidDataException("Worn crystal reused");
                assignedDestinations.Add(step.DestinationSlot);
                moves.Add(new EquipmentRelocation(step.Source, new ItemAddress(3, step.DestinationSlot)));
            }
        }

        // Pure cycles (every remaining unvisited source belongs to a vertex-disjoint pure cycle).
        foreach (short start in edges.Keys.OrderBy(k => k))
        {
            if (visitedSources.Contains(start)) continue;
            var cycle = new List<(short SourceSlot, short DestinationSlot, InventoryItemRecord Source)>();
            var seen = new HashSet<short>();
            short cursor = start;
            while (edges.TryGetValue(cursor, out var edge) && seen.Add(cursor))
            {
                cycle.Add((cursor, edge.Destination, edge.Source));
                cursor = edge.Destination;
            }
            foreach (var step in cycle) visitedSources.Add(step.SourceSlot);
            if (cursor != start || cycle.Count == 0) continue;

            foreach (var step in cycle)
            {
                if (!eligible(activeRows[step.DestinationSlot].Rule))
                    throw new InvalidDataException("Character cannot equip the selected oath/crystal");
            }
            foreach (var step in cycle)
            {
                if (!claimed.Add(step.Source.Instance))
                    throw new InvalidDataException("Worn crystal reused");
                assignedDestinations.Add(step.DestinationSlot);
                moves.Add(new EquipmentRelocation(step.Source, new ItemAddress(3, step.DestinationSlot)));
            }
        }

        return assignedDestinations;
    }

    // Reserve whole cycles before the regular transform attempts to consume armory stock or free a bag slot.
    public static HashSet<short> WornPrimerCycles(PrimerTransformCn115.Request request, CharacterRecord character,
        Cn115Inventory inventory, IReadOnlyDictionary<ItemAddress, InventoryItemRecord> owned,
        ISet<long> claimed, ICollection<EquipmentRelocation> moves)
    {
        var active = new Dictionary<short, PrimerTransformCn115.Entry>();
        for (int i = 0; i < request.Crystals.Length; i++)
        {
            var row = request.Crystals[i];
            if (!row.Empty) active[PrimerTransformCn115.CrystalSlot(i)] = row;
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var edges = new Dictionary<short, (short Destination, InventoryItemRecord Item)>();
        for (int i = 0; i < request.Crystals.Length; i++)
        {
            var row = request.Crystals[i];
            short destination = PrimerTransformCn115.CrystalSlot(i);
            if (row.Empty || owned.GetValueOrDefault(new ItemAddress(3, destination))?.Item == row.Item) continue;
            if (row.Space != 3 || row.Slot == destination || row.Slot < 38 || row.Slot > 48) continue;
            if (!active.ContainsKey(row.Slot)) continue;
            if (!owned.TryGetValue(new ItemAddress(3, row.Slot), out var source) || source.Item != row.Item ||
                !IsUsablePrimerInstance(source, now, inventory.ItemsNeverExpire) ||
                inventory.Rule(source.Item)?.Type != "[primer]" ||
                !inventory.CanPlace(character, source, new ItemAddress(3, destination))) continue;
            edges.TryAdd(row.Slot, (destination, source));
        }
        var completed = new HashSet<short>();
        foreach (short start in edges.Keys.OrderBy(k => k))
        {
            if (completed.Contains(start)) continue;
            var seen = new HashSet<short>();
            short cursor = start;
            while (edges.TryGetValue(cursor, out var edge) && seen.Add(cursor)) cursor = edge.Destination;
            if (cursor != start) continue;
            foreach (short slot in seen)
            {
                var entry = edges[slot];
                if (!claimed.Add(entry.Item.Instance)) throw new InvalidDataException("Worn crystal reused");
                completed.Add(entry.Destination);
                moves.Add(new EquipmentRelocation(entry.Item, new ItemAddress(3, entry.Destination)));
            }
        }
        return completed;
    }

    public static ulong EmblemFame(IEnumerable<StarEmblemRecord> equipped, Func<uint, PvfContentRecord?> lookup,
        PvfFameCatalog? catalog, DateTimeOffset now, bool permanent)
    {
        ulong ordinary = 0;
        var platinum = new List<uint>(4);
        foreach (var slot in equipped)
        {
            if (slot.Slot < 0 || slot.Slot >= StarEmblemCn115.Slots(slot.Group) || slot.State.Length != 212 ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(slot.State.AsSpan(2)) != slot.Item) continue;
            var definition = lookup(slot.Item);
            if (definition == null || !Cn115StarEmblems.Allows(definition, slot.Group) ||
                Cn115ItemExpiration.IsExpired(slot.State, PvfStackableInventoryRules.Read(definition).ExpirationLocal, now, permanent)) continue;
            uint value = PvfFameCatalog.BaseValue(definition, catalog);
            if (slot.Group >= 5) platinum.Add(value);
            else ordinary += value;
        }
        return platinum.OrderByDescending(v => v).Take(2).Aggregate(ordinary, (sum, v) => sum + v);
    }

    public static byte[] DestructionNotice(byte[] keys) =>
        EquipmentNotice(keys, "装备因强化或增幅失败而破碎。");

    internal static byte[] EquipmentNotice(byte[] keys, string message)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var text = System.Text.Encoding.GetEncoding(936).GetBytes(message);
        byte[] body = new byte[5 + text.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), text.Length);
        text.CopyTo(body, 5);
        return GamePacketCn115.Seal(0, 488, Cn115PacketCipher.Transform(keys, 488, body, true));
    }
}
