namespace Serve100.Protocol;
public static class LocalAccountCargoPackets
{
    // AF044: C305 04C70EC5..EDA and C306 04C710DD..10F2 append no body.
    // ACK callbacks 033A4260 / 033C5B20 consume only the shared success/error envelope.
    public static void Read(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Account cargo request must have an empty body");}
    public static byte[] Accepted()=>[1];
}
