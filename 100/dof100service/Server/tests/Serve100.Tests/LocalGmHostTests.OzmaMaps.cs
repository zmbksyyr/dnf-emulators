using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static void OzmaGuideMaps(PvfResourceProvider resources,LocalDungeonCatalog catalog,
        LocalPvfItemTemplates templates,LocalCharacter character)
    {
        // Check reciprocal gates along the actual DGN path, not just the world-map list.
        void Route(uint id,uint boss,int rooms,params uint[] maps)
        {
            var d=catalog.OzmaGuideDungeon(id)??throw new InvalidDataException($"Missing guide dungeon {id}");
            Check.True(d is {MinimumLevel:100,Difficulty:0,DisableClearReward:true,DisableDrops:true,
                DisableExperience:true,ExperienceMultiplier:0,UsesOrdinaryRewards:false,EntryFatigueCost:0,RoomFatigueCost:0});
            Check.Equal(id,d.Id);Check.Equal(rooms,d.Rooms.Length);Check.Equal(maps[0],d.Start.MapId);
            Check.Equal(id is 400001552 or 400001555,d.OzmaRewards is not null);
            Check.True(catalog.GetForCharacter(196,id,character,0,[]) is null);
            var current=d.Start;
            var run=LocalDungeonState.Empty with {Definition=d,Phase=LocalDungeonPhase.Ready};
            foreach(uint map in maps.Skip(1))
            {
                var next=d.Rooms.Single(r=>r.MapId==map);
                run=run with {Room=current,ClearedRooms=run.ClearedRooms.Add((current.X,current.Y))};
                current=LocalDungeonNavigation.Destination(run,next.X,next.Y);
                Check.Equal(map,current.MapId);
            }
            Check.True(current.X==d.BossX&&current.Y==d.BossY);
            Check.True(current.Monsters.Any(m=>m.Code==boss&&m is {Dummy:false,Type:3,BlocksRoom:true}));
            if(id==400001555)Check.True(d.Rooms.Single(r=>r.MapId==400004368).Monsters
                .Any(m=>m.Code==boss&&m is {Dummy:true,Type:3,BlocksRoom:true}));
        }
        Route(400001551,109012547,9,400004342,400004343,400004344,400004345,400004346,400004347,400004348);
        Route(400001552,109012541,7,400004349,400004350,400004352,400004351,400004353);
        Route(400001553,109012554,10,400004355,400004356,400004358,400004359,400004357,400004361,400004362,400004363);
        var alternate=catalog.OzmaGuideDungeon(400001553)!;
        var chariot=LocalDungeonState.Empty with {Gate=196,Definition=alternate,Phase=LocalDungeonPhase.Ready,
            Room=alternate.Rooms.Single(r=>r.MapId==400004362),InitializedRooms=[(4,0)]};
        Check.Equal(400004363u,LocalDungeonNavigation.Destination(chariot,5,0).MapId);
        Check.Equal(400004356u,LocalDungeonNavigation.Destination(chariot,1,0).MapId);
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(chariot with {InitializedRooms=[]},1,0));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(chariot,3,0));
        Check.True(!chariot.DungeonCleared&&chariot.ClearedRooms.IsEmpty&&chariot.DeadActors.IsEmpty);
        Route(400001554,109012561,4,400004364,400004365);
        Route(400001555,109010898,7,400004366,400004367,400004368,400004369,400004370);
        foreach(uint excluded in new uint[]{100000593,100000611,400001556,0})Check.True(catalog.OzmaGuideDungeon(excluded) is null);
        for(uint id=100000592;id<=100000612;id++)
        {
            var map=catalog.OzmaNormalDungeon(id)??throw new InvalidDataException($"Missing normal Ozma dungeon {id}");
            Check.True(map is {Difficulty:4,EntryFatigueCost:0,RoomFatigueCost:0,DisableDrops:true,UsesOrdinaryRewards:false});
            Check.Equal(LocalOzmaRun.StageReward(id),map.OzmaRewards?.Dungeon==id);
            Check.Equal(LocalOzmaRun.IsThrone(id),map.OzmaRewards?.TrophyPool?.Finals.Contains(id)==true);
            Check.True(catalog.OzmaGuideDungeon(id) is null);
            if(id==100000603||LocalOzmaRun.IsThrone(id))
            {
                var boss=map.Rooms.Single(r=>r.X==map.BossX&&r.Y==map.BossY);
                var fighting=LocalDungeonState.Empty with {Gate=196,Definition=map,Phase=LocalDungeonPhase.Ready,
                    Room=boss,InitializedRooms=[(boss.X,boss.Y)]};
                // 王座三图的 DGN 源格 (2,0) 越界，实际首领位于 (1,0)。
                Check.Equal(LocalOzmaRun.IsThrone(id)?8:4,map.Warps.Length);
                foreach(var warp in map.Warps)
                {
                    var ego=LocalDungeonNavigation.Destination(fighting,warp.DestinationX,warp.DestinationY);
                    Check.True(ego.MapId is >=100002200 and <=100002203 or >=100003235 and <=100003238 or >=100003250 and <=100003253);
                    var inside=fighting with {Room=ego,InitializedRooms=fighting.InitializedRooms.Add((ego.X,ego.Y))};
                    Check.Equal(boss.MapId,LocalDungeonNavigation.Destination(inside,boss.X,boss.Y).MapId);
                    Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(inside,map.Start.X,map.Start.Y));
                }
                Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(fighting with {InitializedRooms=[]},0,1));
            }
        }

        var tomb=catalog.OzmaNormalDungeon(100000603)!;
        var chase=LocalDungeonState.Empty with {Gate=196,Definition=tomb,Phase=LocalDungeonPhase.Ready,
            Room=tomb.Rooms.Single(r=>r.MapId==100002874),InitializedRooms=[(1,0)]};
        Check.Equal(100002873u,LocalDungeonNavigation.Destination(chase,0,0).MapId);
        Check.Equal(100002875u,LocalDungeonNavigation.Destination(chase,2,0).MapId);
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(chase with {InitializedRooms=[]},2,0));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(chase,0,1));

        var progress=new LocalOzmaRun {Normal=true,Cleared=[100000596,100000603]};
        foreach(var (id,exit,target,wrong) in new (uint,uint,uint,uint)[]{
            (100000592,100002966,100000594,100000593),(100000597,100003126,100000598,100000599),
            (100000602,100002247,100000605,100000606)})
        {
            var map=catalog.OzmaNormalDungeon(id)!;
            var door=map.Rooms.Single(r=>r.MapId==exit);
            var ready=LocalDungeonState.Empty with {Gate=196,Definition=map,Phase=LocalDungeonPhase.Ready,
                Room=door,InitializedRooms=[(door.X,door.Y)],ClearedRooms=[(door.X,door.Y)]};
            var route=id==100000597?progress:new LocalOzmaRun {Normal=true};
            Check.True(route.CanSwitch(ready,target,1)&&!route.CanSwitch(ready,wrong,1));
            for(byte level=1;level<=3;level++)
            {
                var enter=new LocalDungeonEnterCommand(target,true,0){Difficulty=level};
                Check.True(LocalOzmaRun.NormalDifficulty(ready,enter));
                Check.True(!LocalOzmaRun.NormalDifficulty(ready,enter with {Dungeon=wrong}));
                Check.True(!LocalOzmaRun.NormalDifficulty(LocalDungeonState.Empty,enter));
            }
        }

        var first=catalog.OzmaGuideDungeon(400001552)!.OzmaRewards!;
        var last=catalog.OzmaGuideDungeon(400001555)!.OzmaRewards!;
        Check.True(first.Boxes is [{Id:490022780,Weight:100}]);
        Check.True(first.Boxes[0].Groups[0] is [{Weight:8800,Count:1},{Weight:1200,Count:2}]);
        Check.True(last.Boxes.Select(b=>b.Weight).SequenceEqual(new[]{830,1910,2074,2420,900,900,120,300,60,480,6}));
        Check.True(last.Boxes.Select(b=>b.Id).SequenceEqual(Enumerable.Range(490022782,11).Select(i=>(uint)i)));
        Check.True(last.Boxes.Select(b=>b.Groups.Length==2?0:b.Groups[2].Length).SequenceEqual(new[]{0,0,0,0,0,3,10,0,5,25,35}));
        var runId=Guid.Parse("bfc10687-fd04-4bbc-a305-27e7399ac199");
        foreach(var phase in new[]{first,last})
        {
            Check.Throws<InvalidDataException>(()=>phase.Plan(Guid.Empty));
            var delivered=LocalMailboxRules.Deliver(735,LocalMailboxState.Empty,"phase",phase.Plan(runId),1);
            Check.True(delivered.Created&&!LocalMailboxRules.Deliver(735,delivered.Next,"phase",phase.Plan(runId),2).Created);
            // Exercise every alternative including the low-weight mythology row.
            foreach(var box in phase.Boxes)
            foreach(var choice in box.Groups[^1])
            {
                var single=box with {Groups=box.Groups.SetItem(box.Groups.Length-1,[choice])};
                var draft=new LocalOzmaRewards(phase.Dungeon,phase.ResourceHash,[single]).Plan(runId);
                Check.Equal(0u,draft.Gold);Check.Equal(box.Groups.Length,draft.Attachments.Length);
                Check.Equal(490021192u,draft.Attachments[0].Template.TemplateId);
                Check.Equal(490021193u,draft.Attachments[1].Template.TemplateId);
                Check.True(draft.Attachments.All(a=>a.Template.TemplateId is not (10308807 or 490709037 or 490022818)
                    &&templates.Get(a.Template.TemplateId)==a.Template));
                var tail=draft.Attachments[^1];
                Check.Equal(choice.Template,tail.Template);Check.Equal(choice.Count,tail.Count);
                Check.Equal(box.Id==490022791,tail.Attributes.EpicExchangeInstance);
                Check.True(LocalMailboxRules.Deliver(735,LocalMailboxState.Empty,"single",draft,1).Created);
            }
        }

        const int budget=1024*1024;
        var world=resources.ReadIndex("worldmap",budget).Entries;
        var dungeons=resources.ReadIndex("dungeon",budget).Entries;
        var maps=resources.ReadIndex("map",budget).Entries;
        var monsters=resources.ReadIndex("monster",budget).Entries;
        var degraded=LocalDungeonCatalog.PrepareOzmaGuides(()=>resources.ReadText(world[196],budget),
            id=>id==400001553?throw new KeyNotFoundException():resources.ReadText(dungeons[id],budget),
            id=>id==400004370?throw new InvalidDataException():resources.ReadDungeonMapText(maps[id],budget),
            id=>monsters.ContainsKey(id),_=>throw new InvalidDataException("Missing award"));
        Check.True(degraded.Keys.Order().SequenceEqual(new uint[]{400001551,400001552,400001554}));
        Check.True(degraded[400001552].OzmaRewards is null);
    }
}
