using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalWeiyangPackets
{
    public const ushort Opcode=1782;
    // CN100 keeps twelve opaque bytes before the six-byte compass action.
    // In 042118 the select prefix is all zero, the entry prefix is not.
    public static (byte Mode,ushort Slot) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (18 or 32)||body[12]!=0||body[13]>2||body[18..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Weiyang action");
        uint slot=BinaryPrimitives.ReadUInt32LittleEndian(body[14..]);
        if(slot>=100)throw new ProtocolException("Invalid compass slot");
        return (body[13],(ushort)slot);
    }
    public static byte[] Reply(byte mode,ushort slot,byte error=0)
    {
        var result=new byte[16];result[0]=1;result[1]=error;result[5]=mode;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(6),slot);
        return result;
    }
    public static byte[] Inventory(IReadOnlyList<byte[]> items)
    {
        if(items.Count>100)throw new ProtocolException("Too many compasses");
        var bytes=new byte[3+153*items.Count];bytes[0]=48;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1),(ushort)items.Count);
        for(int i=0;i<items.Count;i++)Copy(items[i],bytes.AsSpan(3+153*i));
        return bytes;
    }
    private static void Copy(ReadOnlySpan<byte> core,Span<byte> destination)
    {
        if(core.Length!=153)throw new ProtocolException("Invalid compass item core");
        core.CopyTo(destination);
        // A locally issued untraded 490015175 may omit the trade marker.
        if(BinaryPrimitives.ReadUInt32LittleEndian(core[2..])==490015175&&destination[10]==0)destination[10]=32;
    }
    public static byte[] Deleted(ushort slot)
    {
        var item=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(item,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(2),uint.MaxValue);
        return Inventory([item]);
    }
    public static byte[] Selection(ReadOnlySpan<byte> core)
    {
        var result=new byte[160];Copy(core,result.AsSpan(1));return result;
    }
    public static byte[] RunState(ReadOnlySpan<byte> core,byte population,byte floor=1,byte follower=0,ushort power=0)
    {
        if(core.Length!=153)throw new ProtocolException("Invalid compass item core");
        var result=new byte[24];core.Slice(128,8).CopyTo(result);
        result[8]=population;result[9]=follower;result[10]=floor;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14),power);
        return result;
    }

    public const ushort FundingOpcode=1891;
    /// <summary>C1891 设置司南众筹价：12 字节前缀、1 字节零、价格。</summary>
    public static uint ReadFunding(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (17 or 32)||body[12]!=0||body[17..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Weiyang funding price");
        int price=BinaryPrimitives.ReadInt32LittleEndian(body[13..]);
        if(price<0)throw new ProtocolException("Invalid Weiyang funding price");
        return (uint)price;
    }
    // N2051：成员编号 U16、空 U16、价格 U32。
    public static byte[] Funding(ushort member,uint price)
        =>new PacketWriter(16).U16(member).U16(0).U32(price).Raw(new byte[8]).Bytes();
}
