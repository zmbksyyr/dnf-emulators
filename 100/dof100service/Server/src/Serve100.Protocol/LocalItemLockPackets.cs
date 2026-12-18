namespace Serve100.Protocol;

// 成品服样本（3060 第10批）：C1/267、C1/705 请求 8B `00 13 00..`（U8 背包号 + U16 格子），
// S1 回 `01 00 13 00..`（U8 结果 + U8 背包号 + U16 格子）；S0/251 `01 00 00 13 00 01 00 00`
// 推断为 U16 条数 + 每条 [U8 背包号, U16 格子, U8 状态, U16 0]，登录时也会下发。
public static class LocalItemLockPackets
{
    public static (byte List,ushort Slot) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is <1 or >8||body.Length>3&&body[3..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Unexpected item lock request shape");
        Span<byte> padded=stackalloc byte[3];body[..Math.Min(3,body.Length)].CopyTo(padded);
        return (padded[0],(ushort)(padded[1]|padded[2]<<8));
    }
    public static byte[] Reply(bool success,byte list,ushort slot)
        =>[(byte)(success?1:0),list,(byte)slot,(byte)(slot>>8),0,0,0,0];
    public static byte[] Protections(IReadOnlyCollection<(byte List,ushort Slot)> rows)
    {
        var writer=new PacketWriter(2+6*rows.Count).U16(checked((ushort)rows.Count));
        foreach(var (list,slot) in rows)writer.U8(list).U16(slot).U8(1).U16(0);
        return writer.Bytes();
    }
}
