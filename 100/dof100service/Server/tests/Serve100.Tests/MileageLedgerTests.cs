using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MileageLedgerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mileage N413/N524 carry cumulative and daily earned values like the native frames",Packets);
        yield return("Mileage account limits count per period and reject the purchase beyond the quota",Limits);
        yield return("Mileage online mission projects idle town time and claims only once",OnlineMission);
        yield return("Mileage schedule excludes login before opening and idle seconds outside its window",Scheduled);
        yield return("Mileage C1911 achievement tiers, N2091, N2092 and repeated claim",Achievement);
    }

    private sealed class Catalog:ILocalActivityCatalog,ILocalMileageCatalog
    {
        public LocalMileageOffer? Find(uint sku)=>null;
        public uint BagAmount(uint templateId)=>0;
        public bool Recommended(uint dungeon,byte level)=>false;
        public int? Rarity(uint template)=>null;
    }
    private static async Task Achievement()
    {
        await using var f=await ActivityFixture.New("mileage-achievement",(store,inner,clock)=>{
            store.BindActivityCatalog(new Catalog());
            return new LocalMileageExecutor(store,new Catalog(),_=>null,_=>null,inner,clock.GetUtcNow);
        });
        var handler=LocalNativeGapModule.Routes([],f.Store).Single(p=>p.Key.Opcode==1911).Value;
        async Task<byte[]> Claim(ushort sequence,bool success)
        {
            var body=new byte[21];body[13]=2;body[17]=19;
            f.Frames.Clear();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1911,sequence,false,body,[]),f.Context,default);
            Check.Equal(success?0:1,BitConverter.ToInt32(f.Frames[0].Body,1));
            Check.Equal(success,f.Frames.Any(p=>p.Opcode==524));
            return f.Frames.Single(p=>p.Opcode==2091).Body;
        }
        long balance=f.Assets.Mileage;
        var empty=await Claim(1,false);
        Check.True(empty.AsSpan(128,420).IndexOfAnyExcept((byte)0)<0);
        // 仅本用例提供两个在线时长档，生产 PVF 没有该成就定义。
        const string table="""
            [mission info] [mission index] 4 [mission type] `accumulate time` [/mission info]
            [achievement info] [achievement index] 19 [achievement group] `test` [achievement type] `accumulate time`
            [achievement reward] 10800 20 14400 30 [/achievement reward] [/achievement info]
            """;
        var rows=LocalMileageCatalog.Achievements(table);
        Check.Equal(1,rows.Length);
        Check.Equal(0,LocalMileageCatalog.Achievements(table.Replace("[achievement reward]","[condition list] 1 [/condition list] [achievement reward]")).Length);
        f.Store.BindMileageAchievements(rows);
        await Claim(2,false);
        var old=await f.Store.ReadMileageStateAsync(f.Account,default);
        f.Time.Now=f.Time.Now.AddHours(4);
        var current=await f.Store.ReadMileageStateAsync(f.Account,default);
        Check.Equal(10800,current.Progress[3]);
        Check.Equal(14400,current.Achievements.Single().Progress);
        var delta=LocalMileageLedger.Delta(old,current);
        Check.Equal(32,delta.Length);
        Check.Equal(1,BitConverter.ToInt32(delta,0));
        Check.Equal(4,BitConverter.ToInt32(delta,4));
        Check.Equal(1,BitConverter.ToInt32(delta,16));
        Check.Equal(19,BitConverter.ToInt32(delta,20));
        Check.Equal(14400,BitConverter.ToInt32(delta,24));
        Check.Equal(0,LocalMileageLedger.Delta(current,current).Length);
        var first=await Claim(3,true);
        Check.Equal(19,BitConverter.ToInt32(first,128));
        Check.Equal(1,BitConverter.ToInt32(first,136));
        await Claim(3,false);
        Check.Equal(balance+20,f.Assets.Mileage);
        var second=await Claim(4,true);
        Check.Equal(2,BitConverter.ToInt32(second,136));
        await Claim(5,false);
        Check.Equal(balance+50,(await f.Store.ReadAssetsAsync(f.Account,default)).Mileage);
        Check.Equal(2,(await f.Store.ReadMileageStateAsync(f.Account,default)).Achievements.Single().Claimed);
    }
    private static async Task Scheduled()
    {
        long start=new ActivityFixture.Clock().Now.ToUnixTimeSeconds()+3600;
        LocalFestivalCalendar.Load(System.Text.Json.JsonSerializer.Serialize(new
        {
            ActivityOverrides=new[]{new LocalFestivalCalendar.Setting(2602,"scheduled",start,start+7200)}
        }));
        try
        {
            await using var f=await ActivityFixture.New("mileage-scheduled",(store,inner,_)=>{
                store.BindActivityCatalog(new Catalog());
                return inner;
            });
            f.Time.Now=f.Time.Now.AddSeconds(3601);
            var first=await f.Store.ReadMileageStateAsync(f.Account,default);
            Check.Equal(0,first.Progress[0]);
            Check.Equal(1,first.Progress[3]);
            f.Time.Now=f.Time.Now.AddHours(3);
            Check.Equal(7200,(await f.Store.ReadMileageStateAsync(f.Account,default)).Progress[3]);
            Check.True(!await f.Store.ClaimMileageMissionAsync(f.Account,4,default));
        }
        finally{LocalFestivalCalendar.Load(null);}
    }
    private static async Task OnlineMission()
    {
        await using var f=await ActivityFixture.New("mileage-online",(store,inner,_)=>{
            store.BindActivityCatalog(new Catalog());
            return inner;
        });
        f.Time.Now=f.Time.Now.AddSeconds(10799);
        var partial=await f.Store.ReadMileageStateAsync(f.Account,default);
        Check.Equal(10799,partial.Progress[3]);
        Check.True(!await f.Store.ClaimMileageMissionAsync(f.Account,4,default));
        f.Time.Now=f.Time.Now.AddSeconds(1);
        Check.True(await f.Store.ClaimMileageMissionAsync(f.Account,4,default));
        Check.True(!await f.Store.ClaimMileageMissionAsync(f.Account,4,default));
        var claimed=await f.Store.ReadMileageStateAsync(f.Account,default);
        Check.Equal(10800,claimed.Progress[3]);
        Check.Equal(partial.Points+50,claimed.Points);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Mileage catalog sells the CN limited shop from the actual PVF",LimitedShop);
    }
    // 限定商店在 etc/mileageshop_chn.etc，每行 9 项，与通用商店的 14 项不同。
    private static Task LimitedShop()
    {
        using var pvf=new Serve100.Infrastructure.Resources.PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        Check.Equal(0,LocalMileageCatalog.Achievements(pvf).Length);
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
