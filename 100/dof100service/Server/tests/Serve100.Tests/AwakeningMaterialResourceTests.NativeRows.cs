using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class AwakeningMaterialResourceTests
{
    private static Task NativeWorldRows()
    {
        const string source="[world drop]\n31 77 3051 100000 -1\n41 -3 3051 50000 0 50000 -1\n199 9 3052 100000 -1\n200 0 3051 100000 -1\n[/world drop]";
        var world=LocalAwakeningMaterialDropCatalog.Parse(source);
        var empty=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(""));
        Check.Equal(200,world.AllRows.Length);Check.Equal(4,world.Rows.Length);
        Check.Equal(4,world.AllRows[30].Columns.Length);Check.Equal(100000U,world.AllRows[30].RawValue);
        Check.Equal(77U,world.AllRows[30].Columns[1]);Check.Equal(unchecked((uint)-3),world.AllRows[40].Columns[1]);
        Check.Equal(3051U,world.AllRows[40].Item);Check.Equal(2,world.AllRows[31].Columns.Length);
        int hits=0,misses=0;
        for(uint seed=0;seed<128;seed++)
        {
            Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,empty,1,31,0,seed).SequenceEqual(new uint[]{3051}));
            Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,empty,1,32,0,seed).IsEmpty);
            Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,empty,1,199,0,seed).SequenceEqual(new uint[]{3052}));
            Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,empty,1,200,0,seed).IsEmpty);
            var roll=LocalAwakeningMaterialDropCatalog.Sample(world,empty,1,41,0,seed);
            if(roll.IsEmpty)misses++;else {hits++;Check.True(roll.SequenceEqual(new uint[]{3051}));}
        }
        Check.True(hits is >35 and <95&&misses>35,"Empty-item weight must retain half of the fixed source pool");
        var repeated=LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 3051 25000 3051 25000 3052 50000 -1\n[/world drop]");
        Check.Equal(3,repeated.Rows.Length);Check.Equal(8,repeated.AllRows[30].Columns.Length);
        Check.True(repeated.Rows.Select(row=>row.RawValue).SequenceEqual(new uint[]{25000,25000,50000}));
        Check.True(LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n[/world drop]").AllRows.All(row=>row.Columns.Length==2));
        var independent=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(
            "0 999 3051 0 0 0 0 0 1 1 1 1 1 0 0 -1 2\n[list]\n0 7 0\n[/list]\n"+Direct(3051,"0 500000 0 0 1000000")));
        Check.Equal(2,independent.RecordCount);Check.Equal(1,independent.Seals.Length);
        Check.Equal(500000,independent.Seals.Single().Probabilities[1]);
        Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,independent,56107,200,0,1).IsEmpty);
        Check.True(LocalAwakeningMaterialDropCatalog.Sample(world,independent,56107,200,4,1).SequenceEqual(new uint[]{3051}));
        return Task.CompletedTask;
    }

    private static Task NativeWorldMalformed()
    {
        foreach(string body in new[]{"0 0 -1","201 0 -1","31 0 -1 31 0 -1","31 0 3051","31 0 3051 -1",
            "31 0 3051 -2 -1","31 0 3051 1","31 0 3051 2147483647 3052 1 -1","31 x -1"})
            Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n"+body+"\n[/world drop]"));
        string pairs=string.Join(' ',Enumerable.Repeat("0 0",256));
        Check.Equal(514,LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 "+pairs+" -1\n[/world drop]").AllRows[30].Columns.Length);
        Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 "+pairs+" 0 0 -1\n[/world drop]"));
        return Task.CompletedTask;
    }
}
