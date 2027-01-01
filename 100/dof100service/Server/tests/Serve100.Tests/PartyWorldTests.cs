using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

/// <summary>
/// 100CN 城镇互见 / 普通组队 / UDP 中继的独立合成测试：验证服务端状态机、字节布局、发送顺序和端口中继。
/// </summary>
internal static partial class PartyWorldTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus world CH63 compatibility roster cancels and clears once per account",()=>OculusWorld(63));
        yield return("Oculus world CH65 native roster cancels and clears once per account",()=>OculusWorld(65));
        yield return("Party world protocol vectors and N9 single/multi layout",ProtocolVectors);
        yield return("Party world town presence movement area change and disconnect",TownPresence);
        yield return("Companion town private actors, movement, real players and departure",()=>CompanionTown(true));
        yield return("Companion town original PVF keeps street invitations and followers without custom outfits or room aliases",()=>CompanionTown(false));
        yield return("Party world slow peer never blocks other players or reorders N86",SlowPeer);
        yield return("Party world upgrade room C568 opens, streams reinforcement to spectators and closes",UpgradeRoom);
        yield return("N86 preserves known actors and temporarily projects strangers across channels",NativeEquipmentNotice);
        yield return("N86 party reservation C683 targets team and drains on leader selection once",ReserveLeaveNotices);
        yield return("N86 special item events, personal notices and UI bodies",EventNoticeBodies);
        yield return("Party world CH35 area change preserves teammate actors, host slot and vitals",PartyAreaChange);
        yield return("Party world private Seria rooms hide peers even in party and restore outdoor actors",SeriaPrivate);
        yield return("Party world CH34 town presence and movement stay isolated from CH19",CatalogTownPresence);
        yield return("Party world peer projection forwards own mode1 between mode0 and 0/3",PeerBinding);
        yield return("C560 title animation updates visible peers, late entrants and cancellation",TitleBinding);
        yield return("Party world invite answer kick leader leave chat and disconnect",PartyLifecycle);
        yield return("Semi raid clear return removes each member and finally the party",SemiRaidFinished);
        yield return("Party world repeated C12 with a live roster never emits a failure announcement",CreateWithRoster);
        yield return("Party world C12 after leader leaves preserves the successor and sends a fresh N9 party id",RecreateAfterLeaderLeave);
        yield return("Party world C12 before accepting an invitation retires the abandoned implicit party",CreateBeforeAnswer);
        yield return("Party solo raid C166 refreshes N153 only in the matching native lobby",SoloRaidVitals);
        yield return("Party world C17 town and solo Fate echo before ACK without leaking to town",SelfChat);
        yield return("Party world native C17 megaphone without a valid item is refused privately",Megaphone);
        yield return("Megaphone 123607 server C17 spends once and sends N118 N14 A17 to the online owner",ServerMegaphone);
        yield return("Megaphone C17 ordinary server and channel horns validate mode, spend once and respect scope",OrdinaryMegaphones);
        yield return("Megaphone C416 validates linked items, preserves padded links and sends N358 N14 A416 once",LinkedMegaphones);
        yield return("Party C10 C11 and C166 preserve request identity and exclude reselected peers",SelectionGuards);
        yield return("Party dungeon story 3145 exchanges both combat profiles between N28 and N29",()=>StoryMapActors(false));
        yield return("Party dungeon slow peer holds only its own N29 behind both N2 profiles",()=>StoryMapActors(false,true));
        yield return("Party dungeon C15 opens once on both screens, C132 closes, C16 reuses selector",()=>StoryMapActors(true));
        yield return("Party dungeon forwards only newly committed C46 and C117 events after both loads",()=>SettlementForwarding(true));
        yield return("Party dungeon C45 C117 C46 reach the teammate once before the sender finishes projection",EarlyTransitions);
        yield return("Party dungeon member C42 removes its actor before C35 and leaves the leader in the map",()=>SettlementForwarding(false));
        yield return("Party dungeon C42 while teammate C37 is waiting reassigns host before release",()=>SettlementForwarding(true,true));
        yield return("Party world UDP relay endpoint table probe and forwarding",RelayAndProbe);
        yield return("CH251 free duel C10 C11 type2 invitations, seat races, stale rooms, expiry and relay",FreeDuelInvitations);
        yield return("Free duel room selectors and round commands use the native body lengths",FreeDuelVectors);
        yield return("CH251 free duel creates a room, runs a round, waits for both results and releases peers",FreeDuelRound);
    }

    private static Task ProtocolVectors()
    {
        byte[] invite=Hex("0200 00 44332211 6655 88776655");
        var request=LocalPartyWorldPackets.ReadPeerRequest(invite);
        Check.Equal((ushort)2,request.Target);Check.Equal((byte)0,request.Mode);
        Check.Equal(0x11223344U,request.Value0);Check.Equal((ushort)0x5566,request.Value1);Check.Equal(0x55667788U,request.Value2);
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerRequest(Hex("0200 00 44332211 6655 887766")));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerRequest(Hex("0200 01 44332211 6655")));
        var menu=LocalPartyWorldPackets.ReadPeerRequest(Hex("0200 0F 44332211 6655 88776655"));
        Check.Equal((byte)15,menu.Mode);
        var trade=LocalPartyWorldPackets.ReadPeerRequest(Hex("0200 01 44332211 88776655"));
        Check.Equal((byte)1,trade.Mode);Check.Equal(0x55667788U,trade.Value2);
        var accept=LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 00000000"));
        Check.True(!accept.Refused);Check.Equal((ushort)1,accept.Source);
        var refuse=LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 00000000 8500"));
        Check.True(refuse.Refused);Check.Equal((ushort)1,refuse.Source);
        var choiceRefuse=LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 01000000"));
        Check.True(choiceRefuse.Refused);
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 00000000 01")));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 01000000 01")));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 00 01000000 8501")));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerAnswer(Hex("0100 02 000000")));
        Check.Equal((byte)2,LocalPartyWorldPackets.ReadSlot([2,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadSlot([4]));
        LocalPartyWorldPackets.ReadEmpty([0,0,0]);
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadEmpty([1]));
        byte[] path=Hex("05 C0A8C801 C0A8C801 0000 C0050000 0C000000 643835656433326133636661 00");
        var report=LocalPartyWorldPackets.ReadPathReport(path);
        Check.Equal((byte)5,report.Nat);Check.Equal((ushort)0,report.Port);Check.Equal(1472U,report.Mtu);Check.Equal("d85ed32a3cfa",report.Key);
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPathReport(path[..31]));
        Check.Bytes(Hex("0100 00 44332211 3200 6400 2A00 00000000"),LocalPartyWorldPackets.Invite(1,0x11223344,50,100,42,0));
        Check.Bytes(Hex("0200 0F 44332211 FFFF"),LocalPartyWorldPackets.MenuNotice(2,0x11223344,null));
        Check.Bytes(Hex("0200 0F 44332211 1760"),LocalPartyWorldPackets.MenuNotice(2,0x11223344,0x6017));
        Check.Bytes(Hex("0200 0000000000"),LocalPartyWorldPackets.Decline(2));
        Check.Bytes([1,1,0,0],LocalPartyWorldPackets.AnswerAccepted(1,0));
        // 0/11 endpoints (22B/row, big-endian port, routing key, NAT=1, MTU, percent).
        byte[] endpoints=LocalPartyWorldPackets.Endpoints([new(2,IPAddress.Parse("127.0.0.1"),40001,0x11223344,1472,100)]);
        Check.Equal(23,endpoints.Length);Check.Equal((byte)1,endpoints[0]);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(endpoints.AsSpan(1)));
        Check.Bytes(IPAddress.Parse("127.0.0.1").GetAddressBytes(),endpoints[3..7]);
        Check.Equal((ushort)40001,BinaryPrimitives.ReadUInt16BigEndian(endpoints.AsSpan(11)));
        Check.Equal(0x11223344U,BinaryPrimitives.ReadUInt32LittleEndian(endpoints.AsSpan(13)));
        Check.Equal((byte)1,endpoints[17]);Check.Equal(1472U,BinaryPrimitives.ReadUInt32LittleEndian(endpoints.AsSpan(18)));
        Check.Equal((byte)100,endpoints[22]);
        byte[] vitals=LocalPartyWorldPackets.Vitals([new(1,100,0,0,0),new(2,100,0,1,0)]);
        Check.Bytes(Hex("02 0100 64 00 00 00 0200 64 00 01 00"),vitals);
        byte[] chat=LocalPartyWorldPackets.Chat(2,7,(byte)0,"你好"u8.ToArray(),"AB"u8.ToArray());
        Check.Equal((byte)2,chat[0]);Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(chat.AsSpan(1)));
        Check.Equal(6,BinaryPrimitives.ReadInt32LittleEndian(chat.AsSpan(4)));
        Check.Equal(2,BinaryPrimitives.ReadInt32LittleEndian(chat.AsSpan(8+6)));
        Check.Bytes("AB"u8.ToArray(),chat[(12+6)..]);
        // 0/9 single-member style6 must match the existing verified 70-byte vector.
        byte[] expected=Convert.FromHexString("01000F27010000130000000000060004000000000500000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000");
        byte[] roster=LocalPartyPackets.Roster(1,0,19,new(0,6,4,5,0,7),[new(0,1)],0);
        Check.Bytes(expected,roster);
        // Multi-member layout: style6 = 57+13n, style0 = 61+13n; leader slot follows members.
        byte[] two=LocalPartyPackets.Roster(0x6000,0,19,new(0,6,4,0,0,0),[new(0,1),new(1,2)],1);
        Check.Equal(57+13*2,two.Length);Check.Equal((byte)2,two[40]);Check.Equal((byte)1,two[56+13]);
        byte[] three=LocalPartyPackets.Roster(0x6000,0,19,new(0,0,4,0,0,0),[new(0,1),new(1,2),new(2,3)],1);
        Check.Equal(61+13*3,three.Length);Check.Equal((byte)3,three[44]);Check.Equal((byte)1,three[60+13*2]);
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Roster(0x6000,0,19,new(0,0,4,0,0,0),[new(0,1),new(0,2)],0));
        return Task.CompletedTask;
    }

    private sealed class Peer(ushort actor,string name,byte town,byte area,ushort x=450,ushort y=234,ICommandExecutor? executor=null)
    {
        public GameSession Session {get;}=new(8,executor??new FoundationExecutor());
        public List<byte[]> Out {get;}=[];
        public ushort Actor {get;}=actor;
        public string Name {get;}=name;
        public byte Town {get;}=town;
        public byte Area {get;}=area;
        public ushort X {get;}=x;
        public ushort Y {get;}=y;
        public ValueTask Send(byte[] raw,CancellationToken token){lock(Out)Out.Add(raw);return ValueTask.CompletedTask;}
        public List<(byte Class,ushort Opcode,byte[] Body)> Frames()
        {
            lock(Out)return Out.Select(raw=>{var p=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);return (p.Class,p.Opcode,p.Body);}).ToList();
        }
        public void Clear(){lock(Out)Out.Clear();}
        public byte[] Profile()=>MakeProfile(Actor,Name);
        public LocalCharacterView View()=>new(Actor,Name,0,100,0,1,new byte[92],true,Town,Area,X,Y,5,3);
    }

    private static byte[] MakeProfile(ushort actor,string name)
    {
        byte[] profile=new byte[160];
        profile[0]=0;profile[1]=1;profile[2]=1;profile[3]=0;profile[4]=19;
        BinaryPrimitives.WriteUInt16LittleEndian(profile.AsSpan(145),actor);
        byte[] bytes=System.Text.Encoding.UTF8.GetBytes(name);
        BinaryPrimitives.WriteInt32LittleEndian(profile.AsSpan(147),bytes.Length);
        bytes.CopyTo(profile,151);
        profile[151+bytes.Length]=0;profile[152+bytes.Length]=1;profile[153+bytes.Length]=1;profile[154+bytes.Length]=100;
        return profile;
    }

    private static LocalPartyOptions Options(bool udp=false,int relayBase=41000,int probe1=41400,int probe2=41401)
        =>new(){Enabled=true,EnableUdp=udp,RelayBindAddress="127.0.0.1",RelayAdvertisedAddress="127.0.0.1",
            RelayPortBase=relayBase,RelayPortCount=64,ProbeFirstPort=probe1,ProbeSecondPort=probe2,RequireSameSourceAddress=true};

    private static ServerOptions Server()=>new(){Address="127.0.0.1",AdvertisedAddress="127.0.0.1"};

    private static async Task Register(LocalPartyWorld world,Peer peer,uint routingKey,string account)
        =>await world.RegisterAsync(peer.Session,peer.Send,new IPEndPoint(IPAddress.Loopback,40000+peer.Actor),19,account,routingKey,CancellationToken.None);

    private static async Task Enter(LocalPartyWorld world,Peer peer)
        =>await world.EnterTownAsync(peer.Session,peer.View() with {Town=peer.Town,Area=peer.Area,X=peer.X,Y=peer.Y},peer.Profile(),CancellationToken.None);

    private sealed record Select(ushort Actor,LocalDungeonPhase Phase=LocalDungeonPhase.Idle,bool SameRun=true,uint RaidKey=0):SessionCommand;
    private sealed record Remember(LocalDungeonPendingConfirmationState Pending):SessionCommand;
    private sealed record Scene(ImmutableArray<IModuleState> StateChanges):IModuleOutcome
    {public string Status=>"Ready";}
    private sealed class PartyExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Select select)
            {
                var stats=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance",
                    "water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed",
                    "mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"};
                var character=new LocalCharacter(select.Actor,0,"Test",0,100,1,1,new LocalCharacterStats(stats.ToImmutableDictionary(k=>k,_=>100L)),
                    38,1,450,234,5,0,"hash");
                var account=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
                var run=new LocalDungeonState(context.SessionId,1,character.Id,select.Phase,0,[]){RunId=Guid.NewGuid()};
                var fate=new LocalFateState(context.SessionId,1,character.Id,select.SameRun?run.RunId:Guid.NewGuid(),[])
                    {Authorized=select.Phase!=LocalDungeonPhase.Idle};
                if(select.RaidKey!=0)
                    return ValueTask.FromResult(new CommandEffect("Scene",new Scene([account,run,fate,
                        new LocalChannelState(LocalChannelKind.Siroco,true,LocalRaid.Spawn(LocalChannelKind.Siroco)),
                        new LocalRaidState(select.RaidKey,new(6,"Solo",1,0,0,7)){Siroco=new(true)}])));
                return ValueTask.FromResult(new CommandEffect("Scene",new Scene([account,run,fate])));
            }
            if(command is Remember saved)return ValueTask.FromResult(new CommandEffect("Scene",new Scene([saved.Pending])));
            var current=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalDungeonSelectCommand)
            {
                var selector=new LocalDungeonState(context.SessionId,1,current.Selected!.Id,LocalDungeonPhase.Selecting,3,[1]);
                return ValueTask.FromResult(new CommandEffect("Select",new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened,current,selector,true)));
            }
            if(command is LocalDungeonSelectionReturnCommand)
                return ValueTask.FromResult(new CommandEffect("Cancel",new LocalRevivalOutcome(LocalRevivalStatus.Returned,current,null,LocalDungeonState.Empty)));
            if(command is LocalDungeonPartyRosterCommand)
                return ValueTask.FromResult(new CommandEffect("Roster",new LocalDungeonOutcome(LocalDungeonStatus.Sync,current,
                    context.Snapshot.Get<LocalDungeonState>()!)));
            if(command is LocalDungeonFollowCommand follow)
            {
                var next=follow.Leader with {Owner=context.SessionId,CharacterId=current.Selected!.Id,RunId=Guid.NewGuid()};
                return ValueTask.FromResult(new CommandEffect("Follow",new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,current,next,true)));
            }
            if(command is LocalDungeonMoveCommand)
            {
                var room=new LocalDungeonRoom(1,0,2,[]);
                var moved=context.Snapshot.Get<LocalDungeonState>()! with {Room=room,Definition=new(1,1,0,1,0,room),Seed=123};
                return ValueTask.FromResult(new CommandEffect("Move",new LocalDungeonOutcome(LocalDungeonStatus.RoomStarted,current,moved,true)));
            }
            if(command is LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand)
            {
                var run=context.Snapshot.Get<LocalDungeonState>()!;
                bool result=command is LocalDungeonPlayResultCommand;
                var state=new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,402,ResultSent:result);
                return ValueTask.FromResult(new CommandEffect("Settlement",new LocalDungeonSettlementOutcome(
                    result?LocalDungeonSettlementStatus.Completed:LocalDungeonSettlementStatus.Entered,current,run,state,
                    Receipt:new(100,0,[0,0,0,0]),Apply:true)));
            }
            var create=(LocalOrdinaryPartyCreateCommand)command;
            var party=new LocalOrdinaryPartyState(context.SessionId,1,current.Selected!.Id,0,create.KindRaw,create.TitleStyle,
                create.TitleBytes,create.Capacity,create.Difficulty,create.DetailRaw8,create.OptionsRaw);
            return ValueTask.FromResult(new CommandEffect("Party",new LocalOrdinaryPartyOutcome(create.Supported,current,party)));
        }
    }
    private static async Task Dispatch(IFrameHandler handler,Peer peer,ushort opcode,byte[] body)
    {
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,77,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(request,new RouteContext(peer.Session,peer.Send,(_,_)=>ValueTask.CompletedTask)
            {NativePartyNotices=true},default);
    }
    private static async Task SemiRaidFinished()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var leader=new Peer(1,"Tom",38,1,executor:new PartyExecutor());var other=new Peer(2,"Eva",38,1);
        await using var owner=leader.Session;await using var guest=other.Session;
        await owner.SubmitAsync(new Select(1));
        await Register(world,leader,1,"local");await Register(world,other,2,"other");
        await Enter(world,leader);await Enter(world,other);
        // 单人：建队、通关回城，只收到一个 12 字节的 N9 移除，队伍登记消失。
        await world.ApplyOrdinaryCreateAsync(owner,new(0,0,4,5,0,0),1,default);
        leader.Clear();
        Check.True(await world.LeaveFinishedAsync(owner,7,default));
        // 另一个 N9 是寻找队伍的目录快照，手动退队时同样会发。
        var removed=leader.Frames().Where(f=>f.Class==0&&f.Opcode==9&&f.Body.Length==12).ToArray();
        Check.Equal(1,removed.Length);Check.Equal(12,removed[0].Body.Length);Check.Equal((byte)3,removed[0].Body[9]);
        Check.True(!leader.Frames().Any(f=>f.Class==1&&f.Opcode==13));
        Check.True(await world.PartyOfAsync(owner,default) is null);
        Check.True(!await world.LeaveFinishedAsync(owner,8,default));
        // 双人：先回城的先离队，另一人仍在队伍里，等他回城后队伍消失。
        await world.ApplyOrdinaryCreateAsync(owner,new(0,0,4,5,0,0),1,default);
        await world.InviteAsync(owner,new(2,0,0,0,0),21,default);
        await world.AnswerAsync(guest,new(1,0,false),22,default);
        Check.True(await world.PartyHasMultipleMembersAsync(owner,default));
        Check.True(await world.LeaveFinishedAsync(owner,9,default));
        Check.True(await world.PartyOfAsync(owner,default) is null&&await world.PartyOfAsync(guest,default) is not null);
        other.Clear();
        Check.True(await world.LeaveFinishedAsync(guest,10,default));
        Check.Equal((byte)3,other.Frames().Single(f=>f.Class==0&&f.Opcode==9&&f.Body.Length==12).Body[9]);
        Check.True(await world.PartyOfAsync(guest,default) is null);
    }
    private static async Task SoloRaidVitals()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(7,"Tom",83,0,executor:new PartyExecutor());
        await using var owner=a.Session;
        var handler=new LocalPartyWorldModule(world);
        var context=new RouteContext(owner,a.Send,(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true,ChannelId=68};
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,166,77,[]),
            TransportKind.Game,PacketDirection.ClientToServer);
        await owner.SubmitAsync(new Select(a.Actor));
        await handler.HandleAsync(request,context,default);
        Check.Equal(0,a.Frames().Count);
        await owner.SubmitAsync(new Select(a.Actor,RaidKey:0x01440001));
        await handler.HandleAsync(request,context,default);
        var frame=a.Frames().Single();
        Check.Equal((ushort)153,frame.Opcode);
        Check.Bytes([1,7,0,100,0,0,0],frame.Body);
        a.Clear();
        await handler.HandleAsync(request,context with {ChannelId=67},default);
        await handler.HandleAsync(request,context with {NativePartyNotices=false},default);
        await owner.SubmitAsync(new Select(a.Actor,LocalDungeonPhase.Loading,RaidKey:0x01440001));
        await handler.HandleAsync(request,context,default);
        Check.Equal(0,a.Frames().Count);
    }

    private static async Task CreateWithRoster()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var leader=new Peer(1,"Tom",38,1,executor:new PartyExecutor());var other=new Peer(2,"Eva",38,1);
        await using var owner=leader.Session;await using var guest=other.Session;
        await owner.SubmitAsync(new Select(1));
        await Register(world,leader,1,"local");await Register(world,other,2,"other");
        await Enter(world,leader);await Enter(world,other);
        var handler=LocalOculusModule.Routes([],new OculusPartyTests.Catalog(),world).Single(x=>x.Key.Opcode==12).Value;
        byte[] preset=Hex("000504000000000500000000000007");
        leader.Clear();
        await Dispatch(handler,leader,12,preset);
        Check.Bytes([1],leader.Frames().Single(f=>f.Class==1&&f.Opcode==12).Body);
        Check.Bytes([1,1,0,100,0,0,0],leader.Frames().Single(f=>f.Opcode==153).Body);
        Check.True(!leader.Frames().Any(f=>f.Opcode==488));
        await world.InviteAsync(owner,new(2,0,0,0,0),21,default);
        await world.AnswerAsync(guest,new(1,0,false),22,default);
        Check.True(await world.PartyHasMultipleMembersAsync(owner,default));
        leader.Clear();other.Clear();
        await Dispatch(handler,leader,12,preset);
        var frames=leader.Frames();
        Check.Equal((ushort)12,frames.First().Opcode);
        Check.Bytes([1],frames.Single(f=>f.Class==1&&f.Opcode==12).Body);
        Check.Equal(4,frames.Count);
        foreach(var notices in new[]{frames.Skip(1).ToArray(),other.Frames().ToArray()})
        {
            Check.True(notices.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,9),(0,153),(0,9)}));
            Check.Bytes([1,0,15,39],notices[0].Body[..4]);
            Check.Equal((byte)2,notices[0].Body[40]);
            Check.Bytes([1,0,1,0,..notices[0].Body[4..]],notices[2].Body);
        }
        leader.Clear();preset[2]=2;
        await Dispatch(handler,leader,12,preset);
        Check.Bytes([0,0,0],leader.Frames().Single(f=>f.Class==1&&f.Opcode==12).Body);
        Check.Equal(1,leader.Frames().Count(f=>f.Class==0&&f.Opcode==488));
        Check.True(await world.PartyHasMultipleMembersAsync(owner,default));
    }
    private static async Task RecreateAfterLeaderLeave()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=await Join(world,1,19);var b=await Join(world,2,19);
        await using var owner=a.Session;await using var guest=b.Session;
        var create=LocalOculusModule.Routes([],new OculusPartyTests.Catalog(),world).Single(x=>x.Key.Opcode==12).Value;
        byte[] preset=Hex("000504000000000500000000000007");
        await Dispatch(create,a,12,preset);
        Check.Equal(a.Actor,(await world.PartyOfAsync(owner,default))!.Id);
        await world.InviteAsync(owner,new(b.Actor,0,0,0,0),1,default);
        await world.AnswerAsync(guest,new(a.Actor,0,false),2,default);
        Check.True(await world.PartyHasMultipleMembersAsync(owner,default));
        Check.True(await world.LeaveAsync(owner,a.Actor,0,19,3,default));
        Check.True(await world.PartyOfAsync(owner,default) is null);
        Check.Equal(a.Actor,(await world.PartyOfAsync(guest,default))!.Id);

        a.Clear();b.Clear();
        await Dispatch(create,a,12,preset);
        Check.Bytes([1],a.Frames().Single(f=>f.Class==1&&f.Opcode==12).Body);
        var old=(await world.PartyOfAsync(guest,default))!;
        var fresh=(await world.PartyOfAsync(owner,default))!;
        Check.Equal(a.Actor,old.Id);Check.Equal(b.Actor,old.LeaderActor);Check.Equal(b.Actor,old.Members.Single().Actor);
        Check.True(fresh.Id!=0&&fresh.Id!=old.Id&&!fresh.Implicit);
        Check.Equal(a.Actor,fresh.LeaderActor);Check.Equal(a.Actor,fresh.Members.Single().Actor);
        var roster=a.Frames().Single(f=>f.Class==0&&f.Opcode==9&&f.Body.Length>12
            &&BinaryPrimitives.ReadUInt16LittleEndian(f.Body.AsSpan(2))==9999).Body;
        Check.Equal(fresh.Id,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(4)));
        Check.Equal((byte)1,roster[40]);
        Check.Equal(a.Actor,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(42)));
    }
    private static async Task CreateBeforeAnswer()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=await Join(world,1,19);var b=await Join(world,2,19);
        await using var owner=a.Session;await using var guest=b.Session;
        await world.InviteAsync(owner,new(b.Actor,0,0,0,0),1,default);
        Check.True(await world.PartyOfAsync(owner,default) is {Implicit:true,Members.Count:1});
        var create=LocalOculusModule.Routes([],new OculusPartyTests.Catalog(),world).Single(x=>x.Key.Opcode==12).Value;
        await Dispatch(create,b,12,Hex("000504000000000500000000000007"));
        Check.Bytes([1],b.Frames().Single(f=>f.Class==1&&f.Opcode==12).Body);
        b.Clear();
        await world.AnswerAsync(guest,new(a.Actor,0,false),2,default);
        Check.Bytes(LocalPartyWorldPackets.AnswerRejected(0),b.Frames().Single(f=>f.Class==1&&f.Opcode==11).Body);
        Check.True(await world.PartyOfAsync(owner,default) is null);
        var created=(await world.PartyOfAsync(guest,default))!;
        Check.True(!created.Implicit);Check.Equal(b.Actor,created.Id);Check.Equal(b.Actor,created.Members.Single().Actor);
    }
    private static async Task Megaphone()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var sender=new Peer(7,"Tom",38,1,executor:new PartyExecutor());var other=new Peer(2,"Eva",38,1);
        await using var owner=sender.Session;await using var guest=other.Session;
        await owner.SubmitAsync(new Select(7));
        await Register(world,sender,1,"local");await Register(world,other,2,"other");
        await Enter(world,sender);await Enter(world,other);
        sender.Clear();other.Clear();
        var handler=new LocalPartyWorldModule(world);
        bool Probe(byte[] body)=>handler.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,17,77,false,body,[]));
        var before=owner.Snapshot;
        bool previous=NativeGameCodec.Enabled;
        try
        {
            byte[] server=Hex("0B000041000000020000002331");
            NativeGameCodec.Enabled=false;
            Check.True(!Probe(server));
            NativeGameCodec.Enabled=true;
            foreach(var invalid in new[]{server[..^1],Hex("0B000000800000020000002331"),Hex("0B00004100000002000000233101"),
                Hex("0B000041000000020000000031"),Hex("0F000041000000020000002331")})
                Check.True(!Probe(invalid));
            foreach(var body in new[]{server,Hex("0D0000420000000E000000B2E2CAD4C0AEB0C861626331323300000000000000")})
            {
                Check.True(Probe(body));
                await Dispatch(handler,sender,17,body);
                var frames=sender.Out.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToList();
                Check.Equal(1,frames.Count);
                Check.True(frames[0] is {Class:1,Opcode:17,Sequence:77});
                if(body[0]==13)Check.Bytes(Hex("00460100000000000000000000000000"),frames[0].Body);
                else Check.Bytes(Hex("00010000000000000000000000000000"),frames[0].Body);
                Check.Equal(0,other.Out.Count);Check.Equal(before,owner.Snapshot);
                sender.Clear();
            }
            await Dispatch(handler,sender,17,Hex("03010000000000020000002331000000"));
            Check.True(sender.Frames().Any(f=>f.Opcode==12));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task SelfChat()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var sender=new Peer(7,"Tom",38,0,executor:new PartyExecutor());var other=new Peer(2,"Eva",38,0);
        await using var owner=sender.Session;await using var guest=other.Session;
        await owner.SubmitAsync(new Select(7));
        await Register(world,sender,1,"local");await Register(world,other,2,"other");
        await Enter(world,sender);await Enter(world,other);
        var handler=new LocalPartyWorldModule(world);
        byte[] town=Hex("03010000000000020000002331000000");
        byte[] solo=Hex("02010000000000020000002334000000");
        void AssertEcho(string expected)
        {
            var frames=sender.Frames();Check.Equal(2,frames.Count);
            Check.Equal((byte)0,frames[0].Class);Check.Equal((ushort)12,frames[0].Opcode);Check.Bytes(Hex(expected),frames[0].Body);
            Check.Equal((byte)1,frames[1].Class);Check.Equal((ushort)17,frames[1].Opcode);Check.Bytes([1],frames[1].Body);
            Check.Equal((ushort)77,PacketCodec.Decode(sender.Out.Last(),TransportKind.Game,PacketDirection.ServerToClient).Sequence);
        }
        sender.Clear();other.Clear();
        await Dispatch(handler,sender,17,town);
        AssertEcho("0307000002000000233100000000");
        Check.Bytes(Hex("0307000002000000233103000000546F6D"),other.Frames().Single(f=>f.Opcode==12).Body);
        sender.Clear();other.Clear();
        await Dispatch(handler,sender,17,solo);
        Check.True(sender.Frames().Single() is {Class:1,Opcode:17,Body:[0,..]});Check.Equal(0,other.Out.Count);
        await world.SetInDungeonAsync(owner,true,default);
        sender.Clear();other.Clear();
        foreach(var invalid in new[]{new Select(7,LocalDungeonPhase.Loading),new Select(7,LocalDungeonPhase.Ready,false),new Select(8,LocalDungeonPhase.Ready)})
        {
            await owner.SubmitAsync(invalid);
            await Dispatch(handler,sender,17,solo);
            Check.Equal(0,sender.Out.Count);
        }
        await owner.SubmitAsync(new Select(7,LocalDungeonPhase.Ready));
        await Dispatch(handler,sender,17,solo);
        AssertEcho("0207000002000000233400000000");
        sender.Clear();solo[11]=0x41;solo[12]=0x42;
        await Dispatch(handler,sender,17,solo);
        AssertEcho("0207000002000000414200000000");
        Check.Equal(0,other.Out.Count);
    }

    private static async Task SelectionGuards()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"Tom",38,1,executor:new PartyExecutor());var b=new Peer(2,"Eva",38,1,executor:new PartyExecutor());
        await using var owner=a.Session;await using var guest=b.Session;
        await owner.SubmitAsync(new Select(1));await guest.SubmitAsync(new Select(2));
        await Register(world,a,1,"first");await Register(world,b,2,"second");
        await Enter(world,a);await Enter(world,b);
        var handler=new LocalPartyWorldModule(world);
        await world.InviteAsync(owner,new(2,0,0,0,0),1,default);
        await Check.ThrowsAsync<ProtocolException>(()=>Dispatch(handler,b,11,Hex("0100 00 01000000 0200")));
        b.Clear();await Dispatch(handler,b,11,Hex("0100 00 00000000"));
        Check.Bytes([1,1,0,0],b.Frames().Single(f=>f.Class==1&&f.Opcode==11).Body);
        a.Clear();b.Clear();await Dispatch(handler,b,166,[]);
        Check.Bytes(Hex("02 0100 64000000 0200 64000100"),b.Frames().Single(f=>f.Class==0&&f.Opcode==153).Body);
        Check.Equal(0,a.Out.Count);
        await owner.SubmitAsync(new Select(3));
        b.Clear();await Dispatch(handler,a,166,[]);
        await Dispatch(handler,b,166,[]);
        Check.Bytes(Hex("01 0200 64000100"),b.Frames().Single(f=>f.Opcode==153).Body);
        await Dispatch(handler,b,17,Hex("02010000000000020000002334000000"));
        Check.Equal(0,a.Out.Count);
        Check.Equal(1,b.Frames().Count(f=>f.Class==0&&f.Opcode==12));
        b.Clear();
        await world.WhisperAsync(guest,new(1,"hello"u8.ToArray(),"Tom"u8.ToArray()),default);
        Check.Equal(0,a.Out.Count);
        Check.Bytes(LocalFriendPackets.Whisper(LocalFriendPackets.WhisperMode,LocalFriendPackets.WhisperOffline,
            "Tom"u8.ToArray(),0,"hello"u8.ToArray()),b.Frames().Single(f=>f.Class==0&&f.Opcode==65).Body);
        await world.SendDirectoryAsync(owner,default);
        Check.Equal(0,a.Out.Count);
        await Dispatch(handler,a,10,Hex("0200 01 44332211 88776655"));
        Check.Bytes([0,19,0,1],a.Frames().Single(f=>f.Class==1&&f.Opcode==10).Body);
    }

    private sealed class SettlementProbe:IFrameHandler
    {
        public Func<Task>? BeforeTown {get;init;}
        public readonly List<(ushort Op,byte Event)> Replayed=[];
        public readonly TaskCompletionSource Completed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==42)
            {
                await context.ForwardPartyTransitionAsync!();
                if(BeforeTown is not null)await BeforeTown();
                return new("LocalRevivalReturned");
            }
            byte step=packet.Body[0];
            if(LocalPartyWorld.Forwarding)
            {
                Replayed.Add((packet.Opcode,step));
                if(step==9||step==37&&BeforeTown is not null)Completed.TrySetResult();
                return new("Replayed");
            }
            if(step==4)
            {
                var run=context.Session.Snapshot.Get<LocalDungeonState>()!;
                var pending=new LocalDungeonPendingConfirmationState(run.Owner,run.Epoch,run.CharacterId,run.RunId,
                    0,0,1,"room",0,[new(402,[4])]);
                await context.Session.SubmitAsync(new Remember(pending),token);
            }
            return new(step switch
            {
                0=>"LocalDungeonSettlementRetiredWindow",1=>"LocalDungeonSettlementResultReplay",
                2=>"LocalTutorialPlayResult",3=>"LocalDungeonSettlementObjectConfirmed",
                4 or 5=>"LocalDungeonSettlementPendingConfirmation",6=>"LocalDungeonSettlementEntered",
                7=>"LocalDungeonSettlementEntryReplay",8=>"LocalDungeonSettlementPersistenceFailure",
                9=>"LocalDungeonSettlementCompleted",_=>throw new InvalidOperationException()
            });
        }
    }
    private static async Task EarlyTransitions()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"Tom",38,1,executor:new PartyExecutor());var b=new Peer(2,"Eva",38,1,executor:new PartyExecutor());
        await using var owner=a.Session;await using var guest=b.Session;
        await owner.SubmitAsync(new Select(1,LocalDungeonPhase.Loading));await guest.SubmitAsync(new Select(2));
        await Register(world,a,1,"first");
        var notices=System.Threading.Channels.Channel.CreateUnbounded<ushort>();
        var target=new RouteContext(guest,async(raw,ct)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            if(frame is {Sequence:77,Class:0,Opcode:29 or 115 or 34})await notices.Writer.WriteAsync(frame.Opcode,ct);
            await b.Send(raw,ct);
        },(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
        await world.RegisterAsync(guest,b.Send,new IPEndPoint(IPAddress.Loopback,40002),19,"second",2,default,target);
        await Enter(world,a);await Enter(world,b);
        await world.InviteAsync(owner,new(2,0,0,0,0),1,default);
        await world.AnswerAsync(guest,new(1,0,false),2,default);
        var run=owner.Snapshot.Get<LocalDungeonState>()! with {Definition=new(1,1,0,0,0,new(0,0,1,[])),Seed=123};
        await world.StartPartyDungeonAsync(owner,run,default);
        using var entry=new LocalEntryModule(new SqliteStateStore(Path.Combine(Program.Work,"party-transition-unused.sqlite")),[],()=>0);
        var routes=LocalDungeonSettlementModule.Routes(entry.Routes()).Where(p=>p.Key.Opcode is 45 or 117 or 46)
            .Append(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,37),new SettlementProbe()));
        var handlers=LocalPartyDungeonModule.Routes(routes,world).ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        await Dispatch(handlers[37],a,37,[37]);await Dispatch(handlers[37],b,37,[37]);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task CheckTransition(ushort opcode,byte[] body,ushort notice)
        {
            // Block the first sender frame until the real teammate handler has projected the event.
            bool first=true;
            var source=new RouteContext(owner,async(raw,ct)=>
            {
                if(first){first=false;Check.Equal(notice,await notices.Reader.ReadAsync(ct));}
                await a.Send(raw,ct);
            },(_,_)=>ValueTask.CompletedTask);
            await handlers[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,77,false,body,[]),source,deadline.Token);
            Check.True(!first);
        }
        var move=new byte[64];move[0]=1;
        var boss=new byte[NativeGameCodec.Enabled?40:39];boss[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(boss.AsSpan(2),402);
        await CheckTransition(45,move,29);await CheckTransition(117,boss,115);await CheckTransition(46,new byte[42],34);
        // A marker in the same FIFO catches any second forwarding after the last projection.
        await world.PostAsync(guest,(_,ct)=>notices.Writer.WriteAsync(0,ct),deadline.Token);
        Check.Equal((ushort)0,await notices.Reader.ReadAsync(deadline.Token));
        Check.Equal(1,b.Frames().Count(f=>f.Opcode==35));
    }
    private static async Task SettlementForwarding(bool leaderLeaves,bool duringLoad=false)
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"Tom",38,1,executor:new PartyExecutor());var b=new Peer(2,"Eva",38,1,executor:new PartyExecutor());
        await using var owner=a.Session;await using var guest=b.Session;
        await owner.SubmitAsync(new Select(1,LocalDungeonPhase.Loading));await guest.SubmitAsync(new Select(2));
        await Register(world,a,1,"first");
        var target=new RouteContext(guest,b.Send,(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
        await world.RegisterAsync(guest,b.Send,new IPEndPoint(IPAddress.Loopback,40002),19,"second",2,default,target);
        await Enter(world,a);await Enter(world,b);
        await world.InviteAsync(owner,new(2,0,0,0,0),1,default);
        await world.AnswerAsync(guest,new(1,0,false),2,default);
        var probe=new SettlementProbe{BeforeTown=duringLoad?async()=>
        {
            Check.True(await world.LoadedRunAsync(guest,default) is not null);
            Check.True(b.Frames().Any(f=>f.Class==0&&f.Opcode==26));
            Check.True(b.Frames().Any(f=>f.Class==0&&f.Opcode==6));
        }:null};
        var handlers=LocalPartyDungeonModule.Routes(new ushort[]{37,42,46,117}.Select(op=>
            new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),probe)),world)
            .ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var run=owner.Snapshot.Get<LocalDungeonState>()! with {Definition=new(1,1,0,0,0,new(0,0,1,[])),Seed=123};
        await world.StartPartyDungeonAsync(owner,run,default);
        if(duringLoad)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var joined=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await world.PostAsync(guest,(_,_)=>{joined.SetResult();return ValueTask.CompletedTask;},deadline.Token);
            await joined.Task.WaitAsync(deadline.Token);
            a.Clear();b.Clear();
            await Dispatch(handlers[37],b,37,[37]);
            Check.True(await world.LoadedRunAsync(guest,default) is null);
            await owner.SubmitAsync(new Select(a.Actor));
            await Dispatch(handlers[42],a,42,[]);
            await probe.Completed.Task.WaitAsync(deadline.Token);
            Check.True(probe.Replayed.SequenceEqual(new (ushort,byte)[]{(37,37)}));
            return;
        }
        await Dispatch(handlers[37],a,37,[37]);
        await Dispatch(handlers[37],b,37,[37]);
        for(byte step=0;step<=9;step++)
        {
            ushort op=step is >=3 and <=8?(ushort)117:(ushort)46;
            await Dispatch(handlers[op],a,op,[step]);
        }
        await probe.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(probe.Replayed.SequenceEqual(new (ushort,byte)[]{(37,37),(117,4),(117,6),(46,9)}));
        Check.True(b.Frames().Any(f=>f.Class==0&&f.Opcode==120));
        Check.True(!b.Frames().Any(f=>f.Class==1&&f.Opcode==16));
        // 不等回城落地 C35，留图端应立即收到保留原槽位的主机号和离开者的移除通知。
        var (leaver,staying)=leaderLeaves?(a,b):(b,a);
        var original=(await world.PartyOfAsync(leaver.Session,default))!;
        var dungeon=(await world.LoadedRunAsync(staying.Session,default))!;
        void CheckRemovedOnce(Peer peer)
        {
            var body=peer.Frames().Single(f=>f.Class==0&&f.Opcode==9&&f.Body.Length==12).Body;
            Check.Equal(original.Id,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));
            Check.Equal((byte)3,body[9]);
        }
        await leaver.Session.SubmitAsync(new Select(leaver.Actor));
        a.Clear();b.Clear();
        await Dispatch(handlers[42],leaver,42,[]);
        Check.True(await world.PartyOfAsync(leaver.Session,default) is null);
        var remaining=(await world.PartyOfAsync(staying.Session,default))!;
        Check.Equal(original.Id,remaining.Id);
        Check.Equal(staying.Actor,remaining.LeaderActor);
        Check.Equal(staying.Actor,remaining.Members.Single().Actor);
        Check.True(ReferenceEquals(dungeon,await world.LoadedRunAsync(staying.Session,default)));
        Check.True(await world.LoadedRunAsync(leaver.Session,default) is null);
        CheckRemovedOnce(leaver);
        Check.True(staying.Frames().Any(f=>f.Class==0&&f.Opcode==9&&f.Body.Length>12));
        Check.True(!staying.Frames().Any(f=>f.Class==0&&f.Opcode==9&&f.Body.Length==12));
        Check.True(!staying.Frames().Any(f=>f.Class==0&&f.Opcode==153));
        Check.Bytes([(byte)(leaderLeaves?1:0)],staying.Frames().Single(f=>f.Class==0&&f.Opcode==26).Body);
        Check.Bytes(BitConverter.GetBytes(leaver.Actor),staying.Frames().Single(f=>f.Class==0&&f.Opcode==6).Body);
        Check.True(await world.ReturnToTownAsync(leaver.Session,leaver.View(),default));
        Check.Equal(1,staying.Frames().Count(f=>f.Class==0&&f.Opcode==6));
        Check.True(!staying.Frames().Any(f=>f.Opcode==42));
        Check.Equal(original.Id,(await world.PartyOfAsync(staying.Session,default))!.Id);

        // 最后一人回城，旧队伍和副本登记都应释放。重复落地不能重复删队。
        await staying.Session.SubmitAsync(new Select(staying.Actor));
        await Dispatch(handlers[42],staying,42,[]);
        Check.True(await world.ReturnToTownAsync(staying.Session,staying.View(),default));
        foreach(var peer in new[]{leaver,staying})
        {
            Check.True(await world.PartyOfAsync(peer.Session,default) is null);
            Check.True(await world.LoadedRunAsync(peer.Session,default) is null);
            CheckRemovedOnce(peer);
        }
        Check.True(dungeon.Members.Count==0&&dungeon.Loaded.Count==0&&dungeon.HeldLoads.Count==0);
        Check.True(await world.ReturnToTownAsync(staying.Session,staying.View(),default));
        CheckRemovedOnce(staying);

        // 主动 C12 建立的单人队没有旧副本登记，落地后仍可邀请刚才的队友。
        await world.ApplyOrdinaryCreateAsync(staying.Session,new(0,0,4,0,0,0),91,default);
        Check.True(await world.ReturnToTownAsync(staying.Session,staying.View(),default));
        Check.True(await world.PartyOfAsync(staying.Session,default) is {Id:91,Implicit:false,Members.Count:1});
        await world.InviteAsync(staying.Session,new(leaver.Actor,0,0,0,0),3,default);
        await world.AnswerAsync(leaver.Session,new(staying.Actor,0,false),4,default);
        Check.True(await world.PartyOfAsync(leaver.Session,default) is {Id:91,Members.Count:2});
        Check.True(await world.PartyHasMultipleMembersAsync(staying.Session,default));
    }

    // A town entry and each party publication end with a full directory snapshot.
    // Implicit parties are never listed. Their incremental roster has marker 9999.
    private static List<(byte Class,ushort Opcode,byte[] Body)> BeforeEmptyDirectory(Peer peer)
    {
        var frames=peer.Frames();
        var directory=frames.Last();
        Check.Equal((byte)0,directory.Class);Check.Equal((ushort)9,directory.Opcode);
        Check.Bytes([0,0,1,0],directory.Body);
        frames.RemoveAt(frames.Count-1);
        return frames;
    }

    private static async Task PartyAreaChange()
    {
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance,catalog);
        var a=new Peer(3,"ALPHA",38,0);var b=new Peer(10,"BETA",38,0);var c=new Peer(11,"GAMMA",38,0);
        var peers=new[]{a,b,c};
        foreach(var p in peers)
        {
            await world.RegisterAsync(p.Session,p.Send,new IPEndPoint(IPAddress.Loopback,40000+p.Actor),35,"acc"+p.Actor,(uint)(10+p.Actor),default);
            var profile=p.Profile();var binding=Binding(p.Actor);profile[4]=binding[4]=35;
            await world.EnterTownAsync(p.Session,p.View() with {Channel=35},profile,default,binding);
        }
        foreach(var p in new[]{b,c})
        {
            await world.InviteAsync(a.Session,new(p.Actor,0,0,0,0),1,default);
            await world.AnswerAsync(p.Session,new(a.Actor,0,false),2,default);
        }
        foreach(var p in peers)p.Clear();
        await world.LeaderAsync(a.Session,1,3,default);
        var roster=BeforeEmptyDirectory(a).Single(f=>f.Opcode==9).Body;
        Check.Equal((byte)1,roster[86]);
        foreach(var p in peers)p.Clear();

        async Task MoveTo(Peer p,byte area)=>await world.UpdateTownAsync(p.Session,p.View() with {Channel=35,Area=area},default);
        await MoveTo(b,2);
        foreach(var p in peers)
        {
            var frames=p.Frames();
            var expected=p==b?new ushort[]{23,23,153}:new ushort[]{23,153};
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(expected));
            Check.Bytes(Hex("03 0300 64000000 0A00 64000100 0B00 64000200"),frames.Last().Body);
            Check.Equal(b.Actor,(await world.PartyOfAsync(p.Session,default))!.LeaderActor);
            foreach(var frame in frames.Where(f=>f.Opcode==23))
            {
                var id=BinaryPrimitives.ReadUInt16LittleEndian(frame.Body);
                Check.True(p==b?id==a.Actor||id==c.Actor:id==b.Actor);
                Check.Equal((byte)(p==b?0:2),frame.Body[6]);
            }
            p.Clear();
        }
        // 重复 C36 不能重建队伍，异区移动也不能把队长重新放到旧场景。
        await MoveTo(b,2);
        await world.MoveAsync(b.Session,[0xCC,1,0xEA,0,5,0x68,0],7,default);
        foreach(var p in peers)Check.Equal(0,p.Frames().Count);
        await MoveTo(b,0);
        foreach(var p in peers)
        {
            var frames=p.Frames();
            Check.Equal(p==b?2:1,frames.Count(f=>f.Opcode==23));
            Check.True(!frames.Any(f=>f.Opcode is 2 or 6 or 9 or 11 or 26));
            Check.Equal((ushort)153,frames.Last().Opcode);
            p.Clear();
        }
        await world.MoveAsync(b.Session,[0xCC,1,0xEA,0,5,0x68,0],8,default);
        foreach(var p in new[]{a,c})Check.Equal((ushort)22,p.Frames().Single().Opcode);
    }

    private static async Task SeriaPrivate()
    {
        var options=Options();options.PublicAreas=["38/0","38/1"];
        await using var world=new LocalPartyWorld(options,Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,1);var b=new Peer(2,"BETA",38,1);
        await Register(world,a,11,"acc0");await Register(world,b,12,"acc1");
        await Enter(world,a);a.Clear();await Enter(world,b);
        Check.Equal(0,a.Frames().Count);Check.Equal(1,BeforeEmptyDirectory(b).Count);
        Check.Equal(2,(await world.OnlinePeersAsync(default)).Count);
        Check.Equal(0,(await world.ScenePeersAsync(a.Session,default)).Count);
        Check.True((await world.FindPeerByNameAsync(a.Session,b.Name,default)) is {SameArea:false});
        await world.InviteAsync(a.Session,new(2,0,0,0,0),1,default);
        await world.AnswerAsync(b.Session,new(1,0,false),2,default);
        Check.True(await world.PartyHasMultipleMembersAsync(a.Session,default));
        Check.True(!a.Frames().Concat(b.Frames()).Any(f=>f.Opcode==23));
        async Task MoveTo(Peer p,byte area)=>await world.UpdateTownAsync(p.Session,p.View() with {Area=area},default);
        await MoveTo(a,0);await MoveTo(b,0);
        foreach(var p in new[]{a,b}){Check.Equal(1,p.Frames().Count(f=>f.Opcode==23));p.Clear();}
        await MoveTo(b,1);await MoveTo(a,1);
        foreach(var p in new[]{a,b})
        {
            var frames=p.Frames();
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,153}));
            Check.Equal((byte)(p==a?1:0),frames[0].Body[6]);p.Clear();
        }
        await world.MoveAsync(a.Session,[0xCC,1,0xEA,0,5,0x68,0],7,default);
        await world.DisplayChangedAsync(a.Session,a.Actor,a.Profile(),[1,0,0x18],default);
        Check.Equal(0,b.Frames().Count);
        await world.ChatAsync(a.Session,2,"party"u8.ToArray(),default);
        Check.True(b.Frames().Any(f=>f.Opcode==12));
        a.Clear();b.Clear();await MoveTo(a,0);await MoveTo(b,0);
        foreach(var p in new[]{a,b})Check.True(p.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,153}));
    }

    private static async Task TownPresence()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,2,450,234);var b=new Peer(2,"BETA",38,2,460,235);var c=new Peer(3,"GAMMA",38,0,100,200);
        foreach(var (p,index) in new[]{(a,0),(b,1),(c,2)})await Register(world,p,(uint)(11+index),"acc"+index);
        await Enter(world,a);
        // Town entry resets the player's own 0/3 to town state 0 (nonzero would remove its entity).
        var aSelf=BeforeEmptyDirectory(a);Check.Equal(1,aSelf.Count);Check.Equal((ushort)3,aSelf[0].Opcode);
        Check.Equal("01010000",Convert.ToHexString(aSelf[0].Body));
        a.Clear();
        await Enter(world,b);
        // Peer projection: 0/2 appearance, 0/3 state 0, 0/23 placement.
        var aFrames=a.Frames();
        Check.Equal(3,aFrames.Count);
        Check.Equal((byte)0,aFrames[0].Class);Check.Equal((ushort)2,aFrames[0].Opcode);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(aFrames[0].Body.AsSpan(145)));
        Check.Equal((ushort)3,aFrames[1].Opcode);Check.Equal("01020000",Convert.ToHexString(aFrames[1].Body));
        Check.Equal((ushort)23,aFrames[2].Opcode);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(aFrames[2].Body));
        Check.Equal((uint)38,BinaryPrimitives.ReadUInt32LittleEndian(aFrames[2].Body.AsSpan(2)));
        Check.Equal((byte)2,aFrames[2].Body[6]);
        var bFrames=BeforeEmptyDirectory(b);
        Check.Equal(4,bFrames.Count);Check.Equal("01020000",Convert.ToHexString(bFrames[0].Body));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(bFrames[1].Body.AsSpan(145)));
        Check.Equal("01010000",Convert.ToHexString(bFrames[2].Body));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(bFrames[3].Body));
        // Movement broadcasts the exact C2S 7-byte tail (x,y,grid,speed) after the actor.
        a.Clear();
        await world.MoveAsync(b.Session,[0xCC,0x01,0xEA,0x00,0x05,0x68,0x00],7,CancellationToken.None);
        var moved=a.Frames().Single();
        Check.Equal((ushort)22,moved.Opcode);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(moved.Body));
        Check.Equal((ushort)460,BinaryPrimitives.ReadUInt16LittleEndian(moved.Body.AsSpan(2)));
        Check.Equal((ushort)234,BinaryPrimitives.ReadUInt16LittleEndian(moved.Body.AsSpan(4)));
        Check.Equal((byte)5,moved.Body[6]);
        // 装扮显示开关只通知同场景的其他人，换编号的旧请求不生效。
        a.Clear();int quiet=b.Frames().Count;
        await world.DisplayChangedAsync(b.Session,9,b.Profile(),[9,0,0x18],CancellationToken.None);Check.Equal(0,a.Frames().Count);
        await world.DisplayChangedAsync(b.Session,2,b.Profile(),[2,0,0x18],CancellationToken.None);
        var display=a.Frames().Single();Check.Equal((ushort)343,display.Opcode);Check.Equal("020018",Convert.ToHexString(display.Body));
        Check.Equal(quiet,b.Frames().Count);
        // A third player in another area sees nobody and is not seen.
        await Enter(world,c);
        Check.Equal(1,BeforeEmptyDirectory(c).Count);Check.Equal(1,a.Frames().Count);Check.Equal(4,BeforeEmptyDirectory(b).Count);
        // B moves to 38/0: old-area A gets 0/6, new-area C gets 0/2+0/23, and B swaps identities.
        a.Clear();b.Clear();c.Clear();
        await world.EnterTownAsync(b.Session,b.View() with {Town=38,Area=0,X=120,Y=210},b.Profile(),CancellationToken.None);
        var aAfter=a.Frames();Check.Equal(1,aAfter.Count);Check.Equal((ushort)6,aAfter[0].Opcode);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(aAfter[0].Body));
        var cAfter=c.Frames();Check.Equal(3,cAfter.Count);Check.Equal((ushort)2,cAfter[0].Opcode);
        Check.Equal((ushort)3,cAfter[1].Opcode);Check.Equal((ushort)23,cAfter[2].Opcode);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(cAfter[2].Body));
        var bAfter=BeforeEmptyDirectory(b);Check.Equal(5,bAfter.Count);
        Check.Equal("01020000",Convert.ToHexString(bAfter[0].Body));
        Check.Equal((ushort)6,bAfter[1].Opcode);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(bAfter[1].Body));
        Check.Equal((ushort)2,bAfter[2].Opcode);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bAfter[2].Body.AsSpan(145)));
        Check.Equal((ushort)3,bAfter[3].Opcode);Check.Equal("01030000",Convert.ToHexString(bAfter[3].Body));
        Check.Equal((ushort)23,bAfter[4].Opcode);Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bAfter[4].Body));
        // Disconnect removes the actor from observers.
        c.Clear();
        await world.DisconnectAsync(b.Session,CancellationToken.None);
        var cGone=c.Frames();Check.Equal(1,cGone.Count);Check.Equal((ushort)6,cGone[0].Opcode);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(cGone[0].Body));
    }

    private static async Task CatalogTownPresence()
    {
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance,catalog);
        foreach(var row in catalog.Entries.Where(row=>row.Type==22))Check.True(world.PartyChannel(row.Id));
        Check.True(!world.PartyChannel(LocalChannelCatalog.FreeDuelId)&&!world.PartyChannel(LocalChannelCatalog.WeiyangId));
        var a=new Peer(1,"ALPHA",38,0);var b=new Peer(2,"BETA",38,0);var c=new Peer(3,"GAMMA",38,0);
        await Register(world,c,13,"acc3");await Enter(world,c);c.Clear();
        foreach(var peer in new[]{a,b})
        {
            await world.RegisterAsync(peer.Session,peer.Send,new IPEndPoint(IPAddress.Loopback,40000+peer.Actor),
                34,"acc"+peer.Actor,(uint)(10+peer.Actor),default);
            var view=peer.View() with {Channel=34};
            byte[] profile,binding;
            bool native=NativeGameCodec.Enabled;
            try
            {
                NativeGameCodec.Enabled=true;
                profile=LocalEntryPackets.Mode0(view,true);
                binding=LocalEntryPackets.Mode1(view);
            }
            finally{NativeGameCodec.Enabled=native;}
            await world.EnterTownAsync(peer.Session,view,profile,default,binding);
        }
        foreach(var (sender,receiver) in new[]{(a,b),(b,a)})
        {
            var frames=receiver.Frames();
            var appearance=frames.Single(f=>f.Opcode==2&&f.Body[0]==0).Body;
            var binding=frames.Single(f=>f.Opcode==2&&f.Body[0]==1).Body;
            Check.Equal((byte)34,binding[4]);
            Check.Equal(sender.Actor,BinaryPrimitives.ReadUInt16LittleEndian(binding.AsSpan(26)));
            Check.Equal((byte)34,appearance[4]);
            Check.Equal(sender.Actor,BinaryPrimitives.ReadUInt16LittleEndian(appearance.AsSpan(145)));
            Check.Equal(sender.Actor,BinaryPrimitives.ReadUInt16LittleEndian(frames.Single(f=>f.Opcode==23).Body));
            receiver.Clear();
            await world.MoveAsync(sender.Session,[0xCC,0x01,0xEA,0,5,0x68,0],7,default);
            var move=receiver.Frames().Single();
            Check.Equal((ushort)22,move.Opcode);Check.Equal(sender.Actor,BinaryPrimitives.ReadUInt16LittleEndian(move.Body));
        }
        Check.Equal(0,c.Frames().Count);
    }

    private static byte[] Binding(ushort actor)
    {
        byte[] body=new byte[64];body[0]=1;body[1]=1;body[4]=19;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(26),actor);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(36),89);
        return body;
    }

    private static async Task PeerBinding()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,0,450,234);var b=new Peer(2,"BETA",38,0,460,235);
        await Register(world,a,11,"acc0");await Register(world,b,12,"acc1");
        await world.EnterTownAsync(a.Session,a.View(),a.Profile(),CancellationToken.None,Binding(1));
        a.Clear();
        // B's binding names another actor: it is not forwarded.
        await world.EnterTownAsync(b.Session,b.View(),b.Profile(),CancellationToken.None,Binding(7));
        var toA=a.Frames();Check.Equal(3,toA.Count);
        Check.Equal((ushort)2,toA[0].Opcode);Check.Equal((ushort)3,toA[1].Opcode);Check.Equal((ushort)23,toA[2].Opcode);
        // B sees A as mode0, A's own mode1, 0/3 state 0, 0/23.
        var toB=BeforeEmptyDirectory(b).Skip(1).ToList();
        Check.Equal(4,toB.Count);
        Check.Equal((ushort)2,toB[0].Opcode);Check.Equal((byte)0,toB[0].Body[0]);
        Check.Equal((ushort)2,toB[1].Opcode);Check.Bytes(Binding(1),toB[1].Body);
        Check.Equal((ushort)3,toB[2].Opcode);Check.Equal("01010000",Convert.ToHexString(toB[2].Body));
        Check.Equal((ushort)23,toB[3].Opcode);
    }

    private static async Task TitleBinding()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,0);var b=new Peer(2,"BETA",38,0);
        var other=new Peer(3,"OTHER",38,1);var late=new Peer(4,"LATE",38,0);
        foreach(var p in new[]{a,b,other,late})await Register(world,p,p.Actor,p.Name);
        await Enter(world,a);await Enter(world,b);await Enter(world,other);
        var native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var view=a.View() with {CloneTitle=26649};
            var selected=LocalEntryPackets.Mode1(view);
            var clear=LocalEntryPackets.Mode1(a.View());
            a.Clear();b.Clear();other.Clear();late.Clear();
            await world.TitleChangedAsync(a.Session,b.View(),clear,default);
            Check.Equal(0,b.Frames().Count);
            await world.TitleChangedAsync(a.Session,view,selected,default);
            Check.Equal(0,a.Frames().Count);Check.Equal(0,other.Frames().Count);
            Check.Bytes(selected,b.Frames().Single().Body);
            await Enter(world,late);
            Check.Bytes(selected,late.Frames().Single(p=>p.Opcode==2&&p.Body[0]==1).Body);
            b.Clear();late.Clear();other.Clear();
            await world.TitleChangedAsync(a.Session,a.View(),clear,default);
            Check.Bytes(clear,b.Frames().Single().Body);
            Check.Bytes(clear,late.Frames().Single().Body);
            Check.Equal(0,other.Frames().Count);
            var worn=a.View() with {Worn=[new(13,26655,50000,0,new byte[119])]};
            var profile=LocalEntryPackets.Mode0(worn);
            var binding=LocalEntryPackets.Mode1(worn);
            b.Clear();late.Clear();
            await world.TitleChangedAsync(a.Session,worn,binding,default,profile);
            foreach(var peer in new[]{b,late})
            {
                Check.Equal(2,peer.Frames().Count);
                Check.Bytes(profile,peer.Frames()[0].Body);Check.Bytes(binding,peer.Frames()[1].Body);
            }
            var next=new Peer(5,"NEXT",38,0);
            await Register(world,next,5,next.Name);await Enter(world,next);
            Check.True(next.Frames().Any(p=>p.Opcode==2&&p.Body.SequenceEqual(profile)));
            Check.True(next.Frames().Any(p=>p.Opcode==2&&p.Body.SequenceEqual(binding)));
        }
        finally{NativeGameCodec.Enabled=native;}
    }

    private static async Task PartyLifecycle()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,0);var b=new Peer(2,"BETA",38,0);var c=new Peer(3,"GAMMA",38,0);var d=new Peer(4,"DELTA",38,0);
        foreach(var (p,index) in new[]{(a,0),(b,1),(c,2),(d,3)}){await Register(world,p,(uint)(21+index),"pa"+index);await Enter(world,p);}
        foreach(var p in new[]{a,b,c,d})p.Clear();
        // Invite A->B, then duplicate within a second: ACK only once, one 0/7.
        await world.InviteAsync(a.Session,new(2,0,0x11223344,0x5566,0x55667788),10,CancellationToken.None);
        var aFrames=a.Frames();Check.Equal(1,aFrames.Count);Check.Equal((byte)1,aFrames[0].Class);Check.Equal((ushort)10,aFrames[0].Opcode);Check.Bytes([1],aFrames[0].Body);
        var bFrames=b.Frames();Check.Equal(1,bFrames.Count);Check.Equal((ushort)7,bFrames[0].Opcode);
        var notice=bFrames[0].Body;Check.Equal(17,notice.Length);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(notice));
        Check.Equal((byte)0,notice[2]);Check.Equal(0x11223344U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(3)));
        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(7))); // source fatigue used
        Check.Equal((ushort)100,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(9))); // stamina/HP percent
        Check.Equal((ushort)100,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(11))); // source level
        Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(13)));
        a.Clear();b.Clear();
        await world.InviteAsync(a.Session,new(2,0,0x11223344,0x5566,0x55667788),11,CancellationToken.None);
        Check.Equal(1,a.Frames().Count);Check.Equal(0,b.Frames().Count);
        // A pending invite must not survive an explicit refusal.
        await world.AnswerAsync(b.Session,new(1,0,true),12,CancellationToken.None);
        Check.Equal(1,b.Frames().Count);Check.Equal((byte)1,b.Frames()[0].Class);Check.Equal((ushort)11,b.Frames()[0].Opcode);
        Check.Bytes([1,1,0,0],b.Frames()[0].Body);
        var declined=a.Frames().Single(f=>f.Class==0);Check.Equal((ushort)8,declined.Opcode);Check.Bytes(Hex("0200 0000000000"),declined.Body);
        // Player menu (C10 mode15): ACK10 first, then 0/7 mode15 to the requester.
        a.Clear();b.Clear();
        await world.InviteAsync(a.Session,new(2,15,0,0,0),20,CancellationToken.None);
        var ack=a.Frames().Single(f=>f.Class==1);Check.Equal((ushort)10,ack.Opcode);Check.Bytes([1],ack.Body);
        var menu=a.Frames().Single(f=>f.Class==0);Check.Equal((ushort)7,menu.Opcode);
        Check.Bytes(Hex("0200 0F 00000000 FFFF"),menu.Body);Check.Equal(0,b.Frames().Count);
        // Unknown target: release the menu request without opening a stale player.
        a.Clear();
        await world.InviteAsync(a.Session,new(99,15,0,0,0),21,CancellationToken.None);
        Check.Bytes(LocalPartyWorldPackets.PeerRejected(3,15),a.Frames().Single().Body);
        // Re-invite and accept.
        a.Clear();b.Clear();
        await world.InviteAsync(a.Session,new(2,0,0,0,0),13,CancellationToken.None);
        b.Clear();
        await world.AnswerAsync(b.Session,new(1,0,false),14,CancellationToken.None);
        var accept=BeforeEmptyDirectory(b);Check.Equal(3,accept.Count);
        Check.Equal((byte)1,accept[0].Class);Check.Equal((ushort)11,accept[0].Opcode);Check.Bytes([1,1,0,0],accept[0].Body);
        // Invitation-created parties use title style 0: member count @44, leader slot @60+13*n.
        Check.Equal((ushort)9,accept[1].Opcode);Check.Equal((byte)2,accept[1].Body[44]);Check.Equal((byte)0,accept[1].Body[73]);
        Check.Equal((ushort)153,accept[2].Opcode);Check.Equal((byte)2,accept[2].Body[0]);
        var party=await world.PartyOfAsync(a.Session,CancellationToken.None);
        Check.True(party is not null);Check.True(party!.Id>=0x6000);Check.Equal(2,party.Members.Count);Check.Equal((ushort)1,party.LeaderActor);
        ushort partyId=party.Id;
        a.Clear();
        await world.InviteAsync(a.Session,new(2,15,0,0,0),22,default);
        Check.Equal(partyId,BinaryPrimitives.ReadUInt16LittleEndian(a.Frames().Single(f=>f.Opcode==7).Body.AsSpan(7)));
        // Third member joins; B and C receive the 3-member roster.
        a.Clear();b.Clear();c.Clear();
        await world.InviteAsync(a.Session,new(3,0,0,0,0),15,CancellationToken.None);
        await world.AnswerAsync(c.Session,new(1,0,false),16,CancellationToken.None);
        Check.Equal((byte)3,BeforeEmptyDirectory(c).Single(f=>f.Opcode==9).Body[44]);
        Check.Equal((byte)3,BeforeEmptyDirectory(b).Single(f=>f.Opcode==9).Body[44]);
        // Leader transfer to slot1 (B): no ACK121; everyone receives N9 with leader slot 1 and N153.
        foreach(var p in new[]{a,b,c})p.Clear();
        await world.LeaderAsync(a.Session,1,17,CancellationToken.None);
        foreach(var p in new[]{a,b,c})
        {
            var frames=BeforeEmptyDirectory(p);Check.Equal(2,frames.Count);
            Check.True(frames.Any(f=>f.Opcode==9&&f.Body[86]==1));Check.True(frames.Any(f=>f.Opcode==153));
        }
        // B (now leader) kicks slot2 (C): ACK14, C gets 0/10 then 0/9 delete; A/B get a 2-member roster.
        foreach(var p in new[]{a,b,c})p.Clear();
        await world.KickAsync(b.Session,2,18,CancellationToken.None);
        Check.Bytes([1],b.Frames().Single(f=>f.Class==1&&f.Opcode==14).Body);
        var cKick=BeforeEmptyDirectory(c);Check.Equal(2,cKick.Count);Check.Equal((ushort)10,cKick[0].Opcode);Check.Bytes([2,0],cKick[0].Body);
        Check.Equal((ushort)9,cKick[1].Opcode);Check.Equal((byte)3,cKick[1].Body[9]);
        Check.Equal((byte)(partyId&0xff),cKick[1].Body[4]);Check.Equal((byte)(partyId>>8),cKick[1].Body[5]); // kind3 delete carries the real party id
        Check.Equal((byte)2,BeforeEmptyDirectory(a).Single(f=>f.Opcode==9).Body[44]);
        // A leaves: ACK13 + delete; B remains in a one-member party with N9 count1+N153, then B leaves and disbands.
        a.Clear();b.Clear();
        await world.LeaveAsync(a.Session,partyId,0,19,19,CancellationToken.None);
        var aLeave=BeforeEmptyDirectory(a);Check.Equal(2,aLeave.Count);Check.Equal((ushort)13,aLeave[0].Opcode);Check.Bytes([1],aLeave[0].Body);
        Check.Equal((ushort)9,aLeave[1].Opcode);Check.Equal((byte)3,aLeave[1].Body[9]);
        var bAfterLeave=BeforeEmptyDirectory(b);Check.Equal((ushort)9,bAfterLeave[0].Opcode);Check.Equal((byte)1,bAfterLeave[0].Body[44]);
        Check.Equal((byte)(partyId&0xff),bAfterLeave[0].Body[4]);
        Check.True(await world.PartyHasMultipleMembersAsync(b.Session,CancellationToken.None)==false);
        b.Clear();
        await world.LeaveAsync(b.Session,partyId,0,19,20,CancellationToken.None);
        Check.Equal(2,BeforeEmptyDirectory(b).Count);Check.Equal((ushort)13,b.Frames()[0].Opcode);
        Check.True(await world.PartyOfAsync(b.Session,CancellationToken.None) is null);
        // Re-form A+B and verify chat scope: A's party chat reaches B but not C; area chat reaches everyone in area.
        foreach(var p in new[]{a,b,c,d})p.Clear();
        await world.InviteAsync(a.Session,new(2,0,0,0,0),21,CancellationToken.None);
        await world.AnswerAsync(b.Session,new(1,0,false),22,CancellationToken.None);
        foreach(var p in new[]{a,b,c,d})p.Clear();
        await world.ChatAsync(a.Session,2,"party"u8.ToArray(),CancellationToken.None);
        Check.True(a.Frames().Any(f=>f.Opcode==12));Check.True(b.Frames().Any(f=>f.Opcode==12));Check.True(!c.Frames().Any(f=>f.Opcode==12));
        foreach(var p in new[]{a,b,c,d})p.Clear();
        await world.ChatAsync(a.Session,3,"area"u8.ToArray(),CancellationToken.None);
        foreach(var p in new[]{a,b,c,d})Check.True(p.Frames().Any(f=>f.Opcode==12));
        // Leader disconnect publishes a one-member roster to B; disconnecting B removes the party.
        foreach(var p in new[]{a,b})p.Clear();
        await world.DisconnectAsync(a.Session,CancellationToken.None);
        var bDisconnect=b.Frames();Check.Equal((ushort)9,bDisconnect[0].Opcode);Check.Equal((byte)1,bDisconnect[0].Body[44]);
        await world.DisconnectAsync(b.Session,CancellationToken.None);
        Check.True(await world.PartyOfAsync(b.Session,CancellationToken.None) is null);
    }

    private static async Task RelayAndProbe()
    {
        int basePort=42000+Random.Shared.Next(0,40)*100;
        int probe1=basePort+90,probe2=basePort+91;
        var options=Options(udp:true,relayBase:basePort,probe1:probe1,probe2:probe2);
        await using var world=new LocalPartyWorld(options,Server(),NullLogger.Instance);
        Check.True(world.UdpEnabled);
        Check.Equal(probe1,world.ProbeFirstPort);Check.Equal(probe2,world.ProbeSecondPort);
        var a=new Peer(1,"ALPHA",38,0);var b=new Peer(2,"BETA",38,0);
        await Register(world,a,0x11111111,"ua");await Register(world,b,0x22222222,"ub");
        await Enter(world,a);await Enter(world,b);
        a.Clear();b.Clear();
        await world.InviteAsync(a.Session,new(2,0,0,0,0),10,CancellationToken.None);
        await world.AnswerAsync(b.Session,new(1,0,false),11,CancellationToken.None);
        var n11a=a.Frames().Single(f=>f.Class==0&&f.Opcode==11);var n11b=b.Frames().Single(f=>f.Class==0&&f.Opcode==11);
        Check.Equal((ushort)26,a.Frames().Single(f=>f.Opcode==26).Opcode);Check.Bytes([0],a.Frames().Single(f=>f.Opcode==26).Body);
        Check.Equal(23,n11a.Body.Length);Check.Equal(23,n11b.Body.Length);
        ushort aToB=BinaryPrimitives.ReadUInt16BigEndian(n11a.Body.AsSpan(11));
        ushort bToA=BinaryPrimitives.ReadUInt16BigEndian(n11b.Body.AsSpan(11));
        Check.True(aToB>=basePort&&aToB<basePort+64);Check.True(bToA>=basePort&&bToA<basePort+64);Check.True(aToB!=bToA);
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(n11a.Body.AsSpan(1)));
        Check.Equal(0x22222222U,BinaryPrimitives.ReadUInt32LittleEndian(n11a.Body.AsSpan(13)));
        Check.Equal(0x11111111U,BinaryPrimitives.ReadUInt32LittleEndian(n11b.Body.AsSpan(13)));
        // 跨区不删队友，不重发端点、名册或主机。下面直接验证原有端口仍能转发。
        a.Clear();b.Clear();
        await world.UpdateTownAsync(a.Session,a.View() with {Area=2},default);
        foreach(var p in new[]{a,b})
        {
            var frames=p.Frames();
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,153}));
            Check.Bytes(Hex("02 0100 64000000 0200 64000100"),frames.Last().Body);
        }
        // Probe port replies with the caller's real IPv4/port in native byte order.
        using var probe=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        await probe.SendAsync(new byte[]{1},new IPEndPoint(IPAddress.Loopback,probe1));
        using var probeDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var probeReply=await probe.ReceiveAsync(probeDeadline.Token);
        Check.Equal(7,probeReply.Buffer.Length);Check.Equal((byte)2,probeReply.Buffer[0]);
        Check.Equal((byte)1,probeReply.Buffer[1]);Check.Equal((byte)127,probeReply.Buffer[4]);
        Check.Equal((ushort)((IPEndPoint)probe.Client.LocalEndPoint!).Port,BinaryPrimitives.ReadUInt16LittleEndian(probeReply.Buffer.AsSpan(5)));
        // Relay: each directed pair forwards raw datagrams from the expected peer leg and learns first traffic.
        using var ua=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));using var ub=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        await ua.SendAsync(new byte[]{0xAA,1,2,3},new IPEndPoint(IPAddress.Loopback,aToB));
        await ub.SendAsync(new byte[]{0xBB,4,5},new IPEndPoint(IPAddress.Loopback,bToA));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var fromB=await ua.ReceiveAsync(deadline.Token);
        var fromA=await ub.ReceiveAsync(deadline.Token);
        Check.Bytes([0xBB,4,5],fromB.Buffer);Check.Equal(aToB,(ushort)((IPEndPoint)fromB.RemoteEndPoint).Port);
        Check.Bytes([0xAA,1,2,3],fromA.Buffer);Check.Equal(bToA,(ushort)((IPEndPoint)fromA.RemoteEndPoint).Port);
        // Path report updates MTU used by later endpoint tables and accepts the native 16-byte ACK.
        a.Clear();b.Clear();
        byte[] report=Hex("05 C0A8C801 C0A8C801 0000 00000000 0C000000 643835656433326133636661 00");
        report[11]=0xC0;report[12]=0x05; // 1472 LE
        bool handled=await world.PathReportAsync(a.Session,LocalPartyWorldPackets.ReadPathReport(report),12,CancellationToken.None);
        Check.True(handled);Check.Bytes(LocalPartyWorldPackets.PathReportAccepted(),a.Frames().Single(f=>f.Opcode==2).Body);
        b.Clear();
        await world.RefreshVitalsAsync(b.Session,CancellationToken.None);
        Check.Equal((ushort)153,b.Frames().Single().Opcode);
        // Disconnect releases both legs so the ports can be bound again.
        await world.DisconnectAsync(a.Session,CancellationToken.None);
        await world.DisconnectAsync(b.Session,CancellationToken.None);
        await world.DisposeAsync();
    }

    private static byte[] Hex(string text)=>Convert.FromHexString(string.Concat(text.Where(c=>!char.IsWhiteSpace(c))));
}
