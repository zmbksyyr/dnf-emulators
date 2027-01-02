namespace Serve100.Protocol;

public static class LocalSewingPackets
{
    public static (byte Action,ushort Source,ushort Thread) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5)throw new ProtocolException("C208 requires an action and two slots");
        var reader=new PacketReader(body);
        return (reader.U8(),reader.U16(),reader.U16());
    }
    public static byte[] Opened(byte action,ushort source,ushort thread,byte[] item)
    {
        if(item.Length is not (ItemCore.Native or ItemCore.Legacy))throw new ProtocolException("Invalid sewing reward");
        // ACK208 always carries one full item core. Avatar sockets follow separately in N13.
        var writer=new PacketWriter(162).U8(1).U8(action).U8(0).U16(source).U16(thread).U16(1).Raw(item);
        return writer.Raw(new byte[ItemCore.Native-item.Length]).Bytes();
    }
    public static byte[] Rejected()=>[0,20,0];
}
