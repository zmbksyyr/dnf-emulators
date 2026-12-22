using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static class MedalDaphne
{
    public sealed record Cost(uint Item, long Amount, bool AccountCommon);
    public sealed record Offer(long ItemId, long Gold, Cost[] Materials, bool SinglePurchase, int MinimumPurchaseLevel, JsonElement[] Limits);
    public sealed record Gem(string[] Attributes, long[] Medals);
    public sealed record Catalog(Dictionary<long, bool> Flags, Dictionary<long, Gem> Gems, Dictionary<long, Offer> Offers, Dictionary<long, string[]> Emblems, Dictionary<string, string[]> Sockets);

    public static readonly Lazy<Catalog> Data = new(() =>
    {
        using var f = PvfAssetCache.Open("FreshRoot.medal-daphne.json");
        return JsonSerializer.Deserialize<Catalog>(f)!;
    });

    // 110 LocalMedalInventory：公会勋章为 [flag] 装备（worn slot 32），守护珠仅 90001..90123 且末位 1..3。
    public const int MedalFirstSlot = 0, MedalLastSlot = 55;
    public const int GemFirstSlot = 56, GemLastSlot = 111, GemStackLimit = 1000;
    public const long GemIdBase = 89999;

    // PVF equipment/character/common/flag 下另有 8 件 [flag] 装备（同 worn slot 32）未收录进 medal-daphne.json 的 Flags，
    // 按 110 的 IsMedal（worn slot 32）判定同样属于公会勋章。
    private static readonly HashSet<long> ExtraMedals = new()
    {
        100344397, 100344398, 100344399, 100344400, 100380000, 100380001, 100380002, 100380003,
    };

    public static bool IsMedal(long item) => Data.Value.Flags.ContainsKey(item) || ExtraMedals.Contains(item);
    public static bool IsGuardianGem(long item) => item is >= 90001 and <= 90123 && item % 10 is >= 1 and <= 3;
    // 只有勋章与守护珠进入专属背包 list38；其他 [flag gem]（如命运宝石）仍走普通背包。
    public static bool Dedicated(long item) => IsMedal(item) || IsGuardianGem(item);
}

public sealed partial class CharStore
{
    public sealed record MedalItem(int Slot, long Item, long Count, string Gems = "");

    public static List<MedalItem> GetMedals(CharRow row)
        => JsonNode.Parse(row.StateJson)?["medal_inventory"]?.Deserialize<List<MedalItem>>() ?? new();

