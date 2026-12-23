namespace Serve100.Protocol;

/// <summary>史诗祈愿。C1346 由客户端 01BC2F90 写出，N1280 由 01BC2840 读取，ACK1346 只决定弹“成功／失败”。</summary>
public static class LocalEpicWishPackets
{
    public const ushort UpdateOpcode=1346,ListOpcode=1280;
    public const int MaximumItems=5;
    /// <summary>客户端有两张互相独立的祈愿单，编号 0 和 1。</summary>
    public const byte Lists=2;
    // U8 祈愿单、U8 数量、U32 物品编号×数量。
    public static (byte List,uint[] Items) ReadUpdate(ReadOnlySpan<byte> body)
    {
        if(body.Length<2||body[0]>=Lists||body[1]>MaximumItems||body.Length!=2+body[1]*4)
            throw new ProtocolException("Epic wish update differs from the native writer");
        var items=new uint[body[1]];
        // 空格子是客户端自己写的 -1，要原样保存、原样下发。
        for(int i=0;i<items.Length;i++)items[i]=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body[(2+i*4)..]);
        return(body[0],items);
    }
    public static byte[] Result(bool accepted)=>[accepted?(byte)1:(byte)0];
    /// <summary>首字节既是组数也决定清空范围：只有等于 2 时客户端才先清掉全部旧单，所以固定发两组。</summary>
    public static byte[] List(IReadOnlyList<uint> first,IReadOnlyList<uint> second)
    {
        var writer=new PacketWriter(45).U8(Lists);
        for(byte list=0;list<Lists;list++)
        {
            var items=list==0?first:second;
            if(items.Count>MaximumItems)throw new ProtocolException("Epic wish list exceeds the native window");
            writer.U8(list).U8((byte)items.Count);
            foreach(uint item in items)writer.U32(item);
        }
        return writer.Bytes();
    }
}
