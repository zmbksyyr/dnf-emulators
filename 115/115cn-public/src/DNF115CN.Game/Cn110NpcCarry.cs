#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record NpcCarryCalendar(DateTimeOffset Now, DateTimeOffset Created, TimeSpan Offset, Func<DateTimeOffset,string> Day);

public static class Cn110NpcCarry
{
    // The 17 tagged entries in the supported client. Read limits and effective times from the current PVF.
    static readonly uint[] Items = [10401268,10401269,10405661,10409150,10409151,10417613,10417614,
        10417615,10417616,10417617,10417763,10417764,10417765,10417767,10417768,490042136,490042137];

    public static CashPurchaseLimit Apply(PvfContentRecord item, CashPurchaseLimit limit, NpcCarryCalendar? calendar)
    {
        if (!item.Sections.TryGetProperty("[purchase carry over]", out var field)) return limit;
        if (calendar == null || item.Id < 0 || item.Id > uint.MaxValue || !Items.Contains((uint)item.Id) ||
            !limit.AccountWide || !limit.Window.StartsWith("npc:monthly:", StringComparison.Ordinal) ||
            field.ValueKind != JsonValueKind.Array || field.GetArrayLength() != 1 ||
            field[0].ValueKind != JsonValueKind.Array || field[0].GetArrayLength() != 2 ||
            field[0][0].ValueKind != JsonValueKind.Number || !field[0][0].TryGetInt32(out int cap) || cap <= 0 ||
            field[0][1].ValueKind != JsonValueKind.String || !DateTime.TryParseExact(field[0][1].GetString(),
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            throw new InvalidDataException("Invalid monthly NPC carry rule or calendar");

        var start = new DateTimeOffset(local, calendar.Offset);
        if (calendar.Now < start) return limit;
        if (calendar.Created > start) start = calendar.Created;
        if (!DateOnly.TryParseExact(calendar.Day(start), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var first) ||
            !DateOnly.TryParseExact(limit.Window.Substring("npc:monthly:".Length) + "-01",
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var current))
            throw new InvalidDataException("Invalid NPC game day");
        return limit with { Carry = new(cap, new DateOnly(first.Year,first.Month,1), current) };
    }

    public static PvfContentRecord[] Definitions(Cn115ShopInventory inventory) =>
        Items.Select(inventory.Stackable).OfType<PvfContentRecord>()
             .Where(i => i.Sections.TryGetProperty("[purchase carry over]", out _)).ToArray();

    public static Dictionary<uint,CashPurchaseLimit> ForDisplay(IEnumerable<PvfContentRecord> items, NpcCarryCalendar? calendar)
    {
        var result = new Dictionary<uint,CashPurchaseLimit>();
        if (calendar == null) return result;
        foreach (var item in items)
        {
            try
            {
                var limit = Cn115NpcPurchase.DailyLimit(item, 1, calendar.Day(calendar.Now), calendar: calendar);
                if (limit?.Carry != null) result.Add(checked((uint)item.Id), limit);
            }
            catch (InvalidDataException) { /* One malformed definition cannot hide the rest of the store. */ }
        }
        return result;
    }
}
