using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural projection of the current-CN Bleeding Mine reward-script CTP.
/// Cell names, tags, and references are retained verbatim; this catalog assigns no reward,
/// probability, eligibility, or wire semantics.
/// </summary>
public sealed class PvfBleedingMineRewardScriptCatalog
{
    public const string Path = "contents/2025/bleedingmine/etc/bleedingminerewardscript.ctp";
    public const string ExpectedRawSha256 = "839be5cf4010299f94ee655bf75cfd4c41740a13f83a71c8af44716c7ce642cf";

    public sealed record Source(string Path, string Sha256, int Bytes);
    public sealed record Cell(uint Tag, double? Number, byte? Byte, string? Text, uint? Index, string? OpaqueHex);
    public sealed record Reference(string Name, IReadOnlyList<ulong> Records);
    public sealed record Record(int Index, int Offset, string Name, uint Flags, long Parent, IReadOnlyList<Cell> Cells, IReadOnlyList<Reference> References);

    public Source Table { get; }
    public IReadOnlyList<Record> Records { get; }
    public IReadOnlyList<Reference> Columns { get; }
    public string Fingerprint { get; }

    public PvfBleedingMineRewardScriptCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        PvfCompiledTable table = read(Path);
        Validate(table);
        Table = new Source(table.Path, table.Sha256.ToLowerInvariant(), table.Bytes);
        Records = Array.AsReadOnly(table.Records.Select(Project).ToArray());
        Columns = Array.AsReadOnly(table.Columns.Select(Project).ToArray());
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(table.Path + ":" + table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static Record Project(PvfCompiledRecord record)
    {
        Cell[] cells = record.Cells.Select(cell => new Cell(
            cell.Tag,
            cell.Number,
            cell.Byte,
            cell.Text,
            cell.Index,
            cell.Opaque is null ? null : Convert.ToHexString(cell.Opaque).ToLowerInvariant())).ToArray();
        Reference[] references = record.References.Select(Project).ToArray();
        return new Record(record.Index, record.Offset, record.Name, record.Flags, record.Parent, Array.AsReadOnly(cells), Array.AsReadOnly(references));
    }

    private static Reference Project(PvfCompiledReference reference) => new(reference.Name, Array.AsReadOnly(reference.Records.ToArray()));

    private static void Validate(PvfCompiledTable table)
    {
        if (!string.Equals(table.Path, Path, StringComparison.Ordinal) ||
            table.Bytes != 3066 ||
            !string.Equals(table.Sha256, ExpectedRawSha256, StringComparison.OrdinalIgnoreCase) ||
            table.Records.Length != 21 ||
            table.Columns.Length != 6)
        {
            throw Bad("unowned or changed current-baseline reward-script table");
        }

        for (int index = 0; index < table.Records.Length; index++)
        {
            PvfCompiledRecord record = table.Records[index];
            if (record.Index != index || record.Parent < -1 || record.Parent >= index || record.Offset < 0 || record.Offset >= table.Bytes)
            {
                throw Bad("invalid record ownership or bounds");
            }
        }
    }

    private static InvalidDataException Bad(string message) => new("Invalid current-CN Bleeding Mine reward-script CTP: " + message);
}
