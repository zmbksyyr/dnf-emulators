using System.Buffers.Binary;

namespace Serve100.Protocol;

// 对照原版：未打补丁的 37.9.13 客户端物品核心行是 153 字节（成品服 0/14 行距 153）。
// S9A1 发 119 字节，由启动器 ItemRaw119 桩把读取宽度改成 119。原生 codec 下把行补零到 153。
public static class ItemCore
{
    public const int Legacy=119, Native=153;
    public static int Width=>Serve100.Protocol.Native.NativeGameCodec.Enabled?Native:Legacy;
    public static byte[] Widen(byte[] row)
    {
        if(row.Length!=Legacy||Width==Legacy)return row;
        var wide=new byte[Native];row.CopyTo(wide,0);return wide;
    }
    public static byte[] Empty(ushort slot)
    {
        var row=new byte[Width];BinaryPrimitives.WriteUInt16LittleEndian(row,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),uint.MaxValue);return row;
    }
}
