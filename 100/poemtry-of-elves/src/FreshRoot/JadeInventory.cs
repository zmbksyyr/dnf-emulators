using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Miang Odd (辟邪玉 & 玉荣): native list47, bag 0..99 (辟邪玉), 100..199 (玉荣), worn 200 (辟邪玉) & 201..208 (玉荣 x8), raw153.
// Miang Compass (司南): native list48, bag 0..99, raw153.
public sealed record JadeItem(int Slot, long ItemId, byte[] Raw);

public static class JadeInventory
{
    public static bool IsJade(long id) => MiangCatalog.Current.IsOdd(id);
    public static bool IsCompass(long id) => MiangCatalog.Current.IsCompass(id);

    public static byte[] Create(long id, int floor = 15) => MiangCatalog.Current.CreateOddRaw(id, floor);
    public static byte[] CreateCompass(long id) => MiangCatalog.Current.CreateCompassRaw(id);

    public static byte[] Validate(long id, byte[] raw)
    {
        if (!IsJade(id) || raw == null || raw.Length != 153 || BitConverter.ToUInt32(raw, 2) != (uint)id)
            throw new InvalidDataException("Invalid jade/odd instance");
        return raw;
    }

    public static byte[] ValidateCompass(long id, byte[] raw)
    {
        if (!IsCompass(id) || raw == null || raw.Length != 153 || BitConverter.ToUInt32(raw, 2) != (uint)id)
            throw new InvalidDataException("Invalid compass instance");
        return raw;
    }

    public static List<JadeItem> Read(CharRow row) => ReadState(row.StateJson);
    public static List<JadeItem> ReadState(string state)
    {
        var node = JsonNode.Parse(state)!;
        return node["jade_inventory"]?.Deserialize<List<JadeItem>>() ?? new();
    }

    public static string WriteState(string state, List<JadeItem> items)
    {
        var node = JsonNode.Parse(state)!;
        node["jade_inventory"] = JsonSerializer.SerializeToNode(items);
        return node.ToJsonString();
    }

    public static List<JadeItem> ReadCompasses(CharRow row) => ReadCompassState(row.StateJson);
    public static List<JadeItem> ReadCompassState(string state)
    {
        var node = JsonNode.Parse(state)!;
        var items = node["miang_compasses"]?.Deserialize<List<JadeItem>>() ?? new();
        foreach (var item in items)
            if (item.Raw is { Length:153 } && MiangCatalog.Current.FindCompass(item.ItemId) is {} def)
                MiangCatalog.Current.NormalizeCounts(def,item.Raw);
        return items;
    }

    public static string WriteCompassState(string state, List<JadeItem> items)
    {
        var node = JsonNode.Parse(state)!;
        node["miang_compasses"] = JsonSerializer.SerializeToNode(items);
        return node.ToJsonString();
    }

    public static bool CanOccupy(long id, int slot) => MiangCatalog.Current.FindOdd(id)?.Real switch
    {
        true => slot is >= 0 and < 100 or 200,
        false => slot is >= 100 and < 200 or >= 201 and <= 208,
        _ => false
    };

    public static int FreeSlot(CharRow row, long id) => FreeSlot(Read(row), id);
    public static int FreeSlot(List<JadeItem> items, long id)
    {
        var odd = MiangCatalog.Current.FindOdd(id);
        if (odd == null) return -1;
        var used = items.Select(i => i.Slot).ToHashSet();
        return Enumerable.Range(odd.Real ? 0 : 100, 100).FirstOrDefault(i => !used.Contains(i), -1);
    }

    // Reserve valid slots first so reciprocal moves work even on two full pages.
    public static List<JadeItem>? Repartition(List<JadeItem> items)
    {
        var misplaced = items.Where(i => i.Slot is >= 0 and < 200 && !CanOccupy(i.ItemId, i.Slot)).ToList();
        if (misplaced.Count == 0 || items.Select(i => i.Slot).Distinct().Count() != items.Count) return null;
        var result = items.Except(misplaced).ToList();
        foreach (var item in misplaced.OrderBy(i => i.Slot))
        {
            int slot = FreeSlot(result, item.ItemId);
            if (slot < 0 || item.Raw is not { Length: 153 } || BinaryPrimitives.ReadUInt32LittleEndian(item.Raw.AsSpan(2)) != item.ItemId)
                return null;
            var raw = (byte[])item.Raw.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(raw, (ushort)slot);
            result.Add(item with { Slot = slot, Raw = raw });
        }
        return result;
    }

    public static int FreeCompassSlot(CharRow row) => FreeCompassSlot(ReadCompasses(row));
    public static int FreeCompassSlot(List<JadeItem> items)
    {
        var used = items.Select(i => i.Slot).ToHashSet();
        return Enumerable.Range(0, 100).FirstOrDefault(i => !used.Contains(i), -1);
    }

