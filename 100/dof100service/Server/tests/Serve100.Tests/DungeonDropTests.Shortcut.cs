using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static async Task ShortcutPickup()
    {
        await ShortcutPickup(false);
        await ShortcutPickup(true);
    }

    private static async Task ShortcutPickup(bool remote)
    {
        var file=PathFor(remote?"shortcut-remote":"shortcut");
        var store=new SqliteStateStore(file);
        var bootstrap=new Bootstrap();
        await using var owner=new GameSession(8,new LocalDungeonPickupExecutor(store,bootstrap));
        var fixture=await Fixture.Create("shortcut",[Equipment,Gold],owner.Id,store,file);
        bootstrap.Fixture=fixture;
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticDungeonDropBootstrap"));
        var sent=new List<WirePacket>();
        var route=new RouteContext(owner,(raw,_)=>
        {
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){RemoteEndPoint=new(remote?IPAddress.Parse("203.0.113.9"):IPAddress.Loopback,5000)};
        var pickup=LocalRevivalModule.Routes(LocalDungeonDropsModule.Routes([])).Single(r=>r.Key.Opcode==43).Value;
        using var service=new LocalShortcutService(()=>[owner],_=>route,opcode=>opcode==43?pickup:null,
            CommerceTests.FixtureCatalog(),_=>null,NullLogger<LocalShortcutService>.Instance);
        if(remote)
        {
            Check.True(!(await service.RunAsync("pickup",default)).Ok);
            var shortcut=LocalSelfLoopModule.Routes(shortcuts:service).Single().Value;
            byte[] body=new PacketWriter(12).U32(LocalSelfLoopPackets.ShortcutMagic).U32(1).U32(1).Bytes();
            var request=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,1,false,body,body);
            Check.Equal("ShortcutApplied",(await shortcut.HandleAsync(request,route,default)).Outcome);
            Check.Equal("ShortcutRejected",(await shortcut.HandleAsync(request,route,default)).Outcome);
            Check.Equal((ushort)488,sent[^1].Opcode);
        }
        else
        {
            var result=await service.RunAsync("pickup",default);
            Check.True(result.Ok,result.Text);
        }
        Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
        Check.Equal(2,sent.Count(p=>p is {Class:1,Opcode:43}));
        Check.Equal(2,sent.Count(p=>p is {Class:0,Opcode:39}));
        sent.Clear();
        Check.True(!(await service.RunAsync("pickup",default)).Ok);
        Check.Equal(0,sent.Count);
        var saved=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(fixture.Assets.Gold+Gold.Gold,saved.Gold);
        Check.Equal(1,saved.Weapons.Length);
    }
}
