using System;
using System.Buffers.Binary;

namespace DNF115CN.Pvf;

/// <summary>
/// Read-only Phase 8 candidate: the 115 opaque hash section appears to use
/// the existing PVF 32-bit XOR stream. Validate independently on real samples
/// before using this mechanism for any archive-writing operation.
/// </summary>
public static class Pvf115HashStreamResearch
{
    private const uint Multiplier = 214013u;
    private const uint MultiplierInverse = 0xB9B33155u;
    public const uint ObservedSeed = 0x5824C072u;

    public static uint RecoverSeed(uint encryptedHeaderWord, uint expectedFileCount)
    {
        uint streamWord = encryptedHeaderWord ^ expectedFileCount;
        uint firstHigh = streamWord & 0xFFFF0000u;
        uint secondHigh = streamWord & 0xFFFFu;
        uint? found = null;
        for (uint low = 0; low < 65536; low++)
        {
            uint state = firstHigh | low;
            uint next = unchecked(Multiplier * state + PvfCipher.DataConstant);
            if (next >> 16 != secondHigh) continue;
            uint previous = unchecked((state - PvfCipher.DataConstant) * MultiplierInverse);
            if (found.HasValue && found.Value != previous)
                throw new InvalidOperationException("Ambiguous first hash-stream word.");
            found = previous;
        }
        return found ?? throw new InvalidOperationException("Cannot recover a PVF stream seed from this header.");
    }

    public static uint RecoverSeed(ReadOnlySpan<byte> opaqueHashSection, uint expectedFileCount)
    {
        if (opaqueHashSection.Length < 4) throw new ArgumentException("Missing hash header.");
        return RecoverSeed(BinaryPrimitives.ReadUInt32LittleEndian(opaqueHashSection), expectedFileCount);
    }

    public static void TransformInPlace(Span<byte> hashSection, uint seed = ObservedSeed)
    {
        PvfCipher.TransformWithSeed(seed, hashSection, PvfCipher.DataConstant);
    }
}
