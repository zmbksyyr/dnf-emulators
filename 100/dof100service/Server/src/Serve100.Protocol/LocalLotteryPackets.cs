namespace Serve100.Protocol;

public sealed record LocalLotteryRequest(ushort SourceSlot,bool DoubleReward,bool GoldPot=false);

/// <summary>
/// Matched client C27, ordinary lottery equipment rewards. This is independent
/// of C160 gift boxes and C208 random-box/hammer transformations.
/// </summary>
public static class LocalLotteryPackets
{
    public static LocalLotteryRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4&&body.Length!=8)throw new ProtocolException("Lottery request requires a 4-byte header with an optional zero U32");
        var reader=new PacketReader(body);ushort mode=reader.U16(),slot=reader.U16();
        // C27 is also the gold-pot open request. The native client appends
        // one zero U32 to the ordinary mode/slot header (for example
        // 00 00 6E 00 00 00 00 00 for a 1亿金币随机罐 in slot 110).
        if(body.Length==8){if(reader.U32()!=0)throw new ProtocolException("Gold-pot request tail must be zero");}
        else reader.End();
        if(mode>1||!LocalItemUsePackets.ConsumableSlot(slot))throw new ProtocolException("Lottery mode or source slot is invalid");
        return new(slot,mode==1,body.Length==8);
    }

    // Native033C95C0 consumes source slot, one full153 core, and one U32.
    // All supported rewards are ordinary equipment types12..23, never the
    // types0..11 that trigger another conditional U32 at033C984A.
    // The final U32 is used only by the zero-item/zero-count reward branch;
    // it remains zero for a genuine equipment reward. The fresh native core
    // uses the same119-byte prefix/zero34-byte tail as the existing ACK21.
    public static byte[] Opened(ushort sourceSlot,LocalCommerceItemView reward)
    {
        if(!LocalItemUsePackets.ConsumableSlot(sourceSlot)||reward.Slot is <3 or >64)
            throw new ProtocolException("Lottery source or equipment destination is invalid");
        return new PacketWriter(160).U8(1).U16(sourceSlot).Raw(LocalCommercePackets.Item119(reward))
            .Raw(new byte[34]).U32(0).Bytes();
    }

    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // N86/13 由客户端按角色和金币罐模板查名，模板 0x908D 的数值是本次提取量。
    public static byte[] GoldNotice(ushort actor,uint source,uint gold)
        =>new PacketWriter(11).U8(13).U16(actor).U32(source).U32(gold).Bytes();

    // Native ACK27 reward branch treats itemId0/count0 as a wallet payout:
    // the final U32 is the gold amount. The fresh 153-byte reward core is zero.
    public static byte[] GoldOpened(ushort sourceSlot,uint gold)
    {
        if(!LocalItemUsePackets.ConsumableSlot(sourceSlot))throw new ProtocolException("Gold-pot source slot is invalid");
        if(gold==0)throw new ProtocolException("Gold-pot payout must be positive");
        return new PacketWriter(160).U8(1).U16(sourceSlot).Raw(new byte[153]).U32(gold).Bytes();
    }
}
