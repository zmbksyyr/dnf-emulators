namespace Serve100.Protocol;

public static class LocalSupportGuidePackets
{
    public const ushort Request=1758,Notice=1810;
    public const int FlagCount=64;

    // 37.9.13 00C2D065..00C2D09E. The first 13 bytes vary independently of the operation.
    public static (int Action,int Index) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=21)throw new ProtocolException("Invalid support request length");
        var reader=new PacketReader(body);
        reader.Raw(13);
        return (reader.I32(),reader.I32());
    }
    public static byte[] Reply(bool accepted)
    {
        var body=new byte[13];
        body[accepted?0:1]=1;
        return body;
    }
    // N1810 00C2A30C..00C2A3CE has two distinct byte arrays. Action 8 changes only the first.
    public static byte[] State(ReadOnlySpan<byte> source,ulong flags)
    {
        if(source.Length!=FlagCount+512)throw new ProtocolException("Invalid support guide projection");
        var body=source.ToArray();
        for(int i=0;i<FlagCount;i++)body[i]=(byte)((flags>>i)&1);
        return body;
    }
}
