using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalMonsterCardPackets
{
    public const ushort Upgrade=595;
    public const ushort Bind=406;
    // 013DFEBB、0214E0F6、0215025D 的卡片格均不带容器号。同格多选保留原序。
    public static (ushort Source,ImmutableArray<ushort> Picks) ReadBind(ReadOnlySpan<byte> body)
    {
        if(body.Length<3||body[2] is <2 or >5||body.Length!=3+2*body[2])
            throw new ProtocolException("C406 requires a tool and 2..5 card slots");
        var slots=ImmutableArray.CreateBuilder<ushort>(body[2]);
        for(int at=3;at<body.Length;at+=2)slots.Add(BinaryPrimitives.ReadUInt16LittleEndian(body[at..]));
        return (BinaryPrimitives.ReadUInt16LittleEndian(body),slots.MoveToImmutable());
    }
    // 0214A630 先逐张取原图、删除材料，再读一个结果和合并后的堆叠总量。
    public static byte[] Bound(ushort tool,ImmutableArray<ushort> picks,ushort result,uint card,uint count,byte stage,bool higher)
    {
        var body=new PacketWriter().U8(1).U16(tool).U8((byte)picks.Length);
        foreach(ushort slot in picks)body.U16(slot);
        return body.U8(1).U16(result).U32(card).U32(count).U8(stage).U8(higher?(byte)1:(byte)0).Bytes();
    }
    // 本版 1413DFE80、142158350 均逐格写容器和背包位置。
    public static (ushort Source,ImmutableArray<ushort> Picks) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<4||body[0]!=0||body[3] is <1 or >3||body.Length!=4+3*body[3])
            throw new ProtocolException("C595 requires a bag card and 1..3 materials");
        var slots=ImmutableArray.CreateBuilder<ushort>(body[3]);
        for(int at=4;at<body.Length;at+=3)
        {
            if(body[at]!=0)throw new ProtocolException("C595 material is outside inventory");
            slots.Add(BinaryPrimitives.ReadUInt16LittleEndian(body[(at+1)..]));
        }
        return (BinaryPrimitives.ReadUInt16LittleEndian(body[1..]),slots.MoveToImmutable());
    }
    // 1413D8405..8427 和 1421552E5..5306：本版两个接收点都只读结果、卡号和当前级。
    public static byte[] Upgraded(bool success,uint card,byte stage)
        =>new PacketWriter().U8(1).U8(success?(byte)1:(byte)0).U32(card).U8(stage).Bytes();
}
