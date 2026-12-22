namespace Serve100.Protocol;

// N537 and C520 bodies. The native room change uses LocalDungeonPackets.ReadMove.
public static class LocalLostLandPackets
{
    public static byte[] Count(byte left)
    {
        if(left>2)throw new ProtocolException("Lost Land has one free and one pending ticket slot");
        return new PacketWriter(6).U32(4000).U8(left).U8(255).Bytes();
    }

    public static (uint Monster,uint Token,uint Source,uint Field14,byte Count) ReadSummon(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        if(body.Length!=19||reader.U16()!=0||body[18]==0)
            throw new ProtocolException("Invalid Lost Land summon group");
        return (reader.U32(),reader.U32(),reader.U32(),reader.U32(),reader.U8());
    }

    public static byte[] Reject(uint token)=>new PacketWriter(5).U8(0).U32(token).Bytes();

    public static byte[] Summoned(uint token,ushort first,uint monster,byte level,byte count)
    {
        if(count==0||first<8000||first+count>11000||monster==0||level==0)
            throw new ProtocolException("Invalid Lost Land actor allocation");
        var writer=new PacketWriter(6+count*9).U8(1).U32(token).U8(count);
        for(int i=0;i<count;i++)writer.U16((ushort)(first+i)).U32(monster).U8(0).U16(level);
        return writer.Bytes();
    }
}
