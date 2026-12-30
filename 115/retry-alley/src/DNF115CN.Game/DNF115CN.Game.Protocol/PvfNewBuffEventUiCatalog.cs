using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN New Buff Event UI CTP.
/// Authored cells are retained without assigning event eligibility, effects,
/// reward, request, reply, state, or transport semantics.
/// </summary>
public sealed class PvfNewBuffEventUiCatalog
{
    public const string Path = "live/event/chn/2025/0807_newbuffevent/newbuffeventui.ctp";
    public const int ExpectedBytes = 7705;
    public const string ExpectedSha256 = "68aa4e38d714d8340ff5b47dcbfe159610e2795c0ca4f686c7346849b42df2ab";
    public const int ExpectedRecords = 1;

    public PvfCompiledTable Table { get; }
    public PvfCompiledRecord ItemInfo { get; }
    public string Fingerprint { get; }

    public PvfNewBuffEventUiCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
            Table.Bytes != ExpectedBytes || !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != ExpectedRecords ||
            Table.Records.Length != ExpectedRecords || Table.Records[0].Index != 0 ||
            Table.Records[0].Parent != -1 || Table.Records[0].Name != "[item info]" || Table.Columns.Length != 1)
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");

        ItemInfo = Table.Records[0];
        if (ItemInfo.Cells.Length == 0 || ItemInfo.Cells.Any(cell => cell.Tag is < 1 or > 5))
            throw Bad("Unexpected authored item-info cell shape");
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN New Buff Event UI CTP: " + reason);
}
