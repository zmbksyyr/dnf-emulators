#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record DelezieWeaponMaterialExchangeRequest(uint RawWord0, uint RawWord1, uint RawWord2, byte[] RawLogicalBody);
/// <summary>Current-baseline C2363 packed 12-byte request with raw fields.</summary>
public static class DelezieWeaponMaterialExchangeCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2363
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 12;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out DelezieWeaponMaterialExchangeRequest? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 16) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new DelezieWeaponMaterialExchangeRequest(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4)), body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

