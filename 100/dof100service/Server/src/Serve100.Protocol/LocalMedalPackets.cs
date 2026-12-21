namespace Serve100.Protocol;

public static class LocalMedalPackets
{
    // NOTI13 and NOTI14: list38 / count U16 / ordinary core rows.
    // Native inventory38 has112 positions; the verified medal partition is0..55.
    public static byte[] Inventory(IReadOnlyList<LocalBagItemView> medals)
    {
        if(medals.Count>56||medals.Select(row=>row.Slot).Distinct().Count()!=medals.Count
            ||medals.Any(row=>!row.Equipment||row.Slot>55))
            throw new ProtocolException("Medal inventory requires distinct equipment slots0..55");
        var writer=new PacketWriter(3+ItemCore.Width*medals.Count).U8(38).U16(checked((ushort)medals.Count));
        foreach(var row in medals.OrderBy(row=>row.Slot))writer.Raw(ItemCore.Widen(LocalAssetsPackets.ItemRow(row)));
        return writer.Bytes();
    }
}
