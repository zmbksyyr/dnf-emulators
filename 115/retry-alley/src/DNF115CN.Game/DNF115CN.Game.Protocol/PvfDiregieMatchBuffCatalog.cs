using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN Diregie match-buff CTP.
/// Authored cells are retained without assigning gameplay, stacking, eligibility,
/// request, reply, state, or transaction semantics.
/// </summary>
public sealed class PvfDiregieMatchBuffCatalog
{
    public const string Path = "contents/2025/delezie_of_plague/etc/delezieraid.match.buff.ctp";
    public const int ExpectedBytes = 4715;
    public const string ExpectedSha256 = "1447243caa4cbdc372f08d3487140dab71a88f3280551cfec1f9dc29d59ecdbb";
    public const int ExpectedBuffCount = 5;

    public PvfCompiledTable Table { get; }
    public PvfCompiledRecord Root { get; }
    public PvfCompiledRecord[] BuffInfo { get; }
    public string Fingerprint { get; }

    public PvfDiregieMatchBuffCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
            Table.Bytes != ExpectedBytes ||
            !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != Table.Records.Length ||
            Table.Records.Length != 42 || Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");

        PvfCompiledRecord[] roots = Table.Records.Where(r => r.Parent == -1 && r.Name == "[RAID BUFF]").ToArray();
        if (roots.Length != 1 || Table.Records.Count(r => r.Parent == -1) != 1)
            throw Bad("Expected one authored RAID BUFF root");
        Root = roots[0];
        PvfCompiledRecord[] rows = Table.Records.Where(r => r.Parent == Root.Index && r.Name == "[BUFF INFO]").OrderBy(r => r.Index).ToArray();
        if (rows.Length != ExpectedBuffCount || rows.Select(r => r.Index).Distinct().Count() != rows.Length ||
            Root.References.Length != 1 || Root.References[0].Name != "[BUFF INFO]" ||
            !Root.References[0].Records.Select(i => checked((int)i)).SequenceEqual(rows.Select(r => r.Index)))
            throw Bad("Unexpected current-CN BUFF INFO rows");
        BuffInfo = rows;
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN Delezie match-buff CTP: " + reason);
}
