using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Independent loopback town boundary tests. All resources and databases below are test owned; no client UI is observed.</summary>
internal static partial class TownTransitionTests
{
    // Static independent vectors generated from declared schema and test values.
    private static readonly string SyntheticRoomReturn=Convert.ToHexString(ProtocolTests.Sample("synthetic_C2S_room_return.bin"));
    private static readonly string SyntheticRoomReturnRetry=Convert.ToHexString(ProtocolTests.Sample("synthetic_C2S_room_return_retry.bin"));
    private static readonly string SyntheticGrid8Position=Convert.ToHexString(ProtocolTests.Sample("synthetic_C2S_position_eight.bin"));
    // Reported native36 body, framed synthetically against an isolated character.
    private const string WestCoastEntryBody="280000000037000E01052700000000000000000000";
    private const string SyntheticChannelScript="[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n";
    private static readonly byte[] Bootstrap=Convert.FromHexString("002400000001");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in CatalogCases()) yield return test;
        foreach(var test in RangeCases()) yield return test;
        yield return("Town episode real TCP NPC entry refusal replay reconnect and completed-quest return",EpisodeNpcRoundTrip);
        yield return("Town Miang C36 exact NPC transfer refuses forged arrivals replays once and reconnects in Seria room",MiangNpcTransfer);
        yield return("Town transition synthetic1418 complete frames CRC and mailbox distinction",IndependentFrames);
        yield return("Town transition real TCP room exit motion and area return commit actual coordinates",RoundTrip);
        yield return("Town transition synthetic native35 grid8 and grid9 save XY speed without replacing scene direction",NativePositionAxis);
        yield return("Town transition duplicate36 and1418 and late120143 never recommit or reset area",ReplayAndLateSync);
        yield return("Town transition illegal routes fields origins and phases leave durable characters unchanged",Invalid);
        yield return("Town transition confirmed1418 refusal preserves phase lease and durable position",RoomReturnRefusal);
        yield return("Town transition native36 refusal preserves phase lease and permits subsequent allowed route",TownChangeRefusal);
        yield return("Town bridge real TCP saves cross-town routes quests and qualified home return across reconnect",BridgeRoundTrip);
        yield return("Town Hendon real TCP local routes shared room return and reconnect preserve complete coordinates and revision",HendonSharedRoomRoundTrip);
        yield return("Town West Coast real TCP native entry local routes shared room and reconnect preserve actual coordinates",WestCoastRoundTrip);
        yield return("Town West Coast real TCP quest and level refusals keep connection and other areas reconnect in place",WestCoastRefusalAndAreaReconnect);
        yield return("Town Seria Warp real TCP refusal cannot bypass menu quests through ordinary edges and opaque legacy tails remain compatible",SeriaWarpEligibility);
        yield return("Town Seria Warp real TCP three destinations preserve menu bounds and Five Tombs return point across reconnect",SeriaWarpRoundTrip);
        yield return("Town Seria Warp four additional menu targets preserve qualification native kind replay and reconnect",SeriaWarpAdditionalTargets);
        yield return("Town transition complete invalid saved return point never silently falls back or commits",InvalidSavedReturnPoint);
        yield return("Town transition real SQLite prepare and deferred COMMIT rollback preserve published character",Rollback);
        yield return("Town transition prepared SQLite write cancels on peer close and server stop with bounded queues",CanceledPrepare);
        yield return("Town transition late prepared write cannot modify replacement TCP owner",OwnerReplacement);
        yield return("Town transition committed room exit survives failed actual socket send and reconnect",CommittedSendFailure);
        yield return("Town transition new server instance restores committed area coordinates after normal stop",Restart);
        yield return("Town selection enters configured home and preserves the last outdoor return point",HomeRoomSelection);
        yield return("Town transition existing Next schema preserves characters and rejects partial saved return points",SchemaUpgrade);
    }

    private static Task IndependentFrames()
    {
        foreach(var (hex,sequence) in new[]{(SyntheticRoomReturn,(ushort)3418),(SyntheticRoomReturnRetry,(ushort)3419)})
        {
            byte[] raw=Convert.FromHexString(hex);Check.Equal(13,raw.Length);
            Check.Equal(13,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));
            Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            Check.Equal((byte)1,packet.Class);Check.Equal((ushort)1418,packet.Opcode);Check.Equal(sequence,packet.Sequence);Check.Bytes([],packet.Body);
            raw[11]^=1;Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer));
        }
        return Task.CompletedTask;
    }
    private static async Task RoundTrip()
    {
        await using var f=await Fixture.Create();using var client=await Open(f);ushort id=await CreateReady(client,"ROUTEA");
        var owner=f.Owner;long before=f.Boundary.SuccessfulSaveCommits;
        await CounterTests.Write(client,Convert.FromHexString(SyntheticRoomReturn));await ReadRoomReturn(client,3418,id);
        AssertCharacter(f,38,0,433,311,5,1);Check.Equal(before+1,f.Boundary.SuccessfulSaveCommits);
        // Source-confirmed grid8 is valid and differs from sceneDirection5. The native
        // motion DTO has13B, whereas the existing position35 DTO has7B.
        await LocalEntryTests.Send(client,623,MotionBody(500,350,8,123),70);await Heartbeat(client,71);
        AssertCharacter(f,38,0,500,350,5,2);Check.Equal((ushort)123,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.WireTail);
        await LocalEntryTests.Send(client,36,TownBody(),72);await ReadAreaAndTown(client,72,id,38,1,450,234,5);
        AssertCharacter(f,38,1,450,234,5,3);await Heartbeat(client,73);
        AssertReturnPoint(f,new(38,0,500,350,5));
        await LocalEntryTests.Send(client,1418,[],74);await ReadRoomReturn(client,74,id,500,350);
        AssertCharacter(f,38,0,500,350,5,4);AssertReturnPoint(f,new(38,0,500,350,5));
        // Fixed native36 body evidence permits an arrival other than the local
        // initial450/234. Preserve873/253 as actual coordinates, not a spawn.
        await LocalEntryTests.Send(client,36,TownBody(x:873,y:253),75);await ReadAreaAndTown(client,75,id,38,1,873,253,5);
        AssertCharacter(f,38,1,873,253,5,5);AssertReturnPoint(f,new(38,0,500,350,5));await Heartbeat(client,76);
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode is 36 or 623));
        Check.Equal(before+5,f.Boundary.SuccessfulSaveCommits);
    }
    private static async Task NativePositionAxis()
    {
        byte[] original=Convert.FromHexString(SyntheticGrid8Position);Check.Equal(20,original.Length);
        Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(7)),IndependentCrc(original.AsSpan(11)));
        var decoded=PacketCodec.Decode(original,TransportKind.Game,PacketDirection.ClientToServer);
        Check.Equal((byte)1,decoded.Class);Check.Equal((ushort)35,decoded.Opcode);Check.Equal((ushort)3035,decoded.Sequence);
        Check.Bytes([0x6E,2,0xC3,0,8,100,0],decoded.Body);
        await using var fixture=await Fixture.Create();Socket client=await Open(fixture);
        try
        {
            ushort id=await CreateReady(client,"NATIVEAXIS");int before=fixture.Boundary.SuccessfulSaveCommits;
            await CounterTests.Write(client,original);await Heartbeat(client,107);
            AssertCharacter(fixture,38,1,622,195,5,1);AssertSpeed(fixture,100);Check.Equal(before+1,fixture.Boundary.SuccessfulSaveCommits);
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(630,200,9,123),108);await Heartbeat(client,109);
            AssertCharacter(fixture,38,1,630,200,5,2);AssertSpeed(fixture,123);
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(640,210,1,111),110);await Heartbeat(client,111);
            AssertCharacter(fixture,38,1,640,210,5,3);AssertSpeed(fixture,111);Check.Equal(before+3,fixture.Boundary.SuccessfulSaveCommits);
            Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Opcode==35 && t.Outcome=="Sent"));
            foreach(byte invalidGrid in new byte[]{0,10})
            {
                client.Dispose();await Check.Eventually(()=>fixture.Server.ActiveConnections==0);client=await Open(fixture);
                await LocalEntryTests.List(client);await EnterTown(client,2,id,x:640,y:210);
                AssertCharacter(fixture,38,1,640,210,5,3);AssertSpeed(fixture,111);
                var selected=fixture.State.Selected!;string rows=CharacterRows(fixture.Database);int commits=fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(client,35,LocalEntryTests.Position(777,346,invalidGrid,222),112);await Eof(client);
                await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
                Check.True(ReferenceEquals(selected,fixture.State.Selected));Check.Equal(rows,CharacterRows(fixture.Database));
                Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);
            }
        }
        finally{client.Dispose();}
    }
    private static async Task ReplayAndLateSync()
    {
        await using var f=await Fixture.Create();using var client=await Open(f);ushort id=await CreateReady(client,"REPLAYA");
        await CounterTests.Write(client,Convert.FromHexString(SyntheticRoomReturn));await ReadRoomReturn(client,3418,id);
        await LocalEntryTests.Send(client,623,MotionBody(500,350),63);await Heartbeat(client,64);
        var outside=f.State;string outsideRows=CharacterRows(f.Database);int outsideCommits=f.Boundary.SuccessfulSaveCommits;
        await CounterTests.Write(client,Convert.FromHexString(SyntheticRoomReturnRetry));await ReadRoomReturn(client,3419,id,500,350);
        Check.True(ReferenceEquals(outside,f.State));Check.Equal(outsideRows,CharacterRows(f.Database));Check.Equal(outsideCommits,f.Boundary.SuccessfulSaveCommits);
        await LateSync(client,80);Check.True(ReferenceEquals(outside,f.State));Check.Equal(outsideRows,CharacterRows(f.Database));
        byte[] enter=TownBody();await LocalEntryTests.Send(client,36,enter,90);await ReadAreaAndTown(client,90,id,38,1,450,234,5);
        await LocalEntryTests.Send(client,623,MotionBody(460,230),88);await Heartbeat(client,89);
        var room=f.State;string roomRows=CharacterRows(f.Database);int roomCommits=f.Boundary.SuccessfulSaveCommits;
        byte[] combined=Frame(36,enter,91).Concat(Frame(120,[],92)).Concat(Frame(143,Bootstrap,93)).ToArray();
        // Coalesced complete requests exercise the actual bounded receive path.
        await CounterTests.Write(client,combined);await ReadAreaAndTown(client,91,id,38,1,460,230,5);
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,92)).Body);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(client,1,143,93)).Body);await Heartbeat(client,94);
        Check.True(ReferenceEquals(room,f.State));Check.Equal(roomRows,CharacterRows(f.Database));Check.Equal(roomCommits,f.Boundary.SuccessfulSaveCommits);
        Check.Equal(1,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==376));
        Check.Equal(1,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==124));
        Check.Equal(1,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==9));
    }
    private static async Task Invalid()
    {
        await using var f=await Fixture.Create();ushort id;
        using(var first=await Open(f)){id=await CreateReady(first,"INVALIDA");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        var invalid=new List<(ushort Opcode,byte[] Body)>
        {
            (36,TownBody()[..^1]),(36,[..TownBody(),0]),
            (623,MotionBody(grid:0)),(623,MotionBody(grid:10)),(623,MotionBody(parameter:1)),
            (623,MotionBody()[..^1]),(1418,[0])
        };
        byte[] signedTown=TownBody();BinaryPrimitives.WriteUInt32LittleEndian(signedTown,0x80000000);invalid.Add((36,signedTown));
        byte[] badZeros=MotionBody();badZeros[12]=1;invalid.Add((623,badZeros));
        foreach(var request in invalid)
        {
            using var client=await Open(f);await LocalEntryTests.List(client);await EnterTown(client,2,id);
            var state=f.State;var selected=state.Selected!;string before=CharacterRows(f.Database);int commits=f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,request.Opcode,request.Body,40);await Eof(client);await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(ReferenceEquals(selected,f.Owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected));
            Check.Equal(before,CharacterRows(f.Database));Check.Equal(commits,f.Boundary.SuccessfulSaveCommits);
        }
        foreach(ushort opcode in new ushort[]{623})
        {
            using var client=await Open(f);await LocalEntryTests.List(client);string before=CharacterRows(f.Database);
            await LocalEntryTests.Send(client,opcode,opcode==36?TownBody():opcode==623?MotionBody():[],41);await Eof(client);
            await Check.Eventually(()=>f.Server.ActiveConnections==0);Check.Equal(before,CharacterRows(f.Database));
        }
    }
    private static async Task TownChangeRefusal()
    {
        await using(var fixture=await Fixture.Create())
        {
            using var client=await Open(fixture);ushort id=await CreateReady(client,"SOFTROUTE");
            foreach(var body in new[]{TownBody(town:99,previousArea:1),TownBody(area:2,previousArea:1),
                TownBody(previousTown:37,previousArea:1),TownBody(previousArea:9),
                TownBody(x:ushort.MaxValue,previousArea:1),TownBody(direction:8,previousArea:1),
                // 码头出口的 -2/-2 请求：回绝并保留连接。
                TownBody(town:uint.MaxValue-1,area:254,x:0,y:0,previousArea:1)})
                await RefusedTownChange(fixture,client,body,50);
            await LocalEntryTests.Send(client,36,TownBody(area:0,x:433,y:311,previousArea:1),52);
            await ReadAreaAndTown(client,52,id,38,0,433,311,5);AssertCharacter(fixture,38,0,433,311,5,1);
        }
        foreach(string phase in new[]{"Authenticated","CharacterList","TownLoading","NoRoutes"})
        {
            await using var fixture=await Fixture.Create(routesAvailable:phase!="NoRoutes");using var client=await Open(fixture);
            if(phase=="CharacterList")await LocalEntryTests.List(client);
            else if(phase=="TownLoading")
            {
                await LocalEntryTests.List(client);ushort id=await LocalEntryTests.Create(client,"LOADINGROUTE",2);
                await EnterTown(client,3,id,confirm:false);
            }
            else if(phase=="NoRoutes")await CreateReady(client,"MISSINGROUTE");
            await RefusedTownChange(fixture,client,TownBody(),53);
            if(phase=="TownLoading")
            {
                await LocalEntryTests.Send(client,120,[],55);await LocalEntryTests.ReadExpected(client,1,120,55);
                await LocalEntryTests.ReadExpected(client,0,2,55);Check.Equal(LocalEntryPhase.TownReady,fixture.State.Phase);
                ushort id=fixture.State.Selected!.Id;
                await LocalEntryTests.Send(client,36,TownBody(area:0,x:433,y:311,previousArea:1),56);
                await ReadAreaAndTown(client,56,id,38,0,433,311,5);
            }
        }
    }
    private static async Task RefusedTownChange(Fixture fixture,Socket client,byte[] body,ushort sequence)
    {
        var before=fixture.State;string rows=CharacterRows(fixture.Database);int commits=fixture.Boundary.SuccessfulSaveCommits;
        await LocalEntryTests.Send(client,36,body,sequence);var failure=await LocalEntryTests.ReadExpected(client,1,36,sequence);
        byte[] expected=[0,0,0,body[0],body[1],body[2],body[3],body[4]];
        Check.Equal(24,failure.Raw.Length);Check.Bytes(expected,failure.Body);await Heartbeat(client,checked((ushort)(sequence+1)));
        Check.True(ReferenceEquals(before,fixture.State));Check.Equal(rows,CharacterRows(fixture.Database));
        Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);Check.True(fixture.Owner.Snapshot.Active);
        Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode is 23 or 24 && Sequence(t.Raw)==sequence));
    }
    private static async Task RoomReturnRefusal()
    {
        foreach(string phase in new[]{"Authenticated","CharacterList","TownLoading","NoRoutes","UnmatchedOutdoor"})
        {
            await using var fixture=await Fixture.Create(routesAvailable:phase!="NoRoutes");Socket socket=await Open(fixture);
            try
            {
                if(phase=="CharacterList")await LocalEntryTests.List(socket);
                else if(phase=="TownLoading")
                {
                    await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"PHASEROUTE",2);
                    await EnterTown(socket,3,id,confirm:false);Check.Equal(LocalEntryPhase.TownLoading,fixture.State.Phase);
                }
                else if(phase=="NoRoutes")await CreateReady(socket,"NOROUTES");
                else if(phase=="UnmatchedOutdoor")
                {
                    ushort id=await CreateReady(socket,"OUTDOORFAIL");await LocalEntryTests.Send(socket,1418,[],48);await ReadRoomReturn(socket,48,id);
                    socket.Dispose();await Check.Eventually(()=>fixture.Server.ActiveConnections==0);socket=await Open(fixture);
                    await LocalEntryTests.List(socket);await EnterTown(socket,2,id,38,0,433,311,state:0);
                    Check.True(fixture.State.LastSceneTransition==null,"New connection must not inherit a replay authorization");
                }
                var before=fixture.State;string rows=CharacterRows(fixture.Database);int commits=fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(socket,1418,[],50);var failure=await LocalEntryTests.ReadExpected(socket,1,1418,50);
                Check.Equal(18,failure.Raw.Length);Check.Bytes([0,0],failure.Body);await Heartbeat(socket,51);
                Check.True(ReferenceEquals(before,fixture.State));Check.Equal(rows,CharacterRows(fixture.Database));Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);
                Check.True(fixture.Owner.Snapshot.Active);
                Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode is 23 or 24 && Sequence(t.Raw)==50));
            }
            finally{socket.Dispose();}
        }
    }
    private static async Task BridgeRoundTrip()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.ConnectionRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"BRIDGEROUTE");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        string gameplay=JsonSerializer.Serialize(LocalTownResourceTests.ConnectionCharacter(20,3155,3156).Gameplay);
        using(var db=Database(fixture.Database))
        using(var command=db.CreateCommand())
        {
            command.CommandText="UPDATE local_entry_characters SET level=20,gameplay_json=$gameplay WHERE id=$id";
            command.Parameters.AddWithValue("$gameplay",gameplay);command.Parameters.AddWithValue("$id",id);Check.Equal(1,command.ExecuteNonQuery());
        }
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id);
            await LocalEntryTests.Send(client,1418,[],60);await ReadRoomReturn(client,60,id);
            await LocalEntryTests.Send(client,623,MotionBody(1605,337),61);await Heartbeat(client,62);
            await LocalEntryTests.Send(client,36,TownBody(area:3,x:176,y:154),63);
            await ReadAreaAndTown(client,63,id,38,3,176,154,5);AssertCharacter(fixture,38,3,176,154,5,3);
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,36,TownBody(area:3,x:176,y:154),64);
            await ReadAreaAndTown(client,64,id,38,3,176,154,5);Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);
            await LocalEntryTests.Send(client,36,TownBody(town:39,area:0,x:300,y:130,previousArea:3),65);
            await ReadAreaAndTown(client,65,id,39,0,300,130,5);AssertCharacter(fixture,39,0,300,130,5,4);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,39,0,300,130,state:0);
            Check.Equal(gameplay,GameplayRow(fixture.Database,id));
            await LocalEntryTests.Send(client,36,TownBody(area:3,x:750,y:340,previousTown:39),66);
            await ReadAreaAndTown(client,66,id,38,3,750,340,5);AssertCharacter(fixture,38,3,750,340,5,5);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,6);AssertReturnPoint(fixture,new(38,3,750,340,5));
            await LocalEntryTests.Send(client,1418,[],67);
            var returned=await LocalEntryTests.ReadExpected(client,1,1418,67);Check.Bytes([1,255,255,255,255],returned.Body);
            await ReadAreaAndTown(client,67,id,38,3,750,340,5);AssertCharacter(fixture,38,3,750,340,5,7);
            await LocalEntryTests.Send(client,36,TownBody(area:0,x:1400,y:360,previousArea:3),68);
            await ReadAreaAndTown(client,68,id,38,0,1400,360,5);AssertCharacter(fixture,38,0,1400,360,5,8);
            Check.Equal(gameplay,GameplayRow(fixture.Database,id));await Heartbeat(client,69);
        }
        static string GameplayRow(string database,ushort id)
        {
            using var db=Database(database);using var command=db.CreateCommand();
            command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";command.Parameters.AddWithValue("$id",id);
            return (string)command.ExecuteScalar()!;
        }
    }

    private static async Task HendonSharedRoomRoundTrip()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.HendonRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"HENDONROOM");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        string gameplay=JsonSerializer.Serialize(LocalTownResourceTests.ConnectionCharacter(22,3156,3186).Gameplay);
        using(var db=Database(fixture.Database))
        using(var command=db.CreateCommand())
        {
            command.CommandText="UPDATE local_entry_characters SET level=22,gameplay_json=$gameplay,town=39,area=0,x=1805,y=268,direction=7,state=0 WHERE id=$id";
            command.Parameters.AddWithValue("$gameplay",gameplay);command.Parameters.AddWithValue("$id",id);Check.Equal(1,command.ExecuteNonQuery());
        }
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,1);AssertReturnPoint(fixture,new(39,0,1805,268,7));
            await LocalEntryTests.Send(client,1418,[],150);await ReadRoomReturn(client,150,id,1805,268,town:39,direction:7);
            AssertCharacter(fixture,39,0,1805,268,7,2);
            long revision=2;ushort sequence=151;
            foreach(var (from,to,x,y,direction) in new (byte,byte,ushort,ushort,byte)[]
            {
                (0,1,450,220,2),(1,0,650,245,6),(0,3,1280,230,3),(3,2,210,245,4),
                (2,4,400,285,0),(4,2,700,240,1),(2,3,620,210,2),(3,0,578,166,7)
            })
            {
                await LocalEntryTests.Send(client,36,TownBody(town:39,area:to,x:x,y:y,direction:direction,previousTown:39,previousArea:from),sequence);
                await ReadAreaAndTown(client,sequence++,id,39,to,x,y,direction);
                AssertCharacter(fixture,39,to,x,y,direction,++revision);
            }
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,36,TownBody(town:39,area:4,previousTown:39),160);
            Check.Bytes([0,0,0,39,0,0,0,4],(await LocalEntryTests.ReadExpected(client,1,36,160)).Body);
            await Heartbeat(client,161);AssertCharacter(fixture,39,0,578,166,7,10);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);
            await LocalEntryTests.Send(client,36,TownBody(x:873,y:253,previousTown:39),162);
            await ReadAreaAndTown(client,162,id,38,1,873,253,5);AssertCharacter(fixture,38,1,873,253,5,11);
            AssertReturnPoint(fixture,new(39,0,578,166,7));
            await LocalEntryTests.Send(client,623,MotionBody(860,253,8,123),163);await Heartbeat(client,164);
            AssertCharacter(fixture,38,1,860,253,5,12);AssertSpeed(fixture,123);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,x:860,y:253,state:0);
            AssertCharacter(fixture,38,1,860,253,5,12);AssertReturnPoint(fixture,new(39,0,578,166,7));AssertSpeed(fixture,123);
            await LocalEntryTests.Send(client,1418,[],165);await ReadRoomReturn(client,165,id,578,166,town:39,direction:7);
            AssertCharacter(fixture,39,0,578,166,7,13);
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],166);await ReadRoomReturn(client,166,id,578,166,town:39,direction:7);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);AssertCharacter(fixture,39,0,578,166,7,13);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,14);AssertReturnPoint(fixture,new(39,0,578,166,7));
            await LocalEntryTests.Send(client,1418,[],167);await ReadRoomReturn(client,167,id,578,166,town:39,direction:7);
            AssertCharacter(fixture,39,0,578,166,7,15);await Heartbeat(client,168);
            await LocalEntryTests.Send(client,36,TownBody(town:39,area:1,x:450,y:220,direction:2,previousTown:39),169);
            await ReadAreaAndTown(client,169,id,39,1,450,220,2);AssertCharacter(fixture,39,1,450,220,2,16);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,town:39,area:1,x:450,y:220,direction:2,state:0);
            AssertCharacter(fixture,39,1,450,220,2,16);AssertReturnPoint(fixture,new(39,0,578,166,7));
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],170);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,1418,170)).Body);await Heartbeat(client,171);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);AssertCharacter(fixture,39,1,450,220,2,16);
        }
    }
    private static async Task WestCoastRoundTrip()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.WestRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"WESTCOAST");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        // No 3186 or additional exit quest is needed for the cross-town edge.
        SeedTownCharacter(fixture,id,24,new(39,0,1805,268,7),3156,3159,3194);
        long revision=0;
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,++revision);AssertReturnPoint(fixture,new(39,0,1805,268,7));
            await LocalEntryTests.Send(client,1418,[],180);await ReadRoomReturn(client,180,id,1805,268,town:39,direction:7);
            AssertCharacter(fixture,39,0,1805,268,7,++revision);
            byte[] entry=Convert.FromHexString(WestCoastEntryBody);
            await LocalEntryTests.Send(client,36,entry,181);await ReadAreaAndTown(client,181,id,40,0,55,270,5);
            AssertCharacter(fixture,40,0,55,270,5,++revision);
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,36,entry,182);await ReadAreaAndTown(client,182,id,40,0,55,270,5);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);AssertCharacter(fixture,40,0,55,270,5,revision);
            await LocalEntryTests.Send(client,623,MotionBody(77,291,9,173),183);await Heartbeat(client,184);
            AssertCharacter(fixture,40,0,77,291,5,++revision);AssertSpeed(fixture,173);
            ushort sequence=185;
            foreach(var (from,to,x,y,direction) in new (byte,byte,ushort,ushort,byte)[]
            {
                (0,1,450,220,2),(1,3,250,215,6),(3,1,510,230,1),(1,4,420,240,0),(4,1,560,244,1),
                (1,0,740,280,6),(0,2,820,250,3),(2,0,870,260,4),(0,3,250,220,7),(3,0,810,300,2)
            })
            {
                await LocalEntryTests.Send(client,36,TownBody(town:40,area:to,x:x,y:y,direction:direction,previousTown:40,previousArea:from),sequence);
                await ReadAreaAndTown(client,sequence++,id,40,to,x,y,direction);
                AssertCharacter(fixture,40,to,x,y,direction,++revision);
            }
            await RefusedTownChange(fixture,client,TownBody(town:40,area:4,previousTown:40),200);
            await LocalEntryTests.Send(client,36,TownBody(x:873,y:253,previousTown:40),202);
            await ReadAreaAndTown(client,202,id,38,1,873,253,5);AssertCharacter(fixture,38,1,873,253,5,++revision);
            AssertReturnPoint(fixture,new(40,0,810,300,2));
            await LocalEntryTests.Send(client,623,MotionBody(860,253,8,123),203);await Heartbeat(client,204);
            AssertCharacter(fixture,38,1,860,253,5,++revision);AssertSpeed(fixture,123);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,x:860,y:253,state:0);
            AssertCharacter(fixture,38,1,860,253,5,revision);AssertReturnPoint(fixture,new(40,0,810,300,2));AssertSpeed(fixture,123);
            await LocalEntryTests.Send(client,36,TownBody(town:40,area:0,x:810,y:300,direction:2,previousArea:1),205);
            await ReadAreaAndTown(client,205,id,40,0,810,300,2);AssertCharacter(fixture,40,0,810,300,2,++revision);
            await LocalEntryTests.Send(client,36,TownBody(x:873,y:253,previousTown:40),206);
            await ReadAreaAndTown(client,206,id,38,1,873,253,5);AssertCharacter(fixture,38,1,873,253,5,++revision);
            AssertReturnPoint(fixture,new(40,0,810,300,2));
            await LocalEntryTests.Send(client,1418,[],207);await ReadRoomReturn(client,207,id,810,300,town:40,direction:2);
            AssertCharacter(fixture,40,0,810,300,2,++revision);
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],208);await ReadRoomReturn(client,208,id,810,300,town:40,direction:2);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);AssertCharacter(fixture,40,0,810,300,2,revision);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,++revision);AssertReturnPoint(fixture,new(40,0,810,300,2));AssertSpeed(fixture,123);
            await LocalEntryTests.Send(client,1418,[],209);await ReadRoomReturn(client,209,id,810,300,town:40,direction:2);
            AssertCharacter(fixture,40,0,810,300,2,++revision);
            await LocalEntryTests.Send(client,36,TownBody(town:39,area:0,x:2000,y:290,direction:6,previousTown:40),210);
            await ReadAreaAndTown(client,210,id,39,0,2000,290,6);AssertCharacter(fixture,39,0,2000,290,6,++revision);
            await Heartbeat(client,211);
        }
    }
    private static async Task WestCoastRefusalAndAreaReconnect()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.WestRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"WESTGATES");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        // Representative TCP boundaries; the complete gate matrix belongs to resource tests.
        foreach(var (town,area,level,cleared,targets) in new (ushort,byte,byte,ushort[],byte[])[]
        {
            (40,1,17,[3156],[3,4]),(40,3,17,[3159],[0,1]),
            (40,1,23,[3156,3159,3194],[4]),(38,1,16,[3156],[0])
        })
        {
            SeedTownCharacter(fixture,id,level,new(town,area,501,211,1),cleared);
            using(var client=await Open(fixture))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,town,area,501,211,1,state:0);
                ushort sequence=220;
                foreach(byte target in targets)
                {
                    await RefusedTownChange(fixture,client,TownBody(town:40,area:target,previousTown:town,previousArea:area),sequence);
                    sequence+=2;
                }
                AssertCharacter(fixture,town,area,501,211,1,0);
            }
            await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        }
        SeedTownCharacter(fixture,id,24,new(40,1,501,211,1),3156,3159,3194);
        Socket socket=await Open(fixture);
        try
        {
            await LocalEntryTests.List(socket);await EnterTown(socket,2,id,40,1,501,211,1,state:0);
            long revision=0;ushort sequence=230;
            foreach(var (from,to,x,y,direction,reconnect) in new (byte,byte,ushort,ushort,byte,bool)[]
            {
                (1,4,440,284,0,true),(4,1,560,244,1,true),(1,3,250,215,6,true),
                (3,0,700,260,7,false),(0,2,830,240,4,true)
            })
            {
                await LocalEntryTests.Send(socket,36,TownBody(town:40,area:to,x:x,y:y,direction:direction,previousTown:40,previousArea:from),sequence);
                await ReadAreaAndTown(socket,sequence++,id,40,to,x,y,direction);
                AssertCharacter(fixture,40,to,x,y,direction,++revision);
                if(!reconnect)continue;
                socket.Dispose();await Check.Eventually(()=>fixture.Server.ActiveConnections==0);socket=await Open(fixture);
                await LocalEntryTests.List(socket);await EnterTown(socket,2,id,40,to,x,y,direction,state:0);
                AssertCharacter(fixture,40,to,x,y,direction,revision);Check.True(fixture.State.Selected!.RoomReturnPoint==null);
                int commits=fixture.Boundary.SuccessfulSaveCommits;
                await LocalEntryTests.Send(socket,1418,[],sequence);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,1418,sequence)).Body);
                await Heartbeat(socket,++sequence);AssertCharacter(fixture,40,to,x,y,direction,revision);
                Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);sequence++;
            }
        }
        finally{socket.Dispose();}
    }
    private static void SeedTownCharacter(Fixture fixture,ushort id,byte level,LocalTownPoint point,params ushort[] cleared)
    {
        Check.Equal(0,fixture.Server.ActiveConnections);
        using var db=Database(fixture.Database);using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_characters SET level=$level,gameplay_json=$gameplay,town=$town,area=$area,x=$x,y=$y,direction=$direction,state=0 WHERE id=$id";
        command.Parameters.AddWithValue("$level",level);
        command.Parameters.AddWithValue("$gameplay",JsonSerializer.Serialize(LocalTownResourceTests.ConnectionCharacter(level,cleared).Gameplay));
        command.Parameters.AddWithValue("$town",point.Town);command.Parameters.AddWithValue("$area",point.Area);
        command.Parameters.AddWithValue("$x",point.X);command.Parameters.AddWithValue("$y",point.Y);
        command.Parameters.AddWithValue("$direction",point.Direction);command.Parameters.AddWithValue("$id",id);
        Check.Equal(1,command.ExecuteNonQuery());
    }
    private static async Task InvalidSavedReturnPoint()
    {
        // These are complete, independently persisted tuples within SQLite's
        // storage width. They are not partial rows or missing destinations.
        foreach(var point in new LocalTownPoint[]{new(38,2,433,311,5),new(38,1,450,234,5),new(38,0,32768,311,5)})
        {
            await using var fixture=await Fixture.Create();ushort id;
            using(var initial=await Open(fixture)){id=await CreateReady(initial,"INVALIDRETURN");}
            await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
            Sql(fixture.Database,$"UPDATE local_entry_characters SET return_town={point.Town},return_area={point.Area},return_x={point.X},return_y={point.Y},return_direction={point.Direction} WHERE id={id}");
            using var client=await Open(fixture);await LocalEntryTests.List(client);await EnterTown(client,2,id);
            // Login/select/read must load this actual stored tuple; testing
            // only an executor input would miss a storage fallback.
            AssertReturnPoint(fixture,point);var before=fixture.State;
            string rows=CharacterRows(fixture.Database);int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],50);var failure=await LocalEntryTests.ReadExpected(client,1,1418,50);
            Check.Equal(18,failure.Raw.Length);Check.Bytes([0,0],failure.Body);await Heartbeat(client,51);
            Check.True(ReferenceEquals(before,fixture.State));Check.Equal(rows,CharacterRows(fixture.Database));
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);Check.True(fixture.Owner.Snapshot.Active);
            Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode is 23 or 24 && Sequence(t.Raw)==50));
            AssertCharacter(fixture,38,1,450,234,5,0);AssertReturnPoint(fixture,point);
        }
    }
    private static async Task Rollback()
    {
        foreach(string failure in new[]{"Prepare","Commit"})
        {
            await using var f=await Fixture.Create();using var client=await Open(f);ushort id=await CreateReady(client,"ROLLBACKA");
            var owner=f.Owner;var selected=f.State.Selected!;string before=CharacterRows(f.Database);int committed=f.Boundary.SuccessfulSaveCommits;
            Sql(f.Database,failure=="Prepare" ? "CREATE TRIGGER fail_route BEFORE UPDATE OF area ON local_entry_characters BEGIN SELECT RAISE(ABORT,'route prepare failure'); END;" : """
                CREATE TABLE fault_parent(id INTEGER PRIMARY KEY);
                CREATE TABLE fault_child(id INTEGER REFERENCES fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER fail_route AFTER UPDATE OF area ON local_entry_characters BEGIN INSERT INTO fault_child VALUES(999); END;
                """);
            await LocalEntryTests.Send(client,36,TownBody(area:0,x:433,y:311,previousArea:1),50);await Eof(client);
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(ReferenceEquals(selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected));
            Check.Equal(before,CharacterRows(f.Database));Check.Equal(committed,f.Boundary.SuccessfulSaveCommits);
            Check.True(f.Sink.Traces.Any(t=>t.Outcome=="LocalEntryPersistenceFailure" && t.Detail!.Contains(failure,StringComparison.Ordinal)));
            if(failure=="Commit")Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM fault_child"));
            Sql(f.Database,"DROP TRIGGER fail_route;");using var recovered=await Open(f);await LocalEntryTests.List(recovered);await EnterTown(recovered,2,id);
            await LocalEntryTests.Send(recovered,36,TownBody(area:0,x:433,y:311,previousArea:1),51);await ReadAreaAndTown(recovered,51,id,38,0,433,311,5);
            AssertCharacter(f,38,0,433,311,5,1);
        }
    }
    private static async Task CanceledPrepare()
    {
        foreach(bool stop in new[]{false,true})
        {
            await using var f=await Fixture.Create();using var client=await Open(f);await CreateReady(client,"CANCELA");
            string before=CharacterRows(f.Database);int committed=f.Boundary.SuccessfulSaveCommits,disposed=f.Boundary.DisposedSaveWrites;
            f.Boundary.Arm();await LocalEntryTests.Send(client,36,TownBody(area:0,x:433,y:311,previousArea:1),60);
            try
            {
                await f.Boundary.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));Check.Equal(before,CharacterRows(f.Database));
                byte[] queued=Enumerable.Range(61,8).SelectMany(sequence=>Frame(36,TownBody(area:0,x:433,y:311,previousArea:1),(ushort)sequence)).ToArray();
                await CounterTests.Write(client,queued);
                // TCP can split this batch: with one prepared request, queue1
                // and the next enqueue blocked, only three frames need have
                // reached Received. Requiring all nine would assume one read.
                await Check.Eventually(()=>f.Sink.Traces.Count(t=>t.Opcode==36 && t.Outcome=="Received")>=3);
                if(stop){int channel=f.Server.ChannelPort,game=f.Server.GamePort;await f.Server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));Bind(channel);Bind(game);}
                else{client.Shutdown(SocketShutdown.Both);client.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);}
                Check.Equal(before,CharacterRows(f.Database));Check.Equal(committed,f.Boundary.SuccessfulSaveCommits);
                Check.Equal(disposed+1,f.Boundary.DisposedSaveWrites);Check.True(f.Sessions.All(session=>session.Completion.IsCompleted && !session.Snapshot.Active));
                Check.Equal(0,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==23 && Sequence(t.Raw)>=60));
                Check.Equal(0,f.Sink.Traces.Count(t=>t.Outcome=="ConnectionFailure"));
            }
            finally{f.Boundary.Release.TrySetResult();}
        }
    }
    private static async Task OwnerReplacement()
    {
        await using var f=await Fixture.Create(ignoreCancellation:true);using var old=await Open(f);ushort id=await CreateReady(old,"OWNERROUTE");
        var owner=f.Owner;var state=f.State;string before=CharacterRows(f.Database);int committed=f.Boundary.SuccessfulSaveCommits,disposed=f.Boundary.DisposedSaveWrites;
        f.Boundary.Arm();await LocalEntryTests.Send(old,36,TownBody(area:0,x:433,y:311,previousArea:1),70);
        await f.Boundary.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));using var replacement=await Client(f.Server.GamePort);
        try
        {await Check.Eventually(()=>!owner.Snapshot.Active);Check.True(!owner.Completion.IsCompleted,"Replacement must join the late prepared transaction owner");Check.Equal(before,CharacterRows(f.Database));}
        finally{f.Boundary.Release.TrySetResult();}
        await LocalEntryTests.ReadLogin(replacement,f.Server.GamePort);
        Check.Equal(disposed+1,f.Boundary.DisposedSaveWrites);Check.Equal(committed,f.Boundary.SuccessfulSaveCommits);
        await LocalEntryTests.List(replacement);await EnterTown(replacement,2,id);
        Check.True(f.State.Epoch>state.Epoch);Check.Equal(before,CharacterRows(f.Database));
        Check.True(ReferenceEquals(state,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Opcode==23 && Sequence(t.Raw)==70));
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await owner.SubmitAsync(new LocalRoomReturnCommand()));
        int afterAdmission=f.Boundary.SuccessfulSaveCommits;Check.True(afterAdmission>=committed);
        await LocalEntryTests.Send(replacement,1418,[],71);await ReadRoomReturn(replacement,71,id);AssertCharacter(f,38,0,433,311,5,1);
        Check.Equal(afterAdmission+1,f.Boundary.SuccessfulSaveCommits);
    }
    private static async Task CommittedSendFailure()
    {
        var gate=new TraceGate(trace=>trace.Outcome=="Sending" && trace.Opcode==1418);
        await using var f=await Fixture.Create(traceGate:gate);using var client=await Open(f);ushort id=await CreateReady(client,"DURABLEROUTE");
        var owner=f.Owner;int before=f.Boundary.SuccessfulSaveCommits;
        await LocalEntryTests.Send(client,1418,[],80);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));AssertCharacter(f,38,0,433,311,5,1);Check.Equal(before+1,f.Boundary.SuccessfulSaveCommits);
            client.LingerState=new(true,0);client.Dispose();await Check.Eventually(()=>!owner.Snapshot.Active);
        }
        finally{gate.Release.TrySetResult();}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);Check.Equal(0,f.Sink.Traces.Count(t=>t.Opcode==1418 && t.Outcome=="Sent"));
        Check.True(f.Sink.Traces.Any(t=>t.Opcode==1418 && t.Outcome=="SendFailed"));
        using var recovered=await Open(f);await LocalEntryTests.List(recovered);await EnterTown(recovered,2,id,38,0,433,311,state:0);
        AssertCharacter(f,38,0,433,311,5,1);
    }
    private static async Task Restart()
    {
        string database;ushort id;int channel,game;
        await using(var first=await Fixture.Create())
        {
            database=first.Database;using var client=await Open(first);id=await CreateReady(client,"RESTARTROUTE");
            await LocalEntryTests.Send(client,1418,[],90);await ReadRoomReturn(client,90,id);
            await LocalEntryTests.Send(client,623,MotionBody(500,350),88);await Heartbeat(client,89);
            await LocalEntryTests.Send(client,36,TownBody(),87);await ReadAreaAndTown(client,87,id,38,1,450,234,5);
            AssertCharacter(first,38,1,450,234,5,3);AssertReturnPoint(first,new(38,0,500,350,5));
            await LocalEntryTests.Send(client,3,[0],91);Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,3,91)).Body);
            channel=first.Server.ChannelPort;game=first.Server.GamePort;await first.Server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));await Eof(client);
        }
        Bind(channel);Bind(game);string before=CharacterRows(database);
        await using(var second=await Fixture.Create(database))
        {
            using var client=await Open(second);await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            Check.Equal(before,CharacterRows(database));AssertCharacter(second,38,1,450,234,5,3);AssertReturnPoint(second,new(38,0,500,350,5));
            await LocalEntryTests.Send(client,1418,[],92);await ReadRoomReturn(client,92,id,500,350);AssertCharacter(second,38,0,500,350,5,4);
        }
        foreach(string path in new[]{database}){using var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length>0);}
    }
    private static async Task SchemaUpgrade()
    {
        // Start with independent frozen historical DDL, rather than dismantling the current schema/view.
        string database=DatabaseMigrationTests.HistoricalLocalDatabase(1);
        Sql(database,"UPDATE local_entry_accounts SET owner=NULL,phase=5,selected_id=NULL;");
        string before=CharacterRows(database,appendAbsentReturnPoint:true);
        Check.Equal(0L,Scalar(database,"SELECT count(*) FROM pragma_table_info('local_entry_characters') WHERE name LIKE 'return_%'"));
        var store=new SqliteStateStore(database);await store.InitializeLocalEntryAsync(default);
        Check.Equal(5L,Scalar(database,"SELECT count(*) FROM pragma_table_info('local_entry_characters') WHERE name LIKE 'return_%'"));
        Check.Equal(before,CharacterRows(database));await store.InitializeLocalEntryAsync(default);Check.Equal(before,CharacterRows(database));
        Sql(database,"UPDATE local_entry_characters SET return_town=38");string partial=CharacterRows(database);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await store.PrepareLoginAsync(Guid.NewGuid(),default);});
        Check.Equal(partial,CharacterRows(database));Check.Equal(1L,Scalar(database,"SELECT count(*) FROM local_entry_accounts WHERE owner IS NULL"));
        using var released=File.Open(database,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(released.Length>0);
    }

    // SourceDerived/Synthetic request bytes: assemble the fixed native field
    // offsets independently of the new Protocol request parser.
    private static byte[] TownBody(uint town=38,byte area=1,ushort x=450,ushort y=234,byte direction=5,uint previousTown=38,byte previousArea=0)
    {
        byte[] body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,town);body[4]=area;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),x);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),y);body[9]=direction;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10),previousTown);body[14]=previousArea;return body;
    }
    private static byte[] MotionBody(ushort x=420,ushort y=275,byte grid=8,ushort speed=100,byte state=3,ushort parameter=0)
    {
        byte[] body=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(body,x);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),y);body[4]=grid;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),speed);body[7]=state;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),parameter);return body;
    }
    private static byte[] Frame(ushort opcode,byte[] body,ushort sequence)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);
    private static ushort Sequence(byte[] raw)=>BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11));
    private static uint IndependentCrc(ReadOnlySpan<byte> bytes)
    {uint crc=uint.MaxValue;foreach(byte value in bytes){crc^=value;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0x4DB89129:crc>>1;}return ~crc;}
    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};try{await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}catch{socket.Dispose();throw;}}
    private static async Task<Socket> Open(Fixture fixture)
    {var socket=await Client(fixture.Server.GamePort);try{await LocalEntryTests.ReadLogin(socket,fixture.Server.GamePort);return socket;}catch{socket.Dispose();throw;}}
    private static async Task<ushort> CreateReady(Socket socket,string name)
    {
        LocalEntryTests.AssertRoster(await LocalEntryTests.List(socket),0);ushort id=await LocalEntryTests.Create(socket,name,2);
        await EnterTown(socket,3,id);return id;
    }
    private static async Task EnterTown(Socket socket,ushort sequence,ushort id,ushort town=38,ushort area=1,ushort x=450,ushort y=234,byte direction=5,byte state=3,bool confirm=true,byte equipmentSlotMask=0)
    {
        await LocalEntryTests.Send(socket,4,[0,0],sequence);var selected=await LocalEntryTests.ReadExpected(socket,1,4,sequence);
        Check.Equal(234,selected.Body.Length);Check.Equal((byte)1,selected.Body[0]);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));
        await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
        await LocalEntryTests.Send(socket,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
        var flags=await LocalEntryTests.ReadExpected(socket,0,376,sequence);Check.Equal(19,flags.Raw.Length);Check.Bytes([0,0,0],flags.Body);
        LocalEntryTests.AssertEmptyActorBody((await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body,0,id);
        LocalEntryTests.AssertEmptyActorBody((await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body,1,id,hp:100,mp:80,equipmentSlotMask:equipmentSlotMask);
        var complete=await LocalEntryTests.ReadExpected(socket,0,124,sequence);Check.Equal(16,complete.Raw.Length);Check.Bytes([],complete.Body);
        var display=await LocalEntryTests.ReadExpected(socket,0,9,sequence);Check.Equal(26,display.Raw.Length);Check.Equal(10,display.Body.Length);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(display.Body));Check.Equal((ushort)9999,BinaryPrimitives.ReadUInt16LittleEndian(display.Body.AsSpan(2)));
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(display.Body.AsSpan(4)));Check.Bytes([0,0,0,3],display.Body[6..]);
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,0,120,sequence)).Body);
        await LocalEntryTests.ReadExpected(socket,0,22,sequence);
        AssertArea(await LocalEntryTests.ReadExpected(socket,0,23,sequence),id,town,area,x,y,direction,state);
        Check.Bytes([1,0,0,0,0,0,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,53,sequence)).Body);
        AssertTown(await LocalEntryTests.ReadExpected(socket,0,24,sequence),id,town,area,x,y,direction,state);
        if(!confirm)return;
        await LocalEntryTests.Send(socket,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
        LocalEntryTests.AssertEmptyActorBody((await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body,1,id,hp:100,mp:80,equipmentSlotMask:equipmentSlotMask);
    }
    private static async Task ReadAreaAndTown(Socket socket,ushort sequence,ushort id,ushort town,ushort area,ushort x,ushort y,byte direction)
    {
        // Fixed fae's Area and Town layout, independently consuming every body
        // field. The shared socket reader checks full length and bitwise CRC.
        AssertArea(await LocalEntryTests.ReadExpected(socket,0,23,sequence),id,town,area,x,y,direction,0);
        AssertTown(await LocalEntryTests.ReadExpected(socket,0,24,sequence),id,town,area,x,y,direction,0);
    }
    private static void AssertArea(WirePacket packet,ushort id,ushort town,ushort area,ushort x,ushort y,byte direction,byte state)
    {
        Check.Equal(29,packet.Raw.Length);Check.Equal(13,packet.Body.Length);byte[] body=packet.Body;
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body));Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2)));
        Check.Equal((byte)area,body[6]);Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)));
        Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)));Check.Equal(direction,body[11]);Check.Equal(state,body[12]);
    }
    private static void AssertTown(WirePacket packet,ushort id,ushort town,ushort area,ushort x,ushort y,byte direction,byte state)
    {
        Check.Equal(28,packet.Raw.Length);Check.Equal(12,packet.Body.Length);byte[] body=packet.Body;
        Check.Equal((byte)town,body[0]);Check.Equal((byte)area,body[1]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)));
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6)));
        Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(8)));Check.Equal(direction,body[10]);Check.Equal(state,body[11]);
    }
    private static async Task ReadRoomReturn(Socket socket,ushort sequence,ushort id,ushort x=433,ushort y=311,
        ushort town=38,ushort area=0,byte direction=5)
    {
        var ack=await LocalEntryTests.ReadExpected(socket,1,1418,sequence);Check.Equal(21,ack.Raw.Length);Check.Bytes([1,255,255,255,255],ack.Body);
        await ReadAreaAndTown(socket,sequence,id,town,area,x,y,direction);
    }
    private static async Task LateSync(Socket socket,ushort sequence)
    {
        await LocalEntryTests.Send(socket,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
        await LocalEntryTests.Send(socket,143,Bootstrap,++sequence);Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,1,143,sequence)).Body);
        await Heartbeat(socket,++sequence);
    }
    private static void AssertCharacter(Fixture fixture,ushort town,ushort area,ushort x,ushort y,byte sceneDirection,long revision)
    {
        Check.Equal(LocalEntryPhase.TownReady,fixture.State.Phase);var character=fixture.State.Selected!;
        Check.Equal(town,character.Town);Check.Equal(area,character.Area);Check.Equal(x,character.X);Check.Equal(y,character.Y);
        Check.Equal(sceneDirection,character.Direction);Check.Equal(revision,character.Revision);
        foreach(var (field,value) in new (string,long)[]{("town",town),("area",area),("x",x),("y",y),("direction",sceneDirection),("revision",revision)})
            Check.Equal(value,Scalar(fixture.Database,"SELECT "+field+" FROM local_entry_characters WHERE id="+character.Id));
    }
    private static void AssertSpeed(Fixture fixture,ushort speed)
    {var character=fixture.State.Selected!;Check.Equal(speed,character.WireTail);Check.Equal((long)speed,Scalar(fixture.Database,"SELECT wire_tail FROM local_entry_characters WHERE id="+character.Id));}
    private static void AssertReturnPoint(Fixture fixture,LocalTownPoint expected)
    {
        Check.Equal(expected,fixture.State.Selected!.RoomReturnPoint);
        foreach(var (field,value) in new (string,long)[]{("return_town",expected.Town),("return_area",expected.Area),("return_x",expected.X),("return_y",expected.Y),("return_direction",expected.Direction)})
            Check.Equal(value,Scalar(fixture.Database,"SELECT "+field+" FROM local_entry_characters WHERE id="+fixture.State.Selected!.Id));
    }
    private static async Task Heartbeat(Socket socket,ushort sequence)
    {
        byte[] body=new byte[17];uint tick=0xD0000000U+sequence;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),tick);
        await LocalEntryTests.Send(socket,1715,body,sequence);var reply=await LocalEntryTests.ReadExpected(socket,1,1715,sequence);
        Check.Bytes([1],reply.Body[..1]);Check.Equal(tick,BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(1)));
    }
    private static async Task Eof(Socket socket)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}}
    private static void Bind(int port)
    {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
    private static SqliteConnection Database(string path)
    {
        path=Path.GetFullPath(path);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))
            path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true,DefaultTimeout=2}.ToString());db.Open();return db;
    }
    private static void Sql(string path,string text)
    {using var db=Database(path);using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();}
    private static long Scalar(string path,string text)
    {using var db=Database(path);using var command=db.CreateCommand();command.CommandText=text;return (long)command.ExecuteScalar()!;}
    private static string CharacterRows(string path,bool appendAbsentReturnPoint=false)
    {
        using var db=Database(path);using var command=db.CreateCommand();
        command.CommandText="SELECT id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail"
            +(appendAbsentReturnPoint?"":",return_town,return_area,return_x,return_y,return_direction")+" FROM local_entry_characters ORDER BY id";
        using var reader=command.ExecuteReader();var rows=new List<object?[]>();
        while(reader.Read())
        {
            IEnumerable<object?> row=Enumerable.Range(0,reader.FieldCount).Select(at=>reader.IsDBNull(at)?null:reader.GetValue(at));
            if(appendAbsentReturnPoint)row=row.Concat(Enumerable.Repeat<object?>(null,5));
            rows.Add(row.ToArray());
        }
        return JsonSerializer.Serialize(rows);
    }
    private sealed class TraceGate(Func<FrameTrace,bool> predicate)
    {
        private int _once;
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask Wait(FrameTrace trace)
        {if(predicate(trace) && Interlocked.Exchange(ref _once,1)==0){Entered.TrySetResult();await Release.Task;}}
    }
    private sealed class DiagnosticTap(string path,TraceGate? gate) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);
        public ConcurrentQueue<FrameTrace> Traces {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {Traces.Enqueue(trace);await _file.RecordAsync(trace,token);if(gate!=null)await gate.Wait(trace);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private sealed class SaveBoundaryStore(ILocalEntryStore inner,bool ignoreCancellation=false) : ILocalEntryStore
    {
        private int _armed,_successfulCommits,_disposedWrites;
        public int SuccessfulSaveCommits=>Volatile.Read(ref _successfulCommits);
        public int DisposedSaveWrites=>Volatile.Read(ref _disposedWrites);
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Arm()=>Interlocked.Exchange(ref _armed,1);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>inner.ReadLocalEntryAsync(owner,epoch,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>inner.PrepareLoginAsync(owner,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>inner.PrepareCreateAsync(expected,name,template,created,token);
        public async ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {
            var write=await inner.PrepareSaveAsync(expected,next,releaseOwner,token);
            try
            {
                if(Interlocked.Exchange(ref _armed,0)==1)
                {Entered.TrySetResult();if(ignoreCancellation)await Release.Task;else await Release.Task.WaitAsync(token);}
                return new SavedWrite(write,this);
            }
            catch{write.Dispose();Interlocked.Increment(ref _disposedWrites);throw;}
        }
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>inner.ReleaseOwnerAsync(owner,token);
        private sealed class SavedWrite(IPreparedLocalEntryWrite inner,SaveBoundaryStore owner) : IPreparedLocalEntryWrite
        {
            private int _disposed;
            public LocalAccountSnapshot Proposed=>inner.Proposed;
            public void Commit(){inner.Commit();Interlocked.Increment(ref owner._successfulCommits);}
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;try{inner.Dispose();}finally{Interlocked.Increment(ref owner._disposedWrites);}}
        }
    }
    private static async Task HomeRoomSelection()
    {
        await using var fixture=await Fixture.Create(homeEntry:true);
        ushort id;
        using(var first=await Open(fixture))
        {
            id=await CreateReady(first,"HOMEENTRY");
            await LocalEntryTests.Send(first,1418,[],140);await ReadRoomReturn(first,140,id);
            await LocalEntryTests.Send(first,623,MotionBody(500,350),141);await Heartbeat(first,142);
            AssertCharacter(fixture,38,0,500,350,5,2);
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using var second=await Open(fixture);
        await LocalEntryTests.List(second);await EnterTown(second,2,id,state:0);
        AssertCharacter(fixture,38,1,450,234,5,3);
        AssertReturnPoint(fixture,new(38,0,500,350,5));
        await LocalEntryTests.Send(second,1418,[],143);await ReadRoomReturn(second,143,id,500,350);
        AssertCharacter(fixture,38,0,500,350,5,4);
    }
    private static async Task SeriaWarpEligibility()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.SeriaWarpRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"WARPREFUSAL");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        // 3156 permits the existing ordinary room->Hendon edge. The two menu
        // quests remain absent, exposing an accidental ordinary-edge fallback.
        SeedTownCharacter(fixture,id,22,new(38,0,650,210,7),3156);
        using var client=await Open(fixture);await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
        AssertCharacter(fixture,38,1,450,234,5,1);AssertReturnPoint(fixture,new(38,0,650,210,7));
        await RefusedTownChange(fixture,client,Convert.FromHexString("2700000000E9060D01052600000001000000000005"),220);
        await RefusedTownChange(fixture,client,Convert.FromHexString("75000000018203FF00052600000001000000000005"),222);
        await RefusedTownChange(fixture,client,WarpBody(39,0,1769,269,6),224);
        await RefusedTownChange(fixture,client,WarpBody(117,1,898,255,0),226);
        AssertReturnPoint(fixture,new(38,0,650,210,7));
        // This is the pre-existing ordinary route contract: an unknown opaque
        // prefix is retained and does not become a canonical menu request just
        // because its last byte is5. No new quest is attached to ordinary roads.
        byte[] legacy=WarpBody(39,0,1769,269,5);legacy[16]=7;
        await LocalEntryTests.Send(client,36,legacy,228);await ReadAreaAndTown(client,228,id,39,0,1769,269,5);
        AssertCharacter(fixture,39,0,1769,269,5,2);await Heartbeat(client,229);
        Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Class==1 && t.Opcode==36 && Sequence(t.Raw)==228));
    }

    private static async Task SeriaWarpRoundTrip()
    {
        await using var fixture=await Fixture.Create(townRoutes:LocalTownResourceTests.SeriaWarpRoutes());ushort id;
        using(var initial=await Open(fixture)){id=await CreateReady(initial,"WARPRETURN");}
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        SeedTownCharacter(fixture,id,22,new(38,0,650,210,7),3156,10100,8927);
        long revision=1;
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            AssertCharacter(fixture,38,1,450,234,5,revision);AssertReturnPoint(fixture,new(38,0,650,210,7));
            await RefusedTownChange(fixture,client,WarpBody(39,0,1736,245,5),240);
            await RefusedTownChange(fixture,client,WarpBody(117,1,958,228,5),242);
            // A valid ordinary 38/1->38/0 edge cannot accept the wrong menu kind.
            await RefusedTownChange(fixture,client,WarpBody(38,0,598,241,5),244);

            // Original observed seq497 body, framed synthetically for this
            // isolated character; the complete private capture is not reused.
            await LocalEntryTests.Send(client,36,Convert.FromHexString("2700000000E9060D01052600000001000000000005"),497);
            await ReadAreaAndTown(client,497,id,39,0,1769,269,5);AssertCharacter(fixture,39,0,1769,269,5,++revision);
            await LocalEntryTests.Send(client,36,TownBody(previousTown:39),246);await ReadAreaAndTown(client,246,id,38,1,450,234,5);
            AssertCharacter(fixture,38,1,450,234,5,++revision);AssertReturnPoint(fixture,new(39,0,1769,269,5));

            await LocalEntryTests.Send(client,36,WarpBody(38,0,598,241,6),248);await ReadAreaAndTown(client,248,id,38,0,598,241,5);
            AssertCharacter(fixture,38,0,598,241,5,++revision);
            await LocalEntryTests.Send(client,36,TownBody(),249);await ReadAreaAndTown(client,249,id,38,1,450,234,5);
            AssertCharacter(fixture,38,1,450,234,5,++revision);AssertReturnPoint(fixture,new(38,0,598,241,5));

            await LocalEntryTests.Send(client,36,Convert.FromHexString("75000000018203FF00052600000001000000000005"),483);
            await ReadAreaAndTown(client,483,id,117,1,898,255,5);AssertCharacter(fixture,117,1,898,255,5,++revision);
            AssertReturnPoint(fixture,new(38,0,598,241,5));
            // Replay identity includes the menu kind. Changing5 to0 cannot
            // replay a prior approved scene, while an exact retry stays read-only.
            await RefusedTownChange(fixture,client,WarpBody(117,1,898,255,0),257);
            int commits=fixture.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,36,WarpBody(117,1,898,255,5),259);await ReadAreaAndTown(client,259,id,117,1,898,255,5);
            Check.Equal(commits,fixture.Boundary.SuccessfulSaveCommits);AssertCharacter(fixture,117,1,898,255,5,revision);
            await LocalEntryTests.Send(client,36,TownBody(previousTown:117,previousArea:1),250);
            await ReadAreaAndTown(client,250,id,38,1,450,234,5);AssertCharacter(fixture,38,1,450,234,5,++revision);
            // Five Tombs is a special outbound destination; returning from it
            // must not replace the earlier complete outdoor return point.
            AssertReturnPoint(fixture,new(38,0,598,241,5));
            await LocalEntryTests.Send(client,1418,[],251);await ReadRoomReturn(client,251,id,598,241);
            AssertCharacter(fixture,38,0,598,241,5,++revision);AssertReturnPoint(fixture,new(38,0,598,241,5));
            await LocalEntryTests.Send(client,36,TownBody(),252);await ReadAreaAndTown(client,252,id,38,1,450,234,5);
            AssertCharacter(fixture,38,1,450,234,5,++revision);
            await LocalEntryTests.Send(client,36,WarpBody(117,1,800,250,5),253);await ReadAreaAndTown(client,253,id,117,1,800,250,5);
            AssertCharacter(fixture,117,1,800,250,5,++revision);AssertReturnPoint(fixture,new(38,0,598,241,5));
            await Heartbeat(client,254);
            Check.Equal(0,fixture.Sink.Traces.Count(t=>t.Outcome=="Sent" && t.Class==1 && t.Opcode==36
                && Sequence(t.Raw) is 497 or 248 or 483 or 253));
        }
        await Check.Eventually(()=>fixture.Server.ActiveConnections==0);
        using(var client=await Open(fixture))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            // The new owner loads the saved117/1 position and enters its shared
            // room gate. The old outdoor tuple survives that select transaction.
            AssertCharacter(fixture,38,1,450,234,5,++revision);AssertReturnPoint(fixture,new(38,0,598,241,5));
            await LocalEntryTests.Send(client,1418,[],255);await ReadRoomReturn(client,255,id,598,241);
            AssertCharacter(fixture,38,0,598,241,5,++revision);AssertReturnPoint(fixture,new(38,0,598,241,5));
            await Heartbeat(client,256);
        }
    }

    private static byte[] WarpBody(uint town,byte area,ushort x,ushort y,byte kind)
    {
        byte[] body=TownBody(town,area,x,y,previousArea:1);body[20]=kind;return body;
    }

    private sealed class SyntheticRoutes(bool homeEntry=false) : ILocalTownRoutes
    {
        // A test resource graph, not a claim about every PVF area/quest gate.
        public bool IsRoom(ushort town,ushort area)=>town==38 && area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38 && area<=1 && level>=1 && x<=32767 && y<=32767;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>from.Town==38 && from.Area<=1 && to.Town==38
            && to.Area<=1 && from.Area!=to.Area && to.Direction<=7 && AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>IsRoom(town,area) && level>=1?new(38,0,433,311,5):null;
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>homeEntry && town==38 && level>=1?new(38,1,450,234,5):null;
    }
    private sealed class ActivityCatalog : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}
    private sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Module {get;init;}
        public required DiagnosticTap Sink {get;init;}
        public required SaveBoundaryStore Boundary {get;init;}
        public required string Database {get;init;}
        public required string TracePath {get;init;}
        public required TraceGate? Gate {get;init;}
        public ConcurrentQueue<GameSession> Sessions {get;}=new();
        public GameSession Owner=>Sessions.Last(session=>session.Snapshot.Get<LocalAccountSnapshot>()!=null);
        public LocalAccountSnapshot State=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        private int _disposed;
        public static async Task<Fixture> Create(string? database=null,bool ignoreCancellation=false,TraceGate? traceGate=null,bool routesAvailable=true,bool homeEntry=false,ILocalTownRoutes? townRoutes=null)
        {
            string folder=Path.Combine(Program.Work,"town-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            database ??=Path.Combine(folder,"entry.db");var store=new SqliteStateStore(database);await store.InitializeLocalEntryAsync(default);
            var boundary=new SaveBoundaryStore(store,ignoreCancellation);string trace=Path.Combine(folder,"frames.jsonl");var sink=new DiagnosticTap(trace,traceGate);
            TcpServer? server=null;Fixture? result=null;
            var module=new LocalEntryModule(boundary,Encoding.UTF8.GetBytes(SyntheticChannelScript),()=>server!.GamePort);
            server=new(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
                RouteRegistry.Foundation(module.Routes(),preserveEntryEvidence:false),sink,NullLogger.Instance,
                ()=>{var session=new GameSession(1,new ChannelEntryExecutor(new LocalEntryExecutor(boundary,new LocalEntryTests.SyntheticTemplates(),routesAvailable?new LocalFateTownRoutes(townRoutes??new SyntheticRoutes(homeEntry),new ActivityCatalog()):null)));
                    result!.Sessions.Enqueue(session);return session;},module);
            result=new(){Store=store,Server=server,Module=module,Sink=sink,Boundary=boundary,Database=database,TracePath=trace,Gate=traceGate};
            try{await server.StartAsync();return result;}catch{await result.DisposeAsync();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            // Cleanup belongs to the test owner even if a preceding assertion
            // fails while a real transaction or send pump is deliberately held.
            Boundary.Release.TrySetResult();Gate?.Release.TrySetResult();
            try{await Server.DisposeAsync();}finally{Module.Dispose();await Sink.DisposeAsync();}
            Check.True(Sessions.All(session=>session.Completion.IsCompleted && !session.Snapshot.Active));
            var receipt=new {Time=DateTimeOffset.UtcNow,Program.Build,ClientUI="NOT_OBSERVED",Resource="SyntheticRoutes and SyntheticTemplates",
                Database,CharacterRows=File.Exists(Database)?TownTransitionTests.CharacterRows(Database):null,TracePath,
                TraceSha256=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(TracePath))),
                Boundary.SuccessfulSaveCommits,Boundary.DisposedSaveWrites,
                Owners=Sessions.Select(session=>new{session.Id,Completed=session.Completion.IsCompleted,session.Snapshot.Active,
                    State=session.Snapshot.Get<LocalAccountSnapshot>()}).ToArray(),Server.ActiveConnections,
                Traces=Sink.Traces.GroupBy(t=>new{t.Direction,t.Class,t.Opcode,t.Outcome}).Select(group=>new{group.Key,Count=group.Count()}).ToArray()};
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(TracePath)!,"boundary-receipt.json"),JsonSerializer.Serialize(receipt,new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
