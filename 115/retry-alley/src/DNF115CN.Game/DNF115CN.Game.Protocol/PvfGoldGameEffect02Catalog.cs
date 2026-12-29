using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only structural catalog for the exact current-CN gold-game effect/02 CTP.</summary>
public sealed class PvfGoldGameEffect02Catalog
{
    public const string Path = "contents/2026/goldgamesystem/effect/02/00_effect.ctp";
    public const int ExpectedBytes = 810;
    public const string ExpectedSha256 = "c9334f674e1b4926561c633cffd1285a7cbf009adb092132ae23a8268f53852c";

    public PvfCompiledTable Table { get; }
    public PvfCompiledRecord Chance { get; }
    public PvfCompiledRecord Effect { get; }
    public PvfCompiledRecord Explain { get; }
    public PvfCompiledRecord Title { get; }
    public PvfCompiledRecord[] EffectChildren { get; }
    public string Fingerprint { get; }

    public PvfGoldGameEffect02Catalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        Table = read(Path);
        if (!string.Equals(Table.Path, Path, StringComparison.OrdinalIgnoreCase) || Table.Bytes != ExpectedBytes ||
            !string.Equals(Table.Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            Table.Header.Length != 9 || Table.Header[0] != 1 || Table.Header[1] != Table.Records.Length || Table.Records.Length != 7 ||
            Table.Columns.Length != 4 || Table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
            throw Bad("Current-CN path/size/hash/header/record shape mismatch");
        Chance = Root("[chance]"); Effect = Root("[effect]"); Explain = Root("[explain]"); Title = Root("[title]");
        if (Chance.Cells.Length != 2 || Effect.Cells.Length != 0 || Explain.Cells.Length != 1 || Title.Cells.Length != 1 ||
            Explain.Cells[0].Tag != 2 || Title.Cells[0].Tag != 2)
            throw Bad("Root cell shape mismatch");
        string[] names = { "[prob]", "[point]", "[reroll]" };
        if (Effect.References.Length != names.Length || names.Except(Effect.References.Select(r => r.Name), StringComparer.Ordinal).Any())
            throw Bad("Effect reference set mismatch");
        EffectChildren = names.Select(name =>
        {
            PvfCompiledReference reference = Effect.References.Single(r => r.Name == name);
            if (reference.Records.Length != 1) throw Bad("Effect reference cardinality mismatch");
            PvfCompiledRecord child = Table.Records[checked((int)reference.Records[0])];
            if (child.Parent != Effect.Index || child.Name != name) throw Bad("Effect reference ownership mismatch");
            return child;
        }).ToArray();
        Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path + ":" + Table.Sha256.ToLowerInvariant()))).ToLowerInvariant();
    }

    private PvfCompiledRecord Root(string name) => Table.Records.SingleOrDefault(r => r.Parent == -1 && r.Name == name) ?? throw Bad("Missing root: " + name);
    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN gold-game effect/02 CTP: " + reason);
}
