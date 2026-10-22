using System.Buffers.Binary;
namespace Serve100.Protocol;
public static class LocalQualityBoxPackets
{
    public const ushort Opcode=81;
    // AF044 shared sender03B2D0C0 source15: U16 target/U32 template/U16 source/U16 mode0.
    public static (ushort TargetSlot,uint TargetTemplate,ushort SourceSlot,ushort Mode) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=10)throw new ProtocolException("Equipment modification81 requires ten bytes");
        return(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..]),BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
    }
    // Consumer033BFDE0: result type2 selects dstr1700 (quality adjusted); type1 is resealing.
    public static byte[] Accepted(ushort source,uint remaining)=>new PacketWriter(9).U8(1).U16(source).U32(remaining).U16(2).Bytes();
    public static byte[] Rejected()=>new PacketWriter(3).U8(0).U16(1).Bytes();
}
