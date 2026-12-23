using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OperationHopeDropTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Actual Operation Hope PVF: equipment, personal pool, exclusions, death replay and privilege fragments",Drops);
    }

    private static Task Drops()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        const int budget=1024*1024;
        string Read(string path)=>pvf.ReadText(path,budget);
        string Key(string category,int id)=>Read(pvf.ReadIndex(category,budget).Entries[id]);
        var items=new LocalPvfItemTemplates(pvf);
        var maps=pvf.ReadIndex("map",budget).Entries;
        var mobs=pvf.ReadIndex("monster",budget).Entries;
        var layouts=LocalDungeonCatalog.BuildOperationHope(Key("worldmap",77),Key("dungeon",8523),
            Read("etc/dungeonetc/operationhopedungeoninfo.etc"),Read("etc/dungeonetc/dungeonincountinfo.etc"),
            id=>pvf.ReadDungeonMapText(maps[id],budget),id=>mobs.ContainsKey(id));
        var drops=ReadDrops(pvf,items);
        var common=drops.Pool(0,1,12);
        Check.Equal(1116,common.Length);
        Check.Equal(18,drops.Pool(0,0x31,11).Length);
        Check.Equal(36,drops.Pool(4,3,0).Length);
        Check.True(drops.Pool(11,5,0).Contains(401010096)&&!common.Contains(401010096));
        Check.True(drops.Pool(2,5,0).SequenceEqual(common));
        Check.True(!common.Contains(401010099)&&!common.Contains(101030831));
        var character=TownRouteCatalogTests.Character(100,6170) with {Job=0,Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,GrowType=1}}};
        var bosses=new HashSet<uint>();
        foreach(var d in layouts)
        foreach(var room in d.Rooms.Where(r=>LocalOperationHope.Terminal(d,r)))
        {
            var run=new LocalDungeonState(Guid.NewGuid(),1,character.Id,LocalDungeonPhase.Ready,77,[8523],d)
                {RunId=Guid.NewGuid(),Room=room,Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
            var boss=room.Monsters.Single(m=>m.Type==3);bosses.Add(boss.Code);
            var actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+room.Monsters.IndexOf(boss)));
            var rewards=drops.Roll(run,actor,boss,character,null);
            Check.Equal(1,rewards.Count(r=>r.Template?.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment));
            Check.True(rewards.All(r=>r.Gold==0)&&rewards[0].QualitySeed>0);
            Check.True(rewards.SequenceEqual(drops.Roll(run,actor,boss,character,null)));
            Check.True(drops.Roll(run with {DeadActors=[actor]},actor,boss,character,null).IsEmpty);
        }
        Check.True(bosses.SetEquals([107005223,107002892,107002807]));
        const string path=LocalDungeonClearRewardSource.ResourcePath;
        var cards=LocalOperationHopeCards.Prepare(pvf,Read(path),pvf.Probe(path).Sha256,items);
        foreach(var (draw,count) in new (uint,uint)[]{(0,130),(2999,130),(3000,140),(6999,140),(7000,200),(9999,200)})
        {
            var ordinary=cards.Items(draw,false).Single();
            Check.Equal((10307917u,count),(ordinary.Template.TemplateId,ordinary.Count));
            var premium=cards.Items(draw,true);
            Check.Equal(2,premium.Length);
            Check.Equal((10307438u,10u),(premium[1].Template.TemplateId,premium[1].Count));
            LocalDungeonSettlementRules.ValidateFreePlan(new("OperationHopeFree/v1",cards.Hash,3000,premium));
        }
        Check.Throws<InvalidDataException>(()=>cards.Items(10000,false));
        return Task.CompletedTask;
    }
    internal static LocalOperationHopeDrops ReadDrops(PvfResourceProvider pvf,LocalPvfItemTemplates items)
    {
        // Keep the native records intact without preparing unrelated equipment tables.
        var rows=Regex.Matches(pvf.ReadText("etc/independent_drop.etc",1024*1024),@"(?s)0 (107005223|107002892|107002807) [^\[]+\[list\].*?\[/list\]");
        Check.Equal(3,rows.Count);
        var source="[independent drop]\n"+string.Join("\n",rows.Select(m=>m.Value))+"\n[/independent drop]";
        return LocalOperationHopeDrops.Prepare(pvf,items,LocalIndependentDropCatalog.Parse(source,[]),
            LocalIndependentCardDropCatalog.Prepare(pvf,items));
    }
}
