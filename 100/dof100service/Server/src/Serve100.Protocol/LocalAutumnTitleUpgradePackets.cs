using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalAutumnTitleUpgradePackets
{
    public const ushort Opcode=338;

    // 实机变更：目标格 18、称号 400330399、升阶器格 71。源格高字节为 0 时
    // 未注册长度探针的原生日志只保留 12 00 9F 8E DC 17 47。
    public static (ushort TitleSlot,uint TitleTemplate,ushort CubeSlot) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new ProtocolException("Title upgrade requires an equipment slot, template and cube slot");
        return (BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..]));
    }

    // 0302D5D0: success, ordinary mode, result template, U16, result slot, flag.
    // Window 862 uses the template directly, not the preceding N14 inventory update.
    public static byte[] Accepted(uint resultTemplate,ushort titleSlot)=>new PacketWriter(13)
        .U8(1).U8(0).U32(resultTemplate).U16(0).U32(titleSlot).U8(0).Bytes();
    public static byte[] Rejected()=>[0,19,0];
}
