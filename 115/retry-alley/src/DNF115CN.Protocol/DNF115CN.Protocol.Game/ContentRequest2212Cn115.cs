#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record ContentRequest2212Request(byte RawByte0, uint RawWord1, uint RawWord5, byte RawByte9, byte[] RawTail30, byte[] RawLogicalBody);
/// <summary>Current-baseline C2212 packed 40-byte request with raw fields.</summary>
public static class ContentRequest2212Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 53)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2212
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 40;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out ContentRequest2212Request? request)



    {



        request = null;



        if (body.Length != LogicalLength && body.Length != 40) return false;



        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;



        request = new ContentRequest2212Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), body[9], body.Slice(10, 30).ToArray(), body.Slice(0, LogicalLength).ToArray());



        return true;



    }



}



