using System;
using System.Buffers.Binary;

namespace DNF115CN.Pvf;

/// <summary>
/// Phase 8 research: independently observed 4-byte hash-section header.
/// Does not recover, generate, or validate the following 12-byte records.
/// Never use this by itself to claim a playable production PVF.
/// </summary>
public static class Pvf115HashIndexResearchHeader
{
    public const uint FileCountXorMask = 0xFC2CD7D8u;
    public const int HeaderBytes = 4;
    public const int ObservedRecordBytes = 12;

    public static uint EncodeFileCount(uint fileCount) => fileCount ^ FileCountXorMask;

    public static uint DecodeFileCount(ReadOnlySpan<byte> hashSection)
    {
        if (hashSection.Length < HeaderBytes)
            throw new ArgumentException("Hash section is missing its four-byte header.", nameof(hashSection));
        return BinaryPrimitives.ReadUInt32LittleEndian(hashSection) ^ FileCountXorMask;
    }

    public static void WriteFileCount(Span<byte> hashSection, uint fileCount)
    {
        if (hashSection.Length < HeaderBytes)
            throw new ArgumentException("Hash section is missing its four-byte header.", nameof(hashSection));
        BinaryPrimitives.WriteUInt32LittleEndian(hashSection, EncodeFileCount(fileCount));
    }

    public static int ObservedRecordCount(ReadOnlySpan<byte> hashSection)
    {
        if (hashSection.Length < HeaderBytes ||
            (hashSection.Length - HeaderBytes) % ObservedRecordBytes != 0)
            throw new ArgumentException("Hash section does not match observed 4+12*N shape.", nameof(hashSection));
        return (hashSection.Length - HeaderBytes) / ObservedRecordBytes;
    }

    // Deliberately no full-index Rebuild() or production-ready flag:
    // record encoding, ordering and client validation are not yet recovered.
}
