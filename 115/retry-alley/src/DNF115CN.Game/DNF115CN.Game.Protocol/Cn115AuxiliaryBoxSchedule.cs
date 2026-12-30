#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Only the pinned local calendar enables these additional package contracts.</summary>
public sealed class Cn115AuxiliaryBoxSchedule
{
    private const string Carry = "[purchase carry over]";
    private const string Flavor = "[scheduled flavor text]";
    private const string ConvertTable = "[convert boost item]";
    private readonly uint[] targets;
    private readonly bool purchase;
    public uint Source { get; }
    public long Start { get; }
    public int Width { get; }
    public int Count => targets.Length;
    public NpcMonthlyCarry? PurchaseCarry { get; private init; }

    private Cn115AuxiliaryBoxSchedule(uint id, bool purchase, uint[] targets, long start, int width)
    {
        Source = id; this.purchase = purchase; this.targets = targets; Start = start; Width = width;
    }

    public bool Handles(string tag) => purchase ? tag == Carry : tag == Flavor || (tag == ConvertTable && Count != 0);

    private static JsonElement Row(PvfContentRecord s, string name, int cells)
    {
        if (!s.Sections.TryGetProperty(name, out var groups) || groups.ValueKind != JsonValueKind.Array ||
            groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != cells)
            throw new InvalidDataException("Unexpected package field " + name);
        return groups[0];
    }

    private static uint Number(JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint n) && n > 0
        ? n : throw new InvalidDataException("Expected a positive package value");

    private static DateTimeOffset Stamp(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String || !DateTime.TryParseExact(v.GetString(), "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) throw new InvalidDataException("Invalid package date");
        return new DateTimeOffset(time, Cn115LocalActivityCalendar.Zone);
    }

    public static Cn115AuxiliaryBoxSchedule? Read(Cn115LocalActivityCalendar? calendar, PvfContentRecord s)
    {
        if (calendar == null) return null;
        bool purchase = s.Id is 10401268 or 10401269 or 10405661 or 10409150 or 10409151
            or (>= 10417613 and <= 10417617) or 10417763 or 10417764 or 10417765 or 10417767 or 10417768
            or 490042136 or 490042137;
        var (lines, count, width) = s.Id switch
        {
            2682570 => (15, 0, 0), 2682608 => (2, 0, 0),
            2682556 => (15, 14, 86400), 2682628 => (2, 21, 86400),
            2749651 => (29, 28, 86400), 2749683 => (700, 700, 1800),
            _ => (0, 0, 0)
        };
        if (lines == 0 && !purchase) return null;
        uint id = checked((uint)s.Id);
        if (Row(s, "[stackable type]", 2)[0].ToString() != "[booster]" ||
            s.Sections.TryGetProperty(Carry, out _) != purchase || s.Sections.TryGetProperty(Flavor, out _) != (lines != 0) ||
            s.Sections.TryGetProperty(ConvertTable, out _) != (count != 0))
            throw new InvalidDataException("Additional package contract mismatch");
        if (purchase)
        {
            // These are monthly acquisition fields, not an inventory expiry or a second purchase at open time.
            var limit = Row(s, "[purchase limit]", 3);
            var carry = Row(s, Carry, 2);
            var first = Stamp(carry[1]);
            if (limit[0].ToString() != "account" || limit[1].ToString() != "monthly" || Number(limit[2]) != Number(carry[0]) ||
                first.Day != 1 || first.TimeOfDay != TimeSpan.FromHours(6)) throw new InvalidDataException("Invalid monthly carry terms");
            // [SERVER_POLICY] No retroactive bank for months before the fixed local season.
            var effective = first > Cn115LocalActivityCalendar.Anchor ? first : Cn115LocalActivityCalendar.Anchor;
            return new(id, true, Array.Empty<uint>(), 0, 0)
            {
                PurchaseCarry = new NpcMonthlyCarry(new DateOnly(effective.Year, effective.Month, 1), checked((int)Number(carry[0])))
            };
        }

        // Flavor timestamps describe display changes. Only the conversion table can select another reward pool.
        var hints = Row(s, Flavor, checked(2 * lines));
        var previous = DateTimeOffset.MinValue;
        for (int i = 0; i < lines; ++i)
        {
            var time = Stamp(hints[2 * i]);
            if (time <= previous || hints[2 * i + 1].ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Invalid scheduled package display");
            previous = time;
        }
        if (count == 0) return new(id, false, Array.Empty<uint>(), 0, 0);
        var data = Row(s, ConvertTable, checked(3 * count));
        long from = Stamp(data[1]).ToUnixTimeSeconds();
        var ids = new uint[count];
        for (int i = 0; i < count; ++i)
        {
            uint target = Number(data[3 * i]);
            bool valid = id switch
            {
                2682556 => target is >= 2682556 and <= 2682569,
                2682628 => target is >= 2682622 and <= 2682627,
                _ => target is >= 2749684 and <= 2749687
            };
            long begin = checked(from + (long)i * width);
            if (!valid || Stamp(data[3 * i + 1]).ToUnixTimeSeconds() != begin ||
                Stamp(data[3 * i + 2]).ToUnixTimeSeconds() != begin + width - 1)
                throw new InvalidDataException("Invalid package conversion window or family");
            ids[i] = target;
        }
        if (Stamp(hints[0]).ToUnixTimeSeconds() != from) throw new InvalidDataException("Mismatched package schedules");
        long end = checked(from + (long)width * count - 1);
        // [SERVER_POLICY] Replay the whole authored sequence, including self-targets, on a fixed
        // cycle. An inclusive authored end is followed by the next slot at the next whole second.
        return new(id, false, ids, calendar.Resolve(from, end, true).Start, width);
    }

    private long Slot(DateTimeOffset now)
    {
        if (Count == 0) return 0;
        long value = now.ToUnixTimeSeconds() - Start;
        return value >= 0 ? value / Width : (value - Width + 1) / Width;
    }

    public uint Target(DateTimeOffset now)
    {
        if (Count == 0) return Source;
        long slot = Slot(now) % Count;
        return targets[slot < 0 ? slot + Count : slot];
    }

    public void CheckTime(DateTimeOffset planned, DateTimeOffset current)
    {
        if (Slot(planned) != Slot(current)) throw new InvalidDataException("Package reward window changed; retry");
    }

    // Charge, receipt, source eligibility, quantity and cooldown remain those of the original box.
    // Only the numeric reward table is substituted; never recursively open a referenced box.
    public PvfContentRecord RewardTable(PvfContentRecord source, DateTimeOffset at, Func<uint, PvfContentRecord?> lookup)
    {
        if (source.Id != Source) throw new InvalidDataException("Wrong package source");
        uint id = Target(at);
        if (id == Source) return source;
        var target = lookup(id) ?? throw new InvalidDataException("Missing package conversion target");
        var rule = PvfConsumableRules.Read(target);
        if (target.Id != id || !string.Equals(Path.GetDirectoryName(target.Path), Path.GetDirectoryName(source.Path), StringComparison.Ordinal) ||
            rule.Type != "[booster]" || rule.Package.Length != 0 || rule.Hp != null || rule.Mp != null || rule.Cure != null ||
            rule.MinimumLevel != 1 || rule.ExpirationLocal.HasValue || rule.Jobs.Any(job => job != "[all]") ||
            PvfPackageMetadata.Unhandled(rule, target).Length != 0)
            throw new InvalidDataException("Unexpected package conversion target");
        return target;
    }
}
