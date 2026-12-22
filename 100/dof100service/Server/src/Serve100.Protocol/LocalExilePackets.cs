namespace Serve100.Protocol;

/// <summary>N1948 的一行：地图、类别（资源顺序 0/0/0/1/2）、角色槽（类别0里 0 开门、1 被动、2 主动）、状态（0 可选/1 进行中/2 已清除）。</summary>
public readonly record struct LocalExileNodeView(uint Dungeon,byte Kind,byte Role,byte State);

/// <summary>
/// 流放者山脉（频道71/类型72，半团本 type7）专用包体，不含帧头和补齐。
/// 100 客户端 IDA（约差两个月，只作参照）注册函数 sub_140005C90：N1948→sub_140AC24A0、N1947→sub_140AC2400、
/// 1816 应答→sub_140AC23C0（失败时提示）。再用成品服帧长核对：N1948 运行中 5 行（80 字节帧）、招募 0 行（32 字节帧），N1947 3 字节。
/// </summary>
public static class LocalExilePackets
{
    public const ushort StartOpcode=1816,CountsOpcode=1947,SnapshotOpcode=1948;
    public const byte StateRecruiting=0,StateCountdown=1,StateRunning=2,StateFinished=3,StateFailed=5;

    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Exile1816 has an empty decoded body");}

    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // sub_140AC2400：三个 U8，依次为日已用、周已用、周 Boss 奖励已用（第三项据外部实现，未抓包验证）。
    public static byte[] Counts(byte dailyUsed,byte weeklyUsed,byte raw2=0)=>[dailyUsed,weeklyUsed,raw2];

    // sub_140AC24A0：U8 状态、U8 子类型、I32 剩余秒、I32 通关毫秒（非 0 时交给结算界面）、I32 行数，每行 I32 地图 + 三个 U8。
    public static byte[] Snapshot(byte state,byte subtype,int seconds,int clearMilliseconds,IReadOnlyList<LocalExileNodeView> nodes)
    {
        if(nodes is null||nodes.Count>64)throw new ProtocolException("Exile1948 requires a bounded node list");
        if(seconds<0)throw new ProtocolException("Exile1948 remaining seconds cannot be negative");
        var writer=new PacketWriter(14+7*nodes.Count).U8(state).U8(subtype).I32(seconds).I32(clearMilliseconds).I32(nodes.Count);
        foreach(var node in nodes)
        {
            if(node.Dungeon>int.MaxValue)throw new ProtocolException("Exile1948 dungeon exceeds the native signed width");
            writer.I32((int)node.Dungeon).U8(node.Kind).U8(node.Role).U8(node.State);
        }
        return writer.Bytes();
    }
}
