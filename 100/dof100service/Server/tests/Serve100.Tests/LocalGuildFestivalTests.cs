using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Game.LocalGuildFestival;

namespace Serve100.Tests;

internal static class LocalGuildFestivalTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV2528 guild festival PVF tickets, dancing and twenty RPS rounds",Festival);
        yield return("EV2528 guild festival ticket mission clear, guild binding and replay",Mission);
        yield return("Guild donation C17 membership cap debit replay and recovery",LocalGuildDonationTests.Donation);
    }
    private sealed class Memory(LocalGuildState state):ILocalGuildStore
    {
        public LocalGuildState Load()=>state;
        public void Save(LocalGuildState next)=>throw new InvalidOperationException("Festival writes belong in the player transaction");
    }
    private sealed class Other:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Other"));
    }
    private static async Task Festival()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(provider);
        var templates=new LocalPvfItemTemplates(provider);
        foreach(var id in Templates)
        {
            templates.PrepareGm(id);
            Check.True(templates.GetGm(id)!=null,$"Missing template {id}");
        }
        Check.True(catalog.FestivalMission is {Quest:8724,Level:50,Dungeon:8508,Reward:QuestBox,Count:1});
        Check.True(templates.GetGm(Dance)!.DailyDeletion&&templates.GetGm(VictoryBox)!.WeeklyDeletionDay==4);
        await using var f=await ActivityFixture.New("guild-party",(store,inner,clock)=>
            new LocalGuildFestivalExecutor(store,templates.GetGm,new LocalMailboxPresentationExecutor(inner),clock,()=>2));
        f.Time.Now=DateTimeOffset.UtcNow;
        var actor=f.Account.Selected! with {Level=50};
        var money=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1500000),nextCharacter:actor);
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,money,default))
        {w.Commit();await f.Reseed(w.ProposedAccount);}
        async Task Enter(ushort area)
        {
            var old=f.Account.Selected!;
            var next=old with {Town=8,Area=area,Revision=old.Revision+1};
            using var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=next,Characters=[next]},false,default);
            save.Commit();
            await f.Reseed(save.Proposed);
        }
        await Enter(0);
        var member=new LocalGuildMember{Id=actor.Id,Grade=LocalGuildRules.MemberGrade};
        var guild=new LocalGuild{Id=35,Name="节日",CreatedAt=99,Members=[member]};
        var service=new LocalGuildService(new Memory(new(){Guilds=[guild]}),null,NullLogger.Instance,f.Time);
        var routes=service.FestivalRoutes(new ushort[]{21,31,36,507,1715}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Other())),catalog).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        ushort serial=0;
        async Task Send(ushort op,byte[] body,string expected="GuildFestivalApplied",bool repeat=false)
        {
            f.Frames.Clear();
            if(!repeat)serial++;
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,serial,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await routes[op].HandleAsync(packet,f.Context,default);
            Check.True(result.Outcome==expected,$"C{op} #{serial} expected {expected}, got {result.Outcome} {result.Detail}");
        }
        byte[] Buy(uint item)=>new PacketWriter().U32(item).U32(1).U32(Shop).U32(Merchant).U8(0).Bytes();
        ushort Slot(uint item)=>LocalItemRules.All(f.Assets).First(x=>x.Template.TemplateId==item).Slot;
        byte[] Use(ushort slot,uint action)=>new PacketWriter().U16(slot).U8(0).U32(0).U32(action).U32(0).U32(0).Bytes();
        byte[] Play(uint action,ushort value)=>new PacketWriter().Raw(new byte[17]).U32(action).U16(value).U16(0).Bytes();
        async Task Move(ushort area)
        {
            await Enter(area);
            await Send(36,[],"Other");
        }
        const string rejected="GuildFestivalRejected";
        long gold=f.Assets.Gold;
        await Send(21,Buy(Dance),rejected);
        Check.Equal(gold,f.Assets.Gold);
        member.Grade=LocalGuildRules.ViceGrade;
        await Send(21,Buy(Dance));
        Check.Equal(gold-500000,f.Assets.Gold);
        await Send(21,Buy(Dance),rejected,true);
        var dance=Use(Slot(Dance),257);
        await Send(507,dance);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{507,14,1919}));
        Check.Equal((byte)1,f.Frames.Last().Body[3]);
        await Send(507,dance,rejected);
        await Move(3);
        await Send(1777,new byte[13],rejected);
        f.Time.Now=f.Time.Now.AddMinutes(1);
        await Send(1777,new byte[13]);
        Check.Equal(DanceBox,BitConverter.ToUInt32(f.Frames[0].Body,1));
        Check.True(f.Frames.Any(p=>p.Opcode==99));
        await Send(1777,new byte[13],rejected,true);
        await Move(0);
        await Send(21,Buy(Rps));
        await Send(1776,Play(1,Slot(Rps)));
        var number=BitConverter.ToUInt16(f.Frames.Single(x=>x.Opcode==497).Body);
        await Send(1776,Play(5,number));
        Check.Equal(42,f.Frames.Single(x=>x.Opcode==1915).Body.Length);
        await Send(1776,Play(6,0),rejected);
        for(int turn=1;turn<=Rounds;turn++)
        {
            f.Time.Now=f.Time.Now.AddSeconds(4);
            await Send(1776,Play(6,0));
            Check.Equal(turn,(int)BitConverter.ToUInt16(f.Frames.First(x=>x.Opcode==1916).Body,1));
        }
        Check.Equal((byte)5,f.Frames.Last(x=>x.Opcode==1916).Body[3]);
        Check.True((await f.Store.ReadGuildFestivalAsync(new(guild.Id,guild.CreatedAt),default)).Room==null);
        Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await Send(1776,Play(6,0),rejected,true);
        await Send(21,Buy(Ticket));
        await Send(507,Use(Slot(Ticket),255));
        Check.Equal((ushort)8724,BitConverter.ToUInt16(f.Frames.Single(x=>x.Opcode==561).Body,4));
        await Send(21,Buy(Ticket));
        await Send(507,Use(Slot(Ticket),255),rejected);
        await Send(21,Buy(Ticket));
        await Send(21,Buy(Ticket),rejected);
        Check.Equal(3,f.Account.Selected!.Gameplay.GuildFestival!.Bought);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Mission()
    {
        await using var f=await ActivityFixture.New("guild-festival-mission",(_,inner,_)=>inner);
        var now=DateTimeOffset.UtcNow;
        var templates=new ActivityFixture.Templates(_=>false);
        var actor=f.Account.Selected!;
        var mission=new LocalGuildFestivalMission(8724,50,8508,QuestBox,1);
        actor=actor with {Gameplay=actor.Gameplay with {GuildFestival=new(LocalCashPurchaseLimits.DayStart(now),Mission:mission,MissionGuild:12)}};
        var definition=new LocalDungeonDefinition(8508,50,1,0,0,new(0,0,1,[])){GuildOwner=12};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,actor.Id,LocalDungeonPhase.Ready,37,[],definition)
            {RunId=Guid.NewGuid(),DungeonCleared=true};
        foreach(var invalid in new[]{run with {DungeonCleared=false},run with {Definition=definition with {GuildOwner=13}},
            run with {Definition=definition with {Id=8507}}})
            Check.Equal(0L,Clear(actor,f.Assets,invalid,"death",templates.Get,now).Mail);
        Check.Equal(0L,Clear(actor,f.Assets,run,"death",templates.Get,now.AddDays(1)).Mail);
        var reward=Clear(actor,f.Assets,run,"death",templates.Get,now);
        Check.True(reward.Mail>0&&reward.Actor.Gameplay.GuildFestival!.Mission==null);
        Check.Equal(QuestBox,reward.Actor.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
        Check.Equal(0L,Clear(actor,reward.Assets,run,"death",templates.Get,now).Mail);
        Check.Throws<InvalidDataException>(()=>Clear(actor,f.Assets,run,"death",_=>null,now));
        foreach(bool fillRows in new[]{false,true})
        {
            var box=LocalMailboxState.Empty;
            var grant=LocalGiftBoxRules.Grant(templates.Get(QuestBox)! with {ResourceExpiration=null},1,now);
            for(int i=0;i<(fillRows?27:100);i++)
            {
                // 第一封空信供清理，另 25 × 10 + 4 个附件占满剩余 254 行。
                int count=!fillRows||i==0?0:i==26?4:10;
                box=LocalMailboxRules.Deliver(actor.Id,box,"festival-capacity:"+i,
                    new("系统","容量","容量",0,[..Enumerable.Repeat(grant,count)]),checked((uint)now.ToUnixTimeSeconds())).Next;
            }
            Check.Equal(fillRows?255:100,LocalMailboxRules.ActiveRows(box));
            var full=actor with {Gameplay=actor.Gameplay with {Mailbox=box}};
            var deferred=Clear(full,f.Assets,run,"death",templates.Get,now);
            Check.True(deferred.Mail==0&&ReferenceEquals(full,deferred.Actor)&&ReferenceEquals(f.Assets,deferred.Assets));
            Check.True(ActiveMission(deferred.Actor,now)==mission);
            var freed=LocalMailboxRules.ChangeVisible(box,[box.Mails[0].MailId],0);
            var ready=full with {Gameplay=full.Gameplay with {Mailbox=freed}};
            var next=run with {RunId=Guid.NewGuid()};
            var paid=Clear(ready,deferred.Assets,next,"death-next",templates.Get,now);
            Check.True(paid.Mail>0&&ActiveMission(paid.Actor,now)==null);
            Check.Equal(fillRows?255:100,LocalMailboxRules.ActiveRows(paid.Actor.Gameplay.Mailbox));
            Check.Equal(0L,Clear(ready,paid.Assets,next,"death-next",templates.Get,now).Mail);
        }
    }
}
