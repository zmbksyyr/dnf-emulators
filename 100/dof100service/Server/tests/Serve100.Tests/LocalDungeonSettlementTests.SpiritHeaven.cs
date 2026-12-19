using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonExecutor SpiritEntry(Fixture f)
        =>new(f.Store,new AbaddonTowns(),SpiritHeavenTests.Catalog(),new FoundationExecutor(),f.Store,f.Quests,true);
    private static async Task<LocalDungeonOutcome> SpiritExecute(Fixture f,SessionCommand command)
        =>(LocalDungeonOutcome)f.Apply(await SpiritEntry(f).ExecuteAsync(command,f.Context,default)).Outcome!;

    internal static async Task SpiritHeavenGameplay()
    {
        var f=await StormFixture("spirit-heaven-gameplay");
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,100,[LocalSpiritHeavenRules.Dungeon]);
        var entered=await SpiritExecute(f,new LocalDungeonEnterCommand(LocalSpiritHeavenRules.Dungeon,true,0));
        Check.Equal(LocalDungeonStatus.EntryStarted,entered.Result);
        Check.True(f.Run.Definition?.SpiritHeaven is not null);
        Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);
        var loaded=await SpiritExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);
        Check.True(f.Run.Phase==LocalDungeonPhase.Ready,$"phase={f.Run.Phase} apply={loaded.Apply}");
        Check.True(f.Run.SpiritLoadedAtTimestamp>0);
        Check.Equal((uint)120,f.Run.SpiritRemainingSeconds);
        Check.True(!f.Run.SpiritTimedOut);
        var moved=await SpiritExecute(f,new LocalDungeonMoveCommand(2,1));
        Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??"Expected moved room");
        Check.True(f.Run.Room is {X:2,Y:1}&&f.Run.Room.Monsters.Length==1);
        Check.Equal(LocalDungeonStatus.Loaded,(await SpiritExecute(f,new LocalDungeonLoadedCommand())).Result);
        Check.Equal((ushort)409,LocalDungeonNavigation.ActorBase(f.Run));

        // The Spirit Heaven clock starts on the first room load and is not
        // restarted by a room transition. Dead players stop the generic
        // ten-second return, but the tower timeout must continue.
        f.Run=f.Run with {SpiritLoadedAtTimestamp=Stopwatch.GetTimestamp()-Stopwatch.Frequency*10};
        var tick=await SpiritExecute(f,new LocalSpiritHeavenClockCommand(f.Run.RunId));
        Check.Equal(LocalDungeonStatus.SpiritHeavenTick,tick.Result);
        Check.True(f.Run.SpiritRemainingSeconds is 109 or 110);
        Check.True(tick.SpiritRemaining==f.Run.SpiritRemainingSeconds);

        var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor());
        f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,2,0),f.Context,default));
        Check.True(f.Run.Death is not null);
        Check.True(!LocalRevivalRules.Due(f.Run,Stopwatch.GetTimestamp()+Stopwatch.Frequency*60,Stopwatch.Frequency));
        f.Run=f.Run with {SpiritLoadedAtTimestamp=Stopwatch.GetTimestamp()-Stopwatch.Frequency*20};
        var whileDead=await SpiritExecute(f,new LocalSpiritHeavenClockCommand(f.Run.RunId));
        Check.Equal(LocalDungeonStatus.SpiritHeavenTick,whileDead.Result);
        Check.True(f.Run.SpiritRemainingSeconds is 99 or 100 or 101);

        f.Run=f.Run with {SpiritLoadedAtTimestamp=Stopwatch.GetTimestamp()-Stopwatch.Frequency*121};
        var timeout=await SpiritExecute(f,new LocalSpiritHeavenClockCommand(f.Run.RunId));
        Check.Equal(LocalDungeonStatus.SpiritHeavenTimeout,timeout.Result);
        Check.True(f.Run.SpiritTimedOut);
        Check.Equal((uint)0,f.Run.SpiritRemainingSeconds);
        Check.Equal(LocalDungeonStatus.SpiritHeavenIdle,(await SpiritExecute(f,new LocalSpiritHeavenClockCommand(f.Run.RunId))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await SpiritExecute(f,new LocalDungeonMoveCommand(2,2))).Result);

        var returned=await revival.ExecuteAsync(new LocalDungeonReturnCommand(),f.Context,default);
        f.Apply(returned);
        Check.True(f.Run==LocalDungeonState.Empty);
        Check.True(f.Recovery?.Current(f.Account)==true);
    }

    internal static async Task SpiritHeavenTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var clock=new CardClock();
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await StormFixture("spirit-heaven-tcp",owner.Id);
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Selecting,100,[LocalSpiritHeavenRules.Dungeon]);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(entry.Routes());
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner,
            new LocalDeathLifecycle(new CardTestLifecycle(),timeProvider:clock));
        bootstrap.Fixture=f;bootstrap.Inner=new LocalRevivalExecutor(f.Store,
            new LocalDungeonExecutor(f.Store,new AbaddonTowns(),SpiritHeavenTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort sequence=1;
            await LocalEntryTests.Send(client,15,[0,0,0,0],sequence);await LocalEntryTests.ReadExpected(client,1,15,sequence);
            foreach(ushort op in new ushort[]{1722,1772,36,5,27})await LocalEntryTests.ReadExpected(client,0,op,sequence);sequence++;
            var body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,337);body[9]=255;body[10]=255;
            await LocalEntryTests.Send(client,16,body,sequence);
            await LocalEntryTests.ReadExpected(client,0,9,sequence);await LocalEntryTests.ReadExpected(client,1,16,sequence);
            foreach(ushort op in new ushort[]{5,2,2,28,29,36,2,9,120})await LocalEntryTests.ReadExpected(client,0,op,sequence);
            var board=await LocalEntryTests.ReadExpected(client,0,1476,sequence);sequence++;
            Check.Equal(336,board.Body.Length);
            var entered=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(entered.Definition?.SpiritHeaven is not null&&entered.RunId!=Guid.Empty);
            Check.Bytes(board.Body,LocalSpiritHeavenPackets.Cells(LocalSpiritHeavenRules.Cells(entered.Definition!)
                .Select(cell=>new LocalSpiritHeavenWireCell(cell.Monster,cell.Kind,cell.Passive,0)).ToArray()));

            await LocalEntryTests.Send(client,37,new byte[16],sequence);
            await LocalEntryTests.ReadExpected(client,1,37,sequence);
            foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(client,0,op,sequence);
            var firstTimer=await LocalEntryTests.ReadExpected(client,0,1474,sequence);sequence++;
            Check.Equal((uint)120,BinaryPrimitives.ReadUInt32LittleEndian(firstTimer.Body.AsSpan()));

            var move=new byte[100];move[0]=2;move[1]=1;
            await LocalEntryTests.Send(client,45,move,sequence);
            await LocalEntryTests.ReadExpected(client,1,45,sequence);
            foreach(ushort op in new ushort[]{29,36})await LocalEntryTests.ReadExpected(client,0,op,sequence);sequence++;
            await LocalEntryTests.Send(client,37,new byte[16],sequence);
            await LocalEntryTests.ReadExpected(client,1,37,sequence);
            foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(client,0,op,sequence);
            var timer=await LocalEntryTests.ReadExpected(client,0,1474,sequence);sequence++;
            Check.Equal(16,timer.Body.Length);
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(timer.Body.AsSpan()) is >0 and <=120);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.Room is {X:2,Y:1});
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
