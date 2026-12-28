using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalGuildCompoundRequest(uint Count,uint Grade,ImmutableArray<uint> Slots);

/// <summary>
/// Native C829 (guardian-gem compound) and C858 (medal compound) share one 37-byte
/// body. Bytes 0..12 are an opaque native prefix; the business fields start at +13.
/// </summary>
public static class LocalGuildCompoundPackets
{
    public const int Length=37,FieldOffset=13,MaterialCount=4;
    public const ushort GemOpcode=829,MedalOpcode=858;
    public static readonly ushort[] Opcodes=[GemOpcode,MedalOpcode];

    public static LocalGuildCompoundRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=Length)throw new ProtocolException("Guild compound request length must be 37");
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[FieldOffset..]);
        uint grade=BinaryPrimitives.ReadUInt32LittleEndian(body[(FieldOffset+4)..]);
        if(count is <0 or >MaterialCount)throw new ProtocolException("Guild compound material count exceeds its four native fields");
        var slots=ImmutableArray.CreateBuilder<uint>(MaterialCount);
        for(int i=0;i<MaterialCount;i++)
        {
            uint slot=BinaryPrimitives.ReadUInt32LittleEndian(body[(FieldOffset+8+i*4)..]);
            if(i>=count && slot!=uint.MaxValue)
                throw new ProtocolException("Guild compound unused material field is not empty");
            if(i<count && slot==uint.MaxValue)
                throw new ProtocolException("Guild compound selected material field is empty");
            slots.Add(slot);
        }
        return new((uint)count,grade,slots.MoveToImmutable());
    }
    public static byte[] Accepted(uint template)=>new PacketWriter(5).U8(1).U32(template).Bytes();
    public static byte[] Rejected(byte error=1)=>new PacketWriter(2).U8(0).U8(error).Bytes();
}
