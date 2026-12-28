using System.Buffers.Binary;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task FreeDuelInvitations()
    {
        int port=48000+100*Random.Shared.Next(10);
        var clock=new ActivityFixture.Clock();
        await using var world=new LocalPartyWorld(Options(udp:true,relayBase:port,probe1:port+90,probe2:port+91),
            Server(),NullLogger.Instance,clock:clock);
        var handler=new LocalPartyWorldModule(world);
        var directory=world.RelayDirectory!;
        Peer New(ushort actor,string name)=>new(actor,name,10,0,474,234,new DuelSelection(name));
        var host=New(101,"Host");var guest=New(202,"Guest");var rival=New(303,"Other");
        await using var first=host.Session;await using var second=guest.Session;await using var third=rival.Session;
        const uint hostKey=0x11223344,guestKey=0x11445566,rivalKey=0x11778899;
        async Task EnterLobby(Peer p,uint key)
        {
            p.Session.Account=p.Name;
            await p.Session.SubmitAsync(new Select(p.Actor));
            await world.RegisterAsync(p.Session,p.Send,new IPEndPoint(IPAddress.Loopback,40000+p.Actor),
                LocalChannelCatalog.FreeDuelId,p.Name,key,default);
            await Enter(world,p);
        }
        await EnterLobby(host,hostKey);await EnterLobby(guest,guestKey);await EnterLobby(rival,rivalKey);
        void Clear(){host.Clear();guest.Clear();rival.Clear();}
        ushort sequence=0;
        async Task Room(Peer p,ushort op,byte[] body)
        {
            Clear();
            Check.True(await world.DuelAsync(p.Session,op,body,++sequence,default));
        }
        static byte[] Notice(Peer p,ushort op)=>p.Frames().Single(r=>r.Class==0&&r.Opcode==op).Body;
        async Task<ushort> Create(Peer p,bool locked=false)
        {
            var writer=new PacketWriter().U8(0).Block("Arena"u8).U16(1).U8(locked?(byte)1:(byte)0);
            if(locked)writer.Block("pin"u8);
            await Room(p,50,writer.U8(0).U8(0).Bytes());
            return BinaryPrimitives.ReadUInt16LittleEndian(Notice(p,41).AsSpan(2));
        }
        async Task PeerCommand(Peer p,ushort op,byte[] body,byte[] expected)
        {
            Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            Check.True(handler.Accepts(packet));
            await handler.HandleAsync(packet,new(p.Session,p.Send,(_,_)=>ValueTask.CompletedTask),default);
            Check.Bytes(expected,p.Frames().Single(r=>r.Class==1&&r.Opcode==op).Body);
            Check.True(!p.Frames().Any(r=>r.Opcode is 9 or 26 or 51));
        }
        Task Invite(Peer source,bool ok=true)=>PeerCommand(source,10,new PacketWriter().U16(guest.Actor).U8(2).U32(0).U32(0).Bytes(),
            ok?[1]:[0,19,0,2]);
        Task Answer(Peer source,bool ok=true,bool refuse=false)=>PeerCommand(guest,11,
            new PacketWriter().U16(source.Actor).U8(2).U32(refuse?1u:0u).Bytes(),ok?
                new PacketWriter().U8(1).U16(source.Actor).U8(2).Bytes():[0,19,0,2]);

        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerRequest([1,0,2,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadPeerAnswer([1,0,2,1,0,0,0,1]));
        await Invite(host,false);
        await Create(host,true);await Invite(host,false);await Room(host,52,[0,254]);
        await Create(host);
        await Invite(host);Check.Bytes([101,0,2,0,0,0,0],Notice(guest,7));
        await Invite(host);Check.True(!guest.Frames().Any(r=>r.Opcode==7));
        await Answer(rival,false);
        await Answer(host,refuse:true);await Answer(host,false);
        await Invite(host);clock.Now=clock.Now.AddMinutes(1);await Answer(host,false);
        await Invite(host);
        world.BlockedBy=(actor,_)=>Task.FromResult<IReadOnlyList<ushort>>(actor==host.Actor?[guest.Actor]:[]);
        await Answer(host,false);
        world.BlockedBy=null;
        await Invite(host);await Room(host,52,[0,254]);
        ushort room=await Create(host);
        await Answer(host,false);
        await Invite(host);
        await Room(host,52,[2,254]);await Room(host,52,[3,254]);
        await Room(rival,51,new PacketWriter().U16(room).U8(0).Bytes());
        await Answer(host,false);
        Check.True(!directory.Mates(hostKey,guestKey));
        await Room(host,52,[2,255]);
        await Invite(host);
        await Room(rival,53,[1]);await Room(host,53,[1]);
        await Answer(host,false);
        await Room(rival,52,[1,254]);await Room(host,52,[0,254]);

        room=await Create(host);await Invite(host);await Answer(host);
        Check.Bytes(new PacketWriter().U16(room).U8(2).U8(1).U8(1).U8(2).U16(guest.Actor).Bytes(),Notice(guest,43));
        Check.True(directory.Mates(hostKey,guestKey));
        Check.Equal(host.Actor,BinaryPrimitives.ReadUInt16LittleEndian(Notice(guest,11).AsSpan(1)));
        await Answer(host,false);
        Check.True(!guest.Frames().Any(r=>r.Opcode==43));
        await Room(guest,52,[1,254]);
        await Invite(host);await world.DisconnectAsync(first,default);await Answer(host,false);
        Check.True(!directory.Mates(hostKey,guestKey));
    }
}
