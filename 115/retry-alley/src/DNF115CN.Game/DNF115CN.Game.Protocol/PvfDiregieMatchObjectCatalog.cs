using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN Diregie match-object CTP.
/// It preserves the authored compiled table and its root/child shape only; no
/// object behavior, client action, wire, reply, or state semantics are inferred.
/// </summary>
public sealed class PvfDiregieMatchObjectCatalog
{
    public const string Path = "contents/2025/delezie_of_plague/etc/delezieraid.match.object.ctp";
    public const int ExpectedBytes = 19094;
    public const string ExpectedSha256 = "1a169ea5b4648130fd15b3de37eaaf94be9e89ec799ca0cad1508d9f3fd51b75";
    public const int ExpectedRecords = 188;

    public sealed record RootShape(string Name, int Record, IReadOnlyList<PvfCompiledRecord> Children);

    public PvfCompiledTable Table { get; }
    public IReadOnlyList<RootShape> Roots { get; }
    public IReadOnlyList<PvfCompiledRecord> ObjectEntries { get; }
    public IReadOnlyList<PvfCompiledRecord> PresetEntries { get; }
    public IReadOnlyList<PvfCompiledRecord> ComboEntries { get; }
    public IReadOnlyList<PvfCompiledRecord> AiEntries { get; }
    public string Fingerprint { get; }

    public PvfDiregieMatchObjectCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        Validate(Table);

        PvfCompiledRecord objects = Root(Table, "[OBJECTS]");
        PvfCompiledRecord presets = Root(Table, "[OBJECT PRESETS]");
        PvfCompiledRecord combos = Root(Table, "[OBJECT COMBOS]");
        PvfCompiledRecord ais = Root(Table, "[AIS]");

        ObjectEntries = Array.AsReadOnly(Children(Table, objects.Index).ToArray());
        PresetEntries = Array.AsReadOnly(Children(Table, presets.Index).ToArray());
        ComboEntries = Array.AsReadOnly(Children(Table, combos.Index).ToArray());
        AiEntries = Array.AsReadOnly(Children(Table, ais.Index).ToArray());
        if (ObjectEntries.Count != 9 || ObjectEntries.Any(record => record.Name != "[OBJECT]") ||
            PresetEntries.Count != 4 || PresetEntries.Any(record => record.Name != "[OBJECT PRESET]") ||
            ComboEntries.Count != 0 || AiEntries.Count != 1 || AiEntries[0].Name != "[AI]")
            throw Bad("Unexpected current-CN root/child shape");

        Roots = Array.AsReadOnly(new[]
        {
            new RootShape(objects.Name, objects.Index, ObjectEntries),
            new RootShape(presets.Name, presets.Index, PresetEntries),
            new RootShape(combos.Name, combos.Index, ComboEntries),
            new RootShape(ais.Name, ais.Index, AiEntries)
        });
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static PvfCompiledRecord Root(PvfCompiledTable table, string name)
    {
        PvfCompiledRecord[] roots = table.Records.Where(record => record.Parent == -1 && record.Name == name).ToArray();
        return roots.Length == 1 ? roots[0] : throw Bad("Missing or ambiguous current-CN root: " + name);
    }

    private static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable table, int parent) => table.Records
        .Where(record => record.Parent == parent)
        .OrderBy(record => record.Index);

    private static void Validate(PvfCompiledTable table)
    {
        if (!string.Equals(table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
            table.Bytes != ExpectedBytes ||
            !string.Equals(table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            table.Header.Length != 9 || table.Header[0] != 1 || table.Header[1] != ExpectedRecords ||
            table.Records.Length != ExpectedRecords || table.Records.Count(record => record.Parent == -1) != 4)
            throw Bad("Current-CN path/size/hash/header/record identity mismatch");

        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 || record.Index >= table.Records.Length || !ReferenceEquals(record, table.Records[record.Index]) ||
                record.Parent < -1 || record.Parent >= record.Index || record.Offset < 0 || record.Offset >= table.Bytes)
                throw Bad("Invalid current-CN compiled record ownership");
        }
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Diregie match-object CTP: " + reason);
}