    public static string Add(string state, int slot, long id, byte[] raw)
    {
        var items = ReadState(state);
        if (!CanOccupy(id, slot) || slot >= 200 || items.Any(i => i.Slot == slot))
            throw new InvalidDataException("Jade bag slot unavailable");
        var copy = (byte[])Validate(id, raw).Clone();
        BitConverter.GetBytes((ushort)slot).CopyTo(copy, 0);
        items.Add(new(slot, id, copy));
        return WriteState(state, items);
    }

    public static string AddCompass(string state, int slot, long id, byte[] raw)
    {
        var items = ReadCompassState(state);
        if (slot < 0 || slot >= 100 || items.Any(i => i.Slot == slot))
            throw new InvalidDataException("Compass bag slot unavailable");
        var copy = (byte[])ValidateCompass(id, raw).Clone();
        BitConverter.GetBytes((ushort)slot).CopyTo(copy, 0);
        BitConverter.GetBytes(1u).CopyTo(copy, 6);
        items.Add(new(slot, id, copy));
        return WriteCompassState(state, items);
    }

    public static int WornVirtualPower(CharRow row)
    {
        int total = 0;
        foreach (var item in Read(row))
        {
            if (item.Slot >= 201 && item.Slot <= 208 && item.Raw.Length == 153)
                total += MiangCatalog.Current.VirtualOddPower(item.Raw);
        }
        return total;
    }

    public static byte[] Bag(CharRow row)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var items = Read(row);
        w.Write((byte)47);
        w.Write((ushort)items.Count);
        foreach (var i in items.OrderBy(i => i.Slot))
        {
            var raw = JadeWire.ForClient(Validate(i.ItemId, i.Raw));
            BitConverter.GetBytes((ushort)i.Slot).CopyTo(raw, 0);
            w.Write(raw);
        }
        return ms.ToArray();
    }

    public static byte[] CompassBag(CharRow row)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var items = ReadCompasses(row);
        w.Write((byte)48);
        w.Write((ushort)items.Count);
        foreach (var i in items.OrderBy(i => i.Slot))
        {
            var raw = (byte[])ValidateCompass(i.ItemId, i.Raw).Clone();
            BitConverter.GetBytes((ushort)i.Slot).CopyTo(raw, 0);
            BitConverter.GetBytes(1u).CopyTo(raw, 6);
            w.Write(raw);
        }
        return ms.ToArray();
    }

    public static void AuctionFields(byte[] record, byte[] raw)
    {
        // Client 34D09A0 (inventory) and 34D0320 (auction) populate the same
        // preview fields at +E4 and +F4. The auction item starts at row +19h.
        const int item = 0x19;
        JadeWire.ForClient(raw).AsSpan(0x80, 16).CopyTo(record.AsSpan(item + 0x5c));
        raw.AsSpan(0x90, 4).CopyTo(record.AsSpan(item + 0x70));
        record[0x19 + 6] = raw[10];
        raw.AsSpan(11, 2).CopyTo(record.AsSpan(0x19 + 0xb));
    }
}

public sealed partial class CharStore
{
    public CharRow NormalizeJadeSlots(CharRow row)
    {
        var fixedItems = JadeInventory.Repartition(JadeInventory.Read(row));
        return fixedItems == null ? row : CommitCharacterState(row, JadeInventory.WriteState(row.StateJson, fixedItems)) ?? row;
    }

    public CharRow? AddJadeItem(string account, int id, long item, byte[] raw)
    {
        var row = FindCharacter(id);
        if (row == null || row.AccountId != account) return null;
        int slot = JadeInventory.FreeSlot(row, item);
        if (slot < 0) return null;
        return MutateState(account, id, state => JadeInventory.Add(state, slot, item, raw));
    }

    public CharRow? AddCompassItem(string account, int id, long item, byte[] raw)
    {
        var row = FindCharacter(id);
        if (row == null || row.AccountId != account) return null;
        int slot = JadeInventory.FreeCompassSlot(row);
        if (slot < 0) return null;
        return MutateState(account, id, state => JadeInventory.AddCompass(state, slot, item, raw));
    }

