using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CountTicketTests
{
    private static readonly DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.FromHours(8));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Count tickets are recognized by PVF action tags only",Tags);
        yield return("Hope tickets restore one day and week entry, week only on a new day, and stop at two per day",Hope);
        yield return("Revelation tickets restore character day, account week and reward counts across characters",Revelation);
        yield return("Count ticket C44 and C507 replies, bag delta, count notice and refusals keep the ticket",Route);
        yield return("Special reward ticket reopens an exhausted Memory Land day and its next claim",LocalDungeonSettlementTests.SpecialTicket);
        yield return("Abaddon ticket allows one more paid entry and one more final reward the same day",LocalDungeonSettlementTests.AbaddonTicket);
        yield return("Oculus tickets restore one weekly card and one admission for the following clear",OculusSettlementTests.Tickets);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Every PVF count ticket resolves to a dungeon the server counts and to an obtainable item",Resources);
    }

    private static string Script(string action,string extra="")=>$"[stackable type]\n`[waste]` 0\n[action type]\n{action}\n[/action type]\n{extra}";
    private static LocalCountTicket? Kind(string action,string extra="")=>LocalCountTicketCatalog.Parse(Script(action,extra));
    private static Task Tags()
    {
        Check.Equal(new LocalCountTicket(LocalCountTicketKind.SpecialReward,100000002,6),Kind("`[add dungeon special reward count]` 100000002 6"));
        Check.Equal(new LocalCountTicket(LocalCountTicketKind.SpecialReward,100000525),Kind("`[add dungeon special reward count]` 100000525 1"));
        Check.Equal(new LocalCountTicket(LocalCountTicketKind.OculusReward,100000007),Kind("`[add dungeon special reward count]` 100000007 1"));
        Check.Equal(new LocalCountTicket(LocalCountTicketKind.OculusEntry),Kind("`[oculus retry]` 0"));
        Check.Equal(new LocalCountTicket(LocalCountTicketKind.Hope,8523,1,2),Kind("`[add dungeon incount item limit count]` 8523 -1 -1","[total usable count]\n2\n"));
        Check.Equal(LocalCountTicketKind.Revelation,Kind("`[add charac and account dungeonincount]` 1 1 100000548")!.Kind);
        Check.Equal(LocalCountTicketKind.RevelationReward,Kind("`[add charac and account dungeonincount reward]` 1 1 100000548")!.Kind);
        Check.Equal(LocalCountTicketKind.Abaddon,Kind("`[add abaddon for the imprisioned enter count]` 1")!.Kind);
        // 流放者、黑鸦、魔界大战各有自己的处理器；没有计数的图不接。
        foreach(string other in new[]{"`[add dungeon special reward count]` 100000381 1","`[add dungeon special reward count]` 100000521 1",
            "`[add dungeon special reward count]` 100000213 1","`[add dungeon incount item limit count]` 5428 0 0","`[any quest clear]` 1 2"})
            Check.True(Kind(other) is null,other);
        return Task.CompletedTask;
    }

    private static LocalAssetsSnapshot Assets(ushort character,params string[] keys)
        =>new(Guid.NewGuid(),1,character,1,[]){Receipts=keys.ToImmutableDictionary(k=>k,k=>new LocalRewardReceipt(k,"","",1))};
    private static LocalAssetsSnapshot Add(LocalAssetsSnapshot assets,LocalRewardReceipt receipt)
        =>assets with {Revision=assets.Revision+1,Receipts=assets.Receipts.Add(receipt.Key,receipt with {Revision=assets.Revision+1})};
    private static LocalRewardReceipt Use(LocalCountTicket ticket,LocalAssetsSnapshot assets,DateTimeOffset now,ImmutableArray<LocalAbaddonHistory>? history=null)
        =>LocalCountTicketRules.Receipt(ticket,10158125,assets,history??[],_=>0,now);
    private static void Refused(string text,Action action)
    {
        try{action();}catch(InvalidDataException ex) when(LocalUseItemRules.Notice(ex.Message).Contains(text,StringComparison.Ordinal)){return;}
        throw new InvalidDataException("Ticket was not refused with "+text);
    }

    private static Task Hope()
    {
        var ticket=new LocalCountTicket(LocalCountTicketKind.Hope,8523,1,2);
        var p=LocalOculusEntryRules.Periods(Now);
        var assets=Assets(1);
        Refused("还没有消耗",()=>Use(ticket,assets,Now));
        assets=Assets(1,[..Enumerable.Range(0,4).Select(i=>$"hope-entry:v1:{p.Week}:{p.Day}:{i}")]);
        assets=Add(assets,Use(ticket,assets,Now));
        Check.Equal((3,3),LocalHopeAdmission.Used(assets,p));
        assets=Add(assets,Use(ticket,assets,Now));
        Check.Equal((2,2),LocalHopeAdmission.Used(assets,p));
        Refused("每天最多使用 2 次",()=>Use(ticket,assets,Now));
        // 次日还没入场：只退周次数。
        var next=Now.AddDays(1);var q=LocalOculusEntryRules.Periods(next);
        assets=Add(assets,Use(ticket,assets,next));
        Check.Equal((0,1),LocalHopeAdmission.Used(assets,q));
        Check.Equal((2,1),LocalHopeAdmission.Used(assets,p));
        assets=LocalEntryQuotas.Reset(assets,["weekly:hope"],next);
        Check.Equal((0,0),LocalHopeAdmission.Used(assets,q));
        assets=Add(assets,new($"hope-entry:v1:{q.Week}:{q.Day}:new","",""));
        Check.Equal((1,1),LocalHopeAdmission.Used(assets,q));
        return Task.CompletedTask;
    }

    private static Task Revelation()
    {
        var entry=new LocalCountTicket(LocalCountTicketKind.Revelation,LocalCountedDungeon.Revelation);
        var both=entry with {Kind=LocalCountTicketKind.RevelationReward};
        var p=LocalOculusEntryRules.Periods(Now);
        string at=$"special-entry:100000548:{p.Week}:{p.Day}:",paid=$"special-entry:reward:{p.Week}:";
        var other=Assets(2,[..Enumerable.Range(0,4).Select(i=>at+"o"+i),paid+"o"]);
        var assets=Assets(1);
        ImmutableArray<LocalAbaddonHistory> History()=>[new(1,"a",assets.Receipts),new(2,"b",other.Receipts)];
        LocalDungeonRejection Enter()=>LocalCountedDungeon.Check(LocalCountedDungeon.Revelation,assets,History(),Now,Guid.NewGuid(),out _);
        Refused("今天还没有进入",()=>Use(entry,assets,Now,History()));
        assets=Assets(1,at+"1",at+"2");
        Check.Equal(LocalDungeonRejection.DailyEntriesExhausted,Enter());
        Check.Equal(((byte)0,(byte)0,(byte)5),LocalCountedDungeon.RevelationRemaining(assets,History(),Now));
        assets=Add(assets,Use(entry,assets,Now,History()));
        Check.Equal(((byte)1,(byte)1,(byte)5),LocalCountedDungeon.RevelationRemaining(assets,History(),Now));
        Check.Equal(LocalDungeonRejection.None,Enter());
        assets=Add(assets,Use(both,assets,Now,History()));
        Check.Equal(((byte)2,(byte)2,(byte)6),LocalCountedDungeon.RevelationRemaining(assets,History(),Now));
        Refused("今天还没有进入",()=>Use(both,assets,Now,History()));
        assets=Add(assets,new(at+"3","",""));
        Refused("还没有领取",()=>Use(both,assets,Now,History()));
        Check.Equal(5,LocalCountedDungeon.RevelationEntries([..assets.Receipts.Keys,..other.Receipts.Keys],p.Week));
        Check.Equal(((byte)2,(byte)6,(byte)6),LocalCountedDungeon.RevelationRemaining(assets,History(),Now.AddDays(3)));
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalCountTicketCatalog
    {
        public LocalCountTicket? Get(uint item)=>item switch
        {
            10158125=>new(LocalCountTicketKind.Hope,8523,1,2),10319264=>new(LocalCountTicketKind.Revelation,LocalCountedDungeon.Revelation),
            490709248=>new(LocalCountTicketKind.SpecialReward,100000002,6),_=>null
        };
    }
    private sealed class Special:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }
    private sealed class Inner:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("Inner"));
    }
    private static async Task Route()
    {
        var special=new Special();var catalog=new Catalog();
        await using var f=await ActivityFixture.New("count-ticket",(store,inner,clock)=>new LocalCountTicketExecutor(store,catalog,
            ((ILocalDungeonSpecialRewardCatalog)special).DailyLimit,new LocalDungeonSpecialRewardCountExecutor(store,special,inner,clock),clock));
        var p=LocalOculusEntryRules.Periods(f.Time.Now);
        var templates=new ActivityFixture.Templates(_=>false);
        async Task Save(ImmutableArray<LocalAssetGrant> grants,LocalRewardReceipt? receipt=null)
        {
            var hero=f.Account.Selected! with {Level=100};
            var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(),receipt,hero);
            using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,plan,default);
            save.Commit();await f.Reseed(save.ProposedAccount);
        }
        LocalItemAsset? Held(uint id)=>LocalItemRules.All(f.Assets).SingleOrDefault(i=>i.Template.TemplateId==id);
        var routes=LocalCountTicketModule.Routes(new ushort[]{44,507}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Inner())),catalog).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task<RouteResult> Send(ushort opcode,uint item)
        {
            f.Frames.Clear();
            var writer=new PacketWriter().U16(Held(item)!.Slot).U8(0);
            byte[] body=opcode==44?writer.U32(77).U32(item).U32(0).Bytes():writer.U32(0).U32(279).U32(0).U32(0).Bytes();
            return await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        }
        string Order()=>string.Join(' ',f.Frames.Select(x=>$"{x.Class}/{x.Opcode}"));
        LocalAssetGrant Grant(uint id,uint count=1)=>LocalGiftBoxRules.Grant(templates.Get(id)!,count,f.Time.Now);
        await Save([Grant(10158125,2),Grant(10319264),Grant(490709248),Grant(555)]);
        Check.Equal("Inner",(await Send(44,555)).Outcome);Check.Equal("Inner",(await Send(507,555)).Outcome);
        foreach(var (opcode,item,text) in new[]{((ushort)44,10158125u,"代号：希望"),((ushort)507,10319264u,"启示之夜"),((ushort)44,490709248u,"领取满 6 次")})
        {
            long revision=f.Assets.Revision;
            var refused=await Send(opcode,item);
            Check.Equal("LocalCountTicketRejected",refused.Outcome);Check.True(refused.Detail!.Contains(text,StringComparison.Ordinal),refused.Detail);
            Check.Equal((byte)0,f.Frames[0].Body[0]);Check.Equal($"1/{opcode} 0/{LocalServerNoticePackets.Opcode}",Order());
            Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        }
        await Save([],new($"hope-entry:v1:{p.Week}:{p.Day}:{Guid.NewGuid():N}","","admitted"));
        await Save([],new($"special-entry:100000548:{p.Week}:{p.Day}:{Guid.NewGuid():N}","","admitted"));
        Check.Equal("LocalCountTicketUsed",(await Send(44,10158125)).Outcome);
        Check.True(Order().StartsWith("1/44 0/14 0/1734",StringComparison.Ordinal),Order());
        Check.Equal((byte)1,f.Frames[0].Body[0]);Check.Equal(1u,Held(10158125)!.Count);
        Check.Equal((0,0),LocalHopeAdmission.Used(f.Assets,p));
        Check.Equal("LocalCountTicketUsed",(await Send(507,10319264)).Outcome);
        Check.Equal("1/507 0/14 0/537 0/1734",Order());
        Check.Bytes([0x24,0xE3,0xF5,5,2,6],f.Frames[2].Body);
        Check.Bytes([1,0x24,0xE3,0xF5,5,6],f.Frames[3].Body);
        Check.True(Held(10319264) is null);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }

    private static Task Resources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);
        var catalog=new LocalCountTicketCatalog(pvf);
        (uint Item,LocalCountTicketKind Kind,uint Dungeon,byte Count)[] known=
        [
            (10313049,LocalCountTicketKind.OculusEntry,0,1),(10313951,LocalCountTicketKind.OculusReward,100000007,1),(490709257,LocalCountTicketKind.OculusReward,100000007,1),
            (10314843,LocalCountTicketKind.SpecialReward,100000002,1),(490709249,LocalCountTicketKind.SpecialReward,100000177,3),
            (490709602,LocalCountTicketKind.SpecialReward,100000178,2),(490021934,LocalCountTicketKind.SpecialReward,100000176,3),
            (490023605,LocalCountTicketKind.SpecialReward,100000179,2),(490709255,LocalCountTicketKind.SpecialReward,100000525,1),
            (490709256,LocalCountTicketKind.SpecialReward,100000524,1),(490023608,LocalCountTicketKind.SpecialReward,100000522,1),
            (10158125,LocalCountTicketKind.Hope,8523,1),(10158126,LocalCountTicketKind.Hope,8523,1),(10158692,LocalCountTicketKind.Hope,8523,1),
            (10314141,LocalCountTicketKind.Hope,8523,1),(10316422,LocalCountTicketKind.Hope,8523,1),(10307551,LocalCountTicketKind.Hope,8523,1),
            (10319264,LocalCountTicketKind.Revelation,100000548,1),(10319319,LocalCountTicketKind.RevelationReward,100000548,1),(10316420,LocalCountTicketKind.Abaddon,0,1)
        ];
        foreach(var row in known)
        {
            var ticket=catalog.Get(row.Item)??throw new InvalidDataException("Missing ticket "+row.Item);
            Check.Equal((row.Kind,row.Dungeon,row.Count),(ticket.Kind,ticket.Dungeon,ticket.Count));
            items.PrepareGm(row.Item);
            Check.True(items.GetGm(row.Item) is {Kind:LocalItemKind.Stackable},"Template "+row.Item);
        }
        Check.Equal((byte)2,catalog.Get(10158125)!.DailyUses);Check.Equal((byte)1,catalog.Get(10316420)!.DailyUses);
        foreach(uint other in new uint[]{10318001,10318003,10319668,490709260,10310974,10315111,10306647})Check.True(catalog.Get(other) is null,other.ToString());
        return Task.CompletedTask;
    }
}

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task SpecialTicket()
    {
        await GhentSpecialCredits();
        var f=await Seed("memory-ticket");var clock=new SpecialClock();var gold=new CardRewards(37);
        var special=new SpecialCards{Dungeon=LocalDungeonSpecialRewardRules.MemoryLand};long day=LocalProgressionRules.DayKey(clock.Now);
        LocalRewardReceipt Ticket(byte count)=>LocalCountTicketRules.Receipt(new(LocalCountTicketKind.SpecialReward,LocalDungeonSpecialRewardRules.MemoryLand,count),
            490709249,f.Assets,[],_=>3,clock.Now);
        async Task Use(byte count)=>await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),Ticket(count)));
        LocalDungeonSpecialRewardCountRow Row()=>LocalDungeonSpecialRewardCredits.Read(f.Assets,day,3,LocalDungeonSpecialRewardRules.MemoryLand);
        async Task Round(int round)
        {
            await StartSpecialRound(f,round,gold,special,clock);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:gold,specialRewards:special,timeProvider:clock)).Result);
        }
        Check.Throws<InvalidDataException>(()=>Ticket(1));
        await Round(0);await Round(1);
        Check.Throws<InvalidDataException>(()=>Ticket(3));
        await Round(2);Check.Equal((byte)0,Row().Remaining);
        await Use(3);Check.Equal((byte)3,Row().Remaining);Check.Throws<InvalidDataException>(()=>Ticket(1));
        await Round(3);Check.Equal((byte)2,Row().Remaining);Check.Equal((byte)4,Row().Used);
        await Use(1);Check.Equal((byte)3,Row().Remaining);
        Check.Equal(4,LocalDungeonSpecialRewardCredits.Added(f.Assets.Receipts,day,LocalDungeonSpecialRewardRules.MemoryLand));
        Check.Equal(0,LocalDungeonSpecialRewardCredits.Added(f.Assets.Receipts,day,LocalDungeonSpecialRewardRules.Ghent));
        var cold=await new Serve100.Infrastructure.Storage.SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        Check.Equal(Row(),LocalDungeonSpecialRewardCredits.Read(cold,day,3,LocalDungeonSpecialRewardRules.MemoryLand));
    }

    internal static async Task AbaddonTicket()
    {
        var f=await AbaddonFixture("abaddon-ticket");
        async Task<ImmutableArray<LocalAbaddonHistory>> History()=>await f.Store.ReadAbaddonHistoryAsync(f.Account,default);
        async Task<LocalRewardReceipt> Ticket()=>LocalCountTicketRules.Receipt(new(LocalCountTicketKind.Abaddon,DailyUses:0),10316420,f.Assets,await History(),_=>0,DateTimeOffset.UtcNow);
        async Task<LocalAbaddonProgress> Progress(){var h=await History();return LocalAbaddonRules.Progress(h.Single(),LocalAbaddonRules.Day(h,DateTimeOffset.UtcNow));}
        async Task Refused(){try{await Ticket();}catch(InvalidDataException){return;}throw new InvalidDataException("Abaddon ticket was not refused");}
        async Task Run(uint id,ushort fatigue,int mails)
        {
            Check.Equal(LocalDungeonStatus.EntryStarted,(await AbaddonExecute(f,new LocalDungeonEnterCommand(id,true,0))).Result);
            Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            await AbaddonExecute(f,new LocalDungeonLoadedCommand());await AbaddonClear(f);
            ushort boss=(ushort)(LocalDungeonNavigation.ActorBase(f.Run)+f.Run.Room!.Monsters.Length-1);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id))).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
            Check.Equal(mails,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            await Execute(f,new LocalDungeonCardScrollCommand());await Execute(f,new LocalDungeonCardLayoutCommand());
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(0))).Result);
            Check.Equal(LocalDungeonStatus.SelectorOpened,(await AbaddonExecute(f,new LocalDungeonSelectCommand(0))).Result);
        }
        await Refused();
        await Run(100000159,146,1);await Run(100000161,146,1);
        Check.True(await Progress() is {Charged:true,Rewarded:true});
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),await Ticket()));
        Check.True(await Progress() is {Charged:false,Rewarded:false});
        await Refused();
        await Run(100000159,136,2);
        Check.True(await Progress() is {Charged:true,Rewarded:true});
        await Run(100000161,136,2);
    }
}

