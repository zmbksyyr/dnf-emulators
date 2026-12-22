namespace Serve100.Protocol;
public static class LocalAccountCargoPackets
{
    // AF044: C305 04C70EC5..EDA and C306 04C710DD..10F2 append no body.
    // ACK callbacks 033A4260 / 033C5B20 consume only the shared success/error envelope.
    public static void Read(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Account cargo request must have an empty body");}
    public static byte[] Accepted()=>[1];
    // C307: 03B293F0; C308: 03B34DC0. Both append exactly U32 amount.
    public static uint ReadGold(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Account cargo gold request must contain exactly one U32");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    // 现网客户端的 C308 是 8 字节分组却发 16 字节：U32 金额后跟全零尾部，比 C307 长。
    // 尾部含义未知，非零时拒绝，避免误读金额。
    public static uint ReadWithdrawGold(ReadOnlySpan<byte> body)
    {
        if(body.Length is <4 or >16||body[4..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Account cargo withdrawal must contain one U32 and an all-zero tail");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    // ACK307/308: 033A55E0 / 033CBDB0 subtract/add this amount to carried gold.
    public static byte[] GoldTransferred(uint amount)=>new PacketWriter().U8(1).U32(amount).Bytes();
}
