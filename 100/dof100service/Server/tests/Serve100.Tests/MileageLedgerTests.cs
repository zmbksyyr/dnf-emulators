using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class MileageLedgerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mileage N413/N524 carry cumulative and daily earned values like the native frames",Packets);
        yield return("Mileage account limits count per period and reject the purchase beyond the quota",Limits);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Mileage catalog sells the CN limited shop from the actual PVF",LimitedShop);
    }
    // 限定商店在 etc/mileageshop_chn.etc，每行 9 项，与通用商店的 14 项不同。
    private static Task LimitedShop()
    {
        using var pvf=new Serve100.Infrastructure.Resources.PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new Serve100.Infrastructure.Resources.LocalPvfItemTemplates(pvf);var catalog=new LocalMileageCatalog(pvf,id=>items.PrepareGm(id));
        foreach(var offer in new LocalMileageOffer[]{new(1000262,490709593,1,1000),new(1000259,490709590,1,4500),new(1000271,490709595,10,100),new(1000270,490709610,1,50)})
            Check.Equal(offer,catalog.Find(offer.Sku)! with {Limits=offer.Limits});
        void Limit(uint sku,params LocalMileageLimit[] expected)=>Check.True(catalog.Find(sku)!.Limits.SequenceEqual(expected),"Limit of "+sku);
        Limit(1000258,new LocalMileageLimit(1000258,LocalCashPurchasePeriod.Lifetime,1));Limit(1000262,new LocalMileageLimit(1000262,LocalCashPurchasePeriod.Lifetime,2));
        Limit(1000257,new LocalMileageLimit(302,LocalCashPurchasePeriod.Weekly,1));Limit(1000266,new LocalMileageLimit(305,LocalCashPurchasePeriod.Daily,2));
        Limit(1000271);
        return Task.CompletedTask;
    }
    private static Task Limits()
    {
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        var offer=new LocalMileageOffer(1000266,1,1,1){Limits=[new(305,LocalCashPurchasePeriod.Daily,2)]};
        var once=LocalMileageRules.Count(System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty,offer,now);
        var twice=LocalMileageRules.Count(once,offer,now);Check.Equal(2u,twice[305].Count);
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.Count(twice,offer,now));
        Check.Equal(1u,LocalMileageRules.Count(twice,offer,now.AddDays(1))[305].Count);
        var lifetime=new LocalMileageOffer(1000258,1,1,1){Limits=[new(1000258,LocalCashPurchasePeriod.Lifetime,1)]};
        var bought=LocalMileageRules.Count(once,lifetime,now);
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.Count(bought,lifetime,now.AddYears(1)));
        return Task.CompletedTask;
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
