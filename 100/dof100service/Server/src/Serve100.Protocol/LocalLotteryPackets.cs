namespace Serve100.Protocol;

public sealed record LocalLotteryRequest(ushort SourceSlot,bool DoubleReward);

/// <summary>
/// Matched client C27, ordinary lottery equipment rewards. This is independent
/// of C160 gift boxes and C208 random-box/hammer transformations.
/// </summary>
public static class LocalLotteryPackets
{
    public static LocalLotteryRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Lottery request must contain two U16 fields");
        var reader=new PacketReader(body);ushort mode=reader.U16(),slot=reader.U16();reader.End();
        if(mode>1||!LocalItemUsePackets.ConsumableSlot(slot))throw new ProtocolException("Lottery mode or source slot is invalid");
        return new(slot,mode==1);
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
}
