using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored player-machine result tables. These are not NPC disjoint rules.
/// Retains the original binary32 coefficients and opaque parameters without inventing
/// the server quantity, random, fee, durability or experience formulas.</summary>
public sealed class PvfExpertDisjointRules
{
    // Native 082dc0a0/082dc2a0 stores each equal-key map payload in this order.
    public sealed record ExtraResult(int Key, int Parameter0, int Parameter1,
        uint Item, int Parameter2, float Coefficient);

    // Native 082dbd0b..082dbe40 reads three byte keys, item, float, two map keys,
    // and one opaque integer. The nested maps copy all rows of the exact key.
    public sealed record Result(byte Key0, byte Key1, byte Key2, uint Item, float Coefficient,
        int AdditionalKey, int BigWinKey, int Parameter,
        IReadOnlyList<ExtraResult> Additional, IReadOnlyList<ExtraResult> BigWin);

    public sealed record Group(int LowerInclusive, int UpperExclusive, int BaseConstant,
        int AdditionalConstant, IReadOnlyList<Result> Results);

    public IReadOnlyList<Group> Groups { get; }
    public IReadOnlyList<ExtraResult> AdditionalResults { get; }
    public IReadOnlyList<ExtraResult> BigWinResults { get; }

    // Exact signed comparisons in native helper 082df330; a boundary belongs to
    // the following group. No result quantity is calculated by this selector.
    public Group? FindGroup(int itemLevel) => Groups.FirstOrDefault(
        g => itemLevel >= g.LowerInclusive && itemLevel < g.UpperExclusive);

    public PvfExpertDisjointRules(IReadOnlyList<PvfToken> tokens)
    {
        AdditionalResults = ReadExtras(ReadBlock(tokens, "[additional result]"));
        BigWinResults = ReadExtras(ReadBlock(tokens, "[big win result]"));
        int start = FindTag(tokens, "[disjoint lv group]");
        if (start < 0) throw new InvalidDataException("Missing player disjoint groups");
        var groups = new List<Group>();
        bool closed = false;
        for (int i = start + 1; i < tokens.Count; i++)
        {
            if (IsTag(tokens[i], "[/disjoint lv group]")) { closed = true; break; }
            if (!IsTag(tokens[i], "[group]")) throw new InvalidDataException("Invalid player disjoint group opening");
            PvfToken[] bounds = Payload(tokens, ref i);
            if (bounds.Length != 2) throw new InvalidDataException("Invalid player disjoint bounds");
            int lower = Integer(bounds[0]), upper = Integer(bounds[1]);
            if (lower >= upper) throw new InvalidDataException("Invalid player disjoint range");
            var fields = new Dictionary<string, PvfToken[]>(StringComparer.Ordinal);
            bool groupClosed = false;
            for (i++; i < tokens.Count; i++)
            {
                if (IsTag(tokens[i], "[/group]")) { groupClosed = true; break; }
                string? tag = tokens[i].Kind == 3 ? tokens[i].Text : null;
                if (tag == "[/disjoint result]") continue;
                if (tag is not ("[base const]" or "[additional const]" or "[disjoint result]"))
                    throw new InvalidDataException("Unexpected player disjoint group field");
                PvfToken[] values = Payload(tokens, ref i);
                if (!fields.TryAdd(tag, values)) throw new InvalidDataException("Repeated player disjoint group field");
            }
            if (!groupClosed || fields.Count != 3) throw new InvalidDataException("Incomplete player disjoint group");
            groups.Add(new Group(lower, upper, One(fields["[base const]"]),
                One(fields["[additional const]"]), ReadResults(fields["[disjoint result]"])));
        }
        if (!closed || groups.Count == 0 || FindTag(tokens, "[disjoint lv group]", start + 1) >= 0)
            throw new InvalidDataException("Incomplete or repeated player disjoint groups");
        groups.Sort((a, b) => a.LowerInclusive.CompareTo(b.LowerInclusive));
        for (int i = 1; i < groups.Count; i++)
            if (groups[i - 1].UpperExclusive > groups[i].LowerInclusive)
                throw new InvalidDataException("Overlapping player disjoint ranges");
        Groups = groups.AsReadOnly();
    }

