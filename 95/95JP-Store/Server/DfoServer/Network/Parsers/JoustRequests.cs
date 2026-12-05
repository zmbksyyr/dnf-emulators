using System.Buffers.Binary;

namespace DfoServer.Network.Parsers;

internal static class JoustRequests
{
    // 1294 下注：当前客户端形状未完全确认，兼容两种：
    // - 9 字节业务体 {u8 knight,u32 slot,u32 amount}
    // - 22 字节 = 13 字节原生前缀 + 9 字节业务体（DNF90 客户端观测形状）
    public static bool TryBetting(ReadOnlySpan<byte> body, out byte knight, out uint slot, out uint amount)
    {
        knight = 0;
        slot = 0;
        amount = 0;
        var span = body;
        if (span.Length == 22) span = span[13..];
        if (span.Length != 9) return false;
        knight = span[0];
        slot = BinaryPrimitives.ReadUInt32LittleEndian(span[1..]);
        amount = BinaryPrimitives.ReadUInt32LittleEndian(span[5..]);
        return true;
    }
}
