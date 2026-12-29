using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalFavorPackets
{
    // 023DD267 赠礼：操作、NPC、列表、格号。02186843 改色：同一前缀、部位数和成对的索引与颜色。
    public static (byte Action,uint Npc,ushort Slot,byte[] Colors) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<8||BinaryPrimitives.ReadUInt32LittleEndian(body[1..]) is not (>0 and var npc))
            throw new ProtocolException("C806 NPC");
        if(body[0]==1&&body[5] is >=1 and <=4&&body.Length==6+2*body[5])
            return (1,npc,0,body[6..].ToArray());
        if(body.Length!=8||(body[0],body[5]) is not ((0,36) or (2,0)))throw new ProtocolException("C806 gift");
        return (body[0],npc,BinaryPrimitives.ReadUInt16LittleEndian(body[6..]),[]);
    }
    public static byte[] List(IReadOnlyList<(uint Npc,int Points,byte Given,byte[] Colors)> entries)
    {
        var writer=new PacketWriter().U8(checked((byte)entries.Count));
        foreach(var row in entries)
        {
            writer.U32(row.Npc).I32(row.Points).U8(row.Given).U8((byte)row.Colors.Count(c=>c!=0));
            for(byte n=0;n<4;n++)if(row.Colors[n]!=0)writer.U8(n).U8(row.Colors[n]);
        }
        return writer.Bytes();
    }
    public static byte[] Gift(byte action,uint npc,ushort delta,int points,byte given)
        =>new PacketWriter().U8(1).U8(action).U32(npc).U16(delta).I32(points).U8(given).Bytes();
}
