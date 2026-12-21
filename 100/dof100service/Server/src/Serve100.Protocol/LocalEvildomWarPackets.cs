namespace Serve100.Protocol;

/// <summary>N1659 的一行：地图、保留字节、节点类别（0钥匙/1封印/2剑/3盾/4最终）、状态（0可选/1进行中/2已清除）。</summary>
public readonly record struct LocalEvildomWarNodeView(uint Dungeon,byte RawA,byte Kind,byte State);
public readonly record struct LocalEvildomWarRewardView(byte CardKind,uint Item,uint Count,uint ExtraRaw);
public sealed record LocalEvildomWarMemberRewardView(byte Slot,IReadOnlyList<LocalEvildomWarRewardView> Items);

/// <summary>
/// 魔界大战（频道62，半团本 type5）专用包体，不含帧头和补齐。
/// 布局按 100 客户端 IDA 消费函数核对（与当前客户端约差两个月，只作参照），
/// 再用 20261222-002751 成品服帧长核对：N1659 运行中 5 行（含最终图），N537 6 字节，N1661 单人 3 件物品。
/// </summary>
public static class LocalEvildomWarPackets
{
    public const ushort StartOpcode=1644,SnapshotOpcode=1659,ResultOpcode=1661,RemainingOpcode=537,MovieClosedOpcode=1645;
    public const byte StateRecruiting=0,StateCountdown=1,StateRunning=2,StateFinished=3,StateFailed=5;

    // 客户端开始按钮只发空包体。
    public static void ReadStart(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Evildom1644 has an empty decoded body");}
    // 通关动画关闭时写一个 U8(1)，与洞察之眼共用 C1645。
    public static void ReadMovieClosed(ReadOnlySpan<byte> body)
    {if(body.Length!=1||body[0]!=1)throw new ProtocolException("Evildom1645 requires the native movie-close byte1");}

    // 1644 应答走通用 class1 结果：成功 01；失败 00 + U16 错误（IDA 中 259 有专门提示）。
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // 100 客户端 sub_1412775A0：U8 状态、U8 子类型、I32 剩余秒、I32 行数，每行 I32 地图 + 三个 U8。
    public static byte[] Snapshot(byte state,byte subtype,int seconds,IReadOnlyList<LocalEvildomWarNodeView> nodes)
    {
        if(nodes is null||nodes.Count>64)throw new ProtocolException("Evildom1659 requires a bounded node list");
        if(seconds<0)throw new ProtocolException("Evildom1659 remaining seconds cannot be negative");
        var writer=new PacketWriter(10+7*nodes.Count).U8(state).U8(subtype).I32(seconds).I32(nodes.Count);
        foreach(var node in nodes)
        {
            if(node.Dungeon>int.MaxValue)throw new ProtocolException("Evildom1659 dungeon exceeds the native signed width");
            writer.I32((int)node.Dungeon).U8(node.RawA).U8(node.Kind).U8(node.State);
        }
        return writer.Bytes();
    }

    // 100 客户端 sub_14305C4B0：U32 用时、U8 成员数；每成员 U8 槽位、U8 件数；每件 U8 牌型、U32 物品、U32 数量、U32 附加。
    public static byte[] Result(uint clearMilliseconds,IReadOnlyList<LocalEvildomWarMemberRewardView> members)
    {
        if(members is null||members.Count>4)throw new ProtocolException("Evildom1661 carries at most four members");
        int size=5;
        foreach(var member in members)
        {
            if(member.Items is null||member.Items.Count>byte.MaxValue)throw new ProtocolException("Evildom1661 item list exceeds U8");
            size+=2+13*member.Items.Count;
        }
        var writer=new PacketWriter(size).U32(clearMilliseconds).U8((byte)members.Count);
        foreach(var member in members)
        {
            writer.U8(member.Slot).U8((byte)member.Items.Count);
            foreach(var item in member.Items)writer.U8(item.CardKind).U32(item.Item).U32(item.Count).U32(item.ExtraRaw);
        }
        return writer.Bytes();
    }

    // 100 客户端 sub_143059760：U32 地图、U8 日剩余、U8 周剩余。
    public static byte[] Remaining(uint dungeon,byte daily,byte weekly)=>new PacketWriter(6).U32(dungeon).U8(daily).U8(weekly).Bytes();
}