    private static string WithMedals(string state, List<MedalItem> items)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        root["medal_inventory"] = JsonSerializer.SerializeToNode(items);
        return root.ToJsonString();
    }

    // Preserve ambiguous legacy records. Picking a survivor could discard sockets or stacks.
    private static bool UniqueMedalSlots(List<MedalItem> bag)
        => bag.Select(item => item.Slot).Distinct().Count() == bag.Count;

    private static int MedalFreeSlot(List<MedalItem> bag, int start, int end)
    {
        var used = bag.Where(b => b.Slot >= start && b.Slot <= end).Select(b => b.Slot).ToHashSet();
        for (int i = start; i <= end; i++) if (!used.Contains(i)) return i;
        return -1;
    }

    // 110 守护珠堆叠上限 1000；公会勋章每个占 0..55 的一个独立格，守护珠占 56..111。
    // 失败时 bag 可能已部分修改，调用方须在副本上调用。
    public static bool TryAddMedals(List<MedalItem> bag, IEnumerable<(long Item, long Count)> grants)
    {
        if (!UniqueMedalSlots(bag)) return false;
        foreach (var (item, count) in grants)
        {
            if (count <= 0) continue;
            if (MedalDaphne.IsMedal(item))
            {
                for (long n = 0; n < count; n++)
                {
                    int slot = MedalFreeSlot(bag, MedalDaphne.MedalFirstSlot, MedalDaphne.MedalLastSlot);
                    if (slot < 0) return false;
                    bag.Add(new MedalItem(slot, item, 1));
                }
            }
            else if (MedalDaphne.IsGuardianGem(item))
            {
                long left = count;
                foreach (var existing in bag.Where(b => b.Item == item && b.Slot >= MedalDaphne.GemFirstSlot && b.Slot <= MedalDaphne.GemLastSlot)
                             .OrderBy(b => b.Slot).ToArray())
                {
                    if (left <= 0) break;
                    long room = MedalDaphne.GemStackLimit - existing.Count;
                    if (room <= 0) continue;
                    long add = Math.Min(left, room);
                    int at = bag.IndexOf(existing);
                    bag[at] = existing with { Count = existing.Count + add };
                    left -= add;
                }
                while (left > 0)
                {
                    int slot = MedalFreeSlot(bag, MedalDaphne.GemFirstSlot, MedalDaphne.GemLastSlot);
                    if (slot < 0) return false;
                    long add = Math.Min(left, MedalDaphne.GemStackLimit);
                    bag.Add(new MedalItem(slot, item, add));
                    left -= add;
                }
            }
            else return false;
        }
        return true;
    }

    public (CharRow? Row, int Slot, long NewCount, bool IsNew) AddMedal(CharRow row, long item, long count)
    {
        if (count < 1 || !MedalDaphne.Dedicated(item)) return (null, -1, 0, false);
        var bag = GetMedals(row);
        var trial = bag.Select(x => x with { }).ToList();
        if (!TryAddMedals(trial, new[] { (item, count) })) return (null, -1, 0, false);
        var saved = CommitCharacterState(row, WithMedals(row.StateJson, trial));
        if (saved == null) return (null, -1, 0, false);
        if (MedalDaphne.IsMedal(item))
        {
            var last = trial.Last(x => x.Item == item);
            return (saved, last.Slot, 1, true);
        }
        var stack = trial.Where(x => x.Item == item).OrderBy(x => x.Slot).Last();
        long total = trial.Where(x => x.Item == item).Sum(x => x.Count);
        return (saved, stack.Slot, total, true);
    }

    public CharRow MigrateMedals(CharRow row)
    {
        var inv = GetInventory(row);
        var candidates = inv.Where(i => MedalDaphne.Dedicated(i.ItemId)).ToArray();
        if (candidates.Length == 0) return row;
        var bag = GetMedals(row);
        bool changed = false;
        foreach (var item in candidates)
        {
            var trial = bag.Select(x => x with { }).ToList();
            if (!TryAddMedals(trial, new[] { (item.ItemId, item.Count) })) continue;
            bag = trial;
            inv.Remove(item);
            changed = true;
        }
        return changed ? CommitCharacterState(row, WithMedals(WithInventory(row.StateJson, inv), bag)) ?? row : row;
    }

    public CharRow? MoveMedal(CharRow row, byte from, ushort source, byte to, ushort target)
    {
        if (from == to && source == target) return null;
        var bag = GetMedals(row);
        var eq = GetEquipment(row).ToList();
        if (!UniqueMedalSlots(bag) || eq.Count(e => e.EquipSlot == 32) > 1) return null;
        var states = GetCraftState(row);
        var worn = eq.FirstOrDefault(e => e.EquipSlot == 32);
        if (from == 38 && to == 3)
        {
            var item = bag.FirstOrDefault(b => b.Slot == source);
            if (item == null || !MedalDaphne.IsMedal(item.Item) || item.Slot is < MedalDaphne.MedalFirstSlot or > MedalDaphne.MedalLastSlot
                || (target != 32 && target != ushort.MaxValue)) return null;
            bag.Remove(item);
            if (worn.ItemId > 0)
            {
                bag.Add(new MedalItem(source, worn.ItemId, 1, states.GetValueOrDefault(65568)?.Gems ?? ""));
            }
            eq.RemoveAll(e => e.EquipSlot == 32);
            eq.Add((32, (uint)item.Item));
            states[65568] = new CraftState(item.Item, Gems: item.Gems);
        }
        else if (from == 3 && source == 32 && to == 38)
        {
            if (worn.ItemId == 0) return null;
            int slot = target == ushort.MaxValue ? MedalFreeSlot(bag, MedalDaphne.MedalFirstSlot, MedalDaphne.MedalLastSlot) : target;
            if (slot < MedalDaphne.MedalFirstSlot || slot > MedalDaphne.MedalLastSlot || bag.Any(b => b.Slot == slot)) return null;
            bag.Add(new MedalItem(slot, worn.ItemId, 1, states.GetValueOrDefault(65568)?.Gems ?? ""));
            eq.RemoveAll(e => e.EquipSlot == 32);
            states.Remove(65568);
        }
        else if (from == 38 && to == 38)
        {
            var item = bag.FirstOrDefault(b => b.Slot == source);
            if (item == null || target >= 112 || (item.Slot < MedalDaphne.GemFirstSlot) != (target < MedalDaphne.GemFirstSlot)) return null;
            var swap = bag.FirstOrDefault(b => b.Slot == target);
            bag.Remove(item);
            if (swap != null)
            {
                bag.Remove(swap);
                bag.Add(swap with { Slot = source });
            }
            bag.Add(item with { Slot = target });
        }
        else return null;
        return CommitCharacterState(row, WithCraftState(WithEquipment(WithMedals(row.StateJson, bag), eq), states));
    }

    // C823 守护珠镶嵌：110 LocalMedalGemRules。
    // 同一孔位可覆盖镶嵌；其他孔位已有同属性组（template/10）时拒绝并返回错误码 0x114。
    public CharRow? AttachGem(CharRow row, uint medal, ushort material, uint gem, byte socket, out ushort error)
    {
        error = 0;
        if (socket >= 4 || material is < MedalDaphne.GemFirstSlot or > MedalDaphne.GemLastSlot || !MedalDaphne.IsGuardianGem(gem) || !MedalDaphne.IsMedal(medal)) return null;
        var equipped = GetEquipment(row).Where(e => e.EquipSlot == 32).ToArray();
        if (equipped.Length != 1 || equipped[0].ItemId != medal) return null;
        var bag = GetMedals(row);
        if (!UniqueMedalSlots(bag)) return null;
        var source = bag.FirstOrDefault(i => i.Slot == material && i.Item == gem && i.Count > 0);
        if (source == null) return null;
        var states = GetCraftState(row);
        var state = states.GetValueOrDefault(65568) ?? new CraftState(medal);
        if (state.Item != medal) state = new CraftState(medal);
        var bytes = state.Gems.Length == 16 ? Convert.FromHexString(state.Gems) : new byte[8];
        uint group = gem / 10;
        for (int i = 0; i < 4; i++)
        {
            if (i == socket) continue;
            int old = BitConverter.ToUInt16(bytes, i * 2);
            if (old > 0 && ((uint)old + MedalDaphne.GemIdBase) / 10 == group)
            {
                error = 0x114;
                return null;
            }
        }
        BitConverter.GetBytes(checked((ushort)(gem - MedalDaphne.GemIdBase))).CopyTo(bytes, socket * 2);
        states[65568] = state with { Gems = Convert.ToHexString(bytes) };
        bag.Remove(source);
        if (source.Count > 1) bag.Add(source with { Count = source.Count - 1 });
        return CommitCharacterState(row, WithCraftState(WithMedals(row.StateJson, bag), states));
    }

    public sealed record NpcBuyResult(CharRow Row, int Slot, long Item, long Count);

    public NpcBuyResult? BuyDaphne(CharRow row, uint npc, uint shop, long item, uint quantity)
    {
        if (npc != 30 || shop != 33 || quantity < 1 || quantity > 65535 || !MedalDaphne.Data.Value.Offers.TryGetValue(item, out var offer) || offer.Limits.Length > 0 || (offer.SinglePurchase && quantity != 1) || row.Level < offer.MinimumPurchaseLevel) return null;
        var inv = GetInventory(row);
        long goldCost = checked(offer.Gold * quantity);
        if (goldCost > GetGold(row)) return null;
        foreach (var cost in offer.Materials)
        {
            if (cost.AccountCommon) return null;
            long amount = checked(cost.Amount * quantity);
            if (inv.Where(i => i.ItemId == cost.Item).Sum(i => i.Count) < amount) return null;
            foreach (var src in inv.Where(i => i.ItemId == cost.Item).ToArray())
            {
                int n = (int)Math.Min(amount, src.Count);
                ConsumeFromSlot(inv, src.Slot, src.ItemId, n);
                amount -= n;
                if (amount == 0) break;
            }
        }
        var old = inv.FirstOrDefault(i => i.ItemId == item);
        int slot = old.ItemId > 0 ? old.Slot : FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), CategoryRange(item).Start, CategoryRange(item).End);
        if (slot < 0) return null;
        long total = checked(old.Count + quantity);
        if (total > int.MaxValue) return null;
        if (old.ItemId > 0) inv.Remove(old);
        inv.Add((slot, item, total));
        var saved = CommitCharacterState(row, WithGold(WithInventory(row.StateJson, inv), GetGold(row) - (int)goldCost));
        return saved == null ? null : new(saved, slot, item, quantity);
    }

    public CharRow? EquipmentSockets(CharRow row, ushort slot, uint item, ushort material, (ushort Slot, uint Item, byte Socket)[]? entries)
    {
        var inv = GetInventory(row);
        if (!inv.Any(i => i.Slot == slot && i.ItemId == item && i.Count == 1) || !MedalDaphne.Data.Value.Sockets.TryGetValue(EquipmentAdjustments.Part(item), out var types) || EquipmentMetadata.Rarity(item) < 2) return null;
        var states = GetCraftState(row);
        var current = states.GetValueOrDefault(slot) ?? new CraftState(item);
        if (entries == null)
        {
            if (current.Emblems != null || !inv.Any(i => i.Slot == material && i.ItemId == 2749124 && i.Count > 0)) return null;
            ConsumeFromSlot(inv, material, 2749124, 1);
            current = current with { Emblems = Enumerable.Repeat(uint.MaxValue, types.Length).ToArray() };
        }
        else
        {
            if (current.Emblems == null || current.Emblems.Length != types.Length || entries.Length < 1 || entries.Length > 2 || entries.Select(i => i.Socket).Distinct().Count() != entries.Length) return null;
            var values = current.Emblems.ToArray();
            foreach (var e in entries)
            {
                if (e.Socket >= types.Length || e.Slot == slot || !MedalDaphne.Data.Value.Emblems.TryGetValue(e.Item, out var colors) || (!colors.Contains(types[e.Socket]) && !colors.Contains("[M socket]")) || !inv.Any(i => i.Slot == e.Slot && i.ItemId == e.Item && i.Count > 0)) return null;
                ConsumeFromSlot(inv, e.Slot, e.Item, 1);
                values[e.Socket] = e.Item;
            }
            current = current with { Emblems = values };
        }
        states[slot] = current;
        return CommitCharacterState(row, WithCraftState(WithInventory(row.StateJson, inv), states));
    }
}
