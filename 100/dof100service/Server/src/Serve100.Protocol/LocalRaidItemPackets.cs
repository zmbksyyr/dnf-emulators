using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalRaidItemPackets
{
    public const ushort QuestEpic=1561,SealCage=1847,FallenGear=1857,PatternState=2070;
    /// <summary>C507 的 [add ozma dedicated option] 动作号。</summary>
    public const uint InscribeAction=292;

    // 印笼窗口先写 13 字节公共头，再写五个 U16。
    public static (ushort[] Gear,ushort Ticket,ushort Choice) ReadSealCage(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (10 or 23))throw new ProtocolException("Invalid seal cage request");
        var reader=new PacketReader(body[^10..]);
        return ([reader.U16(),reader.U16(),reader.U16()],reader.U16(),reader.U16());
    }
    // 0x1433A2C20：格子、物品、套装；套装为 0 时客户端会当成另一种转换器的结果。
    public static byte[] SealCageAccepted(ushort slot,uint item,ushort choice)=>new PacketWriter(9).U8(1).U16(slot).U32(item).U16(choice).Bytes();

    public static ImmutableArray<(ushort Slot,uint Item)> ReadFallen(ReadOnlySpan<byte> body)
    {
        if(body.Length is <6 or >24||body.Length%6!=0)throw new ProtocolException("Invalid fallen gear request");
        var reader=new PacketReader(body);
        var rows=ImmutableArray.CreateBuilder<(ushort,uint)>();
        while(reader.Remaining>0)
        {
            var row=(Slot:reader.U16(),Item:reader.U32());
            if(row.Item!=0)rows.Add(row);
        }
        return rows.ToImmutable();
    }
    // 0x14063A4D0：格子、物品。窗口立刻按格子取新装备，背包变化必须先到。
    public static byte[] FallenAccepted(ushort slot,uint item)=>new PacketWriter(7).U8(1).U16(slot).U32(item).Bytes();

    public static (uint Slot,uint Input,uint Output,uint Group) ReadQuestEpic(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16)throw new ProtocolException("Invalid quest epic exchange request");
        var reader=new PacketReader(body);
        return (reader.U32(),reader.U32(),reader.U32(),reader.U32());
    }
    // 0x1433C5A60：成功和失败都在公共头之后读能力组，据此决定刷新哪个窗口。
    public static byte[] QuestEpicReply(uint group,ushort error=0)
        =>(error==0?new PacketWriter().U8(1):new PacketWriter().U8(0).U16(error)).U32(group).Bytes();
}
