using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Title-book container stored in StateJson as "title_book": [[category, index, itemId], ...].
// Slot layout (category/index -> quest/item) comes from TitleBookCatalog (etc/titlebook.etc).
public sealed partial class CharStore
{
    internal static int TitleCraftSlot(int category, int index) => 0x100000 + (category << 16) + index;
    public readonly record struct TitleBookEntry(int Category, int Index, long ItemId);

    public static List<TitleBookEntry> GetTitleBook(CharRow row)
    {
        var result = new List<TitleBookEntry>();
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("title_book", out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
            foreach (var rowEl in arr.EnumerateArray())
            {
                if (rowEl.ValueKind != JsonValueKind.Array || rowEl.GetArrayLength() < 3) continue;
                var c = rowEl[0]; var i = rowEl[1]; var it = rowEl[2];
                if (c.ValueKind != JsonValueKind.Number || i.ValueKind != JsonValueKind.Number || it.ValueKind != JsonValueKind.Number) continue;
                if (!c.TryGetInt32(out int category) || !i.TryGetInt32(out int index) || !it.TryGetInt64(out long itemId)) continue;
                result.Add(new TitleBookEntry(category, index, itemId));
            }
        }
        catch { }
        return result;
    }

    public static string WithTitleBook(string stateJson, IReadOnlyList<TitleBookEntry> entries)
    {
        try
        {
            var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            var arr = new JsonArray();
            foreach (var e in entries.OrderBy(e => e.Category).ThenBy(e => e.Index))
            {
                var row = new JsonArray();
                row.Add(JsonValue.Create(e.Category));
                row.Add(JsonValue.Create(e.Index));
                row.Add(JsonValue.Create(e.ItemId));
                arr.Add(row);
            }
            root["title_book"] = arr;
            return root.ToJsonString();
        }
        catch { return stateJson; }
    }

    public static bool TitleBookHas(CharRow row, long itemId) => GetTitleBook(row).Any(e => e.ItemId == itemId);

    // One entity per title template may be owned at a time: already worn, in the
    // bag, or stored in the book counts as owned (no duplicate is created).
    public static bool OwnsTitle(CharRow row, long itemId)
    {
        if (itemId <= 0) return false;
        if (GetTitleBook(row).Any(e => e.ItemId == itemId)) return true;
        if (GetEquipment(row).Any(e => e.ItemId == (uint)itemId)) return true;
        return GetInventory(row).Any(i => i.ItemId == itemId);
    }

    // Commit title-book + inventory + equipment changes from a 412/413 title-book
    // move in one revision.
    public CharRow? CommitTitleBook(CharRow expected, IReadOnlyList<TitleBookEntry> book,
        List<(int Slot, long ItemId, long Count)> inventory, IReadOnlyList<(int EquipSlot, uint ItemId)> equipment,
        int clearBagSlot, int source, int target, int displacedBag)
    {
        string state = WithTitleBook(WithInventory(WithEquipment(expected.StateJson, equipment), inventory), book);
        if (displacedBag >= 0) state = MoveCraftRecords(state, target, displacedBag, false);
        state = MoveCraftRecords(state, source, target, target >= 0x100000 && displacedBag < 0);
        if (clearBagSlot >= 0) state = WithoutDurability(state, clearBagSlot);
        return CommitCharacterState(expected, state);
    }

    // Claim-mail path: put a title attachment straight into its title-book slot.
    // Returns the (possibly unchanged) row; bookChanged tells the caller whether
    // a NOTI 358 refresh is needed.
    public CharRow? AddTitleBookItem(string accountId, int charId, long itemId, int category, int index, out bool bookChanged)
    {
        bookChanged = false;
        var row = FindCharacter(charId);
        if (row == null || row.AccountId != accountId) return null;
        if (!TitleBookCatalog.Fits(category, index, itemId)) return row;
        if (OwnsTitle(row, itemId)) return row;
        var book = GetTitleBook(row);
        if (book.Any(e => e.Category == category && e.Index == index)) return row;
        book.Add(new TitleBookEntry(category, index, itemId));
        var saved = CommitCharacterState(row, WithTitleBook(row.StateJson, book));
        if (saved == null) return null;
        bookChanged = true;
        return saved;
    }

    // One-time/automatic migration: every title item in the bag that maps to a
    // free title-book slot moves into the book (removed from the bag). Idempotent:
    // occupied slots and non-title items are left untouched. Existing worn titles
    // stay in the worn slot.
    public CharRow MigrateTitlesToBook(CharRow expected)
    {
        try
        {
            var inv = GetInventory(expected);
            var book = GetTitleBook(expected);
            var removedSlots = new List<(int Slot,int Target)>();
            bool changed = false;
            for (int i = inv.Count - 1; i >= 0; i--)
            {
                var it = inv[i];
                if (it.ItemId <= 0 || it.Count != 1) continue;
                if (!TitleBookCatalog.TryFindItem(it.ItemId, out int category, out int index)) continue;
                if (!TitleBookCatalog.Fits(category, index, it.ItemId)) continue;
                if (book.Any(e => e.Category == category && e.Index == index)) continue;
                book.Add(new TitleBookEntry(category, index, it.ItemId));
                removedSlots.Add((it.Slot, TitleCraftSlot(category,index)));
                inv.RemoveAt(i);
                changed = true;
            }
            if (!changed) return expected;
            string state = WithTitleBook(WithInventory(expected.StateJson, inv), book);
            // Old bag slots may carry a zero durability record written by the
            // former bag-ticket commit; drop it so a later item in that slot
            // does not inherit it.
            foreach (var (slot,target) in removedSlots) state = MoveCraftRecords(WithoutDurability(state, slot), slot, target, false);
            var saved = CommitCharacterState(expected, state);
            if (saved == null) return expected;
            return saved;
        }
        catch { return expected; }
    }
}
