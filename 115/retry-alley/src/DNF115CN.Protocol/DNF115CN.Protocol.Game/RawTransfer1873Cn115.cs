#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1873Request(byte Raw0, uint Raw1, byte Raw5, ushort Raw6, ushort Raw8, ushort Raw10, ushort Raw12, ushort Raw14, ushort Raw16, ushort Raw18, ushort Raw20, byte Raw22, byte Raw23, byte Raw24, byte Raw25, byte Raw26, byte Raw27, byte Raw28, byte Raw29, byte Raw30, byte Raw31, byte Raw32, byte[] RawLogicalBody);
/// <summary>Current-baseline C1873 packed 33-byte request with raw fields.</summary>
public static class RawTransfer1873Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 53)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1873
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 33;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1873Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 40) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1873Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), body[5], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(14, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(16, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(18, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(20, 2)), body[22], body[23], body[24], body[25], body[26], body[27], body[28], body[29], body[30], body[31], body[32], body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
