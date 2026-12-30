using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>婚礼相关包。请求开头都有 13 字节公共头，下面的偏移从包体起算。</summary>
public static class LocalWeddingPackets
{
    public const ushort Application=1026,Answer=1027,GuestMoney=1028,Partner=1029,Ring=1030,Point=1031,Cabinet=1039,Move=1040,Discard=1041,
        Plant=1042,Water=1043,Harvest=1044,Clear=1045,CapsuleMake=1046,CapsuleGive=1047,CapsuleTake=1048;
    public const ushort Relation=991,Points=994,Room=999,CabinetRows=1000,RoomChange=1002,TreeState=1003,Prize=1005,CapsuleState=1006,CapsuleEnergy=1007;
    private const int Positions=28;

    public static int? Length(ushort opcode)=>opcode switch
    {
        Application=>20,Partner=>17,Ring=>18,Point=>17,Cabinet=>14,Move=>27,Discard=>23,Plant or Water=>19,
        Harvest or Clear or CapsuleMake or CapsuleGive or CapsuleTake=>0,_=>null
    };
    public static uint Slot(ReadOnlySpan<byte> body)=>BinaryPrimitives.ReadUInt32LittleEndian(body[13..]);
    public static (byte Side,ushort From,uint Item,byte Target,ushort To) ReadMove(ReadOnlySpan<byte> body)=>(body[13],
        BinaryPrimitives.ReadUInt16LittleEndian(body[14..]),BinaryPrimitives.ReadUInt32LittleEndian(body[16..]),body[20],BinaryPrimitives.ReadUInt16LittleEndian(body[21..]));
    public static (ushort Slot,uint Item,uint Count) ReadDiscard(ReadOnlySpan<byte> body)=>(BinaryPrimitives.ReadUInt16LittleEndian(body[13..]),
        BinaryPrimitives.ReadUInt32LittleEndian(body[15..]),BinaryPrimitives.ReadUInt32LittleEndian(body[19..]));
    public static (ushort Slot,uint Item) ReadGarden(ReadOnlySpan<byte> body)=>(BinaryPrimitives.ReadUInt16LittleEndian(body[13..]),BinaryPrimitives.ReadUInt32LittleEndian(body[15..]));

    /// <summary>N991：关系编号、阶段（1 订婚，4 已婚）、档位、结婚时间、心意点、婚戒阶段。</summary>
    public static byte[] RelationBody(uint? id,bool married=false,byte tier=0,uint since=0,uint points=0,byte ring=0)=>id is not {} key
        ?new PacketWriter(15).U32(uint.MaxValue).Raw(new byte[10]).U8(byte.MaxValue).Bytes()
        :married?new PacketWriter(15).U32(key).U8(4).U8(tier).U32(since).U32(points).U8(ring).Bytes()
        :new PacketWriter(15).U32(key).U8(1).Raw(new byte[9]).U8(byte.MaxValue).Bytes();
    public static byte[] PointsBody(ushort character,uint points)=>new PacketWriter(8).U32(character).U32(points).Bytes();
    public static byte[] TreeBody(uint kind=0,uint expires=0,uint growth=0,byte watered=0)=>new PacketWriter(13).U32(kind).U32(expires).U32(growth).U8(watered).Bytes();
    public static byte[] RoomBody(IReadOnlyCollection<(ushort Position,uint Item)> placed,byte[] tree)
    {
        var writer=new PacketWriter().U32((uint)placed.Count);
        foreach(var row in placed)writer.U16(row.Position).U32(row.Item);
        return writer.Raw(tree).Bytes();
    }
    public static byte[] RoomCleared()
    {
        var writer=new PacketWriter().U32(Positions);
        for(ushort i=0;i<Positions;i++)writer.U8(0).U32(0).U16(i).U32(0);
        return writer.Bytes();
    }
    public static byte[] RoomChanged(uint item,ushort position,bool placed)=>new PacketWriter().U32(1).U8(0).U32(item).U16(position).U32(placed?1u:0u).Bytes();
    public static byte[] CabinetBody(IReadOnlyCollection<(ushort Slot,uint Item,uint Count)> rows)
    {
        var writer=new PacketWriter().U32((uint)rows.Count);
        foreach(var row in rows)writer.U16(row.Slot).U32(row.Item).U32(row.Count);
        return writer.U32(0).Bytes();
    }
    public static byte[] CapsuleBody(uint energy,byte made,byte received)=>new PacketWriter(7).U32(energy).U8(made).U8(received).U8(0).Bytes();
    public static byte[] PrizeBody(uint item,uint count)=>new PacketWriter(10).U16(1).U32(item).U32(count).Bytes();
    public static byte[] Accepted()=>[1,0,0,0,0];
    // 花圃和胶囊的回调读取一个有符号结果，非零时只解除界面锁定。
    public static byte[] Refused()=>[1,255,255,255,255];
    public static byte[] Separated(byte action)=>[1,0,0,0,0,0,0,0,0,action,0,0];

    /// <summary>1/1029：配偶资料与 13 个装扮格。</summary>
    public static byte[] PartnerBody(uint id,string name,byte level,byte job,byte grow,IEnumerable<(int Part,uint Item)> avatars)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var body=new byte[98];
        body[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),id);
        var text=Encoding.GetEncoding(54936).GetBytes(name);
        text.AsSpan(0,Math.Min(text.Length,29)).CopyTo(body.AsSpan(13));
        body[43]=level;body[44]=job;body[45]=grow;
        foreach(var (part,item) in avatars)
            if(part is >=0 and <13)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(46+part*4),item);
        return body;
    }
}
