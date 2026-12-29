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
/// Read-only catalog for the current CN Diregie hard object table.
///
/// The table is configuration input only: this type deliberately does not
/// assign an opcode, reply, or gameplay transaction to any field.
/// </summary>
public sealed class PvfDiregieObjectCatalog
{
    public const string ObjectPath = "contents/2025/delezie_of_plague/etc/delezieraid.hard.object.ctp";

    public sealed record Source(string Path, string Sha256, int Bytes);

    public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);

    public sealed record ObjectRecord(int Record, int Offset, IReadOnlyList<Field> Fields)
    {
        public Field? TryGet(string name)
        {
            return Fields.SingleOrDefault(field => field.Name == name);
        }

        public int? Index
        {
            get
            {
                Field? indexField = TryGet("[INDEX]");
                PvfCompiledCell? cell = indexField?.Cells.SingleOrDefault();
                if (cell?.Number is not double number || !double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                {
                    return null;
                }
                return checked((int)number);
            }
        }
    }

    public Source Table { get; }

    public IReadOnlyList<ObjectRecord> Objects { get; }

    public IReadOnlyList<Field> AiFields { get; }

    public string Fingerprint { get; }

    public PvfDiregieObjectCatalog(Func<string, PvfCompiledTable> compiled)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        PvfCompiledTable table = compiled(ObjectPath);
        Validate(table);
        Table = new Source(table.Path, table.Sha256, table.Bytes);

        PvfCompiledRecord objectsRoot = table.Records.Single(record => record.Parent == -1 && record.Name == "[OBJECTS]");
        PvfCompiledRecord[] objectRecords = table.Records
            .Where(record => record.Parent == objectsRoot.Index && record.Name == "[OBJECT]")
            .OrderBy(record => record.Index)
            .ToArray();
        if (objectRecords.Length == 0)
        {
            throw Bad("Missing Diregie hard object records");
        }

        List<ObjectRecord> objects = new List<ObjectRecord>(objectRecords.Length);
        HashSet<int> identities = new HashSet<int>();
        foreach (PvfCompiledRecord record in objectRecords)
        {
            Field[] fields = Fields(table, record.Index);
            ObjectRecord item = new ObjectRecord(record.Index, record.Offset, Array.AsReadOnly(fields));
            if (item.Index is not int index || index <= 0 || !identities.Add(index))
            {
                throw Bad("Invalid or duplicate Diregie hard object index");
            }
            objects.Add(item);
        }

        Objects = Array.AsReadOnly(objects.ToArray());
        PvfCompiledRecord aisRoot = table.Records.Single(record => record.Parent == -1 && record.Name == "[AIS]");
        AiFields = Array.AsReadOnly(Fields(table, aisRoot.Index));
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(table.Path + ":" + table.Sha256))).ToLowerInvariant();
    }

    public bool ContainsIndex(int index)
    {
        return Objects.Any(item => item.Index == index);
    }

    private static Field[] Fields(PvfCompiledTable table, int parent)
    {
        return table.Records
            .Where(record => record.Parent == parent)
            .OrderBy(record => record.Index)
            .Select(record => new Field(record.Name, Array.AsReadOnly(record.Cells.ToArray()), record.Index, record.Offset))
            .ToArray();
    }

    private static void Validate(PvfCompiledTable table)
    {
        if (table.Path != ObjectPath || table.Bytes <= 0 || table.Sha256.Length != 64 || table.Sha256.Any(character => !Uri.IsHexDigit(character)) || table.Records.Length == 0)
        {
            throw Bad("Unowned Diregie hard object compiled-table identity");
        }
        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 || record.Index >= table.Records.Length || !ReferenceEquals(record, table.Records[record.Index]) || record.Parent < -1 || record.Parent >= record.Index || record.Offset < 0 || record.Offset >= table.Bytes)
            {
                throw Bad("Invalid Diregie hard object record ownership");
            }
        }
    }

    private static InvalidDataException Bad(string message)
    {
        return new InvalidDataException(message);
    }
}
