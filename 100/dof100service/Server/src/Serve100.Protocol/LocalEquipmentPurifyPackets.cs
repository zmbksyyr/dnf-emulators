namespace Serve100.Protocol;

public static class LocalEquipmentPurifyPackets
{
    public const ushort Opcode=204;
    public readonly record struct Request(ushort TargetSlot,uint TargetId,short MaterialSlot,uint MaterialId);
    public static Request Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=12)throw new ProtocolException("Invalid equipment purification request length");
        var r=new PacketReader(body);
        return new(r.U16(),r.U32(),unchecked((short)r.U16()),r.U32());
    }

    public static byte[] Success(short materialSlot,uint remaining,ushort targetSlot,byte type,ushort value)
        =>new PacketWriter().U8(1).U16(checked((ushort)materialSlot)).U32(remaining).U16(targetSlot).U8(type).U16(value).Bytes();
}
