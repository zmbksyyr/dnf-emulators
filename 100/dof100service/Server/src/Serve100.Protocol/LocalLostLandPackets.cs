namespace Serve100.Protocol;

// N537 and C520 bodies. The native room change uses LocalDungeonPackets.ReadMove.
public static class LocalLostLandPackets
{
    // Always rebuild the open-world map. The placement and actor indices
    // refer to the original MAP, even when a prior visit killed an earlier row.
    public static byte[] Room(byte x,byte y,uint map,uint seed,ushort first,
        IReadOnlyList<(ushort Actor,uint Monster,byte Level,byte Type)> alive)
    {
        if(alive.Count>255||first<402)throw new ProtocolException("Invalid Lost Land placements");
        var writer=new PacketWriter(23+22*alive.Count).U8(x).U8(y).U8(0).U32(seed)
            .U8(2).U8(0).U32(1).U8(1).U32(map).U8((byte)alive.Count);
        bool native=Native.NativeGameCodec.Enabled;
        foreach(var row in alive)
        {
            if(row.Actor<first||row.Actor>=8000||row.Level==0||row.Monster==0||row.Type>3)
                throw new ProtocolException("Invalid Lost Land actor row");
            writer.U16(0).U32((uint)(row.Actor-first)).U16(row.Actor).U32(row.Monster).U8(row.Level).U8(row.Type).U8(0).U8(0);
            if(native)writer.U8(255);
            writer.U32(native?100u:0u).U8(0);
        }
        return writer.Raw(new byte[3]).U8(255).Bytes();
    }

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
