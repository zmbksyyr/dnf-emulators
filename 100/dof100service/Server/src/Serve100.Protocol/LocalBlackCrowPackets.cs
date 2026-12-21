namespace Serve100.Protocol;

/// <summary>N2002 黑鸦之境进度快照的字段（不含帧头和补齐）。</summary>
public readonly record struct LocalBlackCrowProgress(byte State,byte Subtype,int Raw2,int ElapsedSeconds,int Count10,int Count14,
    int Count18,int Limit,int Raw26,int ClearMilliseconds,byte Retried,int RetryRaw);

/// <summary>
/// 黑鸦之境（73 号频道，半团本 type8）专用包体。
/// 100 客户端 IDA（约差两个月，只作参照）里 N2002～N2005 由同一处注册：
/// N2002→sub_140874C30、N2003→sub_140874E00、N2004→sub_140874840、N2005→sub_140874FE0。
/// 再用成品服 20261222-002751 conn3 已解密帧核对（帧长 48/8/32/16 是补齐长度）。
/// </summary>
public static class LocalBlackCrowPackets
{
    public const ushort StartOpcode=1851,ResetSkillsOpcode=1853;
    public const ushort ProgressOpcode=2002,FlagsOpcode=2003,PairsOpcode=2004,ShopOpcode=2005;
    public const byte StateReady=1,StateRunning=2,StateCleared=3,StateSettled=4;

    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // sub_140874C30：U8 状态、U8 子类型、I32 保留、I32 已用秒（>0 时客户端按秒×1000 校正计时器）、I32×3 进度计数、
    // I32 上限、I32 保留、I32 结算用时毫秒（状态>2 时交给结算界面）、U8 重试标记、I32 最近一次死亡的 Unix 秒，共 39 字节。
    // 抓包：开局 01/00、运行 02/00、Boss 倒下 03/01、翻牌后 04/01；已用秒到 353，结算用时 353730 毫秒，
    // 对上 00:42:12→00:48:04；上限一直是 5；三个进度计数随特定房间 0→1→2；死亡重来后重试标记变 1，计时不归零。
    public static byte[] Progress(LocalBlackCrowProgress p)
        =>new PacketWriter(39).U8(p.State).U8(p.Subtype).I32(p.Raw2).I32(p.ElapsedSeconds).I32(p.Count10).I32(p.Count14)
            .I32(p.Count18).I32(p.Limit).I32(p.Raw26).I32(p.ClearMilliseconds).U8(p.Retried).I32(p.RetryRaw).Bytes();

    // sub_140874E00：固定 5 个 U8 开关。成品服整局都是 01 00 00 00 00。
    public static byte[] Flags()=>[1,0,0,0,0];

    // sub_140874840：两组 (I32 数量 + 数量×(I32,I32))。成品服各带一行地图/对象对，本服没有对应资源，下发两组空表。
    public static byte[] Pairs()=>new PacketWriter(8).I32(0).I32(0).Bytes();

    // sub_140874FE0：I32、U16、I32 数量 + 数量×(U16,I32,I32,I32)。遇到商人前后成品服都可以是全零，本服下发空表。
    public static byte[] Shop()=>new PacketWriter(10).I32(0).U16(0).I32(0).Bytes();

    // S1853 技能初始化：01 + I32 本局已用次数。
    public static byte[] SkillsReset(int used)=>new PacketWriter(5).U8(1).I32(used).Bytes();
}
