using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class MileageLedgerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mileage N413/N524 carry cumulative and daily earned values like the native frames",Packets);
    }

    // 成品服 20261222-012611 #1554、#1592、#1625（N524）与 #1602（N413），取补齐前的长度。
    private static Task Packets()
    {
        Check.Bytes(Convert.FromHexString("000000000031000000310000003100000000000000000000"),LocalMileagePackets.Change(0,49,49,49));
        Check.Bytes(Convert.FromHexString("003100000078010000780100007801000000000000000000"),LocalMileagePackets.Change(49,376,376,376));
        Check.Bytes(Convert.FromHexString("007801000000010000780100007801000000000000000000"),LocalMileagePackets.Change(376,256,376,376));
        Check.Bytes(Convert.FromHexString("00780100007801000078010000000000"),LocalMileagePackets.Login(376,376,376));
        // 东八区 06:00 换日：12-22 01:41 记为 20261221。
        Check.Equal(20261221,LocalMileageLedger.Day(new(2026,12,22,1,41,23,TimeSpan.FromHours(8))));
        Check.Equal(20261222,LocalMileageLedger.Day(new(2026,12,22,6,0,0,TimeSpan.FromHours(8))));
        return Task.CompletedTask;
    }
}
