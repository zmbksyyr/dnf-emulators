#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record BufferRentalPartyEmployListRequest(byte RawByte0, ulong RawWord1, byte[] RawLogicalBody);
/// <summary>Current-baseline C2403 packed 9-byte request with raw fields.</summary>
public static class BufferRentalPartyEmployListCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2403
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 9;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out BufferRentalPartyEmployListRequest? request)


    {


        request = null;


        if (body.Length != LogicalLength && body.Length != 16) return false;


        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;


        request = new BufferRentalPartyEmployListRequest(body[0], BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(1, 8)), body.Slice(0, LogicalLength).ToArray());


        return true;


    }


}


