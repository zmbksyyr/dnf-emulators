namespace Serve100.Protocol;

public static class LocalDungeonSpecialRewardPackets
{
    // Matching100 class0 registration: AFE60D/AFE612 -> AFE7C0 via 3A40B60 -> 3A459B0.
    // AFE808/AFE82E/AFE83D read U8 rows, then U32 dungeon and U8 current remaining.
    // Selector 272F707..272F758 displays the value directly and marks zero exhausted.
    // This is separate from the class1/1734 equipment acknowledgement.
    public const ushort CountNotification=1734;
    public static byte[] GhentRemaining(byte remaining)
    {
        if(remaining>32)throw new ProtocolException("Special reward remaining count exceeds its supported limit");
        return new PacketWriter(6).U8(1).U32(100000002).U8(remaining).Bytes();
    }
}