    public (CharRow? Row, ushort DstSlot, long ItemId) MoveOddItem(CharRow expected, ushort source, ushort target)
    {
        var items = JadeInventory.Read(expected);
        var src = items.FirstOrDefault(i => i.Slot == source);
        if (src == null) return (null, 0, 0);
        var odd = MiangCatalog.Current.FindOdd(src.ItemId);
        if (odd == null) return (null, 0, 0);

        int dst = target;
        if (target == ushort.MaxValue)
        {
            if (source < 200)
            {
                if (odd.Real) dst = 200;
                else
                {
                    var used = items.Select(i => i.Slot).ToHashSet();
                    dst = Enumerable.Range(201, 8).FirstOrDefault(s => !used.Contains(s), 201);
                }
            }
            else
            {
                dst = JadeInventory.FreeSlot(items, src.ItemId);
                if (dst < 0) return (null, 0, 0);
            }
        }

        if (dst == source || !JadeInventory.CanOccupy(src.ItemId, dst)) return (null, 0, 0);
        var existing = items.FirstOrDefault(i => i.Slot == dst);
        if (existing != null)
        {
            if (!JadeInventory.CanOccupy(existing.ItemId, source)) return (null, 0, 0);
            items.Remove(existing);
            var exRaw = (byte[])existing.Raw.Clone();
            BitConverter.GetBytes(source).CopyTo(exRaw, 0);
            if (source >= 200 && exRaw[13] == 1) exRaw[13] = 0; // unseal on equip
            items.Add(existing with { Slot = source, Raw = exRaw });
        }

        items.Remove(src);
        var srcRaw = (byte[])src.Raw.Clone();
        BitConverter.GetBytes((ushort)dst).CopyTo(srcRaw, 0);
        if (dst >= 200 && srcRaw[13] == 1) srcRaw[13] = 0; // unseal on equip
        items.Add(src with { Slot = dst, Raw = srcRaw });

        var saved = CommitCharacterState(expected, JadeInventory.WriteState(expected.StateJson, items));
        return (saved, (ushort)dst, src.ItemId);
    }

    public (CharRow? Row, ushort DstSlot, long ItemId) MoveCompassItem(CharRow expected, ushort source, ushort target)
    {
        if (source >= 100 || (target >= 100 && target != ushort.MaxValue)) return (null, 0, 0);
        var items = JadeInventory.ReadCompasses(expected);
        var src = items.FirstOrDefault(i => i.Slot == source);
        if (src == null) return (null, 0, 0);
        int dst = target == ushort.MaxValue ? JadeInventory.FreeCompassSlot(items) : target;
        if (dst < 0 || dst >= 100 || dst == source) return (null, 0, 0);

        var existing = items.FirstOrDefault(i => i.Slot == dst);
        if (existing != null)
        {
            items.Remove(existing);
            var exRaw = (byte[])existing.Raw.Clone();
            BitConverter.GetBytes(source).CopyTo(exRaw, 0);
            items.Add(existing with { Slot = source, Raw = exRaw });
        }
        items.Remove(src);
        var srcRaw = (byte[])src.Raw.Clone();
        BitConverter.GetBytes((ushort)dst).CopyTo(srcRaw, 0);
        items.Add(src with { Slot = dst, Raw = srcRaw });

        var saved = CommitCharacterState(expected, JadeInventory.WriteCompassState(expected.StateJson, items));
        return (saved, (ushort)dst, src.ItemId);
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendJadesAsync(Stream stream, GameSession session)
    {
        if (session.Selected != null)
            await SendAsync(stream, session, 0, 13, JadeInventory.Bag(session.Selected), "jade-list47");
    }

    private async System.Threading.Tasks.Task SendCompassesAsync(Stream stream, GameSession session)
    {
        if (session.Selected != null)
            await SendAsync(stream, session, 0, 13, JadeInventory.CompassBag(session.Selected), "compass-list48");
    }

    private (CharRow? Row, int Slot, long NewCount, bool IsNew, bool TitleBookChanged) ClaimAuctionItem(string account, int id, AuctionMailItem item, AuctionMail mail, int index)
    {
        if (item.ItemId == GrowthCapsules.TrainingItem)
        {
            var saved = _store.ClaimTrainingMail(account,id,item.Count,mail.Id,index,mail.CreatedAt);
            return (saved,-1,0,false,false);
        }
        if (JadeInventory.IsJade(item.ItemId))
        {
            if (item.Count != 1) return (null, -1, 0, false, false);
            var raw = item.RawItem ?? JadeInventory.Create(item.ItemId, 15);
            var row = _store.AddJadeItem(account, id, item.ItemId, raw);
            return (row, -1, row == null ? 0 : 1, row != null, false);
        }
        if (JadeInventory.IsCompass(item.ItemId))
        {
            if (item.Count != 1) return (null, -1, 0, false, false);
            var raw = item.RawItem ?? JadeInventory.CreateCompass(item.ItemId);
            var row = _store.AddCompassItem(account, id, item.ItemId, raw);
            return (row, -1, row == null ? 0 : 1, row != null, false);
        }
        // Titles go straight into their etc/titlebook.etc slot instead of the
        // ordinary bag; an already owned title claims as a no-op without dupe.
        if (item.Count == 1 && CharStore.WornSlotForEquipment(item.ItemId) == 17 &&
            TitleBookCatalog.TryFindItem(item.ItemId, out int tbCategory, out int tbIndex))
        {
            var row = _store.AddTitleBookItem(account, id, item.ItemId, tbCategory, tbIndex, out bool bookChanged);
            return (row, -1, row == null ? 0 : 1, bookChanged, bookChanged);
        }
        var add = _store.AddInventoryItem(account, id, item.ItemId, item.Count);
        return (add.Row, add.Slot, add.NewCount, add.IsNew, false);
    }
}
