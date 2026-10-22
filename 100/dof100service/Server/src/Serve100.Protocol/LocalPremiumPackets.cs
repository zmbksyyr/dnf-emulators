namespace Serve100.Protocol;

public static class LocalPremiumPackets
{
    // AF044 033F33C0: N66 subtype U16, type U8, remaining seconds U64.
    // Zero clears the flag; N1755 with zero does not clear it and is deliberately not used here.
    public static byte[] Status(byte type,ulong remaining)
    {
        if(type is not (22 or 27 or 97)||remaining>253402300799UL)throw new ProtocolException("Unsupported premium type or remaining duration");
        return new PacketWriter().U16(2).U8(type).U64(remaining).Bytes();
    }
}
