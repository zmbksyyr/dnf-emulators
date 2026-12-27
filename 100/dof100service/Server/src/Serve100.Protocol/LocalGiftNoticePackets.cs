namespace Serve100.Protocol;

public static class LocalGiftNoticePackets
{
    // N86/2, 0x14342FE42: the client selects 0x9972 or 0x9973 from the actual upgrade.
    // This branch reads the source box first. The multibox branch (4) reverses the IDs.
    public static byte[] Opened(ushort actor,uint box,uint reward,byte upgrade)
    {
        Validate(actor,box,reward,upgrade);
        return new PacketWriter(13).U8(2).U8(1).U16(actor).U32(box).U32(reward).U8(upgrade).Bytes();
    }

    // 0x14342FFA7, 0xB3B2 for one item or 0xB3B0 for a stack.
    public static byte[] VendingMachine(ushort actor,uint reward,uint count)
    {
        if(actor is 0 or ushort.MaxValue || reward is 0 or uint.MaxValue || count is 0 or >int.MaxValue)
            throw new ProtocolException("Invalid vending machine announcement");
        return new PacketWriter(13).U8(3).U8(1).U16(actor).U32(reward).U8(0).U32(count).Bytes();
    }

    // 0x14343034B, including the client's special sewing machine case for source 490708342.
    public static byte[] MultiBox(ushort actor,uint box,uint reward,byte upgrade)
    {
        Validate(actor,box,reward,upgrade);
        return new PacketWriter(13).U8(4).U8(1).U16(actor).U32(reward).U32(box).U8(upgrade).Bytes();
    }

    // 0x1434309E0 reads a local actor directly. 0x11324 includes the actual upgrade.
    public static byte[] UpgradedGift(ushort actor,uint box,uint reward,byte upgrade)
    {
        Validate(actor,box,reward,upgrade);
        return new PacketWriter(12).U8(7).U16(actor).U32(box).U32(reward).U8(upgrade).Bytes();
    }

    // 0x1434301A2, 0x11323. The player is named in the packet, no actor lookup.
    public static byte[] NamedGift(string name,uint box,uint reward)
    {
        if(box is 0 or uint.MaxValue || reward is 0 or uint.MaxValue)throw new ProtocolException("Invalid named gift");
        return new PacketWriter().U8(18).Block(LocalEntryPackets.NameBytes(name)).U32(box).U32(reward).Bytes();
    }

    private static void Validate(ushort actor,uint box,uint reward,byte upgrade)
    {
        if(actor is 0 or ushort.MaxValue || box is 0 or uint.MaxValue || reward is 0 or uint.MaxValue || upgrade>31)
            throw new ProtocolException("Invalid gift announcement");
    }
}
