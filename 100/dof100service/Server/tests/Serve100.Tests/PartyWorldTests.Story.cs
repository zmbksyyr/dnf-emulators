using System.Buffers.Binary;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task StoryMapActors(bool showSelector,bool delayProfiles=false)
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ct=deadline.Token;
            await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
            var a=new Peer(10,"Tom",38,0,executor:new PartyExecutor());
            var b=new Peer(3,"Eva",38,0,executor:new PartyExecutor());
            await using var owner=a.Session;await using var guest=b.Session;
            await owner.SubmitAsync(new Select(a.Actor,showSelector?LocalDungeonPhase.Idle:LocalDungeonPhase.Loading));
            await guest.SubmitAsync(new Select(b.Actor));
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async ValueTask SendGuest(byte[] raw,CancellationToken token)
            {
                var opcode=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode;
                if(delayProfiles&&opcode==2&&b.Frames().Any(f=>f.Opcode==28))await release.Task.WaitAsync(token);
                await b.Send(raw,token);
                if(opcode==120)done.TrySetResult();
            }
            var source=new RouteContext(owner,a.Send,(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
            var target=new RouteContext(guest,SendGuest,(_,_)=>ValueTask.CompletedTask){NativePartyNotices=true};
            await world.RegisterAsync(owner,a.Send,new IPEndPoint(IPAddress.Loopback,40001),19,"first",1,ct,source);
            await world.RegisterAsync(guest,SendGuest,new IPEndPoint(IPAddress.Loopback,40002),19,"second",2,ct,target);
            await Enter(world,a);await Enter(world,b);
            await world.InviteAsync(owner,new(b.Actor,0,0,0,0),1,ct);
            await world.AnswerAsync(guest,new(a.Actor,0,false),2,ct);
            a.Clear();b.Clear();
            if(showSelector)
            {
                using var module=new LocalEntryModule(new SqliteStateStore(Path.Combine(Program.Work,"party-selector-unused.sqlite")),[],()=>0,world:world);
                var routes=LocalPartyDungeonModule.Routes(LocalRevivalModule.Routes(module.Routes()),world)
                    .Where(r=>r.Key.Opcode is 15 or 132).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                await Dispatch(routes[15],a,15,new byte[4]);
                Check.True(a.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{15,36,5,27}));
                Check.True(b.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{36,5,27}));
                Check.True(b.Frames().All(f=>f.Class==0));
                Check.Equal(LocalDungeonPhase.Idle,guest.Snapshot.Get<LocalDungeonState>()!.Phase);
                await Dispatch(routes[15],b,15,new byte[4]);
                Check.True(b.Frames().Single(f=>f.Class==1&&f.Opcode==15).Body[0]==0);
                a.Clear();b.Clear();
                await Dispatch(routes[132],a,132,[]);
                Check.True(b.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,24}));
                Check.Bytes(LocalEntryPackets.Area(b.View()),b.Frames()[0].Body);
                a.Clear();b.Clear();
                await Dispatch(routes[15],a,15,new byte[4]);
                Check.Equal(1,b.Frames().Count(f=>f.Opcode==27));
                await owner.SubmitAsync(new Select(a.Actor,LocalDungeonPhase.Loading));
            }
            await world.SetInDungeonAsync(owner,true,ct);
            var room=new LocalDungeonRoom(0,1,76121,[]);
            var run=owner.Snapshot.Get<LocalDungeonState>()! with {Definition=new(3,1,1,4,0,room),Room=room,Seed=123};
            var entry=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,owner.Snapshot.Get<LocalAccountSnapshot>()!,run,true);
            await LocalDungeonFlow.SendAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,16,77,false,[],[]),
                entry,source,ct,()=>world.StartPartyDungeonAsync(owner,run,ct));
            if(delayProfiles)
            {
                Check.True(a.Frames().Any(f=>f.Opcode==29)&&b.Frames().Last().Opcode==28);
                Check.Equal(PartyDungeonRole.Leader,(await world.DungeonRoleAsync(owner,ct)).Role);
                release.TrySetResult();
            }
            await done.Task.WaitAsync(ct);
            Check.Equal(1,b.Frames().Count(f=>f.Opcode==27));
            foreach(var (recipient,mate) in new[]{(a,b),(b,a)})
            {
                var frames=recipient.Frames();
                int info=frames.FindIndex(f=>f.Opcode==28);
                int firstMap=frames.FindIndex(f=>f.Opcode==29);
                Check.True(info>=0&&firstMap==info+3);
                Check.Equal(76121U,BinaryPrimitives.ReadUInt32LittleEndian(frames[firstMap].Body.AsSpan(14)));
                var bindings=frames.Where(f=>f.Opcode==2).Select(f=>f.Body).ToArray();
                Check.Equal(4,bindings.Length);
                Check.Bytes([0,1,0,1],bindings.Select(p=>p[0]).ToArray());
                Check.Equal(mate.Actor,BinaryPrimitives.ReadUInt16LittleEndian(frames[info+1].Body.AsSpan(145)));
                Check.Equal(mate.Actor,BinaryPrimitives.ReadUInt16LittleEndian(frames[info+2].Body.AsSpan(26)));
                Check.Equal(recipient==a?1:0,frames.Count(f=>f.Class==1&&f.Opcode==16));
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
