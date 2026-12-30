using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN world-minimap warp-point CTP.
/// The table is retained as authored records; no navigation, button, request, reply,
/// state, or transport semantics are inferred.
/// </summary>
public sealed class PvfWorldMinimapWarpPointCatalog
{
    public const string Path = "etc/worldminimapwarppoint.ctp";
    public const int ExpectedBytes = 96803;
    public const string ExpectedSha256 = "5de30e05638c8e5e6dd17dbe10c0a10cba6aa1ed4e3d32b881072459205d09f3";
    public const int ExpectedRecords = 962;
    public const int ExpectedColumns = 3;

    public PvfCompiledTable Table { get; }
    public PvfCompiledRecord[] Roots { get; }
    public string Fingerprint { get; }

    public PvfWorldMinimapWarpPointCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) ||
            Table.Bytes != ExpectedBytes || !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != ExpectedRecords ||
            Table.Records.Length != ExpectedRecords || Table.Columns.Length != ExpectedColumns ||
            Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");

        PvfCompiledRecord[] roots = Table.Records.Where(record => record.Parent == -1).OrderBy(record => record.Index).ToArray();
        string[] expected = { "[custom image list]", "[button list]", "[button list]", "[button list]" };
        if (roots.Length < expected.Length || !expected.SequenceEqual(roots.Take(expected.Length).Select(root => root.Name)))
            throw Bad("Unexpected current-CN root layout");
        Roots = roots;
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN world-minimap warp-point CTP: " + reason);
}
