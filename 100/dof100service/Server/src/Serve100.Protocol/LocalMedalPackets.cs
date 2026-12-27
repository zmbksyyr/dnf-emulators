using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalMedalGemRequest(uint Medal,ushort GemSlot,uint Gem,byte Socket);

public static class LocalMedalPackets
{
    public static LocalMedalGemRequest ReadGem(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (11 or 12) || body.Length==12 && body[11]!=0)
            throw new ProtocolException("Medal gem request must contain eleven bytes and optional zero padding");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[6..]),body[10]);
    }
    public static byte[] GemAccepted()=>[1];
    public static byte[] GemRejected()=>[0,1,0];
    // NOTI13 and NOTI14: list38 / count U16 / ordinary core rows.
    // Native inventory38: medals 0..55, stackable gems 56..111.
    public static byte[] Inventory(IReadOnlyList<LocalBagItemView> medals)
    {
        if(medals.Count>112||medals.Select(row=>row.Slot).Distinct().Count()!=medals.Count
            ||medals.Any(row=>row.Slot>111 || row.Equipment!=(row.Slot<56)))
            throw new ProtocolException("Medal inventory requires distinct medal slots 0..55 and gem slots 56..111");
        var writer=new PacketWriter(3+ItemCore.Width*medals.Count).U8(38).U16(checked((ushort)medals.Count));
        foreach(var row in medals.OrderBy(row=>row.Slot))
        {
            // Native list38 medal rows use 999999998 in the amount field. The tier is
            // carried in byte10 and the four guardian-gem sockets in bytes101..108.
            var wire=row.Slot<56?row with {CountOrQuality=999999998u}:row;
            writer.Raw(ItemCore.Widen(LocalAssetsPackets.ItemRow(wire)));
        }
        return writer.Bytes();
    }
}
