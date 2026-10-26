using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class MainlineDungeonResourceTests
{
    private static Task OrdinaryDifficultySelection()
    {
        var quests=new Quests();var character=Character(quests,false);
        var catalog=Catalog(quests,"[difficulty level]\n1 1 1 0 0\n"+Dungeon);
        var frozen=catalog.Get(20,14,character,0,[])!;
        Check.True(frozen.SelectableDifficulties.SequenceEqual(new byte[]{0,1,2}));
        foreach(byte difficulty in new byte[]{0,1,2})
        {
            var selected=catalog.Get(20,14,character,0,[],difficulty)!;
            Check.Equal(difficulty,selected.Difficulty);Check.Equal(frozen.ResourceHash,selected.ResourceHash);
            Check.True(frozen.MatchesPreparedVariant(selected));Check.True(selected.UsesOrdinaryRewards&&selected.AllowsOrdinaryMonsterDrops);
        }
        foreach(byte difficulty in new byte[]{3,4,255})Check.True(catalog.Get(20,14,character,0,[],difficulty) is null);
        Check.Equal((byte)0,catalog.Get(20,14,character,0,[])!.Difficulty);
        var active=Character(quests);
        Check.True(catalog.Get(20,14,active,101,[101],2) is null,"Fixed quest difficulty cannot fall back to the ordinary maze");
        Check.True(catalog.Get(20,14,active,101,[101],0)!.QuestConnections.Contains(101));
        Check.True(catalog.Get(21,14,character,0,[],2) is null);
        Check.True(catalog.Get(20,14,character with {Level=20},0,[],2) is null);
        Check.Throws<InvalidDataException>(()=>catalog.Get(20,14,active,102,[101],2));
        var legacy=Catalog(quests);Check.True(legacy.Get(20,14,character,0,[],0) is not null);
        Check.True(legacy.Get(20,14,character,0,[],1) is null,"Absent flags cannot grant extra difficulties");
        var onlyOne=Catalog(quests,"[difficulty level]\n0 1 0 0 0\n"+Dungeon);
        Check.True(onlyOne.Get(20,14,character,0,[],0) is null);Check.Equal((byte)1,onlyOne.Get(20,14,character,0,[],1)!.Difficulty);
        var fixedMaze=Catalog(quests,"[difficulty level]\n1 1 1 0 0\n[designate dungeon difficulty]\n1\n"+Dungeon);
        Check.Equal((byte)1,fixedMaze.Get(20,14,active,101,[101],1)!.Difficulty);
        Check.True(fixedMaze.Get(20,14,active,101,[101],0) is null);
        return Task.CompletedTask;
    }
    private static Task OrdinaryDifficultyFlags()
    {
        var quests=new Quests();var character=Character(quests,false);
        foreach(string flags in new[]{"1 1 1 0","1 1 1 0 0 0","1 1 2 0 0","1 1 -1 0 0","1 1 wrong 0 0","","0 0 0 0 0"})
        {
            var catalog=Catalog(quests,"[difficulty level]\n"+flags+"\n"+Dungeon);
            Check.True(catalog.Get(20,14,character,0,[],0) is null);
            Check.True(catalog.Issues.Any(issue=>issue.Dungeon==14&&issue.Maze==0));
        }
        var repeated=Catalog(quests,"[difficulty level]\n1 1 1 0 0\n[difficulty level]\n1 1 1 0 0\n"+Dungeon);
        Check.Equal((byte)2,repeated.Get(20,14,character,0,[],2)!.Difficulty);
        var conflicting=Catalog(quests,"[difficulty level]\n1 1 1 0 0\n[difficulty level]\n1 1 0 0 0\n"+Dungeon);
        Check.True(conflicting.Get(20,14,character,0,[],0) is null);
        return Task.CompletedTask;
    }
    private static void ActualOrdinaryDifficultyEntry(PvfResourceProvider resources,LocalQuestCatalog quests,
        LocalDungeonCatalog catalog,ImmutableArray<LocalDungeonDefinition> definitions)
    {
        var definition=definitions.Single(row=>row.Id==53&&row.QuestConnections.IsEmpty);
        string path=resources.ReadIndex("dungeon",1024*1024).Entries[53];
        string script=resources.ReadText(path,1024*1024);
        Check.True(LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(script,"difficulty level")).SequenceEqual(new[]{1,1,1,0,0}));
        Check.True(definition.SelectableDifficulties.SequenceEqual(new byte[]{0,1,2}));
        var character=TownRouteCatalogTests.Character(100,quests.All.Select(row=>row.Id).ToArray());
        character=character with {Gameplay=character.Gameplay with {Initialized=true}};
        var gates=resources.ReadIndex("worldmap",1024*1024).Entries.Keys.Select(value=>checked((int)value))
            .Where(gate=>catalog.AvailableForCharacter(gate,character).Contains(53U)).ToArray();
        Check.True(gates.Length>0,"The actual dungeon53 ordinary entry must retain a qualified worldmap gate");
        var selected=catalog.GetForCharacter(gates[0],53,character,0,[],2)!;
        Check.True(selected is not null);Check.Equal((byte)2,selected!.Difficulty);Check.True(definition.MatchesPreparedVariant(selected));
        foreach(byte difficulty in new byte[]{3,4})Check.True(catalog.GetForCharacter(gates[0],53,character,0,[],difficulty) is null);
        var quest=quests.Get(158)!;Check.True(quest.UnsupportedReason is null);
        Check.True(LocalQuestDrops.BelongsToDungeon(quest,53,2));Check.True(!LocalQuestDrops.BelongsToDungeon(quest,53,1));
        Check.True(selected.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Code==62110));
        Check.Equal(new LocalQuestDropRule(62110,1,53,2,10089420,1,100,1),quest.DropRules.Single());
    }
}
