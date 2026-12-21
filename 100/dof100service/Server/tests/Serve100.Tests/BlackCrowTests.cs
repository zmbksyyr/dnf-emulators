using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackCrowTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BlackCrow N2002 matches the native clear and retry frames byte for byte",ProgressVector);
        yield return("BlackCrow N2003/N2004/N2005 and S1853 keep the native bodies",FixedVectors);
    }

    // 成品服 20261222-002751 conn3 #3912（Boss 倒下）与 #3140（死亡重来后），各取补齐前的 39 字节。
    // 重试值 0x6B295800=1797871616 是死亡时刻的 Unix 秒（00:46:56）。
    private static Task ProgressVector()
    {
        var clear=LocalBlackCrowPackets.Progress(new(3,1,0,353,2,2,2,5,0,353730,1,1797871616));
        Check.Equal(39,clear.Length);
        Check.Bytes(Convert.FromHexString("030100000000610100000200000002000000020000000500000000000000C2650500010058296B"),clear);
        var retry=LocalBlackCrowPackets.Progress(new(2,0,0,280,2,2,1,5,0,0,1,1797871616));
        Check.Bytes(Convert.FromHexString("02000000000018010000020000000200000001000000050000000000000000000000010058296B"),retry);
        return Task.CompletedTask;
    }

    private static Task FixedVectors()
    {
        Check.Bytes([1,0,0,0,0],LocalBlackCrowPackets.Flags());
        Check.Bytes(new byte[8],LocalBlackCrowPackets.Pairs());
        Check.Bytes(new byte[10],LocalBlackCrowPackets.Shop());
        Check.Bytes(Convert.FromHexString("0101000000"),LocalBlackCrowPackets.SkillsReset(1));
        Check.Bytes([0,20,0],LocalBlackCrowPackets.Rejected(20));
        return Task.CompletedTask;
    }
}
