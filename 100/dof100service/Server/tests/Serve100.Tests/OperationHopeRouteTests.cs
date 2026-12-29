using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OperationHopeRouteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Operation Hope requires level 95 and cleared 6170; seeded 26 percent hidden layouts",Qualification);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual Operation Hope PVF: all 40 paths, four charged rooms and no phantom boss or shortcuts",Routes);
    }

    private static Task Qualification()
    {
        var actor=new LocalCharacter(1,0,"希望",0,95,1,1,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,"");
        var flags=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(6170,1)};
        var unlocked=actor with {Gameplay=actor.Gameplay with {Initialized=true,Quests=flags}};
        Check.True(!LocalOperationHope.Allowed(actor with {Gameplay=actor.Gameplay with {Initialized=true}}));
        Check.True(!LocalOperationHope.Allowed(actor with {Gameplay=actor.Gameplay with {Quests=flags}}));
        Check.True(!LocalOperationHope.Allowed(unlocked with {Level=94}));
        Check.True(LocalOperationHope.Allowed(unlocked));
        var maze=new LocalOperationHopeMaze(ImmutableDictionary<uint,LocalOperationHopeCell>.Empty,26,100);
        var choices=Enumerable.Range(0,400).Select(seed=>maze.MazeIndex((uint)seed)).ToArray();
        Check.Equal(296,choices.Count(index=>index==0));
        for(int i=1;i<=4;i++)Check.Equal(26,choices.Count(index=>index==i));
        return Task.CompletedTask;
    }

    internal static ImmutableArray<LocalDungeonDefinition> LoadLayouts(Func<string,string>? changeInfo=null)
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        const int budget=1024*1024;
        string Read(string path)=>pvf.ReadText(path,budget);
        string Key(string name,int id)=>Read(pvf.ReadIndex(name,budget).Entries[id]);
        var maps=pvf.ReadIndex("map",budget).Entries;
        var enemies=pvf.ReadIndex("monster",budget).Entries;
        string info=Read("etc/dungeonetc/operationhopedungeoninfo.etc");
        return LocalDungeonCatalog.BuildOperationHope(Key("worldmap",77),Key("dungeon",8523),
            changeInfo is null?info:changeInfo(info),Read("etc/dungeonetc/dungeonincountinfo.etc"),
            id=>pvf.ReadDungeonMapText(maps[id],budget),id=>enemies.ContainsKey(id));
    }

    private static Task Routes()
    {
        var layouts=LoadLayouts();
        Check.Equal(5,layouts.Length);
        Check.True(layouts.All(d=>d.Hope is {HiddenRate:26,HiddenTotal:100}));
        var controls=new HashSet<uint>();
        var alternate=LoadLayouts(info=>info.Replace("[hidden boss appear rate]\n26 100","[hidden boss appear rate]\n2 5",StringComparison.Ordinal))[0].Hope!;
        var draws=Enumerable.Range(0,20).Select(seed=>alternate.MazeIndex((uint)seed)).ToArray();
        Check.Equal(12,draws.Count(index=>index==0));
        for(int i=1;i<=4;i++)Check.Equal(2,draws.Count(index=>index==i));
        foreach(var d in layouts)
        {
            Check.Equal(550040U,d.Start.MapId);Check.Equal(21,d.Start.Monsters.Length);
            Check.True(d.Hope is {Cells.Count:22}&&d.Warps.Length==12&&d.DedicatedDropsOnly);
            Check.True(d.EntryFatigueCost==0&&d.RoomFatigueCost==0&&d.Difficulty==2);
            var start=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,77,[8523],d)
                {Room=d.Start,Visited=[(d.Start.X,d.Start.Y)]};
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(start,0,0));
            var cleared=start with {ClearedRooms=start.Visited};
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(cleared,1,1));
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(cleared,8,1));
            Check.True(!LocalOperationHope.Terminal(d,d.Rooms.Single(r=>r.MapId==550025)));
            var reached=new HashSet<uint>();var ends=new HashSet<uint>();int routes=0;
            void Walk(LocalDungeonState run,int cost)
            {
                var room=run.Room!;reached.Add(room.MapId);
                var first=LocalDungeonNavigation.ActorBase(run);
                var enemies=room.Monsters.Select((m,i)=>(m,actor:checked((ushort)(first+i))))
                    .Where(pair=>!LocalOperationHope.Controller(d,pair.m)).Select(pair=>pair.actor).ToImmutableHashSet();
                foreach(var marker in room.Monsters.Where(m=>LocalOperationHope.Controller(d,m)))controls.Add(marker.Code);
                Check.True(LocalDungeonCombatRules.RoomCleared(run with {DeadActors=enemies},room));
                Check.True(!LocalDungeonCombatRules.RoomCleared(run with {DeadActors=enemies.Remove(enemies.First())},room));
                if(LocalOperationHope.Paid(d,room))cost+=LocalOperationHope.Fatigue;
                Check.True(!LocalOperationHope.Won(run));
                run=run with {ClearedRooms=run.ClearedRooms.Add((room.X,room.Y))};
                if(LocalOperationHope.Terminal(d,room))
                {
                    Check.True(LocalOperationHope.Won(run));Check.Equal(16,cost);Check.Equal(8,run.Visited.Count);
                    Check.True(!LocalOperationHope.Won(run with {ClearedRooms=run.ClearedRooms.Remove((0,1))}));
                    ends.Add(room.MapId);routes++;return;
                }
                Check.True(!LocalOperationHope.Won(run));
                foreach(uint id in d.Hope!.Cells[room.MapId].Exits)
                {
                    var target=d.Rooms.Single(r=>r.MapId==id);
                    var next=LocalDungeonNavigation.Destination(run,target.X,target.Y);
                    Check.Equal(id,next.MapId);
                    var changed=run with {Room=next,Visited=run.Visited.Add((next.X,next.Y))};
                    Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(
                        changed with {ClearedRooms=changed.Visited},room.X,room.Y));
                    Walk(changed,cost);
                }
            }
            Walk(start,0);
            Check.Equal(8,routes);Check.Equal(22,reached.Count);
            Check.True(ends.SetEquals(d.MazeIndex==4?[550059U,550023U,550024U]:[550059U,550061U,550063U]));
        }
        Check.True(controls.SetEquals([107002930u,107002931u,109006519u,109006520u,109006521u,109006522u]));
        return Task.CompletedTask;
    }
}
