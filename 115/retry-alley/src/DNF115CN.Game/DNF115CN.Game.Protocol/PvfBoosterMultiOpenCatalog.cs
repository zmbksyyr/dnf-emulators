using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored per-item batch-opening limits from the current client CTP.</summary>
public sealed class PvfBoosterMultiOpenCatalog
{
    public const string Path = "etc/boostermultiopen.ctp";

    public uint DefaultMaximum { get; }
    public uint ExpandedMaximum { get; }
    public IReadOnlySet<uint> ExpandedItems { get; }
    public string Fingerprint { get; }

    public PvfBoosterMultiOpenCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        PvfCompiledTable table = read(Path);
        if (!string.Equals(table.Path, Path, StringComparison.OrdinalIgnoreCase))
            throw Bad("Unexpected source path");
        PvfCompiledRecord[] roots = table.Records.Where(r => r.Parent == -1).ToArray();
        if (roots.Length != 2 || table.Records.Length != 4 || table.Records.Select(r => r.Index).Distinct().Count() != 4)
            throw Bad("Unexpected record shape");
        PvfCompiledRecord root = One(roots, "[expand max open]");
        PvfCompiledRecord standard = One(roots, "[default max use count]");
        PvfCompiledRecord[] children = table.Records.Where(r => r.Parent == root.Index).ToArray();
        if (children.Length != 2 || root.Cells.Length != 0)
            throw Bad("Unexpected expanded-limit shape");
        PvfCompiledRecord expanded = One(children, "[count]");
        PvfCompiledRecord items = One(children, "[items]");
        DefaultMaximum = Scalar(standard);
        ExpandedMaximum = Scalar(expanded);
        if (ExpandedMaximum < DefaultMaximum || items.Cells.Length == 0)
            throw Bad("Invalid expanded opening limit");
        uint[] ids = items.Cells.Select(Integer).ToArray();
        if (ids.Any(id => id == uint.MaxValue) || ids.Distinct().Count() != ids.Length)
            throw Bad("Invalid or duplicate expanded item");
        ExpandedItems = new ReadOnlySet<uint>(ids.ToHashSet());
        Fingerprint = table.Sha256;
    }

    public uint Maximum(uint item)
    {
        if (item is 0 or uint.MaxValue) throw new ArgumentOutOfRangeException(nameof(item));
        return ExpandedItems.Contains(item) ? ExpandedMaximum : DefaultMaximum;
    }

    public void Validate(uint item, uint amount)
    {
        if (amount == 0 || amount > Maximum(item))
            throw Bad("Requested opening count exceeds the current item limit");
    }

    private static PvfCompiledRecord One(PvfCompiledRecord[] records, string name)
    {
        PvfCompiledRecord[] matches = records.Where(r => r.Name == name).ToArray();
        if (matches.Length != 1) throw Bad("Missing or duplicate " + name);
        return matches[0];
    }

    private static uint Scalar(PvfCompiledRecord record)
    {
        if (record.Cells.Length != 1) throw Bad("Invalid scalar " + record.Name);
        return Integer(record.Cells[0]);
    }

    private static uint Integer(PvfCompiledCell cell)
    {
        if (cell.Tag is not (4 or 5) || cell.Number is not double value ||
            !double.IsFinite(value) || value < 1 || value > uint.MaxValue || value != Math.Truncate(value))
            throw Bad("Invalid positive integer");
        return checked((uint)value);
    }

    private static InvalidDataException Bad(string message) => new("Booster batch limits: " + message);
}
