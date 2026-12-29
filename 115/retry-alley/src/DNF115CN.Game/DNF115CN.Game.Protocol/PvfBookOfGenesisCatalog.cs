using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only structural catalog for the exact current-CN Book of Genesis ETC.
/// Authored tokens are retained without assigning gameplay, protocol, reply,
/// persistence, transaction, or feature-owner semantics.
/// </summary>
public sealed class PvfBookOfGenesisCatalog
{
    public const int InventoryIndex = 5615952;
    public const string Path = "contents/2021/bookofgenesis/etc/book_of_genesis.etc";
    public const string ExpectedPvfFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public const int ExpectedBytes = 41740;
    public const string ExpectedSha256 = "93a500360e6d47e7c5194fce58ace91223ff7bf047f412de381ed5d946a8066c";
    public const int ExpectedTokenCount = 8348;

    private static readonly IReadOnlyDictionary<byte, int> ExpectedTokenKinds = new Dictionary<byte, int>
    {
        [0] = 4656,
        [2] = 4,
        [3] = 2811,
        [6] = 413,
        [8] = 464
    };

    public string PvfFingerprint { get; }
    public int RawBytes { get; }
    public string RawSha256 { get; }
    public IReadOnlyList<PvfToken> Tokens { get; }
    public int TokenCount => Tokens.Count;

    public PvfBookOfGenesisCatalog(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        PvfFingerprint = source.Fingerprint;
        if (!string.Equals(PvfFingerprint, ExpectedPvfFingerprint, StringComparison.OrdinalIgnoreCase))
            throw Bad($"PVF fingerprint mismatch: {PvfFingerprint}");

        byte[] raw = source.ReadRaw(Path);
        RawBytes = raw.Length;
        RawSha256 = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        if (RawBytes != ExpectedBytes || !string.Equals(RawSha256, ExpectedSha256, StringComparison.Ordinal))
            throw Bad($"raw path/size/hash mismatch: bytes={RawBytes} sha256={RawSha256}");

        PvfToken[] tokens = source.Read(Path).ToArray();
        if (tokens.Length != ExpectedTokenCount)
            throw Bad($"token count mismatch: {tokens.Length}");

        Dictionary<byte, int> kinds = tokens.GroupBy(token => token.Kind)
            .ToDictionary(group => group.Key, group => group.Count());
        if (kinds.Count != ExpectedTokenKinds.Count ||
            ExpectedTokenKinds.Any(pair => !kinds.TryGetValue(pair.Key, out int count) || count != pair.Value))
            throw Bad("token-kind distribution mismatch");

        Tokens = Array.AsReadOnly(tokens);
    }

    private static InvalidDataException Bad(string reason)
        => new InvalidDataException("CN Book of Genesis ETC: " + reason);
}