internal static partial class OculusSettlementTests
{
    internal static async Task Tickets()
    {
        await using var f=await OculusPartyTests.Fixture.Create(fatigue:120,admission:true,delegatedCombat:true,settlementRooms:true);
        Configure(f);await f.EnterOwner();
        async Task Use(LocalCountTicketKind kind)
        {
            var assets=(await Capture(f)).Assets;
            var receipt=LocalCountTicketRules.Receipt(new(kind),10313951,assets,[],_=>0,f.Clock);
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,assets,f.Account.Selected!,
                LocalAssetMutations.PlanChange(f.Account,assets,[],[],new(),receipt),f.Token);
            write.Commit();
        }
        async Task Refused(LocalCountTicketKind kind)
        {try{await Use(kind);}catch(InvalidDataException){return;}throw new InvalidDataException("Oculus ticket was not refused");}
        await Refused(LocalCountTicketKind.OculusReward);await Refused(LocalCountTicketKind.OculusEntry);
        await Clear(f);await FreezeResult(f);await Layout(f);await Send(f,Free());
        await SecondWeeklyClaim(f);
        Check.Equal((1,2),((int)LocalOculusEntryRules.Read((await Cold(f)).Assets,f.Clock).DailyUsed,(int)LocalOculusEntryRules.Read((await Cold(f)).Assets,f.Clock).WeeklyUsed));
        // 入场和奖励都用完后，两种券各恢复一次，同一天可以再打一场并领到第三份；奖励券最多恢复到一次都没领过。
        await Use(LocalCountTicketKind.OculusEntry);await Reconnect(f);
        await Use(LocalCountTicketKind.OculusReward);await Reconnect(f);
        var cold=await Cold(f);var entry=LocalOculusEntryRules.Read(cold.Assets,f.Clock);
        Check.Equal((0,1),((int)entry.DailyUsed,(int)entry.WeeklyUsed));
        Check.Equal(((byte)2,(byte)3),LocalOculusRewardEntitlements.Count(cold.Assets,f.Clock));
        await Use(LocalCountTicketKind.OculusReward);await Reconnect(f);
        await Refused(LocalCountTicketKind.OculusReward);
        await Clear(f);var plan=await FreezeResult(f);
        Check.Equal(((byte)3,(byte)4),(plan.Ordinal,plan.Limit));
        await Layout(f);await Send(f,Free());
        Check.Equal(((byte)3,(byte)4),LocalOculusRewardEntitlements.Count((await Cold(f)).Assets,f.Clock));
    }
}
