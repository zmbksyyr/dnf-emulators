using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WatcherBoxTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Watcher PVF gauge boxes, C507 action294, one debit, cooldown, replay and cap",Transaction);
    }
    private sealed class Other:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new RouteResult("Other"));}
    }
    private static async Task Transaction()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new Dictionary<uint,int>{{490709379,30000},{490709380,50000},{490022948,100000},{490022949,30000},
            {490023472,10000},{490023473,50000},{490023681,10000}};
        items.Prepare(catalog.Keys);
        foreach(var (id,value) in catalog)
        {
            Check.True(items.Get(id) is not null,id.ToString());
            Check.Equal(new LocalWatcherBoxDefinition(value,300000,1000),items.GetWatcherBox(id)!);
        }
        Check.True(items.GetWatcherBox(7454)==null);
        await using var f=await ActivityFixture.New("watcherbox",(store,inner,clock)=>
            new LocalWatcherBoxExecutor(store,items.GetWatcherBox,inner,()=>clock.Now.ToUnixTimeMilliseconds()));
        var plan=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            [LocalGiftBoxRules.Grant(items.Get(490022949)!,2,f.Time.Now),LocalGiftBoxRules.Grant(items.Get(490022948)!,3,f.Time.Now)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var other=new Other();
        var handler=LocalWatcherBoxModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),other)]).Single().Value;
        ushort Slot(uint id)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==id).Slot;
        ushort box=Slot(490022949),large=Slot(490022948);
        async Task Call(ushort seq,ushort slot,uint action=294,uint reserved=0)
        {
            f.Frames.Clear();
            byte[] body=new PacketWriter().U16(slot).U8(0).U32(reserved).U32(action).U32(0).U32(0).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,f.Context,default);
        }
        void Balance(int value)
        {
            Check.Equal(value,f.Account.Selected!.Gameplay.Progression.WatcherGauge);
            Check.Bytes(LocalFissureWatcherPackets.Balance(value),f.Frames.Single(x=>x.Opcode==2086).Body);
        }
        await Call(10,box,58);Check.Equal(1,other.Calls);Check.Equal(0,f.Frames.Count);
        await Call(10,box);Balance(0);Check.Equal((byte)0,f.Frames[0].Body[0]);
        var actor=f.Account.Selected!;
        var quests=actor.Gameplay.Quests;
        actor=actor with {Gameplay=actor.Gameplay with
            {Quests=quests with {Cleared=quests.Cleared.SetItem(12483,1)}}};
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,f.Assets,default))
        {save.Commit();await f.Reseed(save.ProposedAccount);}
        Check.True(LocalWisdomRules.WatcherUnlocked(f.Account.Selected!));
        await Call(10,box,reserved:1);Balance(0);Check.Equal((byte)0,f.Frames[0].Body[0]);
        await Call(11,box);Balance(30000);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{507,14,2086}));
        Check.Bytes(LocalQuestTicketPackets.Accepted(new(box,0,0,294,0,0)),f.Frames[0].Body);
        await Call(12,box);Balance(30000);Check.Equal((byte)0,f.Frames[0].Body[0]);
        await Call(13,large);Balance(130000);
        f.Time.Now=f.Time.Now.AddSeconds(1);
        await Call(11,box);Balance(130000);Check.Equal((byte)0,f.Frames[0].Body[0]);
        await Call(12,box);Balance(160000);Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.Slot==box));
        await Call(14,large);Balance(260000);
        f.Time.Now=f.Time.Now.AddSeconds(1);
        await Call(15,large);Balance(260000);Check.Equal((byte)0,f.Frames[0].Body[0]);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Slot==large).Count);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
}
