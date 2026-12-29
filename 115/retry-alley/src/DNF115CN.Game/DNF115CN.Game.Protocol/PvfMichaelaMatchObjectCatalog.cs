using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the current CN Michaela match-object CTP.
/// It preserves authored cells and object/preset references without assigning
/// a wire operation, state transition, or reply meaning.
/// </summary>
public sealed class PvfMichaelaMatchObjectCatalog
{
    public const string Path = "contents/2026/fallensaintmichaela/etc/michaelaraid.match.object.ctp";

    public sealed record Source(string Path, string Sha256, int Bytes);

    public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);

    public sealed record ObjectRecord(int Record, int Offset, int Index, IReadOnlyList<Field> Fields);

    public sealed record Preset(int Record, int Offset, int Index, IReadOnlyList<int> ObjectIndexes);

    public Source Table { get; }

    public IReadOnlyList<ObjectRecord> Objects { get; }

    public IReadOnlyList<Preset> Presets { get; }

    public string Fingerprint { get; }

    public PvfMichaelaMatchObjectCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        PvfCompiledTable table = read(Path);
        ValidateIdentity(table);
        Table = new Source(table.Path, table.Sha256, table.Bytes);

        PvfCompiledRecord objectsRoot = Child(table, -1, "[OBJECTS]");
        PvfCompiledRecord[] objectRecords = Children(table, objectsRoot.Index, "[OBJECT]");
        if (objectRecords.Length == 0)
        {
            throw Bad("Missing Michaela match object records");
        }

        List<ObjectRecord> objects = new List<ObjectRecord>(objectRecords.Length);
        HashSet<int> objectIndexes = new HashSet<int>();
        foreach (PvfCompiledRecord record in objectRecords)
        {
            int index = Positive(Scalar(table, record.Index, "[INDEX]"));
            _ = Text(Child(table, record.Index, "[TYPE]").Cells.Single());
            _ = Text(Child(table, record.Index, "[GRADE]").Cells.Single());
            int dungeon = Positive(Scalar(table, record.Index, "[DUNGEON INDEX]"));
            int[] locations = Child(table, record.Index, "[CREATABLE LOCATION INDEX]").Cells.Select(Integer).ToArray();
            if (locations.Length == 0 || locations.Any(location => location <= 0) || !objectIndexes.Add(index))
            {
                throw Bad("Invalid or duplicate Michaela match object identity/location");
            }
            if (dungeon <= 0)
            {
                throw Bad("Invalid Michaela match object dungeon reference");
            }
            objects.Add(new ObjectRecord(record.Index, record.Offset, index, Array.AsReadOnly(Fields(table, record.Index))));
        }

        PvfCompiledRecord presetsRoot = Child(table, -1, "[OBJECT PRESETS]");
        PvfCompiledRecord[] presetRecords = Children(table, presetsRoot.Index, "[OBJECT PRESET]");
        if (presetRecords.Length == 0)
        {
            throw Bad("Missing Michaela match object presets");
        }
        List<Preset> presets = new List<Preset>(presetRecords.Length);
        HashSet<int> presetIndexes = new HashSet<int>();
        foreach (PvfCompiledRecord record in presetRecords)
        {
            int index = Positive(Scalar(table, record.Index, "[INDEX]"));
            int[] refs = Child(table, record.Index, "[OBJECT INDEX]").Cells.Select(Integer).ToArray();
            if (refs.Length == 0 || refs.Any(reference => !objectIndexes.Contains(reference)) || refs.Distinct().Count() != refs.Length || !presetIndexes.Add(index))
            {
                throw Bad("Invalid Michaela match object preset references");
            }
            presets.Add(new Preset(record.Index, record.Offset, index, Array.AsReadOnly(refs)));
        }

        Objects = Array.AsReadOnly(objects.ToArray());
        Presets = Array.AsReadOnly(presets.ToArray());
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(table.Path + ":" + table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static Field[] Fields(PvfCompiledTable table, int parent)
    {
        return table.Records.Where(record => record.Parent == parent).OrderBy(record => record.Index)
            .Select(record => new Field(record.Name, Array.AsReadOnly(record.Cells.ToArray()), record.Index, record.Offset)).ToArray();
    }

    private static PvfCompiledRecord[] Children(PvfCompiledTable table, int parent, string name)
    {
        return table.Records.Where(record => record.Parent == parent && record.Name == name).OrderBy(record => record.Index).ToArray();
    }

    private static PvfCompiledRecord Child(PvfCompiledTable table, int parent, string name)
    {
        PvfCompiledRecord[] matches = Children(table, parent, name);
        if (matches.Length != 1)
        {
            throw Bad("Missing or ambiguous Michaela match field " + name);
        }
        return matches[0];
    }

    private static int Scalar(PvfCompiledTable table, int parent, string name)
    {
        PvfCompiledCell[] cells = Child(table, parent, name).Cells;
        if (cells.Length != 1)
        {
            throw Bad("Expected scalar Michaela match field " + name);
        }
        return Integer(cells[0]);
    }

    private static int Integer(PvfCompiledCell cell)
    {
        if (cell.Number is double number && double.IsFinite(number) && number == Math.Truncate(number) && number >= int.MinValue && number <= int.MaxValue)
        {
            return checked((int)number);
        }
        throw Bad("Expected exact Michaela match integer");
    }

    private static string Text(PvfCompiledCell cell)
    {
        if (!string.IsNullOrWhiteSpace(cell.Text))
        {
            return cell.Text;
        }
        throw Bad("Expected Michaela match text cell");
    }

    private static int Positive(int value)
    {
        return value > 0 ? value : throw Bad("Expected positive Michaela match identity");
    }

    private static void ValidateIdentity(PvfCompiledTable table)
    {
        if (table.Path != Path || table.Bytes < 36 || table.Records.Length == 0 || table.Sha256.Length != 64 || table.Sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw Bad("Unowned Michaela match compiled-table identity");
        }
        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 || record.Index >= table.Records.Length || !ReferenceEquals(record, table.Records[record.Index]) || record.Parent < -1 || record.Parent >= record.Index || record.Offset < 0 || record.Offset >= table.Bytes)
            {
                throw Bad("Invalid Michaela match record ownership");
            }
            foreach (PvfCompiledReference reference in record.References)
            {
                if (reference.Records.Any(index => index >= (ulong)table.Records.Length || table.Records[index].Parent != record.Index || table.Records[index].Name != reference.Name))
                {
                    throw Bad("Michaela match CTP reference crosses owner");
                }
            }
        }
    }

    private static InvalidDataException Bad(string message) => new InvalidDataException(message);
}