    private IReadOnlyList<Result> ReadResults(IReadOnlyList<PvfToken> values)
    {
        if (values.Count == 0 || values.Count % 8 != 0) throw new InvalidDataException("Invalid player disjoint result row");
        var results = new List<Result>();
        var keys = new HashSet<(byte, byte, byte)>();
        for (int i = 0; i < values.Count; i += 8)
        {
            byte a = Key(values[i]), b = Key(values[i + 1]), c = Key(values[i + 2]);
            uint item = Item(values[i + 3]);
            float factor = Coefficient(values[i + 4]);
            int additional = Integer(values[i + 5]), bigWin = Integer(values[i + 6]);
            if (!keys.Add((a, b, c))) throw new InvalidDataException("Repeated player disjoint result key");
            results.Add(new Result(a, b, c, item, factor, additional, bigWin, Integer(values[i + 7]),
                Resolve(AdditionalResults, additional), Resolve(BigWinResults, bigWin)));
        }
        return results.AsReadOnly();
    }

    private static IReadOnlyList<ExtraResult> Resolve(IReadOnlyList<ExtraResult> rows, int key)
    {
        if (key == 0) return Array.Empty<ExtraResult>();
        ExtraResult[] found = rows.Where(r => r.Key == key).ToArray();
        if (found.Length == 0) throw new InvalidDataException("Unknown player disjoint result reference");
        return Array.AsReadOnly(found);
    }

    private static IReadOnlyList<ExtraResult> ReadExtras(IReadOnlyList<PvfToken> values)
    {
        if (values.Count % 6 != 0) throw new InvalidDataException("Invalid player disjoint additional row");
        var result = new List<ExtraResult>();
        for (int i = 0; i < values.Count; i += 6)
            result.Add(new ExtraResult(Integer(values[i]), Integer(values[i + 1]), Integer(values[i + 2]),
                Item(values[i + 3]), Integer(values[i + 4]), Coefficient(values[i + 5])));
        return result.AsReadOnly();
    }

    private static PvfToken[] ReadBlock(IReadOnlyList<PvfToken> tokens, string opening)
    {
        int start = FindTag(tokens, opening);
        if (start < 0) return Array.Empty<PvfToken>();
        int i = start;
        PvfToken[] values = Payload(tokens, ref i);
        if (i + 1 >= tokens.Count || !IsTag(tokens[i + 1], "[/" + opening[1..])
            || FindTag(tokens, opening, i + 2) >= 0) throw new InvalidDataException("Invalid player disjoint result block");
        return values;
    }

    private static PvfToken[] Payload(IReadOnlyList<PvfToken> tokens, ref int index)
    {
        var values = new List<PvfToken>();
        while (index + 1 < tokens.Count && tokens[index + 1].Kind != 3) values.Add(tokens[++index]);
        return values.ToArray();
    }
    private static bool IsTag(PvfToken t, string name) => t.Kind == 3 && t.Text == name;
    private static int FindTag(IReadOnlyList<PvfToken> tokens, string name, int start = 0)
    {
        for (int i = start; i < tokens.Count; i++) if (IsTag(tokens[i], name)) return i;
        return -1;
    }
    private static int Integer(PvfToken token) => token.Kind == 0 ? token.Bits
        : throw new InvalidDataException("Non-integer player disjoint rule");
    private static int One(PvfToken[] values) => values.Length == 1 ? Integer(values[0])
        : throw new InvalidDataException("Invalid player disjoint constant");
    private static byte Key(PvfToken token)
    {
        int value = Integer(token);
        return value is >= 0 and <= byte.MaxValue ? (byte)value
            : throw new InvalidDataException("Invalid player disjoint byte key");
    }
    private static uint Item(PvfToken token)
    {
        int value = Integer(token);
        return value > 0 ? (uint)value : throw new InvalidDataException("Invalid player disjoint item");
    }
    private static float Coefficient(PvfToken token)
    {
        float value = token.Kind switch { 0 => token.Bits, 2 => token.Single,
            _ => throw new InvalidDataException("Non-numeric player disjoint coefficient") };
        return float.IsFinite(value) && value >= 0 ? value
            : throw new InvalidDataException("Invalid player disjoint coefficient");
    }
}
