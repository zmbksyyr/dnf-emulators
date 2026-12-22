using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExileReconnectTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile reconnect keeps paid progress without replaying the room, party or fee",()=>Reconnect(6));
        yield return("Exile reconnect rejects an admission restored by a ticket",()=>Reconnect(2));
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
        var cache=new LocalExileReconnect(()=>now);
        var lifecycle=cache.Wrap(new Release(store));
        var sync=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,120,3,false,[],[]);
        var frames=new List<ushort>();
        RouteContext Route(GameSession s)=>new(s,(bytes,_)=>{frames.Add(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=LocalExileModule.ChannelId};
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
            exec=new LocalExileReconnectExecutor(rules,store,exec,()=>now);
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
        Check.True(!LocalExileReconnectCommand.CanReturn(started with {Mode=0},now,now));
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
        Check.True(frames.Take(7).SequenceEqual(new ushort[]{23,24,9,1948,1947,537,537}),string.Join(",",frames));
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
        Check.Equal(paid.Assets!.Receipts.Count,persisted.Receipts.Count);
        Check.Equal(paid.Assets.Receipts[key].Revision,persisted.Receipts[key].Revision);
        Check.Equal(new LocalExileCounts(1,1),restored.Counts);
        Check.Equal("Entered",(await Submit(second,new LocalExileEnterCommand(next))).Status);
        await world.DisconnectAsync(second,default);await Disconnect(second);
        now=now.AddSeconds(300);
        await using var late=Owner();await Login(late);
        Check.True(!await cache.ResumeAsync(Route(late),sync,null,default));
        Check.True(late.Snapshot.Get<LocalExileState>() is null);
    }
}
