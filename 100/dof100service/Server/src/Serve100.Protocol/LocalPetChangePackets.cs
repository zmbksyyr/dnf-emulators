namespace Serve100.Protocol;

public static class LocalPetChangePackets
{
    public const ushort Opcode=874;
    public const int RequestLength=9;
    public static (byte List,ushort Slot,uint PetId,ushort SourceSlot) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=RequestLength)throw new ProtocolException("Pet change requires list, slot, pet ID and stone slot");
        var reader=new PacketReader(body);
        var request=(reader.U8(),reader.U16(),reader.U32(),reader.U16());
        reader.End();
        return request;
    }

    public static byte[] Accepted(byte list,ushort slot)=>new PacketWriter().U8(1).U8(0).U8(list).U16(slot).Bytes();
    public static byte[] Rejected()=>[0,22,0];
}
