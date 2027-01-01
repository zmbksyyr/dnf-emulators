using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FestivalAttendanceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native town activity reads preserve progress across consecutive projections",TownActivityReadTests.Measure);
        yield return("EV2208 weekly thresholds, Thursday rollover, two makeups and both totals",Stamps);
        yield return("Pooled activity reads share inventory scans and recheck both local and external writes",ActivityReadTests.PooledReads);
        yield return("EV313 six o'clock split, daily cap, permanent period masks",Honey);
        yield return("EV2208 C1107 C681, EV313 C680, settlement and durable mailbox",Flow);
        yield return("EV320 EV2370 EV2637 preview, flower, panda and durable claims",May);
        yield return("EV2347 online fruit mail, daily reset and C680 322 recipe transaction",Juice);
        yield return("EV313 and EV2347 scheduled starts exclude earlier time and wake the fruit timer after the honey cap",Scheduled);
        yield return("EV2403 recommended death, C43 sand pickup, replay, daily cap and reset",GoldenSand);
        yield return("EV2365 optional visitor, N29 placement, C39 hunt quota and C43 fragments",JoustHunt);
        yield return("EV368/851 Blade-only binding, dungeon facts, levels and daily tiers",Blade);
        yield return("EV368 N1588 displays zero for accounts without a Blade and tracks the registered roster index",BladeRoster);
        yield return("EV368 C5 echoed ID registers only the new Blade via C681 and persists the roster index mapping",BladeCreation);
        if(Program.ExternalFixtures.Length!=0)
        {
            yield return("EV851 Blade equipment pools and Fosha exchange",BladeFestivalTests.Resources);
            yield return("EV851 Blade disassembly and milestone mail",BladeFestivalTests.Rewards);
            yield return("EV2208 EV313 reward templates match both PVF tables",Resources);
            yield return("EV313 C95 timed gift mail transfers into inventory once",TimedMail);
        }
    }

    private static readonly DateTimeOffset First=new(2026,12,22,12,0,0,TimeSpan.FromHours(8));
    private static LocalFestivalAttendanceState Visit(LocalFestivalAttendanceState card,DateTimeOffset now,long seconds=0)
        =>LocalFestivalAttendanceRules.Visit(card,now,seconds,true);
    private static LocalFestivalClaim Claim(LocalFestivalAttendanceState card,LocalFestivalAction action,int slot=0)
        =>LocalFestivalAttendanceRules.Claim(card,new(action,slot),17);

    private static Task Stamps()
    {
        var book=Visit(new(),First).Clear(3);
        Check.Throws<InvalidDataException>(()=>Claim(book,LocalFestivalAction.Stamp));
        book=book.Clear(50);
        Check.Equal((4,1,false),(book.Proper,book.Number,book.Makeup));
        Check.Throws<InvalidDataException>(()=>LocalFestivalAttendanceRules.Claim(book,new(LocalFestivalAction.Stamp),16));
        Check.Equal(4,Visit(book,First.AddHours(41)).Proper);
        Check.Equal(0,Visit(book,First.AddHours(42)).Proper);
        book=Visit(book,First.AddDays(21)).Clear(99);
        Check.Equal((44,4,true),(book.Proper,book.Number,book.Makeup));
        for(int i=0;i<3;i++)
        {
            var stamp=Claim(book,LocalFestivalAction.Stamp);
            Check.Equal(490022652u+(uint)i,stamp.Prizes.Single().Item);
            book=stamp.After;
        }
        Check.Equal((3,0,2,false),(book.Stamps,book.Proper,book.Extra,book.Makeup));
        Check.Throws<InvalidDataException>(()=>Claim(book.Clear(30),LocalFestivalAction.Stamp));
        for(int i=4;i<=6;i++)book=Claim(Visit(book,First.AddDays(7*i)).Clear(4),LocalFestivalAction.Stamp).After;
        var body=LocalFestivalAttendanceModule.Weekly(book,true);
        Check.Equal(459,body.Length);
        Check.Equal(6,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)));
        Check.Equal(1,body[0x1ca]);
        var total=Claim(book,LocalFestivalAction.Total);
        Check.True(total.Prizes.Select(p=>(p.Item,p.Count)).SequenceEqual([(490022662u,1u),(490022661u,2u)]));
        Check.Equal(72,total.After.Claimed);
        Check.Throws<InvalidDataException>(()=>Claim(total.After,LocalFestivalAction.Total));
        return Task.CompletedTask;
    }

    private static Task Honey()
    {
        var state=Visit(new(),First,1799);
        Check.Throws<InvalidDataException>(()=>Claim(state,LocalFestivalAction.Daily));
        state=Claim(Visit(state,First.AddSeconds(1),1),LocalFestivalAction.Daily).After;
        Check.Throws<InvalidDataException>(()=>Claim(state,LocalFestivalAction.Daily));
        var reset=First.AddHours(18);
        state=Visit(state,reset.AddSeconds(3),5403);
        Check.Equal((3,0,1),(state.Seconds,state.DailyMask,state.Days));
        state=Visit(state,reset.AddDays(4),4*86400-3);
        Check.Equal((0,5),(state.Seconds,state.Days));
        state=Claim(state,LocalFestivalAction.Period).After;
        Check.Throws<InvalidDataException>(()=>Claim(state,LocalFestivalAction.Period));
        Check.Throws<InvalidDataException>(()=>Claim(state,LocalFestivalAction.Period,1));
        state=Visit(state,reset.AddDays(25),21*86400);
        Check.Equal((0,20,1),(state.Seconds,state.Days,state.PeriodMask));
        Check.Equal(5u,Claim(state,LocalFestivalAction.Period,1).Prizes.Single().Count);
        var body=LocalFestivalAttendanceModule.Honey(state);
        Check.Equal(52,body.Length);
        Check.Equal(20,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(9)));
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(14)));
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalActivityCatalog
    {
        public bool Recommended(uint dungeon,byte level)=>dungeon is 100000151 or 123;
        public bool JoustReady=>true;
        public int? Rarity(uint template)=>null;
    }
    private sealed class Ping(string outcome="LocalPing"):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(outcome));
    }
    private sealed record SandScene(LocalDungeonState Scene):SessionCommand,IModuleOutcome
    {
        public string Status=>"Ready";
        public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>[Scene];
    }
    private sealed class SandDriver(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SandScene scene?ValueTask.FromResult(new CommandEffect("SandScene",scene)):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>5;
    }
    private static Task<ActivityFixture> WithCombat(string name)
    {
        var items=new ActivityFixture.Templates(_=>false);
        return ActivityFixture.New(name,(store,inner,clock)=>
            new SandDriver(new LocalDungeonPickupExecutor(store,new LocalDungeonCombatExecutor(store,
                new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),inner,
                enabled:true,questItems:items.Get,timeProvider:clock),clock)));
    }
    private static async Task JoustHunt()
    {
        await using var f=await WithCombat("joust-hunt");
        f.Store.BindActivityCatalog(new Catalog());
        var room=new LocalDungeonRoom(0,0,123,[new(782,79,0)]);
        var def=new LocalDungeonDefinition(123,1,0,1,0,room){ResourceHash=new string('B',64),Rooms=[room]};
        Check.Equal(def,await LocalJoustHunt.EnterAsync(f.Store,f.Account,def,3,default));
        var quest=def with {QuestConnections=[1]};
        Check.Equal(quest,LocalJoustHunt.Place(quest,3));
        var bossRoom=room with {Monsters=[new(782,79,3)]};
        var boss=def with {Start=bossRoom,Rooms=[bossRoom]};
        Check.Equal(boss,LocalJoustHunt.Place(boss,3));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=50},f.Assets,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var player=f.Account.Selected!;
        var original=def;
        def=await LocalJoustHunt.EnterAsync(f.Store,f.Account,def,3,default);
        Check.True(original.MatchesPreparedVariant(def)&&def.PvfSource()==original);
        Check.True(!original.MatchesPreparedVariant(def with {ResourceHash=new string('C',64)}));
        Check.True(!original.MatchesPreparedVariant(def with {Start=room}));
        Check.True(!original.MatchesPreparedVariant(def with {Rooms=[room]}));
        Check.Equal(def,LocalJoustHunt.Place(def,44));
        room=def.Start;
        Check.True(room.Monsters is [{Code:782},{Code:110410,Level:50,BlocksRoom:false,JoustAnchor:0}]);
        byte[] wire=LocalDungeonPackets.Start(new(def.Id,0,1,0,0,0,room.MapId,3,LocalDungeonFlow.WireMonsters(def,room)));
        int row=19+(wire.Length-23)/2;
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(row+2)));
        Check.Equal(403,BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(row+6)));
        Check.Equal(LocalJoustHunt.Monster,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(row+8)));
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,player.Id,LocalDungeonPhase.Ready,2,[def.Id],def,3)
        {
            RunId=Guid.NewGuid(),RewardLevel=player.Level,Room=room,InitializedRooms=[(0,0)],
            StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp()
        };
        Check.True(LocalDungeonCombatRules.RoomCleared(run with {DeadActors=[402]},room));
        await f.Session.SubmitAsync(new SandScene(run));
        byte[] body=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body,403);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),player.Id);
        body[30]=1;body[^1]=0xA5;
        var death=new LocalDungeonDeathCommand(403,player.Id,[..body]);
        var killed=(LocalDungeonCombatOutcome)(await f.Session.SubmitAsync(death)).Outcome!;
        Check.True(killed.Result==LocalDungeonCombatStatus.Accepted,killed.Reason??"C39");
        Check.True(killed.ExperienceAward==0&&killed.Run.ClearedRooms.IsEmpty&&!killed.QuestChanged);
        var drop=killed.Drops.Single();
        Check.True(drop.Reward is {Template.TemplateId:490009183,StackCount:10});
        Check.True((await f.Session.SubmitAsync(death)).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Replay});
        var saved=await f.Store.ReadJoustHuntAsync(f.Account,default);
        Check.True(saved.Runs.SetEquals([run.RunId]));
        Check.Throws<InvalidDataException>(()=>saved.Kill(run.RunId));
        for(int i=1;i<30;i++)saved=saved.Kill(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>saved.Kill(Guid.NewGuid()));
        byte[] take=new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(take,drop.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(drop.ObjectKey,[..take]);
        var grant=(LocalDungeonPickupOutcome)(await f.Session.SubmitAsync(pickup)).Outcome!;
        Check.True(grant.Result==LocalDungeonPickupStatus.Accepted,grant.Reason??"C43");
        Check.True((await f.Session.SubmitAsync(pickup)).Outcome is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Replay});
        Check.Equal(10u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==490009183).Count);
        f.Time.Now=f.Time.Now.AddDays(1);
        Check.Equal(0,(await f.Store.ReadJoustHuntAsync(f.Account,default)).Runs.Count);
    }
    private static async Task GoldenSand()
    {
        await using var f=await WithCombat("golden-sand");
        f.Store.BindActivityCatalog(new Catalog());
        var actor=f.Account.Selected!;
        var room=new LocalDungeonRoom(0,0,123,[new(782,1,0),new(783,1,0)]);
        var def=new LocalDungeonDefinition(123,1,0,0,0,room){ResourceHash=new string('B',64)};
        uint seed=1;
        while(!LocalGoldenSandDrops.Draw(seed,room,402))seed++;
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,actor.Id,LocalDungeonPhase.Ready,2,[def.Id],def,seed)
        {
            RunId=Guid.NewGuid(),RewardLevel=actor.Level,Room=room,InitializedRooms=[(0,0)],
            StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp()
        };
        Check.True(!LocalGoldenSandDrops.Eligible(run,room.Monsters[0] with {Dummy=true}));
        Check.True(!LocalGoldenSandDrops.Eligible(run,room.Monsters[0] with {Code=110410}));
        Check.True(!f.Store.GoldenSandRecommended(99,actor.Level));
        await f.Session.SubmitAsync(new SandScene(run));
        byte[] body=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body,402);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),actor.Id);
        body[30]=1;body[^1]=0xA5;
        var death=new LocalDungeonDeathCommand(402,actor.Id,[..body]);
        var killed=(LocalDungeonCombatOutcome)(await f.Session.SubmitAsync(death)).Outcome!;
        Check.True(killed.Result==LocalDungeonCombatStatus.Accepted,killed.Reason??"C39");
        var drop=killed.Drops.Single(d=>d.Reward.GoldenSand);
        Check.Equal(0,(await f.Store.ReadGoldenSandAsync(f.Account,default)).Found.Count);
        var retry=(LocalDungeonCombatOutcome)(await f.Session.SubmitAsync(death)).Outcome!;
        Check.True(retry.Result==LocalDungeonCombatStatus.Replay&&retry.Drops.Single()==drop);
        byte[] take=new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(take,drop.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(drop.ObjectKey,[..take]);
        var grant=(LocalDungeonPickupOutcome)(await f.Session.SubmitAsync(pickup)).Outcome!;
        Check.True(grant.Result==LocalDungeonPickupStatus.Accepted,grant.Reason??"C43");
        Check.True((await f.Session.SubmitAsync(pickup)).Outcome is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Replay});
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==LocalGoldenSandDrops.Sand).Count);
        var saved=await f.Store.ReadGoldenSandAsync(f.Account,default);
        Check.Equal(1,saved.Found.Count);
        Check.Throws<InvalidDataException>(()=>saved.Take(saved.Day,drop.DeathKey));
        for(int i=1;i<50;i++)saved=saved.Take(saved.Day,"room:"+i);
        Check.Throws<InvalidDataException>(()=>saved.Take(saved.Day,"51"));
        f.Time.Now=f.Time.Now.AddDays(1);
        Check.Equal(0,(await f.Store.ReadGoldenSandAsync(f.Account,default)).Found.Count);
    }

    private static async Task Scheduled()
    {
        long start=First.ToUnixTimeSeconds();
        LocalFestivalCalendar.Load(JsonSerializer.Serialize(new {ActivityOverrides=new[]{
            new LocalFestivalCalendar.Setting(313,"scheduled",start+900,start+86400),
            new LocalFestivalCalendar.Setting(2347,"scheduled",start+9000,start+86400)}}));
        try
        {
            await using var f=await ActivityFixture.New("scheduled-fruit",(store,inner,clock)=>
                new LocalFestivalAttendanceExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
            var heartbeat=LocalFestivalAttendanceModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715),new Ping())],f.Time)
                .Single(row=>row.Key.Opcode==1715).Value;
            async Task Tick(int elapsed)
            {
                f.Time.Now=First.AddSeconds(elapsed);
                f.Frames.Clear();
                await heartbeat.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715,1,false,[],[]),f.Context,default);
            }
            await Tick(1000);
            Check.Equal(100,(await f.Store.ReadFestivalAttendanceAsync(f.Account,default)).Seconds);
            await Tick(8100);
            Check.Equal(7200,(await f.Store.ReadFestivalAttendanceAsync(f.Account,default)).Seconds);
            await Tick(9000);
            await Tick(10799);
            Check.Equal(0,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            await Tick(10800);
            Check.Equal(490008930u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
            Check.True(f.Frames.Any(row=>row.Opcode==99));
            await Tick(10801);
            Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally{LocalFestivalCalendar.Load(null);}
    }

    private static async Task Juice()
    {
        int[] recipes=[30,21,120,3,12,102,300,210,201,111];
        for(int i=0;i<recipes.Length;i++)Check.Equal((uint)(490008891+i),LocalFestivalAttendanceRules.Drink(recipes[i]));
        Check.Equal(0u,LocalFestivalAttendanceRules.Drink(222));
        var split=LocalFestivalAttendanceRules.Visit(new(),First.AddHours(18).AddSeconds(1),0,false,1801);
        Check.Equal((1,1,0),(split.FruitSeconds,split.FruitPending.Length,split.Seconds));
        var templates=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("summer-juice",(store,inner,clock)=>
            new LocalFestivalAttendanceExecutor(store,templates,inner,clock.GetUtcNow));
        var heartbeat=LocalFestivalAttendanceModule.Routes([
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715),new Ping())],f.Time)
            .Single(row=>row.Key.Opcode==1715).Value;
        async Task Tick(int seconds,int expected)
        {
            f.Time.Now=f.Time.Now.AddSeconds(seconds);
            f.Frames.Clear();
            await heartbeat.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715,1,false,[],[]),f.Context,default);
            Check.Equal(expected,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        await Tick(1799,0);
        await Tick(1,1);
        Check.True(f.Frames.Any(p=>p.Opcode==99));
        await Tick(5400,4);
        await Tick(1,4);
        var letters=f.Account.Selected!.Gameplay.Mailbox.Mails;
        Check.True(letters.Select(m=>m.Attachments.Single().Asset.Template.TemplateId).SequenceEqual(
            new uint[]{490008930,490008931,490008932,490008933}));
        var saved=await f.Store.ReadFestivalAttendanceAsync(f.Account,default);
        Check.True(saved.FruitPending.IsEmpty&&saved.FruitSeconds==7200);
        var after=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(templates.Get(490008888)!,4,f.Time.Now),
            LocalGiftBoxRules.Grant(templates.Get(490008889)!,4,f.Time.Now),
            LocalGiftBoxRules.Grant(templates.Get(490008890)!,4,f.Time.Now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,after,default))
        {
            write.Commit();
            await f.Reseed(write.ProposedAccount);
        }
        async Task Make(ushort seq,int recipe,int cups,int failed,bool ok,bool shortForm=false)
        {
            var body=new byte[16];
            int offset=0;
            foreach(int value in new[]{322,recipe,cups,failed})
            {
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),value);
                offset+=4;
            }
            f.Frames.Clear();
            var result=await LocalFestivalAttendanceModule.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,
                1,680,seq,false,shortForm?body[..12]:body,[]),f.Context,default);
            Check.True((result.Outcome=="LocalFestivalAttendanceChanged")==ok,result.Outcome+" "+result.Detail);
            byte[] reply=f.Frames.Single(p=>p.Opcode==680).Body;
            Check.Equal(ok?45:7,reply.Length);
            Check.Equal(322,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(ok?1:3)));
            if(!ok)return;
            Check.Equal(490008900,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(5)));
            Check.Equal(2,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(9)));
            Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(13)));
            Check.True(f.Frames.Any(p=>p.Opcode==13)&&f.Frames.Any(p=>p.Opcode==99)&&f.Frames.All(p=>p.Opcode!=1294));
        }
        await Make(1,111,2,1,false);
        await Make(2,112,1,0,false);
        await Make(3,30,2,0,false);
        await Make(4,111,2,0,true,true);
        await Make(4,111,2,0,false);
        var bag=await f.Store.ReadAssetsAsync(f.Account,default);
        foreach(uint fruit in new uint[]{490008888,490008889,490008890})
            Check.Equal(2u,LocalItemRules.All(bag).Single(row=>row.Template.TemplateId==fruit).Count);
        Check.Equal(5,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var item=f.Account.Selected.Gameplay.Mailbox.Mails.Last().Attachments.Single().Asset;
        Check.Equal((490008900u,2u),(item.Template.TemplateId,item.Count));
        await Tick(16*3600+1800,6);
    }
    private static async Task May()
    {
        var saturday=First.AddDays(4);
        var card=LocalFestivalAttendanceRules.Recommended(Visit(new(){FlowerCount=6},saturday),5,saturday);
        Check.Equal((2,5),(card.FlowerProper,card.Panda.Proper));
        var stamp=Claim(card,LocalFestivalAction.Flower);
        Check.Equal((8,2),(stamp.After.FlowerCount,stamp.Prizes.Length));
        var state=LocalMayModule.Flower(stamp.After);
        Check.Equal(37,state.Length);
        Check.Equal(1,BitConverter.ToInt32(state,9));
        Check.Throws<InvalidDataException>(()=>Claim(stamp.After,LocalFestivalAction.Flower));
        var bouquet=Claim(stamp.After,LocalFestivalAction.Bouquet);
        Check.Equal(490025787u,bouquet.Prizes.Single().Item);
        Check.Throws<InvalidDataException>(()=>Claim(bouquet.After,LocalFestivalAction.Bouquet));
        Check.Throws<InvalidDataException>(()=>Claim(bouquet.After,LocalFestivalAction.Bouquet,1));
        var owner=Guid.NewGuid();
        LocalFestivalClaim Match(LocalPandaMove move)=>LocalFestivalAttendanceRules.MatchPanda(card,move,owner,1);
        card=Match(new(1,0)).After;
        Check.Equal(158,LocalMayModule.Panda(card.Panda).Length);
        Check.Throws<InvalidDataException>(()=>Match(new(1,0)));
        var round=card.Panda.Round!;
        foreach(var g in Enumerable.Range(0,12).GroupBy(i=>round.Faces[i]))
        {
            var pair=new LocalPandaMove(2,6000,g.Key,g.First(),g.Key,g.Last());
            Check.Throws<InvalidDataException>(()=>Match(pair with {Elapsed=100}));
            Check.Throws<InvalidDataException>(()=>Match(pair with {PosA=g.Last()}));
            var result=Match(pair);
            card=result.After;
            Check.Throws<InvalidDataException>(()=>Match(pair));
            Check.Equal(card.Panda.Score==6?2:0,result.Prizes.Length);
        }
        var end=Match(new(3,6200));
        Check.True(end.Prizes.IsEmpty);
        card=end.After;
        card=Match(new(4,0)).After;
        Check.True(!card.Panda.Spent&&card.Panda.Reset);
        Check.Throws<InvalidDataException>(()=>Match(new(4,0)));
        await using var f=await ActivityFixture.New("festival-may",(store,inner,clock)=>
            new LocalFestivalAttendanceExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        f.Store.BindActivityCatalog(new Catalog());
        async Task Send(ushort op,byte[] data,bool ok)
        {
            f.Frames.Clear();
            var reply=await LocalMayModule.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,
                1,op,17,false,data,[]),f.Context,default);
            Check.True((reply.Outcome=="LocalFestivalAttendanceChanged")==ok,reply.Outcome+" "+reply.Detail);
            Check.Equal(ok?1:0,f.Frames.Single(frame=>frame.Opcode==op).Body[0]);
        }
        await Send(1405,[],true);
        await Send(680,new PacketWriter().U32(320).U32(0).Bytes(),false);
        await Send(681,BitConverter.GetBytes(2370),false);
        var begin=new PacketWriter().U32(2637).U32(1).U32(1).Bytes();
        await Send(681,begin,true);
        await Send(681,begin,false);
        var saved=await f.Store.ReadFestivalAttendanceAsync(f.Account,default);
        Check.True(saved.Panda.Round!=null&&saved.Panda.Spent&&saved.BladePreviewDay==saved.Day);
        await Send(681,new PacketWriter().U32(2637).U32(5).U32(5).Bytes(),true);
        Check.True((await f.Store.ReadFestivalAttendanceAsync(f.Account,default)).Panda.Round==null);
        Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }

    private static async Task Flow()
    {
        await using var f=await ActivityFixture.New("festival-flow",(store,inner,clock)=>
            new LocalFestivalAttendanceExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        f.Store.BindActivityCatalog(new Catalog());
        async Task Send(ushort op,byte[] data,bool ok)
        {
            f.Frames.Clear();
            var reply=await LocalFestivalAttendanceModule.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,
                1,op,17,false,data,[]),f.Context,default);
            Check.True(ok==(reply.Outcome!="LocalFestivalAttendanceInvalid"),reply.Outcome+" "+reply.Detail);
            Check.Equal(ok?1:0,f.Frames.Single(frame=>frame.Opcode==op).Body[0]);
        }
        async Task Play(int count)
        {
            var rows=Enumerable.Range(0,count).Select(i=>
            {
                string key="dungeon-settlement:v1:"+Guid.NewGuid().ToString("N")+":result";
                return KeyValuePair.Create(key,new LocalRewardReceipt(key,JsonSerializer.Serialize(new{Dungeon=100000151u}),"{}"));
            });
            var after=f.Assets with {Receipts=f.Assets.Receipts.AddRange(rows)};
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=17},after,default);
            write.Commit();
            await f.Reseed(write.ProposedAccount);
        }
        await Send(1107,new byte[13],false);
        await Send(680,Convert.FromHexString("3901000000000000"),true);
        await Send(680,Convert.FromHexString("390100000100000000000000"),false);
        f.Time.Now=f.Time.Now.AddMinutes(30);
        var town=f.Account;
        var savedBook=f.Document("festival_attendance");
        foreach(var channel in new[]{LocalChannelKind.FreeDuel,LocalChannelKind.RankedDuel})
        {
            await f.Seat(town,channel);
            await Send(680,Convert.FromHexString("3901000000000000"),true);
            Check.Equal((ushort)1294,f.Frames.Last().Opcode);
            await Send(680,Convert.FromHexString("390100000100000000000000"),false);
            Check.True(savedBook==f.Document("festival_attendance"));
            Check.Equal(0,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        await f.Seat(town);
        await Send(680,Convert.FromHexString("390100000100000000000000"),true);
        Check.Equal(490021322u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.Template.TemplateId);
        await Send(680,Convert.FromHexString("390100000100000000000000"),false);
        await Send(680,Convert.FromHexString("390100000100000004000000"),false);
        await Play(1);
        await Play(4);
        await Send(1107,new byte[12],false);
        await Send(1107,new byte[13],true);
        await Send(1107,new byte[13],false);
        await Send(681,Convert.FromHexString("A0080000000000000000000000000000"),false);
        for(int i=0;i<2;i++)
        {
            f.Time.Now=f.Time.Now.AddDays(7);
            await Play(4);
            await Send(1107,new byte[13],true);
        }
        await Send(681,Convert.FromHexString("A0080000000000000000000001000000"),false);
        await Send(681,Convert.FromHexString("A0080000000000000000000000000000"),true);
        await Send(681,Convert.FromHexString("A0080000000000000000000000000000"),false);
        Check.Equal(5,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        var saved=await f.Store.ReadFestivalAttendanceAsync(f.Account,default);
        Check.Equal((3,8,0),(saved.Stamps,saved.Claimed,saved.DailyMask));
        using var entry=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default);
        entry.Commit();
        await f.Seat(entry.Proposed,LocalChannelKind.RankedDuel);
        await Send(680,Convert.FromHexString("3901000000000000"),true);
        Check.Bytes(LocalFestivalAttendanceModule.Honey(saved),f.Frames.Last().Body);
    }

    private sealed class BladeTemplates:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>job==11?new LocalEntryTests.SyntheticTemplates().Get(0)! with {Job=11}:null;
        public LocalCharacterTemplate? Get(byte job,byte growType)=>growType==5&&Get(job) is {} template
            ?template with {Gameplay=template.Gameplay with {Progression=template.Gameplay.Progression with {GrowType=5}}}:null;
    }

    private static async Task BladeCreation()
    {
        await using var f=await ActivityFixture.New("blade-create",(store,_,clock)=>
            new LocalBladeFestivalExecutor(store,new ActivityFixture.Templates(_=>false),
                new LocalEntryExecutor(store,new BladeTemplates()),clock.GetUtcNow));
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {
            list.Commit();
            await f.Seat(list.Proposed);
        }
        using var entry=new LocalEntryModule(f.Store,[],()=>0);
        var create=LocalBladeFestivalModule.Routes(entry.Routes()).Single(r=>r.Key.Opcode==5).Value;
        var body=LocalEntryTests.CreateBody("BladeNew",11,[0,0,0,0,0,0,255,0,5,0,0,0]);
        var result=await create.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,5,562,false,body,[]),f.Context,default);
        Check.Equal("LocalEntryCreated",result.Outcome);
        ushort id=BinaryPrimitives.ReadUInt16LittleEndian(f.Frames.Single(p=>p.Opcode==5).Body.AsSpan(1));
        var created=f.Account;
        Check.True(id>=created.Characters.Length);
        Check.Equal(created.Characters[1].Id,id);
        Check.Bytes([0,0,255,255,255,255,0,0,0],f.Frames.Single(p=>p.Opcode==1588).Body);

        async Task<string> Register(ushort value)
        {
            f.Frames.Clear();
            var request=new PacketWriter(16).U32(368).U32(1).U32(value).U32(0).Bytes();
            return (await LocalBladeFestivalModule.HandleAsync(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,681,565,false,request,[]),f.Context,default)).Outcome;
        }
        var cold=await f.Store.ReadLocalEntryAsync(created.OwnerGuid,created.Epoch,default);
        await f.Seat(cold);
        Check.Equal("LocalBladeFestivalInvalid",await Register(id));
        Check.True(f.Document("blade_festival_2021")==null);
        await f.Seat(created);
        Check.Equal("LocalBladeFestivalChanged",await Register(id));
        Check.Bytes([0,1,1,0,0,0,1,0,0],f.Frames[0].Body);
        Check.Equal((ushort)1588,f.Frames[0].Opcode);
        Check.Equal((byte)1,f.Frames.Single(p=>p.Opcode==681).Body[0]);
        var saved=(await f.Store.ReadBladeBookAsync(cold,default)).Book;
        Check.Equal(id,saved.Character);
        Check.Equal((byte)1,saved.InitialLevel);
        await f.Seat(cold);
        Check.Equal("LocalBladeFestivalUnchanged",await Register(1));
    }

    private static async Task BladeRoster()
    {
        await using var f=await ActivityFixture.New("blade-roster",(store,inner,clock)=>
            new LocalBladeFestivalExecutor(store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        var actor=f.Account.Selected!;
        var roster=f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null};
        async Task Refresh(LocalAccountSnapshot account,ushort opcode,string outcome)
        {
            await f.Seat(account);
            f.Frames.Clear();
            var handler=LocalBladeFestivalModule.Routes([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Ping(outcome))]).Single().Value;
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,17,false,[],[]),f.Context,default);
            var frame=f.Frames.Single();
            Check.Equal((ushort)1588,frame.Opcode);
            Check.Bytes([0,0,255,255,255,255,0,0,0],frame.Body);
        }
        await Refresh(roster with {Characters=[]},8,"LocalEntryList");
        await Refresh(roster with {Phase=LocalEntryPhase.Selected,Selected=actor},4,"LocalEntrySelected");
        var blade=actor with {Id=77,Job=11,Level=50,Gameplay=actor.Gameplay with
            {Progression=actor.Gameplay.Progression with {GrowType=5}}};
        var book=LocalBladeFestivalRules.Register(new(),blade);
        Check.Bytes([0,1,1,0,0,0,50,0,0],LocalBladeFestivalModule.Roster(roster with {Characters=[actor,blade]},book));
        Check.Bytes([0,1,0,0,0,0,50,0,0],LocalBladeFestivalModule.Roster(roster with {Characters=[blade,actor]},book));
    }

    private static Task Blade()
    {
        var actor=TownRouteCatalogTests.Character(50,[]) with {Job=11,Id=7};
        actor=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {GrowType=5}}};
        Check.Throws<InvalidDataException>(()=>LocalBladeFestivalRules.Register(new(),actor with {Job=0}));
        var state=LocalBladeFestivalRules.Register(new(),actor);
        Check.Throws<InvalidDataException>(()=>LocalBladeFestivalRules.Register(state,actor with {Id=8}));
        foreach(int day in new[]{1,1,2,3})state=LocalBladeFestivalRules.Visit(state,actor,day);
        Check.Equal(3,state.Progress[0]);
        var (first,p)=LocalBladeFestivalRules.Claim(state,0);
        Check.Equal((490022512u,10u),(p.Item,p.Count));
        Check.Throws<InvalidDataException>(()=>LocalBladeFestivalRules.Claim(first,0));
        var (second,gift)=LocalBladeFestivalRules.Claim(first,1);
        Check.Equal(490022926u,gift.Item);
        Check.Throws<InvalidDataException>(()=>LocalBladeFestivalRules.Claim(second,1));
        var monster=new LocalActivityFact(LocalActivityFacts.BladeMonster,109012355,400001401);
        var book=LocalBladeFestivalRules.Apply(second,[monster,monster,monster,monster,monster with {Dungeon=1}]);
        Check.Equal(4,book.Progress[7]);
        var (third,_)=LocalBladeFestivalRules.Claim(book,7);
        Check.Equal(1,third.Progress[36]);
        var data=LocalBladeFestivalModule.Missions(third);
        Check.Equal(808,data.Length);
        Check.Equal(300,BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)));
        Check.Equal(1,data[12+8*7]);
        var dismantled=LocalBladeFestivalRules.Apply(third,LocalActivityFacts.Disassembled(10,8));
        Check.Equal(8,dismantled.Progress[6]);
        Check.True(!dismantled.Progress.ContainsKey(5));
        Check.Equal(370,LocalBladeFestivalRules.Claim(dismantled,6).Book.Experience);
        var milestones=LocalBladeFestivalRules.ExperiencePrizes(0,9800).ToArray();
        Check.Equal(27,milestones.Select(x=>x.Key).Distinct().Count());
        Check.Equal(20,milestones.Select(x=>x.Key.Split(':')[3]).Distinct().Count());
        Check.True(!milestones.Any(x=>x.Item is >=490022560 and <=490022562));
        Check.Equal(70u,LocalBladeFestivalRules.ExperiencePrizes(249,250).Single().Count);
        Check.Equal(2,LocalBladeFestivalRules.ExperiencePrizes(250,500).Count());
        Check.True(!LocalBladeFestivalRules.ExperiencePrizes(500,500).Any());
        Check.True(!LocalBladeEquipment.Contains(400060201)&&LocalBladeEquipment.Contains(400060336));
        var capped=actor with {Level=100};
        var max=LocalBladeFestivalRules.Visit(LocalBladeFestivalRules.Register(new(),capped),capped,1);
        Check.Throws<InvalidDataException>(()=>LocalBladeFestivalRules.Claim(max,1));
        return Task.CompletedTask;
    }

    private static async Task TimedMail()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        var items=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalFestivalAttendanceRules.RewardTemplates)items.PrepareGm(id);
        await using var f=await ActivityFixture.New("festival-mail",(store,inner,clock)=>
            new LocalFestivalAttendanceExecutor(store,items,
                new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),items,inner),clock.GetUtcNow));
        async Task Request(int index)
        {
            var result=await f.Session.SubmitAsync(new LocalFestivalAttendanceCommand(LocalFestivalAction.Daily,index),default);
            var outcome=(LocalFestivalAttendanceOutcome)result.Outcome!;
            Check.True(outcome.Status=="Changed",outcome.Reason??outcome.Status);
        }
        await f.Session.SubmitAsync(new LocalFestivalAttendanceCommand(LocalFestivalAction.Query,0),default);
        f.Time.Now=f.Time.Now.AddMinutes(120);
        for(int i=0;i<4;i++)await Request(i);
        var attachments=f.Account.Selected!.Gameplay.Mailbox.Mails.Select(m=>m.Attachments.Single()).ToArray();
        Check.Equal(490021322u,attachments[0].Asset.Template.TemplateId);
        foreach(var attachment in attachments)
        {
            var effect=await f.Session.SubmitAsync(new LocalMailClaimCommand((ushort)(100+attachment.Asset.Count),[attachment.ClaimId]),default);
            var outcome=(LocalCommerceOutcome)effect.Outcome!;
            Check.True(outcome.Result==LocalCommerceStatus.MailClaimed,attachment.Asset.Template.TemplateId+" "+outcome.Reason);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);
            var received=saved.Items.Single(row=>row.Template.TemplateId==attachment.Asset.Template.TemplateId);
            Check.Equal(attachment.Asset.Count,received.Count);
            Check.True(received.Attributes.ExpiresAt==attachment.Asset.Attributes.ExpiresAt);
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(f.Account,saved,[attachment.ClaimId]));
        }
    }

    private static Task Resources()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        string source=pvf.ReadText("event/chn_event/chn_totalattendance.evt",4096)+pvf.ReadText("event/honeytime.evt",4096);
        var templates=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalFestivalAttendanceRules.RewardTemplates)
        {
            Check.True(source.Contains(id.ToString()));
            templates.PrepareGm(id);
            var item=templates.Get(id);
            Check.True(item!=null,id.ToString());
            var grant=LocalGiftBoxRules.Grant(item!,id==490021324?5u:id==490022661?2u:1u,First);
            Check.True(grant.Attributes.ExpiresAt is null||grant.Attributes.ExpiresAt>First.ToUnixTimeSeconds());
            Check.True(grant.Count<=item!.StackLimit,id.ToString());
        }
        return Task.CompletedTask;
    }
}
