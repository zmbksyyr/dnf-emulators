using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExileReconnectTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile reconnect keeps paid progress without replaying the room, party or fee",()=>Reconnect(6));
        yield return("Exile reconnect rejects an admission restored by a ticket",()=>Reconnect(2));
        yield return("SemiRaid reconnect across service restart restores War nodes and Crow maze, then compensates once",WarAndCrow);
    }
    private sealed class Ready:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>new EvildomWarTests.RewardCharacters().Get(job)! with
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class NoSpecial:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }
    private sealed class Release(SqliteStateStore store):IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)=>await store.ReleaseOwnerAsync(session.Id,default);
    }
    private static async Task Reconnect(ushort id)
    {
        var store=new SqliteStateStore(Path.Combine(Program.Work,"exile-reconnect-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
        var cache=new LocalSemiRaidReconnect(store,()=>now);
        var lifecycle=cache.Wrap(new Release(store));
        var sync=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,120,3,false,[],[]);
        var frames=new List<ushort>();
        RouteContext Route(GameSession s)=>new(s,(bytes,_)=>{frames.Add(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=LocalExileModule.ChannelId,NativePartyNotices=true};
        LocalDungeonDefinition Node(uint dungeon)
        {
            var room=new LocalDungeonRoom(0,0,900,[new(11,100,3)]);
            return new(dungeon,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),EntryFatigueCost=0,RoomFatigueCost=0};
        }
        uint firstNode=id==2?100000382U:100002664U;
        var mode=new LocalExileMode(id,1,1,id==2?100000386U:100000381U,
            [Node(firstNode),Node(firstNode+1),Node(firstNode+2),Node(firstNode+3),Node(firstNode+4)],new(3600,30,1,2));
        var rules=new LocalExileRules(ImmutableDictionary<ushort,LocalExileMode>.Empty.Add(id,mode));
        GameSession Owner()
        {
            ICommandExecutor exec=new LocalEntryExecutor(store,new Ready());
            exec=new LocalExileExecutor(rules,exec,()=>now,()=>0x9E3779B9,store);
            exec=new LocalSemiRaidReconnectExecutor(store,rules,null,null,exec,()=>now);
            exec=new LocalSemiRaidLobbyExecutor(store,new Towns(),exec);
            exec=new LocalDungeonSpecialRewardCountExecutor(store,new NoSpecial(),exec,exile:rules);
            return new(8,new EvildomWarTests.Seed(exec));
        }
        async Task Login(GameSession owner,ushort slot=0,bool create=false)
        {
            await lifecycle.OpenedAsync(TransportKind.Game,Route(owner),default);
            await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());
            if(create)
            {
                await owner.SubmitAsync(new LocalCreateCommand(0,"流放重连"));
                await owner.SubmitAsync(new LocalCreateCommand(0,"流放别角"));
            }
            await owner.SubmitAsync(new LocalSelectCommand(slot));
            await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());
            Check.Equal(LocalEntryPhase.TownReady,Account(owner).Phase);
        }
        async Task Disconnect(GameSession owner)
        {
            owner.Cancel();await owner.Completion;await lifecycle.ClosedAsync(TransportKind.Game,owner);
        }
        static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
        static async Task<LocalExileOutcome> Submit(GameSession s,SessionCommand command)
            =>(LocalExileOutcome)(await s.SubmitAsync(command)).Outcome!;
        await using var first=Owner();await Login(first,create:true);
        Check.Equal("Created",(await Submit(first,new LocalExileCreateCommand(id,1))).Status);
        var paid=await Submit(first,new LocalExileStartCommand());Check.Equal("Started",paid.Status);
        var fatigue=paid.Account.Selected!.Gameplay.Progression.Fatigue;
        var started=paid.State!;
        Check.True(LocalExileReconnectCommand.CanReturn(started,now,now.AddMilliseconds(299999)));
        Check.True(!LocalExileReconnectCommand.CanReturn(started,now,now.AddSeconds(300)));
        Check.True(!LocalExileReconnectCommand.CanReturn(started,now,now.AddMilliseconds(-1)));
        Check.True(LocalExileReconnectCommand.CanReturn(started with {Mode=0},now,now));
        Check.True(!LocalExileReconnectCommand.CanReturn(started with {Mode=0,SoloAdmission=false},now,now));
        Check.True(!LocalExileReconnectCommand.CanReturn(started with {Rewarded=true},now,now));
        Check.True(!LocalExileReconnectCommand.CanReturn(started with {Phase=LocalExilePhase.FinalCleared},now,now));
        Check.True(!LocalExileReconnectCommand.CanReturn(started with {Rule=new(5,30,1,2)},now,now.AddSeconds(5+LocalExileRules.CountdownSeconds)));
        now=now.AddSeconds(LocalExileRules.CountdownSeconds+1);
        var gate=started.Nodes.Single(n=>n.Kind==0&&n.Role==0);
        Check.Equal("Entered",(await Submit(first,new LocalExileEnterCommand(gate.Dungeon))).Status);
        var room=first.Snapshot.Get<LocalDungeonState>()!;
        await first.SubmitAsync(new EvildomWarTests.SeedCommand(room with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true}));
        Check.Equal("NodeCleared",(await Submit(first,new LocalExileClearedCommand())).Status);
        await first.SubmitAsync(new EvildomWarTests.SeedCommand(LocalDungeonState.Empty));
        var next=started.Nodes[3].Dungeon;
        var active=(await Submit(first,new LocalExileEnterCommand(next))).State!;
        Check.True(active.ActiveRun!=Guid.Empty);
        await Disconnect(first);now=now.AddSeconds(120);

        await using var other=Owner();await Login(other,1);
        Check.True(!await cache.ResumeAsync(Route(other),sync,null,default));
        await Disconnect(other);
        await using var second=Owner();await Login(second);
        var context=Route(second);
        Check.True(!await cache.ResumeAsync(context with {ChannelId=19},sync,null,default));
        var account=Account(second);
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},new(),NullLogger.Instance);
        await world.RegisterAsync(second,context.SendAsync,null,context.ChannelId,account.Account,42,default,context);
        await world.EnterTownAsync(second,LocalEntryModule.View(account.Selected!),[],default);
        await world.ApplyOrdinaryCreateAsync(second,new(0,0,4,5,0,0),53,default);
        Check.True(!await cache.ResumeAsync(context,sync,world,default));
        Check.Equal((ushort)53,(await world.PartyOfAsync(second,default))!.Id);
        await world.ForgetSoloPartyAsync(second,default);
        if(id==2)
        {
            var before=await store.ReadAssetsAsync(account,default);
            var c=account.Selected! with {Revision=account.Selected!.Revision+1};
            var refunded=LocalAssetMutations.PlanChange(account,before,[],[],new(),new("exile-entry-ticket:1:1:1","ticket","restored"),c);
            using(var write=await store.PrepareGameplayChangeAsync(account,before,c,refunded,default))write.Commit();
            await world.DisconnectAsync(second,default);await Disconnect(second);
            await using var after=Owner();await Login(after);
            Check.True(!await cache.ResumeAsync(Route(after),sync,null,default));
            Check.True(after.Snapshot.Get<LocalExileState>() is null);
            return;
        }
        frames.Clear();
        Check.True(await cache.ResumeAsync(context,sync,world,default));
        Check.True(frames.Take(8).SequenceEqual(new ushort[]{23,24,9,153,1948,1947,537,537}),string.Join(",",frames));
        var restored=second.Snapshot.Get<LocalExileState>()!;
        Check.Equal(id,(await world.PartyOfAsync(second,default))!.Settings.SemiRaidMode);
        Check.Equal(LocalExileReconnectCommand.Waiting,LocalTownRules.Point(Account(second).Selected!));
        Check.True(restored.Current(Account(second),second.Snapshot.Get<LocalChannelState>()));
        Check.True(restored.Nodes.SequenceEqual(active.Nodes)&&!restored.Selectable(gate.Dungeon)&&restored.Selectable(next));
        Check.Equal(started.Challenge,restored.Challenge);Check.Equal(started.StartedAtUnixMilliseconds,restored.StartedAtUnixMilliseconds);
        Check.Equal(3479,restored.RemainingSeconds(now));Check.Equal(Guid.Empty,restored.ActiveRun);Check.Equal(0U,restored.ActiveDungeon);
        Check.True(!await cache.ResumeAsync(context,sync,null,default));
        Check.Equal("StartReplay",(await Submit(second,new LocalExileStartCommand())).Status);
        Check.Equal(fatigue,Account(second).Selected!.Gameplay.Progression.Fatigue);
        var persisted=await store.ReadAssetsAsync(Account(second),default);
        var key=LocalExileCounts.Key(started.Challenge,DateTimeOffset.FromUnixTimeMilliseconds(started.StartedAtUnixMilliseconds));
        Check.Equal(paid.Assets!.Receipts.Count+2,persisted.Receipts.Count);
        Check.True(!LocalSemiRaidCheckpoint.Pending(Account(second),persisted,now).Any());
        Check.Equal(paid.Assets.Receipts[key].Revision,persisted.Receipts[key].Revision);
        Check.Equal(new LocalExileCounts(1,1),restored.Counts);
        Check.Equal("Entered",(await Submit(second,new LocalExileEnterCommand(next))).Status);
        await world.DisconnectAsync(second,default);await Disconnect(second);
        now=now.AddSeconds(300);
        await using var late=Owner();await Login(late);
        Check.True(!await cache.ResumeAsync(Route(late),sync,null,default));
        Check.True(late.Snapshot.Get<LocalExileState>() is null);
    }

    private static async Task WarAndCrow()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var war=LocalEvildomWarCatalog.Load(pvf,items)!;
        var crow=LocalBlackCrowCatalog.Load(pvf,items)!;
        var exile=LocalExileCatalog.Load(pvf,items)!;
        foreach(uint id in new uint[]{10318001,10310974,10319668})
            Check.True(items.Get(id) is {PvfGiftItem:true,StackLimit:1,WeeklyDeletionDay:4},"retry template "+id);
        foreach(var (black,mode) in new (bool,ushort)[]{(false,2),(true,5),(false,1),(true,0),(false,0),(true,2),(false,6),(true,6)})
        {
            var db=Path.Combine(Program.Work,"semi-rejoin-"+Guid.NewGuid().ToString("N")+".sqlite");
            var store=new SqliteStateStore(db);
            await store.InitializeLocalEntryAsync(default);
            var now=new DateTimeOffset(2026,12,24,12,0,0,TimeSpan.FromHours(8));
            var hook=new LocalSemiRaidReconnect(store,()=>now,()=>crow);
            var lifecycle=hook.Wrap(new Release(store));
            var sync=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,120,3,false,[],[]);
            var frames=new List<ushort>();
            RouteContext Route(GameSession s)=>new(s,(bytes,_)=>{frames.Add(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){ChannelId=black?LocalChannelCatalog.BlackCrowId:LocalChannelCatalog.EvildomWarId,NativePartyNotices=true};
            async Task<GameSession> Login(bool create=false)
            {
                ICommandExecutor exec=new LocalEntryExecutor(store,new Ready());
                exec=new LocalEvildomWarExecutor(war,exec,()=>now,()=>0,store,items);
                exec=new LocalBlackCrowExecutor(crow,exec,()=>now,()=>0,store,items);
                exec=new LocalSemiRaidReconnectExecutor(store,exile,war,crow,exec,()=>now);
                exec=new LocalSemiRaidRetryExecutor(store,items,exec,()=>now);
                exec=new LocalSemiRaidLobbyExecutor(store,new Towns(),exec);
                exec=new LocalDungeonSpecialRewardCountExecutor(store,new NoSpecial(),exec,blackCrow:crow);
                var s=new GameSession(8,new EvildomWarTests.Seed(exec));
                await lifecycle.OpenedAsync(TransportKind.Game,Route(s),default);
                await s.SubmitAsync(new LocalLoginCommand());await s.SubmitAsync(new LocalListCommand());
                if(create)await s.SubmitAsync(new LocalCreateCommand(0,"重连测试"));
                await s.SubmitAsync(new LocalSelectCommand(0));
                await s.SubmitAsync(new LocalTownSyncCommand());await s.SubmitAsync(new LocalTownSyncCommand());
                if(create)
                {
                    var a=s.Snapshot.Get<LocalAccountSnapshot>()!;
                    var assets=await store.ReadAssetsAsync(a,default);
                    using var write=await store.PrepareGameplayChangeAsync(a,assets,a.Selected! with {Level=100},assets,default);
                    write.Commit();
                    await s.SubmitAsync(new EvildomWarTests.SeedCommand(write.ProposedAccount));
                }
                return s;
            }
            async Task Disconnect(GameSession owner)
            {
                owner.Cancel();await owner.Completion;await lifecycle.ClosedAsync(TransportKind.Game,owner);
                store=new SqliteStateStore(db);
                await store.InitializeLocalEntryAsync(default);
                hook=new LocalSemiRaidReconnect(store,()=>now,()=>crow);
                lifecycle=hook.Wrap(new Release(store));
            }
            await using var first=await Login(true);
            async Task Seed(IModuleState value)=>await first.SubmitAsync(new EvildomWarTests.SeedCommand(value));
            if(black)
            {
                await first.SubmitAsync(new LocalBlackCrowCreateCommand(mode));
                var paid=(LocalBlackCrowOutcome)(await first.SubmitAsync(new LocalBlackCrowStartCommand())).Outcome!;
                Check.Equal("Started",paid.Status);
                var run=first.Snapshot.Get<LocalDungeonState>()!;
                var room=run.Definition!.Rooms.First(r=>r!=run.Room);
                await Seed(run with {Phase=LocalDungeonPhase.Ready,Room=room,Visited=run.Visited.Add((room.X,room.Y)),
                    ClearedRooms=run.Visited,NextGroundSlot=17});
                await Seed(paid.State! with {CoinsUsed=1,SkillResets=2,ApcUses=ImmutableDictionary<uint,int>.Empty.Add(paid.State!.FixApc!.Code,1)});
            }
            else
            {
                await first.SubmitAsync(new LocalEvildomWarCreateCommand(mode,war.Modes[mode].Capacity));
                var paid=(LocalEvildomWarOutcome)(await first.SubmitAsync(new LocalEvildomWarStartCommand())).Outcome!;
                Check.Equal("Started",paid.Status);
                now=now.AddSeconds(7);
                var sword=paid.State!.Nodes.Single(n=>n.Kind==2);
                await first.SubmitAsync(new LocalEvildomWarEnterCommand(sword.Dungeon));
                var run=first.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(sword.Dungeon,run.Definition!.Id);
                await Seed(run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=true});
            }
            var fatigue=first.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue;
            int gate=black?LocalBlackCrowRules.Gate:LocalEvildomWarRules.Gate;
            var tag=$"gate={gate} mode={mode}";
            var hold=LocalSemiRaidCheckpoint.Capture(first.Snapshot,first.Snapshot.Get<LocalAccountSnapshot>()!,gate,now);
            Check.True(hold?.Mode==mode,"capture "+tag);
            // Losing the other party members before the socket closes is not
            // equivalent to starting alone, even in a currently one-seat room.
            IModuleState solo=black?first.Snapshot.Get<LocalBlackCrowState>()!:first.Snapshot.Get<LocalEvildomWarState>()!;
            await Seed(black?((LocalBlackCrowState)solo) with {SoloAdmission=false}
                :((LocalEvildomWarState)solo) with {SoloAdmission=false});
            Check.True(LocalSemiRaidCheckpoint.Capture(first.Snapshot,first.Snapshot.Get<LocalAccountSnapshot>()!,gate,now) is null);
            await Seed(solo);
            await Disconnect(first);
            now=now.AddMilliseconds(299999);
            await using var second=await Login();
            var fresh=second.Snapshot.Get<LocalAccountSnapshot>()!;
            var history=await store.ReadAssetsAsync(fresh,default);
            Check.True(LocalSemiRaidCheckpoint.Pending(fresh,history,now).Any(h=>h.Key==hold!.Key),"pending "+tag);
            Check.True(await hook.ResumeAsync(Route(second),sync,null,default),"resume "+tag+" level="+fresh.Selected!.Level);
            Check.True(frames.Take(4).SequenceEqual(new ushort[]{23,24,9,153}));
            Check.Equal(fatigue,second.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
            if(black)
            {
                var before=first.Snapshot.Get<LocalBlackCrowState>()!;
                var b=second.Snapshot.Get<LocalBlackCrowState>()!;
                Check.Equal(before.Challenge,b.Challenge);Check.Equal(before.FixApc!,b.FixApc!);
                Check.Equal(1,b.ApcUses[b.FixApc!.Code]);Check.Equal(1,b.CoinsUsed);Check.Equal(2,b.SkillResets);
                Check.True(new ushort[]{2002,2003,2004,2005,537}.All(frames.Contains),string.Join(",",frames));
                var prior=first.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal("Resumed",((LocalBlackCrowOutcome)(await second.SubmitAsync(new LocalBlackCrowResumeCommand())).Outcome!).Status);
                var current=second.Snapshot.Get<LocalDungeonState>()!;
                Check.True(current.RunId!=prior.RunId&&current.Room==prior.Room&&current.Seed==prior.Seed);
                Check.True(current.ClearedRooms.SetEquals(prior.ClearedRooms)&&current.NextGroundSlot==17);
            }
            else
            {
                var before=first.Snapshot.Get<LocalEvildomWarState>()!;
                var w=second.Snapshot.Get<LocalEvildomWarState>()!;
                Check.Equal(before.Challenge,w.Challenge);Check.Equal(before.StartedAtUnixMilliseconds,w.StartedAtUnixMilliseconds);
                Check.True(w.Nodes.Select(n=>n with {Cleared=false}).SequenceEqual(before.Nodes)&&w.Nodes.Single(n=>n.Kind==2).Cleared);
                Check.True(frames.Contains(1659)&&frames.Contains(537)&&!w.FinalOpen&&w.DamageBuffPercent==w.SwordRate);
            }
            await Disconnect(second);
            now=now.AddSeconds(299);
            await using var last=await Login();
            var town=Route(last) with {ChannelId=19};
            Check.True(!await hook.ResumeAsync(town,sync,null,default)&&!hook.Due(last.Id));
            now=now.AddSeconds(1);
            Check.True(hook.Due(last.Id));
            frames.Clear();await hook.PulseAsync(town,default);
            Check.True(!hook.Due(last.Id)&&frames.Contains(13),string.Join(",",frames));
            await hook.PulseAsync(town,default);
            var ledger=await store.ReadAssetsAsync(last.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal(1,ledger.Receipts.Keys.Count(k=>k.StartsWith("semiraid-retry:",StringComparison.Ordinal)));
            Check.Equal(1,frames.Count(op=>op==13));
            Check.True(!await hook.ResumeAsync(Route(last),sync,null,default));
            await Disconnect(last);
        }
    }
}
