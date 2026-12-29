namespace Serve100.Protocol;

// 活动 143“裂缝注视者快车道”。请求 16 字节，首字节是任务号，其余为补齐。
// 应答：U8(1)、物品 U32、数量 U32、7 个零。状态包：行数 U8，
// 每行任务号 U8、进度 I32、可领 U8、已领 I32，补齐到 72 字节。
public static class LocalFissureWatcherPackets
{
    public static byte[] Balance(int points)=>new PacketWriter(4).U32(checked((uint)points)).Bytes();
    public static byte[] MemberBalance(ushort id,int points)=>new PacketWriter(8).U16(1).U16(id).U32(checked((uint)points)).Bytes();
    // 100 版 N2088，第三个 DWORD 是怪物分类。坐标和等级由客户端查 [break in monster create info]。
    public static byte[] Guest(uint code,ushort actor)=>new PacketWriter(15).U8(1).U32(code).U32(actor).U32(0).U16(0).Bytes();
    public const ushort ClaimOpcode=614,StateOpcode=538;
    public const int ClaimLength=16;
    public static byte ReadClaim(ReadOnlySpan<byte> body)
        =>body.Length==ClaimLength&&body[0] is >=1 and <=7?body[0]
            :throw new ProtocolException("Invalid event 143 claim request");
    public static byte[] Claimed(uint template,uint count)
        =>new PacketWriter(16).U8(1).U32(template).U32(count).Raw(new byte[7]).Bytes();
    public static byte[] State(IReadOnlyCollection<(byte Id,int Progress,bool Claimable,bool Claimed)> rows)
    {
        var writer=new PacketWriter(72).U8(checked((byte)rows.Count));
        foreach(var row in rows)
            writer.U8(row.Id).U32((uint)row.Progress).U8(row.Claimable?(byte)1:(byte)0).U32(row.Claimed?1u:0u);
        return writer.Raw(new byte[(8-(1+rows.Count*10)%8)%8]).Bytes();
    }
}
