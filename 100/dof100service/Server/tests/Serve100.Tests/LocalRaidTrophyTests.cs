using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRaidTrophyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid trophy PVF normal pools, paid clears, shared Songs, stale list, rollback and weekly reset",Flow);
    }

    private static async Task Flow()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources).Trophies;
        Check.Equal(5,catalog.Pools.Count);
        Check.True(catalog.Pools[LocalSirocoRun.HardTicket].Finals is [100000367,100000368,100000369]);
        Check.True(catalog.Pools[LocalOzmaGuide.Ticket].Finals is [100000610,100000611,100000612]);
        // 既有四个普通奖池的 19 项未变，困难希洛克另有 6 项。
        var ordinary=catalog.Pools.Values.Where(pool=>pool.Ticket!=LocalSirocoRun.HardTicket)
            .SelectMany(pool=>pool.Choices).Where(choice=>choice.Sku>0).Select(choice=>(uint)choice.Sku).ToHashSet();
        Check.Equal(19,ordinary.Count);
        Check.Equal(6,catalog.Offers.Keys.Count(sku=>!ordinary.Contains(sku)));
        Check.Equal(25,catalog.Offers.Count);
        Check.True(catalog.Pools[10308560].Choices.Sum(x=>x.Weight)==9998);
        Check.True(catalog.Pools[LocalOzmaGuide.Ticket].Choices.Sum(x=>x.Weight)==10001);
        Check.True(catalog.Offers[10316048] is {Price:500,Item.TemplateId:10316048,Item.WeeklyDeletionDay:4,Count:1});
        Check.True(catalog.Offers[10316253] is {Price:100,Item.TemplateId:10305821,Count:45});
        Check.True(!catalog.Pools.ContainsKey(LocalSirocoRun.GuideTicket)&&!catalog.Pools.ContainsKey(LocalOzmaGuide.GuideTicket));
        var items=new LocalPvfItemTemplates(resources);
        items.PrepareGm(LocalNormalFiend.Song);
        var song=items.GetGm(LocalNormalFiend.Song)!;
        Check.True(song.AccountCommonInventory);
        var f=await LocalGmGameTests.New("trophy");
        var clock=new ActivityFixture.Clock();
        var now=clock.Now;
        var pool=catalog.Pools[10306760] with {Choices=[(1,10316253)]};
        LocalAssetsSnapshot Clear(LocalAssetsSnapshot before,uint ticket,uint dungeon,bool miss=false)
        {
            var run=Guid.NewGuid();
            string key=LocalClassicRewards.Key(run);
            var paid=before with {Receipts=before.Receipts.Add(key,new(key,"{}","{\"Finished\":true}"))};
            var table=miss?pool with {Choices=[(1,-1)]}:pool;
            return table.Credit(paid,ticket,dungeon,run,key,now);
        }
        LocalRaidTrophyView View(LocalAssetsSnapshot bag)=>LocalRaidTrophy.View(bag,0,clock.Now);
        // 三条普通王座路线使用同一张终局表。固定抽中只用于核对资格与同一局的重放。
        var ozma=catalog.Pools[LocalOzmaGuide.Ticket] with {Choices=[(1,10316048)]};
        foreach(uint throne in ozma.Finals)
        {
            var run=Guid.NewGuid();
            var key=LocalOzmaRun.Key(run);
            var cleared=f.Assets with {Receipts=f.Assets.Receipts.Add(key,new(key,"{}","{\"Finished\":true}"))};
            Check.True(View(ozma.Credit(f.Assets,ozma.Ticket,throne,run,key,now)).Rows.IsEmpty);
            Check.True(View(ozma.Credit(cleared,0,throne,run,key,now)).Rows.IsEmpty);
            foreach(uint excluded in new uint[]{100000601,100000609,LocalOzmaRun.Throne})
                Check.True(View(ozma.Credit(cleared,ozma.Ticket,excluded,run,key,now)).Rows.IsEmpty);
            var won=ozma.Credit(cleared,ozma.Ticket,throne,run,key,now);
            Check.Equal(new LocalRaidTrophyRow(run,10316048),View(won).Rows.Single());
            Check.True(ReferenceEquals(won,ozma.Credit(won,ozma.Ticket,throne,run,key,now)));
        }
        const uint boss=291100339;
        Check.True(View(Clear(f.Assets,0,boss)).Rows.IsEmpty);
        Check.True(View(Clear(f.Assets,pool.Ticket,5356)).Rows.IsEmpty);
        Check.True(View(Clear(f.Assets,pool.Ticket,boss,true)).Rows.IsEmpty);
        var first=Clear(f.Assets,pool.Ticket,boss);
        var second=Clear(first,pool.Ticket,boss);
        await f.Save(f.Account.Selected!,second);
        var screen=View(f.Assets);
        Check.Equal(2,screen.Rows.Length);
        Check.Bytes(new PacketWriter().U16(2).U32(10316253).U32(10316253).Bytes(),LocalRaidTrophyModule.ListBody(screen));
        var body=new PacketWriter().U16(0).U32(10316253).Bytes();
        Check.Equal((Index:(ushort)0,Sku:10316253u),LocalRaidTrophyModule.Read(body));
        Check.Throws<ProtocolException>(()=>LocalRaidTrophyModule.Read(body[..5]));
        var executor=new LocalRaidTrophyExecutor(f.Store,()=>catalog,new FoundationExecutor(),clock);
        var buy=new LocalRaidTrophyBuy(screen,0,10316253,1);
        async Task<string> Send(LocalRaidTrophyBuy request)=>f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!.Status;
        Check.Equal("Rejected",await Send(buy));
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(song,250,now)));
        Check.Equal(250u,LocalRaidTrophyModule.Songs(f.Assets));
        Check.Equal("Rejected",await Send(buy with {Sku=10316254}));
        Check.Equal("Rejected",await Send(buy with {Index=2}));
        Check.Equal("Rejected",await Send(buy with {View=screen with {Selection=9}}));
        var pending=await executor.ExecuteAsync(buy,f.Context,default);
        Check.True(pending.Prepared!=null);
        pending.Prepared!.Dispose();
        await f.ColdUnchanged(f.Assets);
        Check.Equal("Bought",await Send(buy));
        Check.Equal(150u,LocalRaidTrophyModule.Songs(f.Assets));
        Check.Equal(45u,f.Assets.Items.Single(r=>r.Template.TemplateId==10305821).Count);
        Check.Equal(1,View(f.Assets).Rows.Length);
        Check.Equal("Rejected",await Send(buy));
        var next=buy with {View=View(f.Assets),Sequence=2};
        clock.Now=clock.Now.AddDays(7);
        Check.True(View(f.Assets).Rows.IsEmpty);
        Check.Equal("Rejected",await Send(next));
        Check.Equal(150u,LocalRaidTrophyModule.Songs(f.Assets));
        await f.ColdUnchanged(f.Assets);
    }
}
