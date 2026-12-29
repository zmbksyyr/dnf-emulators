using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalJoustTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV2365 shared draw, two players and offline winnings",Rules);
        yield return("EV2365 C1285/86/87, N1232-35, replay, persisted bets and mail",Flow);
        yield return("EV2365 C251, N219 firework roll, cooldown, indoor rejection and Lancelot",Supplies);
        yield return("EV2365 full inbox at login, heartbeat recovery and one durable payout",Recovery);
    }

    private sealed class Town:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==120?"LocalEntryTownReady":"LocalPing"));
    }

    private static async Task Recovery()
    {
        var items=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("joust-recovery",(store,inner,clock)=>
            new LocalJoustExecutor(store,items,inner,clock.GetUtcNow));
        KeyValuePair<RouteKey,IFrameHandler> Route(ushort op)=>new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Town());
        var handlers=LocalJoustModule.Routes([Route(120),Route(1715)],f.Time).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Pulse(ushort op)
        {
            f.Frames.Clear();
            await handlers[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,[],[]),f.Context,default);
        }
        var actor=f.Account.Selected!;
        var mailbox=actor.Gameplay.Mailbox;
        for(int i=0;i<99;i++)mailbox=LocalMailboxRules.Deliver(actor.Id,mailbox,"fill:"+i,new("A","A","A",0,[]),1).Next;
        var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(490009181)!,10,f.Time.Now));
        var next=actor with {Level=50,Gameplay=actor.Gameplay with {Mailbox=mailbox}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,next,after,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        async Task<LocalJoustOutcome> Submit(ushort op,LocalJoustWager? wager=null)
            =>(LocalJoustOutcome)(await f.Session.SubmitAsync(new LocalJoustCommand(op,wager))).Outcome!;
        var first=await Submit(1285);
        var view=first.View!;
        Check.True(view.Current(f.Account));
        Check.True(!view.Current(f.Account with {Selected=next with {Id=(ushort)(next.Id+1)}}));
        Check.True(!view.Current(f.Account with {Selected=next with {Created=next.Created+1}}));
        var item=f.Assets.Items.Single(i=>i.Template.TemplateId==490009181);
        var wager=new LocalJoustWager(first.Book!.Race!.Results[24],item.Slot,5);
        Check.Equal("Changed",(await Submit(1286,wager)).Status);
        Check.Equal(100,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal("Invalid",(await Submit(1286,wager with {Amount=2})).Status);
        Check.Equal(5u,f.Assets.Items.Single(i=>i.Template.TemplateId==490009181).Count);
        f.Time.Now=f.Time.Now.AddSeconds(95);
        await Pulse(120);
        var saved=await f.Store.ReadJoustAsync(f.Account,default);
        Check.True(saved.Settled);
        Check.Equal(5u,saved.Pending[saved.Player].Count);
        Check.Equal(f.Time.Now.ToUnixTimeSeconds()+5,f.Session.Snapshot.Get<LocalJoustView>()!.Next);
        actor=f.Account.Selected!;
        mailbox=actor.Gameplay.Mailbox;
        mailbox=mailbox with {Mails=mailbox.Mails.SetItem(0,mailbox.Mails[0] with {Read=true,Deleted=true})};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
            actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}},f.Assets,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        f.Time.Now=f.Time.Now.AddSeconds(4);
        await Pulse(1715);
        Check.Equal(1,(await f.Store.ReadJoustAsync(f.Account,default)).Pending.Count);
        f.Time.Now=f.Time.Now.AddSeconds(1);
        await Pulse(1715);
        Check.Equal(0,(await f.Store.ReadJoustAsync(f.Account,default)).Pending.Count);
        await Pulse(120);
        await Pulse(1715);
        var award=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey.StartsWith("event:2365:win:",StringComparison.Ordinal));
        Check.Equal(5u,award.Attachments.Single().Asset.Count);
        Check.Equal(1,(await f.Store.ReadJoustAsync(f.Account,default)).History.Length);
    }

    private static async Task Supplies()
    {
        int roll=79999;
        var items=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("joust-supplies",(store,inner,clock)=>
            new LocalJoustExecutor(store,items,inner,clock.GetUtcNow,()=>roll++));
        var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(490009180)!,2,f.Time.Now),
            LocalGiftBoxRules.Grant(items.Get(490009189)!,1,f.Time.Now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,after,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        async Task Move(ushort area)
        {
            var actor=f.Account.Selected!;
            using var w=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor with {
                Town=38,Area=area,Revision=actor.Revision+1}},false,default);
            w.Commit();await f.Reseed(w.Proposed);
            Check.Equal(area,f.Account.Selected!.Area);
        }
        var handler=LocalJoustModule.Routes([]).Single(x=>x.Key.Opcode==251).Value;
        ushort slot=f.Assets.Items.Single(x=>x.Template.TemplateId==490009180).Slot;
        async Task Use(int effect)
        {
            f.Frames.Clear();
            byte[] data=[..BitConverter.GetBytes(490009180),..BitConverter.GetBytes(slot)];
            var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,251,1,false,data,[]),f.Context,default);
            Check.True(result.Outcome==(effect<0?"LocalJoustFireworkRejected":"LocalJoustFireworkUsed"),result.Detail??"");
            if(effect<0){Check.True(f.Frames.All(x=>x.Opcode!=219));return;}
            Check.Bytes([1,..BitConverter.GetBytes(slot),(byte)effect],f.Frames.Single(x=>x.Opcode==251).Body);
            Check.Bytes([..BitConverter.GetBytes(f.Account.Selected!.Id),..BitConverter.GetBytes(490009180),(byte)effect],
                f.Frames.Single(x=>x.Opcode==219).Body);
        }
        await Move(1);
        await Use(-1);
        await Move(0);
        await Use(0);
        await Use(-1);
        f.Time.Now=f.Time.Now.AddMilliseconds(800);
        await Use(1);
        Check.Equal(80001,roll);
        Check.True(!f.Assets.Items.Any(x=>x.Template.TemplateId==490009180));
        Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==490009190).Count);
        var disguise=f.Assets.Items.Single(x=>x.Template.TemplateId==490009189);
        var definition=new LocalDisguiseDefinition(disguise.Template,[new(2,110271,300)]);
        var use=new LocalPotionUseCommand(44,disguise.Slot,0,1,490009189,0);
        Check.True(LocalDisguiseRules.Supported(use.TemplateId));
        var spent=LocalDisguiseRules.Consume(f.Account,f.Assets,use,definition,1000);
        var receipt=new LocalDisguiseState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,use,
            spent.Revision,spent.AccountRevision,1000,38,0);
        var applied=LocalDisguiseRules.Apply(f.Account,spent,receipt,new(211,2,110271,490009189),definition,1001);
        Check.Equal(1301L,applied.EndsAt);
    }

    private static Task Rules()
    {
        var book=LocalJoustRules.Visit(new(){Player="a"},100,1,true);
        var race=book.Race!;
        Check.Equal(8,race.Roster.Distinct().Count());
        Check.True(race.Roster.Contains(race.Hidden));
        Check.Equal(1,race.Phase(9999));
        int[] a=new int[12],b=new int[12];
        a[race.Results[24]]=10;
        b[race.Results[26]]=40;
        book=book with {Race=race with {First=101},Votes=new(){["a"]=a,["b"]=b}};
        book=LocalJoustRules.Visit(book,196,1,false);
        Check.Equal(40u,book.Pending["a"].Count);
        Check.True(!book.Pending.ContainsKey("b"));
        Check.Equal(7,book.Wins.Sum(n=>(int)n));
        Check.Equal(7,book.Losses.Sum(n=>(int)n));
        book=LocalJoustRules.Visit(book,211,1,true);
        Check.Equal((ushort)2,book.Race!.Number);
        Check.Equal(0,book.Votes.Count);
        Check.Equal(1,book.History.Length);
        Check.Equal(40u,LocalJoustRules.Visit(book,212,2,true).Pending["a"].Count);
        return Task.CompletedTask;
    }

    private static async Task Flow()
    {
        var items=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("joust",(store,inner,clock)=>
            new LocalJoustExecutor(store,items,inner,clock.GetUtcNow));
        var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(items.Get(490009181)!,1000,f.Time.Now),
            LocalGiftBoxRules.Grant(items.Get(490009182)!,5,f.Time.Now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=50},after,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var routes=LocalJoustModule.Routes([]).ToDictionary(k=>k.Key.Opcode,k=>k.Value);
        async Task Request(ushort op,string status,byte knight=0,int slot=0,int amount=0)
        {
            f.Frames.Clear();
            byte[] data=op==1286?[..new byte[13],knight,..BitConverter.GetBytes(slot),..BitConverter.GetBytes(amount)]:new byte[13];
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,data,[]);
            Check.True(((IBodyProbe)routes[op]).Accepts(packet));
            Check.True(!((IBodyProbe)routes[op]).Accepts(packet with {Body=data[..^1]}));
            var result=await routes[op].HandleAsync(packet,f.Context,default);
            Check.True(result.Outcome=="LocalJoust"+status,result.Outcome+" "+result.Detail);
            Check.Equal(status=="Invalid"?0:1,(int)Body(op)[0]);
        }
        byte[] Body(ushort op)=>f.Frames.Single(x=>x.Opcode==op).Body;
        int Count(uint template)=>f.Account.Selected!.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments)
            .Where(a=>a.Asset.Template.TemplateId==template).Sum(a=>(int)a.Asset.Count);
        int normal=f.Assets.Items.Single(i=>i.Template.TemplateId==490009181).Slot;
        int limited=f.Assets.Items.Single(i=>i.Template.TemplateId==490009182).Slot;
        await Request(1286,"Invalid",1,limited,5);
        await Request(1285,"Ready");
        Check.Bytes([1,0,1],Body(1232));
        Check.Equal(90,Body(1233).Length);
        Check.Equal(46,Body(1234).Length);
        var original=await f.Store.ReadJoustAsync(f.Account,default);
        byte champion=original.Race!.Results[24];
        await Request(1285,"Ready");
        Check.True(!f.Frames.Any(x=>x.Opcode==1232));
        await Request(1286,"Invalid",champion,normal,2);
        await Request(1286,"Invalid",12,limited,2);
        await Request(1286,"Changed",champion,limited,5);
        await Request(1286,"Replayed",champion,limited,5);
        Check.Equal(5,BitConverter.ToInt32(Body(1234),2));
        await Request(1286,"Invalid",champion,normal,996);
        Check.Equal(5,Count(490009180));
        Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==490009182));
        f.Time.Now=f.Time.Now.AddSeconds(45);
        await Request(1286,"Invalid",champion,normal,1);
        await Request(1285,"Ready");
        Check.Bytes([1,0,2],Body(1232));
        f.Time.Now=f.Time.Now.AddSeconds(5);
        await Request(1285,"Ready");
        Check.Bytes([1,0,3],Body(1232));
        Check.Bytes([1,0,0,..original.Race.Results],Body(1235));
        f.Time.Now=f.Time.Now.AddSeconds(45);
        await f.Reseed(f.Account);
        await Request(1285,"Changed");
        Check.Bytes([1,0,4],Body(1232));
        Check.Bytes([1,0,3,..original.Race.Results],Body(1235));
        await Request(1287,"Ready");
        Check.Equal(3505,Body(1287).Length);
        Check.Equal(champion,Body(1287)[7]);
        Check.Equal(5,Count(490009181));
        f.Time.Now=f.Time.Now.AddSeconds(15);
        // Another player starts the following race while we only read the history.
        var previous=await f.Store.ReadJoustAsync(f.Account,default);
        var following=LocalJoustRules.Visit(previous,f.Time.Now.ToUnixTimeSeconds(),previous.Season,true);
        await f.Store.SaveJoustAsync(f.Account,following,default);
        await Request(1287,"Ready");
        Check.True(!f.Frames.Any(x=>x.Opcode is 1232 or 1233));
        await Request(1286,"Invalid",following.Race!.Roster.Intersect(original.Race.Roster).First(),normal,1);
        Check.Equal(1000u,f.Assets.Items.Single(i=>i.Template.TemplateId==490009181).Count);
        await Request(1285,"Ready");
        Check.Bytes([2,0,1],Body(1232));
        Check.Equal(0,BitConverter.ToInt32(Body(1234),2));
        Check.Equal(5,Count(490009181));
        Check.Equal(1,(await f.Store.ReadJoustAsync(f.Account,default)).History.Length);
    }
}
