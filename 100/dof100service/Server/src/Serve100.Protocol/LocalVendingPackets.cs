using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalVendingPackets
{
    public const ushort Opcode=215;
    // 049F4026..405E 发界面机台序号+1、次数 1、硬币槽。ACK 033E7539..7570。
    public static (uint Machine,ushort Slot) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=10||BinaryPrimitives.ReadUInt32LittleEndian(body[4..])!=1)
            throw new ProtocolException("C215 requires one vending draw");
        return (BinaryPrimitives.ReadUInt32LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
    }
    public static byte[] Granted(ushort slot,uint left,uint reward,uint count,IReadOnlyList<LocalBagItemView> changed,uint? coin)
    {
        // ACK 使用实际入包后的绝对行。抽中复活币时同样使用钱包格 1 的绝对余额。
        var rows=LocalAssetsPackets.OrdinaryBagUpdate(null,changed,coin);
        var packet=new PacketWriter().U8(1).U16(slot).U32(left).U32(reward).U32(count).U32(0).U32(0)
            .U16(BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(1)));
        for(int i=3;i<rows.Length;i+=ItemCore.Width)packet.U8(0).Raw(rows.AsSpan(i,ItemCore.Width));
        return packet.Bytes();
    }
}
