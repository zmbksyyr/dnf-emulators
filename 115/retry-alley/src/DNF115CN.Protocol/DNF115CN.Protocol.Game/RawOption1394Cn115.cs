#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;

/// <summary>CN115 C1394 boolean option and S1394 entity flag, with current native layouts.</summary>
public static class RawOption1394Cn115
{
    public const ushort OpCode = 1394;
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length == 21
        && frame[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == OpCode
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out bool enabled)
    {
        enabled = false;
        if (body.Length != 1 && body.Length != 8) return false;
        if (body[0] > 1 || body[1..].IndexOfAnyExcept((byte)0) >= 0) return false;
        enabled = body[0] == 1;
        return true;
    }
    public static byte[] EntityFlag(ushort entityId, bool enabled)
    {
        if (entityId == 0) throw new ArgumentOutOfRangeException(nameof(entityId));
        var body = new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(body, entityId);
        body[2] = enabled ? (byte)1 : (byte)0;
        return body;
    }
}
