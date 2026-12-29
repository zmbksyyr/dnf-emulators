using System.Buffers.Binary;
using Serve100.Protocol.Native;

namespace Serve100.Protocol;

public static class LocalTitleQuestPackets
{
    public const ushort Report=409,Category=344,List=345,Clone=560;
    // 022E4AC8 / 022E4CC6 写 0 取消，022E4B0A / 022E4F7C 写称号模板，022D9190 成功后读回 U32。
    public static uint ReadClone(ReadOnlySpan<byte> body)
    {
        // 本版 C560 实帧是 U32 加 12 个零，超过通用长度探测器可裁掉的 7 字节。
        if(body.Length!=4&&(body.Length!=16||body[4..].IndexOfAnyExcept((byte)0)>=0))
            throw new ProtocolException("C560 requires one title ID");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    public static byte[] CloneResult(uint? item)=>item is {} id?new PacketWriter().U8(1).U32(id).Bytes():[0,2,0];
    private static readonly byte[] Initial=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==List).Body;

    public static (uint Quest,uint Count) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new ProtocolException("Title quest report requires a quest and count");
        return (BinaryPrimitives.ReadUInt32LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[4..]));
    }

    public static byte[] Result(uint quest,ushort? remaining)=>remaining is {} value
        ?new PacketWriter(11).U8(1).U32(quest).U16(value).U16(0).U16(0).Bytes()
        :new PacketWriter(7).U8(0).U16(7).U32(quest).Bytes();

    // 原始顺序、另两项计数和表尾的 16 字节状态保持本版初值。每个角色独立投影。
    public static byte[] Progress(Func<uint,ushort?> remaining)
    {
        var body=(byte[])Initial.Clone();
        int rows=BinaryPrimitives.ReadInt32LittleEndian(body);
        for(int i=0;i<rows;i++)
        {
            var row=body.AsSpan(4+10*i,10);
            if(remaining(BinaryPrimitives.ReadUInt32LittleEndian(row)) is {} value)
                BinaryPrimitives.WriteUInt16LittleEndian(row[4..],value);
        }
        return body;
    }

    // N344 的 22 字节基础行后跟扩展长度、扩展内容和到期时间。实物带 4 字节扩展。
    public static byte[] Book(int category,SortedDictionary<ushort,byte[]> rows)
    {
        int size=11+rows.Values.Sum(row=>row.Length==22?30:row.Length);
        var writer=new PacketWriter(size).U8(0).U16(0).I32(category).I32(rows.Count);
        foreach(var row in rows.Values)
        {
            if(row.Length==34)writer.Raw(row);
            else if(row.Length==22)writer.Raw(row).I32(0).I32(-1);
            else throw new ProtocolException("Invalid title entry size");
        }
        return writer.Bytes();
    }
    public static byte[] Physical(ushort cell,LocalBagItemView title,long? expiry)
    {
        var core=LocalAssetsPackets.ItemRow(title with {Slot=cell});
        return new PacketWriter(34).Raw(core.AsSpan(0,22)).U32(4).Raw(core.AsSpan(97,4))
            .I32(checked((int)(expiry??-1))).Bytes();
    }
    public static byte[] Entry(ushort slot,uint item)=>new PacketWriter(22).U16(slot).U32(item).U32(50000).Raw(new byte[12]).Bytes();
}
