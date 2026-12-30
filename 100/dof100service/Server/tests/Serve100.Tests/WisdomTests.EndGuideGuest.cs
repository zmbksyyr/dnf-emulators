using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static async Task EndGuideGuestTcp()
    {
        await Run(false,false);
        await Run(true,false);
        await Run(true,true);

        static async Task Run(bool withGuest,bool guestFirst)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var token=deadline.Token;
            var store=new SqliteStateStore(Path.Combine(Program.Work,"end-guide-guest-"+Guid.NewGuid().ToString("N")+".db"));
            await store.InitializeLocalEntryAsync(token);
            var entrance=new LocalDungeonRoom(0,0,100,[]);
            var boss=new LocalDungeonRoom(1,0,100003473,[new(109013262,135,0),new(LocalWisdomRules.EndGuideMarker,135,3,false){Dummy=true}]);
            var prepared=new LocalDungeonDefinition(LocalWisdomRules.EndGuide,100,0,1,0,entrance)
                {Rooms=[entrance,boss],SelectableDifficulties=[0],EntryTicketCount=27,EntryFatigueCost=8,RoomFatigueCost=0,
                    ResourceHash=new('A',64),DisableClearReward=true,WatcherGaugeCost=100000,WatcherCap=300000};
            var epic=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
            var material=new LocalDungeonDropReward(0,new(10316033,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('F',64))
                {PvfGiftItem=true}){StackCount=1,PvfDungeonReward=true};
            var plan=new LocalWisdomReward(LocalWisdomRules.Policy,new('D',64),600,2,epic)
                {EndGuideGuest=withGuest?new LocalEndGuideGuest(109013266,135,600,300,0,material):null};
            var definition=LocalWisdomRules.BindEndGuide(prepared,plan);
            Check.True(prepared.MatchesPreparedVariant(definition));
            Check.Equal(2,boss.Monsters.Length);
            await using var owner=new GameSession(8,new EntryExecutor(store,definition,false,false));
            foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"ENDGUEST"),
                new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new FundEntry(27,100000),
                new LocalDungeonSelectCommand(0),new LocalDungeonEnterCommand(definition.Id,true,0),new LocalDungeonLoadedCommand()})
                await owner.SubmitAsync(command,token);
            LocalDungeonState Current()=>owner.Snapshot.Get<LocalDungeonState>()!;
            LocalAccountSnapshot Account()=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(LocalDungeonPhase.Ready,Current().Phase);
            using var entry=new LocalEntryModule(store,[1],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(entry.Routes(),false),
                new MemorySink(),NullLogger.Instance,()=>owner,nativePartyNotices:true);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=token.Register(socket.Dispose);
            await server.StartAsync(token);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
            var move=new byte[100];move[0]=1;
            await LocalEntryTests.Send(socket,45,move,10);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,10)).Body);
            var rows=(await LocalEntryTests.ReadExpected(socket,0,29,10)).Body;
            await LocalEntryTests.ReadExpected(socket,0,36,10);
            var room=Current().Room!;ushort guardian=LocalDungeonNavigation.ActorBase(Current()),guest=checked((ushort)(guardian+2));
            Check.Equal(withGuest?3:2,room.Monsters.Length);
            Check.Equal(withGuest,room.Monsters[^1].EndGuideGuest);
            // N29 保持两行静态演员及原编号，乱入只在领主房首次加载后登记。
            Check.Equal((byte)2,rows[18]);
            int stride=Serve100.Protocol.Native.NativeGameCodec.Enabled?22:21;
            for(int i=0;i<2;i++)
            {
                Check.Equal((ushort)(guardian+i),BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(19+i*stride+6)));
                Check.Equal(boss.Monsters[i].Code,BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(19+i*stride+8)));
            }
            await LocalEntryTests.Send(socket,37,new byte[8],11);
            await LocalEntryTests.ReadExpected(socket,1,37,11);
            foreach(ushort opcode in new ushort[]{37,30,120,36,3,2087})await LocalEntryTests.ReadExpected(socket,0,opcode,11);
            if(withGuest)
            {
                var expected=new byte[15];expected[0]=1;
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),109013266);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(5),guest);
                Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,2088,11)).Body);
            }
            await LocalEntryTests.Send(socket,37,new byte[8],12);
            await LocalEntryTests.ReadExpected(socket,1,37,12);
            await LocalEntryTests.Send(socket,120,[],13);
            await LocalEntryTests.ReadExpected(socket,1,120,13);
            Check.Equal(LocalDungeonPhase.Ready,Current().Phase);
            async Task<LocalDungeonCombatOutcome> Kill(ushort actor)
            {
                var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Current().CharacterId);
                return (LocalDungeonCombatOutcome)(await owner.SubmitAsync(
                    new LocalDungeonDeathCommand(actor,Current().CharacterId,body.ToImmutableArray()),token)).Outcome!;
            }
            if(!withGuest)Check.Equal(LocalDungeonCombatStatus.Rejected,(await Kill(guest)).Result);
            ushort[] order=!withGuest?[guardian]:guestFirst?[guest,guardian]:[guardian,guest];
            foreach(ushort actor in order)
            {
                var death=await Kill(actor);bool last=actor==order[^1];
                Check.True(death.Result==LocalDungeonCombatStatus.Accepted,death.Reason??"End Guide death rejected");
                Check.Equal(last,death.DungeonClearCommitted);
                Check.Equal(last,Current().DungeonCleared);
                Check.Equal(last,LocalDungeonCombatRules.RoomCleared(Current(),room));
                var ground=death.Drops.Single();
                Check.Equal(actor,ground.MonsterActor);
                if(actor==guest)Check.Equal(material,ground.Reward);
                var revision=Account().Selected!.Revision;
                var replay=await Kill(actor);
                Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);
                Check.True(!replay.DungeonClearCommitted);
                Check.Equal(ground.ObjectKey,replay.Drops.Single().ObjectKey);
                Check.Equal(revision,Account().Selected!.Revision);
            }
            Check.Equal(order.Length,Current().GroundDrops.Count);
            if(withGuest)
            {
                var drop=Current().GroundDrops.Values.Single(d=>d.MonsterActor==guest);
                var pick=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pick,drop.ObjectKey);
                var pickup=new LocalDungeonPickupCommand(drop.ObjectKey,pick.ToImmutableArray());
                foreach(var result in new[]{LocalDungeonPickupStatus.Accepted,LocalDungeonPickupStatus.Replay})
                    Check.Equal(result,((LocalDungeonPickupOutcome)(await owner.SubmitAsync(pickup,token)).Outcome!).Result);
                var replay=await Kill(guest);
                Check.True(replay.Result==LocalDungeonCombatStatus.Replay&&replay.Drops.IsEmpty);
            }
            var assets=await store.ReadAssetsAsync(Account(),token);
            Check.Equal(guardian,LocalWisdomRules.RequireClear(Account(),assets,Current()));
            Check.Equal(withGuest?1L:0L,LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==10316033).Sum(i=>(long)i.Count));
        }
    }
}
