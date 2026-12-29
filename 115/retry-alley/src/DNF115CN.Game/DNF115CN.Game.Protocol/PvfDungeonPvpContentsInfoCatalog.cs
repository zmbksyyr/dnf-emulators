using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only current-CN token catalog for the exact Road of Domination dungeon-PvP ETC.
/// Retains authored PVF tokens without assigning gameplay, request, reply, or state semantics.
/// </summary>
public sealed class PvfDungeonPvpContentsInfoCatalog
{
    public const int InventoryIndex = 5616396;
    public const string Path = "contents/2026/roadofdomination/etc/dungeonpvpcontentsinfo.etc";
    public const string ExpectedPvfFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public const int ExpectedBytes = 17520;
    public const string ExpectedSha256 = "ea1768a88944ca0ae688b6628470606f4e9ab2faa04767df67ce188fd8b725cc";
    public const int ExpectedTokenCount = 3504;

    private static readonly IReadOnlyDictionary<byte, int> ExpectedTokenKinds = new Dictionary<byte, int>
    {
        [0] = 1139,
        [2] = 1,
        [3] = 1686,
        [6] = 363,
        [8] = 315
    };

    public string Fingerprint { get; }
    public int RawBytes { get; }
    public string RawSha256 { get; }
    public IReadOnlyList<PvfToken> Tokens { get; }

    public int TokenCount => Tokens.Count;

    public PvfDungeonPvpContentsInfoCatalog(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Fingerprint = source.Fingerprint;
        if (!string.Equals(Fingerprint, ExpectedPvfFingerprint, StringComparison.OrdinalIgnoreCase))
            throw Bad($"PVF fingerprint mismatch: {Fingerprint}");

        byte[] raw = source.ReadRaw(Path);
        RawBytes = raw.Length;
        RawSha256 = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        if (RawBytes != ExpectedBytes || !string.Equals(RawSha256, ExpectedSha256, StringComparison.Ordinal))
            throw Bad($"raw path/size/hash mismatch: bytes={RawBytes} sha256={RawSha256}");

        PvfToken[] tokens = source.Read(Path).ToArray();
        if (tokens.Length != ExpectedTokenCount)
            throw Bad($"token count mismatch: {tokens.Length}");
        Dictionary<byte, int> kinds = tokens.GroupBy(token => token.Kind).ToDictionary(group => group.Key, group => group.Count());
        if (kinds.Count != ExpectedTokenKinds.Count || ExpectedTokenKinds.Any(pair => !kinds.TryGetValue(pair.Key, out int count) || count != pair.Value))
            throw Bad("token-kind distribution mismatch");
        Tokens = Array.AsReadOnly(tokens);
    }

    private static InvalidDataException Bad(string reason) => new InvalidDataException("CN dungeon-PvP ETC: " + reason);
}
