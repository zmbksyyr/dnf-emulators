using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class MainlineDungeonResourceTests
{
    private static Task MissionCollectionEntry()
    {
        var quests=new Quests();
        var mission=LocalQuestCatalog.Parse(6394,MainlineQuestDropTests.MissionSourceText());quests.Rows.Add(mission.Id,mission);
        var worlds=new Dictionary<int,string>{{20,"[dungeon]\n14 [in progress] 6394\n[/dungeon]\n"}};
        var ids=new HashSet<uint>();var owners=new HashSet<ushort>();
        LocalMainlineDungeonCatalog.IncludeMissionCollectionSources(worlds,quests,ids,owners);
        Check.True(ids.SetEquals(new uint[]{14})&&owners.SetEquals(new ushort[]{6394}));
        var catalog=LocalMainlineDungeonCatalog.Parse(worlds,ids,owners,quests,_=>"[minimum required level]\n21\n[basis level]\n23\n"+Maze(100,6394),_=>Room,code=>code==51);
        var actor=Character(quests,false);Check.True(catalog.Available(20,actor).IsEmpty);
        actor=LocalQuestsRules.Accept(actor,new(Guid.Empty,0,actor.Id,0,[]),mission,quests);
        Check.True(catalog.Available(20,actor).SequenceEqual(new uint[]{14}));
        var selected=catalog.Get(20,14,actor,6394,[6394],0)!;
        Check.True(selected.QuestConnections.SetEquals(new ushort[]{6394}));
        Check.True(catalog.Get(20,14,actor,6394,[6394],1) is null&&catalog.Get(21,14,actor,6394,[6394],0) is null);
        var stale=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Active=actor.Gameplay.Quests.Active.SetItem(6394,
            actor.Gameplay.Quests.Active[6394] with {ObjectiveHash=new('E',64)})}}};
        Check.True(catalog.Available(20,stale).IsEmpty&&catalog.Get(20,14,stale,6394,[6394],0) is null);
        Check.True(catalog.Available(20,actor with {Level=1}).IsEmpty);
        foreach(string world in new[]{"[dungeon]\n14 -1\n[/dungeon]\n","[dungeon]\n14 [is clear quest] 6394\n[/dungeon]\n",
            "[dungeon]\n15 [in progress] 6394\n[/dungeon]\n","[dungeon]\n14 [in progress] 101\n[/dungeon]\n",
            "[dungeon]\n15 -1\n[/dungeon]\n[extra map]\n[dungeon]\n14 [in progress] 6394\n[/dungeon]\n"})
        {
            ids.Clear();owners.Clear();LocalMainlineDungeonCatalog.IncludeMissionCollectionSources(new Dictionary<int,string>{{20,world}},quests,ids,owners);
            Check.True(ids.Count==0&&owners.Count==0,"A collection source cannot grant an unrelated or extra-map selector");
        }
        foreach(var changed in new[]{mission with {Grade="side"},mission with {Grade="daily mission"},mission with {DropRules=[]},
            mission with {UnsupportedReason="unprepared"},mission with {Kind=LocalQuestKind.MeetNpc}})
        {
            quests.Rows[6394]=changed;ids.Clear();owners.Clear();LocalMainlineDungeonCatalog.IncludeMissionCollectionSources(worlds,quests,ids,owners);
            Check.True(ids.Count==0&&owners.Count==0);
        }
        return Task.CompletedTask;
    }
    private static void ActualMissionCollectionEntry(LocalQuestCatalog quests,LocalDungeonCatalog catalog,
        ImmutableArray<LocalDungeonDefinition> definitions)
    {
        var quest=quests.Get(6394)!;Check.True(quest is {Grade:"mission",Kind:LocalQuestKind.Seeking,UnsupportedReason:null});
        var definition=definitions.Single(d=>d.Id==291100435);Check.Equal((byte)0,definition.MazeIndex);
        Check.True(definition.QuestConnections.SetEquals(new ushort[]{6394}));Check.Equal(6,definition.Rooms.Length);
        Check.Equal(292106942U,definition.Start.MapId);Check.True(definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Code==56470&&!monster.Dummy));
        var actor=TownRouteCatalogTests.Character(100,quests.All.Select(q=>q.Id).Where(id=>id!=6394).ToArray());
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        Check.True(!catalog.AvailableForCharacter(19,actor).Contains(291100435U));
        actor=LocalQuestsRules.Accept(actor,new(Guid.Empty,0,actor.Id,0,[]),quest,quests);
        Check.True(catalog.AvailableForCharacter(19,actor).Contains(291100435U));
        var selected=catalog.GetForCharacter(19,291100435,actor,6394,[6394],0)!;
        Check.True(selected==definition);Check.True(catalog.GetForCharacter(19,291100435,actor,6394,[6394],1) is null);
        Check.Equal(new LocalQuestDropRule(56470,1,291100435,-1,10312155,1,100,1),quest.DropRules.Single());
        Check.True(LocalQuestDrops.BelongsToDungeon(quest,selected.Id,selected.Difficulty));
    }
}
