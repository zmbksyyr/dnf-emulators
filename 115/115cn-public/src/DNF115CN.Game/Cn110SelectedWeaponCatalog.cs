using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SelectedWeaponCatalog(PvfCompiledTable expanded, PvfCompiledTable prices)
{
    public const string ExpansionPath = "etc/expandstackableitems.ctp";
    public const string CostsPath = "etc/costs.ctp";

    public Dictionary<uint, long> Quote(uint ticket, uint input, uint output, uint currency)
    {
        var row = One(expanded.Named("[stackable]").Where(r => Scalar(r) == ticket));
        var groups = One(Children(expanded, row, "[input output item groups]"));
        bool Match(PvfCompiledRecord group)
        {
            var inputs = Ids(One(Children(expanded, group, "[input item]")));
            var outputs = Ids(One(Children(expanded, group, "[output item]")));
            return inputs.Contains(input) && outputs.Contains(output);
        }
        if (input == output || Children(expanded, groups, "[input output item group]").Count(Match) != 1)
            throw new InvalidDataException("Selected weapon is outside its ticket group");
        uint key = Scalar(One(Children(expanded, row, "[cost key]")));
        Dictionary<uint, long> result = new();
        if (key == 0)
        {
            if (currency != 0) throw new InvalidDataException("No alternate currency on a free ticket");
            return result;
        }
        var price = One(prices.Named("[cost]").Where(r => Scalar(One(Children(prices,r,"[idx]"))) == key));
        var required = One(Children(prices,price,"[required item]"));
        Known(required, "[materials]", "[gold]");
        var physical = Children(prices,required,"[materials]");
        if (physical.Length > 1) throw new InvalidDataException("Duplicate materials");
        if (physical.Length != 0) result = Pairs(physical[0]);
        var gold = One(Children(prices,required,"[gold]"));
        Known(gold, "[substitute materials]");
        if (currency == 0)
        {
            uint amount = Scalar(gold);
            if (amount != 0) result[0] = amount;
        }
        else
        {
            var alternatives = Pairs(One(Children(prices,gold,"[substitute materials]")));
            if (!alternatives.TryGetValue(currency, out long amount)) throw new InvalidDataException("Unknown selected weapon currency");
            result[currency] = checked(result.GetValueOrDefault(currency) + amount);
        }
        return result;
    }

    static void Known(PvfCompiledRecord record, params string[] fields)
    {
        if (record.References.Any(r => !fields.Contains(r.Name))) throw new InvalidDataException("Unsupported selected weapon cost field");
    }
    static PvfCompiledRecord[] Children(PvfCompiledTable table, PvfCompiledRecord row, string name)
    {
        return row.References.Where(r=>r.Name==name).SelectMany(r=>r.Records).Select(index =>
        {
            if (index >= (ulong)table.Records.Length || table.Records[(int)index] is not {} child || child.Parent != row.Index || child.Name != name)
                throw new InvalidDataException("Invalid selected weapon table reference");
            return child;
        }).ToArray();
    }
    static PvfCompiledRecord One(IEnumerable<PvfCompiledRecord> rows) =>
        rows.Take(2).ToArray() is [var row] ? row : throw new InvalidDataException("Missing or ambiguous selected weapon rule");
    static uint Number(PvfCompiledCell cell) => cell.Number is double n && n >= 0 && n <= uint.MaxValue && n == Math.Truncate(n)
        ? (uint)n : throw new InvalidDataException("Invalid selected weapon table scalar");
    static uint Scalar(PvfCompiledRecord r) => r.Cells is [var cell] ? Number(cell) : throw new InvalidDataException("Invalid selected weapon key");
    static uint[] Ids(PvfCompiledRecord record)
    {
        var ids = record.Cells.Select(Number).ToArray();
        if (ids.Length == 0 || ids.Contains(0u) || ids.Distinct().Count() != ids.Length) throw new InvalidDataException("Ambiguous selected weapon IDs");
        return ids;
    }
    static Dictionary<uint,long> Pairs(PvfCompiledRecord record)
    {
        if (record.Cells.Length % 2 != 0) throw new InvalidDataException("Incomplete selected weapon price");
        Dictionary<uint,long> result = new();
        for (int i=0; i<record.Cells.Length; i+=2)
        {
            uint id = Number(record.Cells[i]), count = Number(record.Cells[i+1]);
            if (id == 0 || count == 0 || !result.TryAdd(id,count)) throw new InvalidDataException("Invalid selected weapon price");
        }
        return result;
    }
}
