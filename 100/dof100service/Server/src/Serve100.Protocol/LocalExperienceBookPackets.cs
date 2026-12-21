using System.Buffers.Binary;
namespace Serve100.Protocol;

public static class LocalExperienceBookPackets
{
    // Native03B35790 sends opcode30 with the 16-byte item-use envelope; its
    // first U16 is the inventory slot. Keep the slot-only synthetic form for
    // existing vectors and older callers.
    public static ushort Read(ReadOnlySpan<byte> body)
    {if(body.Length is not (2 or 16))throw new ProtocolException("Experience book request must contain a slot-only U16 or the 16-byte native item-use envelope");return BinaryPrimitives.ReadUInt16LittleEndian(body);}
    // 033AF7E3..033AF813 reads slot,U8 kind,U32 award,U16,U16 after success.
    // Kind0 is EXP. Both U16 fields are ignored in that branch and remain zero.
    public static byte[] Accepted(ushort slot,uint award)=>new PacketWriter(12).U8(1).U16(slot).U8(0).U32(award).U16(0).U16(0).Bytes();
    // Native SP/TP book success is the 16-byte form: U8 success, slot U16 LE,
    // U8 category (SP 0x00, TP 0x11), U8 increment, then eleven zero bytes.
    public static byte[] SkillAccepted(ushort slot,byte category,byte increment)
    {
        if(category is not (0x00 or 0x11)||increment==0)
            throw new ProtocolException("Native skill book reply requires an SP/TP category and a positive increment");
        byte[] body=new byte[16];body[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),slot);body[3]=category;body[4]=increment;return body;
    }
    public static byte[] Rejected()=>new PacketWriter(3).U8(0).U16(0).Bytes();
}
