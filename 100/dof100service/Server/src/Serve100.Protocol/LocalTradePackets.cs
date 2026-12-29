using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 37.9.13 玩家交易线格式（依据客户端反汇编，见 Docs/Protocols/Trade.md）。
/// C2S：1/10、1/11 种类 1；1/19 进出交易栏（list 4）；1/24 交易状态。
/// S2C：0/7 邀请、0/8 接受、0/15 交易栏变更、0/16 取消、0/17 状态、0/18 成交；ACK11/ACK19/ACK24。
/// </summary>
public static class LocalTradePackets
{
    public const byte Kind=1, TradeList=4;
    public const ushort StateOpcode=24;
    public const ushort InviteNoticeOpcode=7, AcceptNoticeOpcode=8, ItemNoticeOpcode=15, CancelNoticeOpcode=16,
        StateNoticeOpcode=17, FinishNoticeOpcode=18;
    /// <summary>0/642（处理器 0x3448120，空正文）：双方都准备后揭示对方物品并允许点“交易”。</summary>
    public const ushort RevealNoticeOpcode=642;
    public const ushort GoldSlot=0, FirstItemSlot=3, LastItemSlot=0x1A;
    // ACK10/11 错误（客户端按种类 1 选交易文案）：3 对方不在，0x12 对方正在交易，0x13 无法交易，0x85 对方拒绝。
    public const ushort ErrorGone=3, ErrorBusy=0x12, ErrorUnavailable=0x13, ErrorRefused=0x85;
    // ACK24 错误：1 泛用失败，4 对方背包放不下，7 状态不对。
    public const ushort StateErrorFailed=1, StateErrorBagFull=4, StateErrorBadState=7;

    /// <summary>C11 种类 1：U16 邀请人, U8 1, U32 应答方剩余负重；拒绝时再带 U16 拒绝码（手动 0x85、自动 0x13）。</summary>
    public sealed record Answer(ushort Source,uint Cookie,bool Refused);
    public static Answer ReadAnswer(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 9) || body[2]!=Kind)throw new ProtocolException("Trade answer body is not the native kind1 form");
        ushort code=body.Length==9?BinaryPrimitives.ReadUInt16LittleEndian(body[7..]):(ushort)0;
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[3..]),code!=0);
    }
    /// <summary>C24：U8 交易状态（0 解锁、1 点“交易”、2 取消、3 最终确认、4 双方解锁、5 准备），其后为块填充。</summary>
    public static byte ReadState(ReadOnlySpan<byte> body)
    {
        if(body.Length<1)throw new ProtocolException("Trade state body is empty");
        return body[0];
    }

    /// <summary>0/7 种类 1（处理器 0x344C1E0）：U16 邀请人, U8 1, U32 邀请人剩余负重, U32 邀请人角色创建时间。</summary>
    public static byte[] Invite(ushort sourceActor,uint cookie,uint created)
        =>new PacketWriter(11).U16(sourceActor).U8(Kind).U32(cookie).U32(created).Bytes();
    /// <summary>0/8 种类 1（处理器 0x344CAB0）：U16 接受方, U8 1, U32 接受方剩余负重, U8 信用, U32 创建时间。</summary>
    public static byte[] Accepted(ushort acceptorActor,uint cookie,byte credit,uint created)
        =>new PacketWriter(12).U16(acceptorActor).U8(Kind).U32(cookie).U8(credit).U32(created).Bytes();
    /// <summary>ACK11 给接受方：01, U16 邀请人, U8 1（客户端据此打开交易窗）, U8 信用。</summary>
    public static byte[] AnswerAccepted(ushort inviterActor,byte credit)
        =>new PacketWriter(5).U8(1).U16(inviterActor).U8(Kind).U8(credit).Bytes();
    /// <summary>
    /// 0/15（处理器 0x340FFD0）：定长 153B 原生物品行（U16 交易格、U32 模板、U32 数量/品质……；模板 FFFFFFFF 清空该格），
    /// 某些模板随后再读一个 U32，这里总是补 0（读不到时客户端也不会出错）。
    /// </summary>
    public static byte[] Item(byte[] nativeRow)
    {
        if(nativeRow.Length!=ItemCore.Width)throw new ProtocolException("Trade item row width differs from the native core");
        var body=new byte[nativeRow.Length+4];nativeRow.CopyTo(body,0);return body;
    }
    public static byte[] Cleared(ushort tradeSlot)=>Item(ItemCore.Empty(tradeSlot));
    /// <summary>金币格：slot 0、模板 0、数量为当前放入的总金额。</summary>
    public static byte[] Gold(uint amount)
    {
        var row=new byte[ItemCore.Width];BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),amount);return Item(row);
    }
    /// <summary>0/17（处理器 0x34336E0）：U16 角色, U8 状态。</summary>
    public static byte[] State(ushort actor,byte state)=>new PacketWriter(3).U16(actor).U8(state).Bytes();
    /// <summary>
    /// 0/18 成交：U16 行数，每行 U16 交易格、U16 背包格。客户端按行把对方交易栏的物品放进背包并列进自带的收到物品窗口。
    /// 交易格必须是已用 0/15 放入且未清空的格子，空格会让客户端读空指针。
    /// </summary>
    public static byte[] Finished(IReadOnlyCollection<(ushort TradeSlot,ushort BagSlot)> rows)
    {
        var body=new PacketWriter(2+rows.Count*4).U16(checked((ushort)rows.Count));
        foreach(var (trade,bag) in rows)body.U16(trade).U16(bag);
        return body.Bytes();
    }
    /// <summary>0/16 取消：U16 行数 0（客户端关窗；背包随后用 0/13 整体刷新）。</summary>
    public static byte[] Closed()=>[0,0];
    public static byte[] StateAccepted()=>[1];
    public static byte[] StateRejected(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
