using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class IndependentDropTests
{
    private static readonly LocalItemTemplate Inline=new(100140512,LocalItemKind.Equipment,9,64,14,1,28,100,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
    private static readonly LocalItemTemplate Replacement=Inline with {TemplateId=100140511,ResourceHash=new('B',64)};
    private static readonly LocalItemTemplate External=Inline with {TemplateId=100140510,ResourceHash=new('C',64)};

    private static string Source=>"[independent drop]\n"
        // flag1: the ordinary pool, always hit in this vector.
        +"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n100140512 1\n[/list]\n"
        // flag5: challenge row. Its replacement list must be used and the flag1 row above suppressed.
        +"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 5\n[list]\n100140512 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n100140511 1\n[/replace list]\n"
        // flag2: direct external entry, using the 100,000,000 denominator.
        +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
        +"[/independent drop]";

    private static LocalDungeonDefinition Definition(uint id)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(700,100,3)]);
        return new(id,100,0,0,0,room){Rooms=[room],ResourceHash=new('D',64)};
    }

    private static LocalDungeonState Run(LocalDungeonDefinition definition)=>new(
        Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[definition.Id],definition,123)
        {RunId=Guid.Parse("b7de3abe-f426-43e0-acb6-a9070b72ce64"),Room=definition.Start,ActorFirst=402};

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Independent drops use flag denominators and challenge flag5 replacement without additive flag1",DenominatorsAndReplacement);
        yield return("Independent drops keep duplicate records as independent samples",DuplicateRows);
        yield return("Independent drops ignore disabled PVF flag0 placeholder rows",DisabledRowsAreIgnored);
    }

    private static Task DenominatorsAndReplacement()
    {
        var catalog=LocalIndependentDropCatalog.Parse(Source,[Inline,Replacement,External]);
        Check.True(catalog.HasSupportedEntries(700));
        Check.True(!catalog.HasSupportedEntries(701));
        var normal=Run(Definition(900));
        var ordinary=catalog.Roll(normal,402,normal.Definition!.Start.Monsters[0]);
        Check.Equal(2,ordinary.Length);
        Check.True(ordinary.Any(row=>row.Template?.TemplateId==Inline.TemplateId));
        Check.True(ordinary.Any(row=>row.Template?.TemplateId==External.TemplateId));
        var challenge=Run(Definition(901) with {Difficulty=4});
        var hard=catalog.Roll(challenge,402,challenge.Definition!.Start.Monsters[0]);
        Check.Equal(2,hard.Length);
        Check.True(hard.Any(row=>row.Template?.TemplateId==Replacement.TemplateId));
        Check.True(hard.Any(row=>row.Template?.TemplateId==External.TemplateId));
        Check.True(hard.All(row=>row.Template?.TemplateId!=Inline.TemplateId));
        return Task.CompletedTask;
    }

    private static Task DuplicateRows()
    {
        string source="[independent drop]\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"[/independent drop]";
        var catalog=LocalIndependentDropCatalog.Parse(source,[External]);
        var run=Run(Definition(900));
        Check.Equal(2,catalog.Roll(run,402,run.Definition!.Start.Monsters[0]).Length);
        return Task.CompletedTask;
    }

    private static Task DisabledRowsAreIgnored()
    {
        string source="[independent drop]\n"
            // The native PVF keeps disabled placeholders with zero quantities.
            +"0 700 100140510 300000 500000 700000 700000 700000 0 0 0 0 0 0 0 -1 0\n"
            // Unsupported legacy scales are parsed for alignment and omitted.
            +"0 700 0 4000000 4000000 4000000 4000000 4000000 1 1 1 1 1 0 0 -1 1\n[list]\n100140510 1\n[/list]\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"[/independent drop]";
        var catalog=LocalIndependentDropCatalog.Parse(source,[External]);
        var run=Run(Definition(900));
        Check.Equal(3,catalog.RecordCount);
        Check.Equal(1,catalog.SupportedRecordCount);
        Check.Equal(1,catalog.Roll(run,402,run.Definition!.Start.Monsters[0]).Length);
        return Task.CompletedTask;
    }
}
