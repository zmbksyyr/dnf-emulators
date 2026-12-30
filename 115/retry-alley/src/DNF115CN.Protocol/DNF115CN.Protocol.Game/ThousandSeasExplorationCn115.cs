#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record ThousandSeasExplorationRequest(byte RawByte0, byte RawByte1, byte[] RawLogicalBody);
/// <summary>Current-baseline C2425 packed 2-byte request with raw fields.</summary>
public static class ThousandSeasExplorationCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2425
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 2;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out ThousandSeasExplorationRequest? request)


    {


        request = null;


        if (body.Length != LogicalLength && body.Length != 16) return false;


        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;


        request = new ThousandSeasExplorationRequest(body[0], body[1], body.Slice(0, LogicalLength).ToArray());


        return true;


    }


}


