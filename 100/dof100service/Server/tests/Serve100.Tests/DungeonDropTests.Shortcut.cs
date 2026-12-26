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
        var file=PathFor("shortcut");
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
        },(_,_)=>ValueTask.CompletedTask){RemoteEndPoint=new(IPAddress.Loopback,5000)};
        var pickup=LocalRevivalModule.Routes(LocalDungeonDropsModule.Routes([])).Single(r=>r.Key.Opcode==43).Value;
        using var service=new LocalShortcutService(()=>[owner],_=>route,opcode=>opcode==43?pickup:null,
            CommerceTests.FixtureCatalog(),_=>null,NullLogger<LocalShortcutService>.Instance);
        var result=await service.RunAsync("pickup",default);
        Check.True(result.Ok,result.Text);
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
