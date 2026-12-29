namespace Serve100.Protocol;

/// <summary>优享礼遇：N1632 面板、C1632 领奖、C1633 个人传送、C1769 装备租赁、N473/474 副本增益。
/// C1769 请求 17B（前 13B 栈头）、S1769 响应 125B 由本版客户端 00F76D80/00F74C70 确认。</summary>
public static class LocalPrivilegePackets
{
    public const ushort PanelOpcode=1632,TeleportOpcode=1633,RentOpcode=1769,BuffAddOpcode=473,BuffRemoveOpcode=474;
    // 末字节是“今日可租”资格：Renter==0 或 Renter==当前角色（仅特权有效时可用）。
    public static byte[] Panel(bool active,uint expiresAt,bool dailyReady,uint days,byte claimed,uint season,uint daysLeft,bool eligible=false)
        =>new PacketWriter(26).U32(active?0u:2u).U32(active?expiresAt:0).U8(active&&dailyReady?(byte)1:(byte)0)
            .U32(active?days:0).U32(active?claimed:0u).U32(season).U32(active?daysLeft:0).U8(active&&eligible?(byte)1:(byte)0).Bytes();
    // 客户端整体写 21 字节，前 13 字节不是领奖参数。
    public static (int Group,int Key) ReadClaim(ReadOnlySpan<byte> body)
    {
        if(body.Length!=21)throw new ProtocolException("Invalid privilege claim length");
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body[13..]),System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body[17..]));
    }
    public static byte[] Claimed(bool accepted)=>accepted?[1,0,0,0,0]:[0,20,0,0,0,0,0];
    public static (uint Town,byte Area,ushort X,ushort Y) ReadTeleport(ReadOnlySpan<byte> body)
    {
        if(body.Length!=22)throw new ProtocolException("Invalid privilege teleport length");
        return (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body[13..]),body[17],
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body[18..]),System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body[20..]));
    }
    public static byte[] Teleported(bool accepted,bool cooling=false)
        =>accepted?[1,0,0,0,0,0,0,0,0]:[0,cooling?(byte)2:(byte)1,0,0,0,0,0,0,0,0,0];
    public static byte[] BuffAdd(uint buff,uint expiresAt)=>new PacketWriter(17).U8(1).U32(buff).U32(expiresAt).U32(0).U32(1).Bytes();
    public static byte[] BuffRemove(uint buff)=>new PacketWriter(5).U8(1).U32(buff).Bytes();
    // body[13]=职业, body[14]=套装选择序号, body[15]=主套0/增益套1, body[16]=自动穿戴标记0/1（仅回显/提示，服务端不代穿）。
    public static (byte Job,byte Index,bool Buff,bool Auto) ReadRent(ReadOnlySpan<byte> body)
    {
        if(body.Length!=17||body[15]>1||body[16]>1)throw new ProtocolException("Invalid privilege rent length");
        return (body[13],body[14],body[15]==1,body[16]==1);
    }
    // 本版 00F74C70 只读 a2 成功位；成功体 125B：[0]=1，[1..120]=FF，
    // 每件租赁件从 1+36+i*3 写 U8 0 + U16 背包槽位，末尾 [121..124] 为 U32 结果码（0）。
    public static byte[] RentAccepted(ReadOnlySpan<ushort> slots)
    {
        if(slots.Length!=12)throw new ProtocolException("Privilege rent must report twelve slots");
        var ack=new byte[125];
        ack[0]=1;
        Array.Fill(ack,byte.MaxValue,1,120);
        for(int i=0;i<slots.Length;i++)
        {
            int at=1+36+i*3;
            ack[at]=0;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(at+1),slots[i]);
        }
        return ack;
    }
    public static byte[] RentRejected()=>[0,20];
}
