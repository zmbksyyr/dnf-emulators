using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class AeternaTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Aeterna PVF field snapshot, normal and hard encounters, fatigue and persisted growth",World);
    }

    private static Task World()
    {
        using var source=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var world=new LocalAeternaWorld(source);
        Check.True(world.CanMove(0,1,1)&&world.CanMove(1,2,1)&&!world.CanMove(1,5,99));
        var field=world.Field(2);
        Check.True(field.Points.Length==25&&field.Points.Count(x=>x.Group>=0)==15);
        var point=field.Points.First(x=>x.Group>=0);
        var snapshot=field.Snapshot(point.Id);
        Check.True(snapshot.Length==8+25*41&&BinaryPrimitives.ReadInt32LittleEndian(snapshot.AsSpan(16+41*point.Id))==0);
        var arena=world.Arena(2,point);
        Check.True(arena is {Id:400001053,EntryFatigueCost:4,RoomFatigueCost:0,Difficulty:1,Aeterna.Seconds:180});
        Check.True(arena.Start.MapId==400002160&&arena.Rooms.Single(arena.IsBossRoom).Monsters.Length==point.Monsters.Length
            &&point.Monsters.Length is 15 or 20);
        var bosses=world.Field(5);
        Check.True(bosses.HardNotice() is {Length:16} notice&&BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(8))==105);
        var normal=world.Arena(5,bosses.Points.Single(x=>x.Group==104));
        var hard=world.Arena(5,bosses.Points.Single(x=>x.Group==105));
        Check.True(normal is {Id:400001003,EntryFatigueCost:15,EntryMaterialId:490019298,EntryMaterialCount:50});
        Check.True(hard is {Id:400001010,EntryFatigueCost:30,EntryMaterialCount:1500});
        Check.True(normal.Rooms.Single(normal.IsBossRoom).Monsters is [{Code:407001422,Type:3}]);
        var run=LocalDungeonState.Empty with {Definition=normal,RunId=Guid.NewGuid(),DungeonCleared=true,ClearElapsedMilliseconds=60000};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[],null);
        var after=normal.Aeterna!.Complete(assets,run,"kill");
        Check.True(LocalAeternaEncounter.Progress(after,world.Required)==(2,2000));
        Check.Throws<InvalidDataException>(()=>normal.Aeterna.Complete(assets,run with {DungeonCleared=false},"kill"));
        Check.Throws<InvalidDataException>(()=>normal.Aeterna.Complete(assets,run with {ClearElapsedMilliseconds=481000},"kill"));
        return Task.CompletedTask;
    }
}
