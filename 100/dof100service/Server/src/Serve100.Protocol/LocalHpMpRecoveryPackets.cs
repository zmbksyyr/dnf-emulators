namespace Serve100.Protocol;
/// <summary>HP/MP 恢复上报包的识别。</summary>
public static class LocalHpMpRecoveryPackets
{
    public static bool IsOrdinaryReport(ReadOnlySpan<byte> body)
    {
        _=LocalSevenBuffPackets.ReadKnownReport(body);
        return body[0]==1&&body[2]==4;
    }
}
