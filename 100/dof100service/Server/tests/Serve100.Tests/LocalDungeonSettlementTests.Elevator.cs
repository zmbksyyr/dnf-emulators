using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task ElevatorRooms()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var definitions=new LocalDungeonCatalog(pvf,quests).PreparedDefinitions().Where(d=>d.Id==53).ToArray();
        var ordinary=definitions.First(d=>d.MazeIndex==0);
        Check.True(ordinary.Start is {MapId:16408,Monsters:[{Code:56716,Level:49,ElevatorController:true,BlocksRoom:true}]});
        await ElevatorTcp(ordinary);
        var d=definitions.Single(d=>d.QuestConnections.Contains(3352));
        var origin=d.Rooms.Single(r=>r.MapId==76383);
        var stage=origin.CinematicLayer!;
        Check.True(stage is {MapId:76384,IndependentStage:true,Monsters:[{Code:1,BlocksRoom:false,StoryFriend:true},
            {Code:56716,Level:49,ElevatorController:true,BlocksRoom:true}]});
        Check.True(d.Rooms.All(r=>!r.Monsters.Any(m=>m.ElevatorController)));
        var f=await StoryActor(80,3,100,3351);f.Quests=quests;
        var hero=LocalQuestsRules.Accept(f.Account.Selected!,f.Assets,quests.Get(3352)!,quests);
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        f.Run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,hero.Id,LocalDungeonPhase.Loading,162,[d.Id],d,123)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=origin,Visited=[(origin.X,origin.Y)]};
        var entry=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(d),new FoundationExecutor(),f.Store,quests,true);
        async Task Navigate(SessionCommand command,LocalDungeonStatus expected)
        {
            var outcome=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(outcome.Result==expected,$"{command} {outcome.Reason??outcome.Status}");
            Check.True(!f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[3352].Remaining is [1]);
        }
        var next=new LocalDungeonMoveCommand(1,3);
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        await Navigate(next,LocalDungeonStatus.Rejected);
        await Navigate(new LocalDungeonMoveCommand(origin.X,origin.Y){Layer=true,Sequence=1},LocalDungeonStatus.RoomStarted);
        ushort first=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.Equal((ushort)423,first);
        var death=Death((uint)first+1,hero.Id);
        long before=f.Assets.Revision;
        var early=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!;
        Check.True(!early.ElevatorStopped&&!early.Apply&&f.Assets.Revision==before&&f.Run.DeadActors.IsEmpty);
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        Check.Equal(stage,f.Run.Room!);
        CheckMovieTeams(f.Run,1);
        CheckElevatorPacket(f.Run,1);
        CombatRejected(await Combat(f,Death(first,hero.Id)),"Scenery cannot stop the elevator");
        await Navigate(next,LocalDungeonStatus.Rejected);
        var kill=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death,drops:new NoCleanupDrops())).Outcome!;
        Check.True(kill.ElevatorStopped&&kill.ExperienceAward==0&&kill.Drops.IsEmpty&&!kill.DungeonClearCommitted);
        Check.True(f.Run.ClearedRooms.Contains((origin.X,origin.Y))&&f.Run.DeadActors.SetEquals([(ushort)(first+1)]));
        long revision=f.Assets.Revision;
        var replay=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!;
        Check.True(replay.Result==LocalDungeonCombatStatus.Replay&&!replay.ElevatorStopped&&f.Assets.Revision==revision);
        await Navigate(next,LocalDungeonStatus.RoomStarted);
        await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        Check.Equal(76385U,f.Run.Room!.MapId);
        Check.Equal((ushort)425,LocalDungeonNavigation.ActorBase(f.Run));
        foreach(var map in new uint[]{76385,76386})
        {
            Check.Equal(map,f.Run.Room!.MapId);
            ushort start=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<f.Run.Room!.Monsters.Length;i++)await Kill(f,(ushort)(start+i));
            await Navigate(new LocalDungeonMoveCommand((byte)(f.Run.Room.X+1),3),LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
        }
        Check.Equal(76387U,f.Run.Room!.MapId);
        await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[3352].Remaining is [0]);
    }

    private static void CheckElevatorPacket(LocalDungeonState run,int slot)
    {
        var d=run.Definition!;var room=run.Room!;
        var wire=new LocalDungeonWireRun(d.Id,d.MazeIndex,d.BossX,d.BossY,room.X,room.Y,room.MapId,run.Seed,
            LocalDungeonFlow.WireMonsters(d,room),LocalDungeonNavigation.ActorBase(run));
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            byte[] body=LocalDungeonPackets.Start(wire);
            Check.Bytes([49,0,0,1,0,100,0,0,0,0],body.AsSpan(19+22*slot+12,10).ToArray());
            if(slot>0)Check.Bytes([0,255],body.AsSpan(19+15,2).ToArray());
        }
        finally{NativeGameCodec.Enabled=native;}
    }

    private static async Task ElevatorTcp(LocalDungeonDefinition definition)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("elevator-tcp",definition.Start,owner:owner.Id,token:deadline.Token,dungeonId:definition.Id);
        var room=definition.Start;
        f.Run=f.Run with {Definition=definition,InitializedRooms=[(room.X,room.Y)],Visited=[(room.X,room.Y)]};
        CheckElevatorPacket(f.Run,0);
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true,new NoCleanupDrops());
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            var bytes=Death(402,f.Account.Selected!.Id).CompleteBody.ToArray();
            await LocalEntryTests.Send(client,39,bytes,1);
            Check.Bytes([0,1],(await LocalEntryTests.ReadExpected(client,0,254,1)).Body);
            Check.Bytes(LocalDungeonPackets.DeathNotice(402),(await LocalEntryTests.ReadExpected(client,0,38,1)).Body);
            await LocalEntryTests.Send(client,39,bytes,2);
            Check.Bytes(LocalDungeonPackets.DeathNotice(402),(await LocalEntryTests.ReadExpected(client,0,38,2)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(!run.DungeonCleared&&run.ClearedRooms.Contains((room.X,room.Y)));
            Check.Equal(1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
        }
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
