using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalProperDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV374 weekly clears, deadline, grade and one bonus",Rules);
        yield return("EV374 C680 and N1616 use committed recommended clears and reward mail",Flow);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("EV374 PVF guide clears refresh N1616 without cards and enable one weekly claim",Guides);
    }

    private static async Task Guides()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var catalog=new LocalActivityCatalog(pvf,null);
        await using var f=await ActivityFixture.New("proper-guides",(store,inner,clock)=>
            new LocalProperDungeonExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        f.Store.BindActivityCatalog(catalog);
        async Task Death(uint dungeon,bool cleared,bool dummy=false)
        {
            string key="dungeon-death:"+Guid.NewGuid().ToString("N");
            var row=new LocalRewardReceipt(key,JsonSerializer.Serialize(new{Dungeon=dungeon,Dummy=dummy}),
                JsonSerializer.Serialize(new{DungeonCleared=cleared}));
            var after=f.Assets with {Receipts=f.Assets.Receipts.Add(key,row)};
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=100},after,default);
            write.Commit();
            await f.Reseed(write.ProposedAccount);
        }
        await Death(LocalWisdomRules.Watcher,false);
        await Death(LocalWisdomRules.Watcher,true,dummy:true);
        await Death(100000178,true); // 普通推荐图还要等翻牌结算收据
        Check.Equal(0,(await f.Store.ReadProperDungeonAsync(f.Account,default)).Clears[0]);
        int clears=0;
        foreach(uint dungeon in new[]{LocalWisdomRules.Watcher,LocalWisdomRules.EndGuide,LocalWisdomRules.Dungeon})
        {
            Check.True(catalog.Recommended(dungeon,100),dungeon.ToString());
            await Death(dungeon,true);
            var run=LocalDungeonState.Empty with {DungeonCleared=true,Definition=new(dungeon,100,0,0,0,new(0,0,1,[]))};
            var outcome=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,f.Account,f.Assets,run,1){DungeonClearCommitted=true};
            f.Frames.Clear();
            await LocalDungeonCombatModule.ProjectDeathAsync(outcome,new LocalGameplayRulesTests.QuestCatalog(),f.Context,42,default);
            Check.Equal(++clears,BitConverter.ToInt32(f.Frames.Single(p=>p.Opcode==1616).Body,1));
            Check.True(!LocalActivityFacts.Collect(f.Account,f.Assets,f.Account.Selected!,f.Assets,null,catalog).Any(x=>x.Type==5));
        }
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,680,43,false,
            new[]{374,1,0}.SelectMany(BitConverter.GetBytes).ToArray(),[]);
        Check.Equal("LocalProperDungeonChanged",(await LocalProperDungeonModule.HandleAsync(packet,f.Context,default)).Outcome);
        Check.Equal("LocalProperDungeonInvalid",(await LocalProperDungeonModule.HandleAsync(packet,f.Context,default)).Outcome);
        Check.Equal(490023680u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
    }

    private static Task Rules()
    {
        DateTimeOffset start=new(2026,12,24,6,0,0,TimeSpan.FromHours(8));
        LocalProperDungeonState Visit(LocalProperDungeonState s,DateTimeOffset now,int count)
            =>LocalProperDungeonRules.Visit(s,now,count);
        var state=Visit(new(),start,2);
        state=Visit(state,start.AddDays(7).AddSeconds(-1),1);
        Check.Throws<InvalidDataException>(()=>LocalProperDungeonRules.Claim(state,new(1,0),16));
        state=Visit(state,start.AddDays(7),2);
        Check.Equal(1,state.Slot);
        Check.Throws<InvalidDataException>(()=>LocalProperDungeonRules.Claim(state,new(1,1),17));
        state=Visit(state,start.AddDays(21),3);
        Check.Equal(3,state.Slot);
        state=LocalProperDungeonRules.Claim(state,new(1,3),17).Next;
        Check.Throws<InvalidDataException>(()=>LocalProperDungeonRules.Claim(state,new(2),17));
        state=LocalProperDungeonRules.Claim(state,new(1,0),17).Next;
        var bonus=LocalProperDungeonRules.Claim(state,new(2),17);
        Check.Equal(490023686u,bonus.Prize.Item);
        Check.Throws<InvalidDataException>(()=>LocalProperDungeonRules.Claim(bonus.Next,new(2),17));
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalActivityCatalog
    {
        public bool Recommended(uint dungeon,byte level)=>dungeon==100000151;
        public int? Rarity(uint template)=>null;
    }
    private static async Task Flow()
    {
        await using var f=await ActivityFixture.New("proper-dungeon",(store,inner,clock)=>
            new LocalProperDungeonExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        f.Store.BindActivityCatalog(new Catalog());
        async Task Play(int count,uint dungeon=100000151)
        {
            var rows=Enumerable.Range(0,count).Select(_=>
            {
                string key="dungeon-settlement:v1:"+Guid.NewGuid().ToString("N")+":result";
                return KeyValuePair.Create(key,new LocalRewardReceipt(key,JsonSerializer.Serialize(new{Dungeon=dungeon}),"{}"));
            });
            var after=f.Assets with {Receipts=f.Assets.Receipts.AddRange(rows)};
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=17},after,default);
            write.Commit();
            await f.Reseed(write.ProposedAccount);
        }
        async Task<byte[]> Claim(bool ok,params int[] args)
        {
            f.Frames.Clear();
            byte[] data=args.SelectMany(BitConverter.GetBytes).ToArray();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,680,17,false,data,[]);
            Check.True(LocalProperDungeonModule.Accepts(packet));
            Check.True(!LocalProperDungeonModule.Accepts(packet with {Body=data[..^1]}));
            var result=await LocalProperDungeonModule.HandleAsync(packet,f.Context,default);
            Check.True(ok==(result.Outcome=="LocalProperDungeonChanged"),result.Detail??"");
            Check.Equal(ok?1:0,f.Frames.Single(x=>x.Opcode==680).Body[0]);
            return f.Frames.Single(x=>x.Opcode==1616).Body;
        }
        await Play(1,100000150);
        var body=await LocalProperDungeonModule.BootstrapAsync(f.Session,default);
        Check.Equal(32,body.Length);
        Check.Equal((byte)4,body[0]);
        Check.Equal(0,BitConverter.ToInt32(body,1));
        await Play(2);
        await Claim(false,374,1,0);
        await Play(1);
        body=await Claim(true,374,1,0);
        Check.Equal(3,BitConverter.ToInt32(body,1));
        Check.Equal(1,BitConverter.ToInt32(body,17));
        await Claim(false,374,1,0);
        await Claim(false,374,2);
        for(int i=1;i<=3;i++)
        {
            f.Time.Now=f.Time.Now.AddDays(7);
            await Play(3);
            body=await Claim(true,374,1,i);
            Check.Equal((byte)i,body[25]);
        }
        body=await Claim(true,374,2);
        Check.Equal(15,BitConverter.ToInt32(body,17));
        Check.Equal(1,BitConverter.ToInt32(body,21));
        await Claim(false,374,2);
        var mails=f.Account.Selected!.Gameplay.Mailbox.Mails;
        Check.Equal(5,mails.Length);
        Check.Equal(1,mails.Count(m=>m.Attachments.Single().Asset.Template.TemplateId==490023690));
    }
}
