using System;
using System.Buffers.Binary;

namespace DNF115CN.Persistence;

public static class InventoryStackCompatibility
{
    public const int ExpirationOffset = 56;
    public const uint LegacyPermanentUntil = 2114380800u;
    public const uint PermanentUntil = 2145916800u;

    // Compare without rewriting either row. A top-up retains the original instance
    // (including its old marker); two different real expiry dates must never merge.
    public static bool SameMetadata(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool ignoreBlueLock = false)
    {
        if (left.Length != 212 || right.Length != 212 ||
            !left[2..6].SequenceEqual(right[2..6]) ||
            !left[10..ExpirationOffset].SequenceEqual(right[10..ExpirationOffset]) ||
            !left[(ExpirationOffset + 4)..96].SequenceEqual(right[(ExpirationOffset + 4)..96]) ||
            (!ignoreBlueLock && left[96] != right[96]) ||
            !left[97..].SequenceEqual(right[97..])) return false;
        uint a = BinaryPrimitives.ReadUInt32LittleEndian(left[ExpirationOffset..]);
        uint b = BinaryPrimitives.ReadUInt32LittleEndian(right[ExpirationOffset..]);
        return a == b || ((a is LegacyPermanentUntil or PermanentUntil) &&
                          (b is LegacyPermanentUntil or PermanentUntil));
    }
}
