#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record BakalWeaponOptionCubeRequestRequest(byte Raw0, ushort Raw1, uint Raw3, byte Raw7, byte[] RawLogicalBody);
/// <summary>Current-baseline C2093 packed 8-byte request with raw fields.</summary>
public static class BakalWeaponOptionCubeRequestCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2093
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 8;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out BakalWeaponOptionCubeRequestRequest? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 8) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new BakalWeaponOptionCubeRequestRequest(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3, 4)), body[7], body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

