using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only structural catalog for the exact current-CN Delezie single-object CTP.</summary>
public sealed class PvfDelezieSingleObjectCatalog
{
    public const string Path = "contents/2025/delezie_of_plague/etc/delezieraid.single.object.ctp";
    public const int ExpectedBytes = 15899;
    public const string ExpectedSha256 = "6766d10ceead66c10fcbdab09f4f0d9ff1110b244209a7aa42e78935efc6a068";
    public const int ExpectedRecords = 155;
    public const int ExpectedObjects = 7;

    public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);
    public sealed record ObjectRecord(int Record, int Offset, IReadOnlyList<Field> Fields)
    {
        public Field? TryGet(string name) => Fields.SingleOrDefault(field => field.Name == name);
        public int? Index => TryGet("[INDEX]")?.Cells.SingleOrDefault()?.Number is double n && double.IsFinite(n) && n == Math.Truncate(n) ? checked((int)n) : null;
    }

    public sealed record Preset(int Record, int Offset, int Index, IReadOnlyList<int> ObjectIndexes);

    public PvfCompiledTable Table { get; }
    public ObjectRecord[] Objects { get; }
    public Preset[] Presets { get; }
    public string Fingerprint { get; }

    public PvfDelezieSingleObjectCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
            !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) || Table.Header.Length != 9 ||
            Table.Header[0] != 1 || Table.Header[1] != ExpectedRecords || Table.Records.Length != ExpectedRecords ||
            Table.Columns.Length != 4 || Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");

        PvfCompiledRecord root = Table.Records.SingleOrDefault(r => r.Parent == -1 && r.Name == "[OBJECTS]") ?? throw Bad("Missing OBJECTS root");
        PvfCompiledRecord[] rows = Table.Records.Where(r => r.Parent == root.Index && r.Name == "[OBJECT]").OrderBy(r => r.Index).ToArray();
        if (rows.Length != ExpectedObjects) throw Bad("Unexpected object count");
        Objects = rows.Select(r => new ObjectRecord(r.Index, r.Offset, Table.Records.Where(c => c.Parent == r.Index).OrderBy(c => c.Index).Select(c => new Field(c.Name, Array.AsReadOnly(c.Cells.ToArray()), c.Index, c.Offset)).ToArray())).ToArray();
        if (Objects.Select(o => o.Index).Distinct().Count() != Objects.Length || Objects.Any(o => o.Index is null)) throw Bad("Invalid object identity");

        PvfCompiledRecord presetRoot = Table.Records.SingleOrDefault(r => r.Parent == -1 && r.Name == "[OBJECT PRESETS]") ?? throw Bad("Missing OBJECT PRESETS root");
        PvfCompiledRecord[] presetRows = Table.Records.Where(r => r.Parent == presetRoot.Index && r.Name == "[OBJECT PRESET]").OrderBy(r => r.Index).ToArray();
        if (presetRows.Length == 0) throw Bad("Missing object presets");
        HashSet<int> objectIndexes = Objects.Select(o => o.Index!.Value).ToHashSet();
        Presets = presetRows.Select(r =>
        {
            PvfCompiledRecord index = Table.Records.SingleOrDefault(c => c.Parent == r.Index && c.Name == "[INDEX]") ?? throw Bad("Missing preset index");
            int presetIndex = Integer(index.Cells.Single());
            PvfCompiledRecord refs = Table.Records.SingleOrDefault(c => c.Parent == r.Index && c.Name == "[OBJECT INDEX]") ?? throw Bad("Missing preset object indexes");
            int[] values = refs.Cells.Select(Integer).ToArray();
            if (values.Length == 0 || values.Any(v => !objectIndexes.Contains(v)) || values.Distinct().Count() != values.Length) throw Bad("Invalid preset object indexes");
            return new Preset(r.Index, r.Offset, presetIndex, Array.AsReadOnly(values));
        }).ToArray();
        if (Presets.Select(p => p.Index).Distinct().Count() != Presets.Length) throw Bad("Duplicate preset index");
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static int Integer(PvfCompiledCell cell)
    {
        if (cell.Number is double n && double.IsFinite(n) && n == Math.Truncate(n) && n >= int.MinValue && n <= int.MaxValue) return checked((int)n);
        throw Bad("Expected exact integer cell");
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Delezie single-object CTP: " + reason);
}
