using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only catalog for the exact current-CN Delezie raid system-notice CTP.
/// Keeps authored records intact; it does not assign trigger, wire, reply, or state semantics.
/// </summary>
public sealed class PvfDelezieRaidSystemNoticeCatalog
{
    public const string Path = "contents/2025/delezie_of_plague/etc/delezieraidsystemnotice.ctp";
    public const string ExpectedSha256 = "acbd3d95b9417c074dfbbc3d6ad8245c561d9954852c48447bc2bdacd897673e";
    public const int ExpectedBytes = 96813;
    public const int ExpectedRecords = 1012;
    public const int ExpectedNoticeCount = 99;

    public PvfCompiledTable Table { get; }
    public IReadOnlyList<PvfCompiledRecord> Notices { get; }
    public string Fingerprint { get; }

    public PvfDelezieRaidSystemNoticeCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        Validate(Table);

        PvfCompiledRecord[] notices = Table.Records
            .Where(record => record.Parent == -1)
            .OrderBy(record => record.Index)
            .ToArray();

        if (notices.Length != ExpectedNoticeCount || notices.Any(record => record.Name != "[NOTICE]"))
            throw Bad("Unexpected Delezie system-notice root layout");

        Notices = Array.AsReadOnly(notices);
        Fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Table.Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static void Validate(PvfCompiledTable table)
    {
        if (!string.Equals(table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
            table.Bytes != ExpectedBytes ||
            !string.Equals(table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            table.Header.Length != 9 ||
            table.Header[0] != 1 ||
            table.Header[1] != ExpectedRecords ||
            table.Records.Length != ExpectedRecords ||
            table.Columns.Length != 1 ||
            table.Columns[0].Name != "[NOTICE]" ||
            table.Columns[0].Records.Length != ExpectedNoticeCount)
            throw Bad("Unowned or changed current-CN Delezie system-notice table");

        foreach (PvfCompiledRecord record in table.Records)
        {
            if (record.Index < 0 ||
                record.Index >= table.Records.Length ||
                !ReferenceEquals(record, table.Records[record.Index]) ||
                record.Parent < -1 ||
                record.Parent >= record.Index ||
                record.Offset < 0 ||
                record.Offset >= table.Bytes)
                throw Bad("Invalid Delezie system-notice record ownership");
        }
    }

    private static InvalidDataException Bad(string message) => new InvalidDataException(message);
}