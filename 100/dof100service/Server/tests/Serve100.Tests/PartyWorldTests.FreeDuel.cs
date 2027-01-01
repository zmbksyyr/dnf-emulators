using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static Task FreeDuelVectors()
    {
        var create=Hex("00 05000000 4172656E61 0100 01 04000000 31323334 0000");
        var join=Hex("3412 01 04000000 31323334");
        Check.True(LocalFreeDuelPackets.Valid(50,create)&&LocalFreeDuelPackets.Valid(51,join));
        var room=LocalFreeDuelPackets.Create(create);
        Check.Equal((ushort)1,room.Map);
        Check.Bytes("Arena"u8.ToArray(),room.Title);
        Check.Bytes("1234"u8.ToArray(),room.Password);
        Check.True(LocalFreeDuelPackets.Valid(55,new byte[26]));
        Check.True(!LocalFreeDuelPackets.Valid(55,new byte[10])&&!LocalFreeDuelPackets.Valid(55,new byte[24]));
        var selector=LocalFreeDuelPackets.Join(join);
        Check.Equal((ushort)0x1234,selector.Id);Check.Bytes(room.Password,selector.Password);
        Check.True(!LocalFreeDuelPackets.Valid(50,create[..^1]));
        Check.True(!LocalFreeDuelPackets.Valid(51,join[..^1]));
        Check.True(!LocalFreeDuelPackets.Valid(51,Hex("3412 01 00000000")));
        foreach(var (opcode,length) in new (ushort,int)[]{(52,2),(53,1),(54,1),(55,2),(55,5),(55,12),(56,32),(57,0),(58,70),(58,78),(59,2)})
        {
            Check.True(LocalFreeDuelPackets.Valid(opcode,new byte[length]));
            Check.True(!LocalFreeDuelPackets.Valid(opcode,new byte[length+1]));
            if(length>0)Check.True(!LocalFreeDuelPackets.Valid(opcode,new byte[length-1]));
        }
        return Task.CompletedTask;
    }

    private sealed class DuelSelection(string name):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var actor=((Select)command).Actor;
            var character=new LocalCharacter(actor,0,name,0,100,1,1,new LocalCharacterStats(ImmutableDictionary<string,long>.Empty),
                38,1,450,234,5,0,"hash");
            var account=new LocalAccountSnapshot(name,context.SessionId,1,LocalEntryPhase.Selected,[character],character);
            var channel=new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,0,474,234,5));
            return ValueTask.FromResult(new CommandEffect("DuelSelection",new Scene([account,channel])));
        }
    }

    private sealed class DuelStore:ILocalDuelRecordStore
    {
        public readonly List<IReadOnlyList<LocalDuelResult>> Rounds=[];
        public Task RecordDuelAsync(IReadOnlyList<LocalDuelResult> results,CancellationToken token)
        {
            Rounds.Add(results);
            return Task.CompletedTask;
        }
        public Task<LocalDuelRecord?> ReadDuelRecordAsync(ushort actor,CancellationToken token)=>throw new NotSupportedException();
    }

    private static async Task FreeDuelRound()
    {
        int port=46000+100*Random.Shared.Next(20);
        var store=new DuelStore();
        await using var world=new LocalPartyWorld(Options(udp:true,relayBase:port,probe1:port+90,probe2:port+91),
            Server(),NullLogger.Instance){DuelRecords=store};
        var directory=world.RelayDirectory!;
        const uint firstKey=0x11112222,secondKey=0x33334444;
        var host=new Peer(101,"Host",10,0,474,234,new DuelSelection("Host"));
        var guest=new Peer(202,"Guest",10,0,474,234,new DuelSelection("Guest"));
        await using var first=host.Session;await using var second=guest.Session;
        async Task Lobby(Peer p,uint key)
        {
            p.Session.Account=p.Name;
            await p.Session.SubmitAsync(new Select(p.Actor));
            Check.True(LocalDuelLobby.InLobby(p.Session));
            await world.RegisterAsync(p.Session,p.Send,new IPEndPoint(IPAddress.Loopback,40000+p.Actor),
                LocalChannelCatalog.FreeDuelId,p.Name,key,default);
            await Enter(world,p);
        }
        ushort sequence=0;
        async Task Send(Peer p,ushort opcode,byte[] body)
            =>Check.True(await world.DuelAsync(p.Session,opcode,body,++sequence,default),$"Unhandled C{opcode} from {p.Name}");
        void Clear(){host.Clear();guest.Clear();}
        static byte[] Notice(Peer p,ushort op)=>p.Frames().Single(f=>f.Class==0&&f.Opcode==op).Body;
        static bool Has(Peer p,ushort op)=>p.Frames().Any(f=>f.Class==0&&f.Opcode==op);
        ushort CheckRelay(Peer viewer,Peer mate,uint key)
        {
            var endpoint=Notice(viewer,11);
            Check.Equal(23,endpoint.Length);
            Check.Equal((byte)1,endpoint[0]);
            Check.Equal(mate.Actor,BinaryPrimitives.ReadUInt16LittleEndian(endpoint.AsSpan(1)));
            var relay=BinaryPrimitives.ReadUInt16BigEndian(endpoint.AsSpan(11));
            Check.True(relay>=port&&relay<port+64);
            Check.Equal(key,BinaryPrimitives.ReadUInt32LittleEndian(endpoint.AsSpan(13)));
            Check.True(!Has(viewer,26));
            return relay;
        }
        await Lobby(host,firstKey);await Lobby(guest,secondKey);
        Clear();
        await Send(host,50,new PacketWriter().U8(0).Block("Arena"u8).U16(1).U8(0).U8(0).U8(0).Bytes());
        var list=Notice(guest,41);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(list));
        ushort room=BinaryPrimitives.ReadUInt16LittleEndian(list.AsSpan(2));
        Check.True(room>0);Check.Bytes(list,Notice(host,41));
        Check.Bytes("Arena"u8.ToArray(),list[9..14]);
        Check.True(!directory.Mates(firstKey,secondKey));
        var join=new PacketWriter().U16(room).U8(0).Bytes();
        Clear();
        await Send(guest,51,join);
        var ack=guest.Frames().Single(f=>f.Class==1&&f.Opcode==51).Body;
        Check.Equal(17,ack.Length);Check.Equal((byte)1,ack[0]);
        for(int i=0;i<8;i++)Check.Bytes([0,100],ack[(1+i*2)..(3+i*2)]);
        Check.Bytes(new PacketWriter().U16(room).U8(2).U8(1).U8(1).U8(2).U16(guest.Actor).Bytes(),Notice(host,43));
        var toGuest=CheckRelay(host,guest,secondKey);
        var toHost=CheckRelay(guest,host,firstKey);
        using var a=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var b=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        await a.SendAsync(new byte[]{1,2,3},new IPEndPoint(IPAddress.Loopback,toGuest));
        await b.SendAsync(new byte[]{4,5},new IPEndPoint(IPAddress.Loopback,toHost));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var fromGuest=await a.ReceiveAsync(deadline.Token);
        var fromHost=await b.ReceiveAsync(deadline.Token);
        Check.Bytes([1,2,3],fromHost.Buffer);Check.Bytes([4,5],fromGuest.Buffer);
        Check.Equal((int)toGuest,fromGuest.RemoteEndPoint.Port);Check.Equal((int)toHost,fromHost.RemoteEndPoint.Port);
        Check.True(directory.Mates(firstKey,secondKey)&&directory.Mates(secondKey,firstKey));
        Clear();
        await Send(host,52,[0,3]);Check.True(!Has(host,43));
        await Send(guest,52,[1,3]);Check.Equal((byte)3,Notice(host,43)[5]);
        Clear();await Send(host,54,[1]);Check.Equal((byte)4,Notice(host,43)[9]);
        Clear();await Send(guest,53,[1]);await Send(host,53,[1]);Check.True(!Has(host,44)&&!Has(host,45));
        Clear();await Send(host,54,[2]);Check.Equal((byte)3,Notice(host,43)[9]);
        Clear();await Send(guest,52,[1,2]);Check.Equal((byte)2,Notice(host,43)[5]);
        Clear();
        await Send(host,53,[1]);
        Check.True(!Has(host,45)&&!Has(guest,45));
        Clear();
        await Send(guest,53,[1]);
        Check.Bytes([1,1],Notice(host,44));
        await Send(host,53,[1]);
        foreach(var p in new[]{host,guest})Check.Bytes([1,2],Notice(p,45));

        // A report must name its sender as the defeated actor. Seats and actor IDs are different here.
        Clear();
        var death=new PacketWriter().U16(guest.Actor).U16(host.Actor).U32(0).U32(0).Bytes();
        await Send(host,55,death);
        Check.True(!Has(host,46)&&!Has(guest,46)&&!Has(host,49)&&!Has(guest,49));
        await Send(guest,55,death);
        await Send(guest,55,death);
        foreach(var p in new[]{host,guest})
        {
            Check.Bytes([1,0],Notice(p,46));
            Check.Bytes([],Notice(p,49));
        }
        Clear();
        await Send(guest,58,new byte[78]);
        Check.True(!Has(host,47)&&!Has(guest,47));
        await Send(host,58,new byte[78]);
        var result=Notice(host,47);
        Check.Bytes(result,Notice(guest,47));
        Check.Equal(72,result.Length);
        Check.Equal((byte)0,result[0]);Check.Equal((byte)2,result[10]);
        Check.Equal(host.Actor,BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(11)));
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(30)));
        Check.Equal(guest.Actor,BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(34)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(53)));
        Clear();
        await Send(host,57,[]);
        Check.True(!Has(host,42)&&!Has(guest,42));
        await Send(guest,57,[]);
        foreach(var p in new[]{host,guest})Check.Equal((byte)1,Notice(p,42)[2]);

        Clear();
        foreach(int length in new[]{2,5})
        {
            await Send(guest,53,[1]);await Send(host,53,[1]);Clear();
            var shortDeath=new byte[length];BinaryPrimitives.WriteUInt16LittleEndian(shortDeath,guest.Actor);
            await Send(host,55,shortDeath);Check.True(!Has(host,46));
            await Send(guest,55,shortDeath);Check.Bytes([1,0],Notice(host,46));
            await Send(host,58,new byte[70]);await Send(guest,58,new byte[78]);
            Check.Equal((byte)2,Notice(host,47)[10]);
            await Send(host,57,[]);await Send(guest,57,[]);Clear();
        }
        await Send(guest,52,[1,0xFE]);
        Check.True(Has(host,43));
        Check.True(!directory.Mates(firstKey,secondKey)&&!directory.Mates(secondKey,firstKey));
        await Send(guest,51,join);
        Check.True(directory.Mates(firstKey,secondKey));
        Clear();
        await Send(guest,59,[4,0]);
        Check.True(!Has(host,42));
        await Send(host,59,[4,0]);
        Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(Notice(guest,42).AsSpan(4)));
        Clear();
        await Send(host,54,[1]);
        Check.Equal((byte)1,Notice(guest,42)[6]);
        Clear();
        // 混战按座位判胜。C56 提前结束且无胜者时不记胜负。
        await Send(guest,53,[1]);await Send(host,53,[1]);
        await Send(host,55,new PacketWriter().U16(host.Actor).Bytes());
        await Send(host,58,new byte[70]);await Send(guest,58,new byte[78]);
        await Send(host,57,[]);await Send(guest,57,[]);Clear();
        await Send(guest,53,[1]);await Send(host,53,[1]);
        await Send(host,56,new byte[32]);
        await world.FlushDuelRecordsAsync(default);
        Check.Equal(4,store.Rounds.Count);
        for(int i=0;i<4;i++)
        {
            var round=store.Rounds[i];
            Check.Equal(2,round.Count);
            Check.Equal(i==3?guest.Actor:host.Actor,round.Single(r=>r.Won).Account.Selected!.Id);
            Check.Equal(i==3?host.Actor:guest.Actor,round.Single(r=>!r.Won).Account.Selected!.Id);
        }
        await Send(host,58,new byte[70]);await Send(guest,58,new byte[78]);
        await Send(host,57,[]);await Send(guest,57,[]);Clear();
        var ally=new Peer(303,"Ally",10,0,474,234,new DuelSelection("Ally"));
        var rival=new Peer(404,"Rival",10,0,474,234,new DuelSelection("Rival"));
        await using var third=ally.Session;await using var fourth=rival.Session;
        await Lobby(ally,0x33333333);await Send(ally,51,join);
        await Send(ally,52,[2,4]);
        await Send(guest,53,[1]);await Send(host,53,[1]);
        await Send(guest,55,death);
        await Send(host,58,new byte[70]);await Send(guest,58,new byte[78]);
        await Send(host,57,[]);await Send(guest,57,[]);
        await world.FlushDuelRecordsAsync(default);
        Check.Equal(5,store.Rounds.Count);
        Check.Equal(2,store.Rounds[4].Count);
        Check.True(store.Rounds[4].All(r=>r.Account.Selected!.Id!=ally.Actor));

        // 2v2 中即使队友先倒下，整队仍可获胜。
        await Send(ally,52,[2,0]);await Lobby(rival,0x44444444);
        await Send(rival,51,join);await Send(host,54,[2]);
        var fighters=new[]{guest,ally,rival,host};
        foreach(var p in fighters)await Send(p,53,[1]);
        foreach(var p in new[]{ally,guest,rival})await Send(p,55,new PacketWriter().U16(p.Actor).Bytes());
        foreach(var p in fighters)await Send(p,58,new byte[70]);
        foreach(var p in fighters)await Send(p,57,[]);
        await world.FlushDuelRecordsAsync(default);
        Check.Equal(6,store.Rounds.Count);
        Check.Equal(4,store.Rounds[5].Count);
        foreach(var p in fighters)
            Check.Equal(p==host||p==ally,store.Rounds[5].Single(r=>r.Account.Selected!.Id==p.Actor).Won);
        await world.DisconnectAsync(fourth,default);
        await world.DisconnectAsync(third,default);
        Clear();
        await world.DisconnectAsync(first,default);
        Check.Equal((byte)1,Notice(guest,42)[3]);
        Check.True(!directory.Mates(firstKey,secondKey)&&!directory.Admits(firstKey,IPAddress.Loopback));
        Clear();
        await Send(guest,52,[1,254]);
        Check.Equal((byte)0,Notice(guest,42)[2]);
        await Send(guest,51,join);
        Check.Bytes([0,19,0],guest.Frames().Single(f=>f.Class==1&&f.Opcode==51).Body);
        await world.DisconnectAsync(second,default);
        Check.True(!directory.Admits(secondKey,IPAddress.Loopback));
    }
}
