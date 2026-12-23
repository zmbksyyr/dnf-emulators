namespace Serve100.Protocol;

/// <summary>优享礼遇：N1632 面板、C1632 领奖、C1633 个人传送、N473/474 副本增益。格式取自参考源码，客户端表现待实测。</summary>
public static class LocalPrivilegePackets
{
    public const ushort PanelOpcode=1632,TeleportOpcode=1633,BuffAddOpcode=473,BuffRemoveOpcode=474;
    public static byte[] Panel(bool active,uint expiresAt,bool dailyReady,uint days,byte claimed,uint season,uint daysLeft)
        =>new PacketWriter(26).U32(active?0u:2u).U32(active?expiresAt:0).U8(active&&dailyReady?(byte)1:(byte)0)
            .U32(active?days:0).U32(active?claimed:0u).U32(season).U32(active?daysLeft:0).U8(0).Bytes();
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
}
