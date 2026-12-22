namespace Serve100.Protocol;

/// <summary>N2002 黑鸦之境进度快照的字段（不含帧头和补齐）。</summary>
public readonly record struct LocalBlackCrowProgress(byte State,byte Subtype,int ElapsedSeconds,int DarkKnights,
    int Followers,int CoinLimit,int CoinsUsed,int ClearMilliseconds,byte Leaves,int LeftAtUnixSeconds);
public readonly record struct LocalBlackCrowApcView(ushort Uid,uint Code,int Used,int Total);

/// <summary>
/// 黑鸦之境（73 号频道，半团本 type8）专用包体。
/// 100 客户端 IDA（约差两个月，只作参照）里 N2002～N2005 由同一处注册：
/// N2002→sub_140874C30、N2003→sub_140874E00、N2004→sub_140874840、N2005→sub_140874FE0。
/// 再用成品服 20261222-002751 conn3 已解密帧核对（帧长 48/8/32/16 是补齐长度）。
/// </summary>
public static class LocalBlackCrowPackets
{
    public const ushort StartOpcode=1851,UseApcOpcode=1852,ResetSkillsOpcode=1853;
    public const ushort ProgressOpcode=2002,FlagsOpcode=2003,RescuableOpcode=2004,RescuedOpcode=2005;
    public const byte StateReady=1,StateRunning=2,StateCleared=3,StateSettled=4;

    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // sub_140874C30，共 39 字节：U8 状态、U8 子类型、I32 保留、I32 已用秒、I32 暗黑骑士、I32 暗黑骑士（同值）、
    // I32 追随者、I32 复活币上限、I32 已用复活币（客户端显示上限-已用）、I32 通关毫秒、
    // U8 未通关离场次数（客户端用它查 [revival time] 等待秒数）、I32 最近一次离场的 Unix 秒。
    // 抓包：清 (4,0)、(8,0) 暗黑骑士图后前两个计数 +1，清 (6,0)、(12,2) 追随者图后第三个计数 +1。
    public static byte[] Progress(LocalBlackCrowProgress p)
        =>new PacketWriter(39).U8(p.State).U8(p.Subtype).I32(0).I32(p.ElapsedSeconds).I32(p.DarkKnights).I32(p.DarkKnights)
            .I32(p.Followers).I32(p.CoinLimit).I32(p.CoinsUsed).I32(p.ClearMilliseconds).U8(p.Leaves).I32(p.LeftAtUnixSeconds).Bytes();

    // sub_140874E00：固定 5 个 U8 开关。成品服整局都是 01 00 00 00 00。
    public static byte[] Flags(bool linear=false)=>linear?[0,0,0,0,0]:[1,0,0,0,0];

    // sub_140874840：两组 (I32 数量 + 数量×(I32 地图,I32 APC))，即 [select/fix map index for apc] 上可救援的 APC。
    public static byte[] Rescuable(uint selectMap,uint selectApc,uint fixMap,uint fixApc)
        =>selectMap==0&&selectApc==0?new PacketWriter(16).I32(0).I32(1).U32(fixMap).U32(fixApc).Bytes()
            :new PacketWriter(24).I32(1).U32(selectMap).U32(selectApc).I32(1).U32(fixMap).U32(fixApc).Bytes();

    // sub_140874FE0：I32 当前可用 APC、U16 当前编号、I32 行数 + 行数×(U16 玩家场景编号,I32 APC,I32 已用,I32 总次数)。
    public static byte[] Rescued(LocalBlackCrowApcView? current,IReadOnlyList<LocalBlackCrowApcView> rows)
    {
        var writer=new PacketWriter(10+14*rows.Count).U32(current?.Code??0).U16(current?.Uid??0).I32(rows.Count);
        foreach(var row in rows)writer.U16(row.Uid).U32(row.Code).I32(row.Used).I32(row.Total);
        return writer.Bytes();
    }

    // C1852 召唤 APC：空包体（sub_1408795D0）。S1852 由 sub_142FE9F90 读 01 + I32 APC + I32 已用次数，
    // 剩余次数和召唤动作由客户端自己算。成品服抓包里没有这一步，只有 IDA 依据。
    public static byte[] ApcUsed(uint code,int used)=>new PacketWriter(9).U8(1).U32(code).I32(used).Bytes();

    // S1853 技能初始化：01 + I32 本局已用次数。
    public static byte[] SkillsReset(int used)=>new PacketWriter(5).U8(1).I32(used).Bytes();
}
