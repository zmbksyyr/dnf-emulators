#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1396Request(int LogicalLength, byte[] LeadingRawBytes, ushort FirstU16, byte SelectorU8, uint[] RawDwords, ushort Field31U16, ushort Field33U16, byte TailU8, byte[] ExtensionRawBytes, byte[] RawLogicalBody);
/// <summary>Current client raw49, raw49+57 and serialized36+57 forms. Business semantics remain unproven.</summary>
public static class RawTransfer1396Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 65 || frame.Length == 109 || frame.Length == 121)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1396
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int CipherBlockSize = 4;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1396Request? request)
    {
        request = null;
        int length = body.Length switch { 49 or 52 => 49, 93 or 96 => 93, 106 or 108 => 106, _ => 0 };
        if (length == 0) return false;
        for (int i = length; i < body.Length; i++) if (body[i] != 0) return false;
        int leading = length == 93 ? 0 : 13;
        var fields = new uint[7];
        for (int i = 0; i < fields.Length; i++) fields[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(leading + 3 + 4 * i, 4));
        request = new RawTransfer1396Request(length, body[..leading].ToArray(), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(leading,2)), body[leading + 2], fields, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(leading + 31,2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(leading + 33,2)), body[leading + 35], body.Slice(leading + 36,length - leading - 36).ToArray(), body[..length].ToArray());
        return true;
    }
}
