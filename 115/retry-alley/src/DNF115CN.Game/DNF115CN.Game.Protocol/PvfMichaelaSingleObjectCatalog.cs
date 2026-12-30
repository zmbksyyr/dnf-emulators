using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only structural catalog for the exact current-CN Michaela single-object CTP.</summary>
public sealed class PvfMichaelaSingleObjectCatalog
{
    public const string Path = "contents/2026/fallensaintmichaela/etc/michaelaraid.single.object.ctp";
    public const int ExpectedBytes = 7232;
    public const string ExpectedSha256 = "166d1db4953d681311298d6da8a15e5f38a11b0d91597f33e173a7d2872c05b4";
    public const int ExpectedRecords = 73;
    public const int ExpectedObjects = 4;

    public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);
    public sealed record ObjectRecord(int Record, int Offset, IReadOnlyList<Field> Fields)
    {
        public Field? TryGet(string name) => Fields.SingleOrDefault(field => field.Name == name);
        public int? Index => TryGet("[INDEX]")?.Cells.SingleOrDefault()?.Number is double n && double.IsFinite(n) && n == Math.Truncate(n) ? checked((int)n) : null;
    }

    public PvfCompiledTable Table { get; }
    public ObjectRecord[] Objects { get; }
    public string Fingerprint { get; }

    public PvfMichaelaSingleObjectCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
            !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) || Table.Header.Length != 9 ||
            Table.Header[0] != 1 || Table.Header[1] != ExpectedRecords || Table.Records.Length != ExpectedRecords ||
            Table.Columns.Length != 1 || Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");
        PvfCompiledRecord root = Table.Records.SingleOrDefault(r => r.Parent == -1 && r.Name == "[OBJECTS]") ?? throw Bad("Missing OBJECTS root");
        PvfCompiledRecord[] rows = Table.Records.Where(r => r.Parent == root.Index && r.Name == "[OBJECT]").OrderBy(r => r.Index).ToArray();
        if (rows.Length != ExpectedObjects) throw Bad("Unexpected object count");
        Objects = rows.Select(r => new ObjectRecord(r.Index, r.Offset, Table.Records.Where(c => c.Parent == r.Index).OrderBy(c => c.Index).Select(c => new Field(c.Name, Array.AsReadOnly(c.Cells.ToArray()), c.Index, c.Offset)).ToArray())).ToArray();
        if (Objects.Select(o => o.Index).Distinct().Count() != Objects.Length || Objects.Any(o => o.Index is null)) throw Bad("Invalid object identity");
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }
    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Michaela single-object CTP: " + reason);
}
