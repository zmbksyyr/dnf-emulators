using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN Diregie Heroes object CTP.
/// It preserves compiled records and cells; it does not infer gameplay, request,
/// reply, transaction, or state semantics from the table.
/// </summary>
public sealed class PvfDiregieHeroesObjectCatalog
{
    public const string ObjectPath = "contents/2025/delezie_of_plague/etc/delezieraid.heroes.object.ctp";
    public const int ExpectedBytes = 32049;
    public const string ExpectedSha256 = "af242ddf7c6a6f9770d2000038e1ae5936111f41ef2b3bea11b29a6f3140b679";
    public const int ExpectedObjectRecords = 18;

    public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);

    public sealed record ObjectRecord(int Record, int Offset, IReadOnlyList<Field> Fields)
    {
        public Field? TryGet(string name) => Fields.SingleOrDefault(field => field.Name == name);

        public int? Index
        {
            get
            {
                PvfCompiledCell? cell = TryGet("[INDEX]")?.Cells.SingleOrDefault();
                if (cell?.Number is not double number || !double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                    return null;
                return checked((int)number);
            }
        }
    }

    public PvfCompiledTable Table { get; }
    public IReadOnlyList<ObjectRecord> Objects { get; }
    public IReadOnlyList<Field> AiFields { get; }
    public string Fingerprint { get; }

    public PvfDiregieHeroesObjectCatalog(Func<string, PvfCompiledTable> compiled)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        Table = compiled(ObjectPath);
        Validate(Table);

        PvfCompiledRecord objectsRoot = Root(Table, "[OBJECTS]");
        PvfCompiledRecord[] objectRecords = Children(Table, objectsRoot.Index, "[OBJECT]");
        if (objectRecords.Length != ExpectedObjectRecords)
            throw Bad("Unexpected current-CN object record count");

        HashSet<int> identities = new HashSet<int>();
        ObjectRecord[] objects = objectRecords.Select(record => new ObjectRecord(
            record.Index,
            record.Offset,
            Array.AsReadOnly(Fields(Table, record.Index))))
            .ToArray();
        foreach (ObjectRecord item in objects)
        {
            if (item.Index is not int index || index <= 0 || !identities.Add(index))
                throw Bad("Invalid or duplicate current-CN object index");
        }
        Objects = Array.AsReadOnly(objects);

        PvfCompiledRecord aisRoot = Root(Table, "[AIS]");
        AiFields = Array.AsReadOnly(Fields(Table, aisRoot.Index));
        if (AiFields.Count != 1 || AiFields[0].Name != "[AI]")
            throw Bad("Unexpected current-CN AI root shape");

        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ObjectPath + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    public bool ContainsIndex(int index) => Objects.Any(item => item.Index == index);

    private static PvfCompiledRecord Root(PvfCompiledTable table, string name)
    {
        PvfCompiledRecord[] roots = table.Records.Where(record => record.Parent == -1 && record.Name == name).ToArray();
        if (roots.Length != 1)
            throw Bad("Missing or ambiguous current-CN root: " + name);
        return roots[0];
    }

    private static PvfCompiledRecord[] Children(PvfCompiledTable table, int parent, string name) => table.Records
        .Where(record => record.Parent == parent && record.Name == name)
        .OrderBy(record => record.Index)
        .ToArray();

    private static Field[] Fields(PvfCompiledTable table, int parent) => table.Records
        .Where(record => record.Parent == parent)
        .OrderBy(record => record.Index)
        .Select(record => new Field(record.Name, Array.AsReadOnly(record.Cells.ToArray()), record.Index, record.Offset))
        .ToArray();

    private static void Validate(PvfCompiledTable table)
    {
        if (!string.Equals(table.Path, ObjectPath, StringComparison.OrdinalIgnoreCase) ||
            table.Bytes != ExpectedBytes ||
            !string.Equals(table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            table.Header.Length != 9 || table.Header[0] != 1 || table.Header[1] != table.Records.Length ||
            table.Records.Length != 316)
            throw Bad("Current-CN path/size/hash/header/record identity mismatch");

        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 || record.Index >= table.Records.Length || !ReferenceEquals(record, table.Records[record.Index]) ||
                record.Parent < -1 || record.Parent >= record.Index || record.Offset < 0 || record.Offset >= table.Bytes)
                throw Bad("Invalid current-CN compiled record ownership");
        }

        if (table.Records.Count(record => record.Parent == -1) != 2)
            throw Bad("Unexpected current-CN root count");
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Diregie Heroes object CTP: " + reason);
}
