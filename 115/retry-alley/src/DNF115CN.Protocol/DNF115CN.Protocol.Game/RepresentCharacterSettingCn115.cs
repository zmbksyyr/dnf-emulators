#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RepresentCharacterSettingRequest(byte RawByte0, byte RawByte1, byte RawByte2, byte[] RawLogicalBody);
/// <summary>Current-baseline C2387 packed 3-byte request with raw fields.</summary>
public static class RepresentCharacterSettingCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2387
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 3;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RepresentCharacterSettingRequest? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 8) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new RepresentCharacterSettingRequest(body[0], body[1], body[2], body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

