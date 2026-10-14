using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MainlineQuestResourceTests
{
    private const string Quest="""
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        44 255
        [type]
        `[clear map]`
        [int data]
        92120
        [/int data]
        [dungeon info]
        141 -1
        [/dungeon info]
        [pre required quest]
        3319
        [/pre required quest]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Mainline quest repeated identical job and dungeon metadata preserve restrictions and reject conflicting declarations",RepeatedMetadata);
    }

    // Reuse the mainline resource case's already prepared quest catalog.
    public static void ActualResources(ILocalQuestCatalog quests)
    {
        foreach(var (id,dungeon,map,prerequisite) in new (ushort,int,int,ushort)[]{(3320,141,92120,3319),(3465,159,70352,3464)})
        {
            var quest=quests.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap,Job:-1});
            Check.True(quest.DestinationDungeons.SequenceEqual(new[]{dungeon}));
            Check.True(quest.Data.SequenceEqual(new[]{map}));
            Check.True(quest.Required.Length==1 && quest.Required[0].SequenceEqual(new[]{prerequisite}));
        }
    }

    private static Task RepeatedMetadata()
    {
        var original=LocalQuestCatalog.Parse(3320,Quest);
        foreach(string repeated in new[]{"\n[job]\n`[all]`","\n[dungeon info]\n141\t-1\n[/dungeon info]",
            "\n[job]\n`[all]`\n[dungeon info]\n141 -1\n[/dungeon info]"})
        {
            var parsed=LocalQuestCatalog.Parse(3320,Quest+repeated);
            Check.Equal(original.Job,parsed.Job);
            Check.True(original.DestinationDungeons.SequenceEqual(parsed.DestinationDungeons));
            Check.True(original.Data.SequenceEqual(parsed.Data));
            Check.True(original.Required[0].SequenceEqual(parsed.Required[0]));
            Check.True(original.Hash!=parsed.Hash,"Repeated source bytes remain part of the frozen quest identity");
        }
        string restricted=Quest.Replace("`[all]`","`[swordman]`");
        Check.Equal(0,LocalQuestCatalog.Parse(3320,restricted+"\n[job]\n`[swordman]`").Job);
        foreach(string conflict in new[]{"\n[job]\n`[swordman]`","\n[job]\n`[unknown]`",
            "\n[dungeon info]\n159 -1\n[/dungeon info]","\n[dungeon info]\n141 -1 159 -1\n[/dungeon info]",
            "\n[dungeon info]\n141 1\n[/dungeon info]","\n[dungeon info]\n141\n[/dungeon info]",
            "\n[level]\n44 255"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3320,Quest+conflict));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3320,restricted+"\n[job]\n`[all]`"));
        return Task.CompletedTask;
    }
}
