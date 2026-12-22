using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalMythConversionRequest(ushort Slot,uint Template,ushort Ticket);

/// <summary>C1908 神话变换：列表 0、装备格、装备编号、凭证格。</summary>
public static class LocalMythConversionPackets
{
    public const ushort Opcode=1908;
    public static LocalMythConversionRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<9||body[0]!=0||body[9..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid mythology conversion");
        var request=new LocalMythConversionRequest(BinaryPrimitives.ReadUInt16LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[3..]),BinaryPrimitives.ReadUInt16LittleEndian(body[7..]));
        return request.Template==0||request.Slot==request.Ticket?throw new ProtocolException("Invalid mythology conversion"):request;
    }
    /// <summary>成功码后是 U32 结果、U8 列表、U16 格子，客户端按这个位置查新装备，所以要先更新背包。</summary>
    public static byte[] Converted(ushort slot)
    {
        var body=new byte[12];
        body[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),slot);
        return body;
    }
}
