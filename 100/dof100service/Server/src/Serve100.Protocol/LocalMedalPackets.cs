namespace Serve100.Protocol;

public static class LocalMedalPackets
{
    // NOTI13 and NOTI14: list38 / count U16 / ordinary core rows.
    // Native inventory38: medals 0..55, stackable gems 56..111.
    public static byte[] Inventory(IReadOnlyList<LocalBagItemView> medals)
    {
        if(medals.Count>112||medals.Select(row=>row.Slot).Distinct().Count()!=medals.Count
            ||medals.Any(row=>row.Slot>111 || row.Equipment!=(row.Slot<56)))
            throw new ProtocolException("Medal inventory requires distinct medal slots 0..55 and gem slots 56..111");
        var writer=new PacketWriter(3+ItemCore.Width*medals.Count).U8(38).U16(checked((ushort)medals.Count));
        foreach(var row in medals.OrderBy(row=>row.Slot))writer.Raw(ItemCore.Widen(LocalAssetsPackets.ItemRow(row)));
        return writer.Bytes();
    }
}
