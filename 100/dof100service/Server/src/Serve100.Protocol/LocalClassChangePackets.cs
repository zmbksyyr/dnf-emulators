using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalClassChangeDto(byte Grow,ImmutableArray<byte> Opaque);
public static class LocalClassChangePackets
{
    public const ushort Opcode=1880;
    public static LocalClassChangeDto Read(ReadOnlySpan<byte> body)
    {
        // Native01F5A350 appends this entire14-byte payload after the outer
        // transport header. The first13 bytes remain uninterpreted.
        if(body.Length!=14)throw new ProtocolException("First class-change request requires its complete native14-byte body");
        return new(body[13],ImmutableArray.CreateRange(body[..13].ToArray()));
    }
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error=7)=>LocalSkillsPackets.Rejected(error);
}
