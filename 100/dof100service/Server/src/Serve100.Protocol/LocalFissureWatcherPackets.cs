namespace Serve100.Protocol;

// EV143 "裂缝注视者快车道": the only captured claim is the daily-login row.
// Its request is a 16-byte body: action U8 = 1 followed by 15 zero bytes.
// The success reply is 16 bytes: U8(1), template U32, count U32, 7 zero bytes.
public static class LocalFissureWatcherPackets
{
    public const ushort ClaimOpcode=614,DailyLoginStateOpcode=538;
    public const int ClaimLength=16;
    public static void ReadDailyLoginClaim(ReadOnlySpan<byte> body)
    {
        if(body.Length!=ClaimLength)
            throw new ProtocolException("Event 143 daily-login claim requires a 16-byte body");
        if(body[0]!=1 || body[1..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Event 143 daily-login claim requires action 1 with a zero tail");
    }
    public static byte[] DailyLoginClaimed(uint templateId,uint count)
        =>new PacketWriter(16).U8(1).U32(templateId).U32(count).Raw(new byte[7]).Bytes();
}
