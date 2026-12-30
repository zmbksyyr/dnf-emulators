#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record BestHonorCharacterSettingRequestRequest(byte Raw0, byte Raw1, byte Raw2, byte Raw3, uint Raw4, uint Raw8, byte[] RawLogicalBody);
/// <summary>Current-baseline C2332 packed 12-byte request with raw fields.</summary>
public static class BestHonorCharacterSettingRequestCn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2332
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 12;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out BestHonorCharacterSettingRequestRequest? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 16) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new BestHonorCharacterSettingRequestRequest(body[0], body[1], body[2], body[3], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4)), body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

