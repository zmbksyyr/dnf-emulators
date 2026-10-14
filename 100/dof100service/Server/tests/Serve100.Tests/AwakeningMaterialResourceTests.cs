using System.Text;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class AwakeningMaterialResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Awakening seals preserve exact world-drop keys without inventing a probability",Rows);
        yield return("Approved seal drops are stable ten percent and reject excluded actor sources",Roll);
        yield return("Awakening seal templates admit only the pinned subtype ten material cores",Templates);
    }
    private static Task Templates()
    {
        const string source="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 10\n[item group name]\n`cloth stuff`\n";
        foreach(uint id in LocalAwakeningMaterialDropCatalog.PrepareIds)
        {
            var template=LocalPvfItemTemplates.Parse(id,false,source,new('A',64));
            Check.True(LocalAwakeningMaterialDropRules.IsSealReward(new(0,template)));
            foreach(string invalid in new[]{source.Replace("cloth stuff","cube stuff",StringComparison.Ordinal),
                source.Replace("[free]","[account]",StringComparison.Ordinal),source.Replace("[material]` 10","[material]` 0",StringComparison.Ordinal),
                source.Replace("[all]","[swordman]",StringComparison.Ordinal),source.Replace("[minimum level]\n1","[minimum level]\n2",StringComparison.Ordinal)})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new('A',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3053,false,source,new('A',64)));
        return Task.CompletedTask;
    }
    private static string Source()
    {
        var text=new StringBuilder("[world drop]\n");
        for(int level=1;level<=200;level++)
        {
            text.Append(level).Append(" 0 ");
            text.Append(level<31?"3176 0 ":level<=40?"3051 1000 ":"3052 1000 ");
            for(int pair=1;pair<111;pair++)text.Append("0 0 ");
            text.Append("-1\n");
        }
        text.Append("[/world drop]\n");return text.ToString();
    }
    private static Task Rows()
    {
        string source=Source();
        var parsed=LocalAwakeningMaterialDropCatalog.Parse(source);
        Check.Equal(70,parsed.Rows.Length);Check.Equal((byte)31,parsed.Rows[0].LevelKey);
        Check.Equal(3051U,parsed.Rows[9].Item);Check.Equal(3052U,parsed.Rows[10].Item);
        Check.Equal((byte)100,parsed.Rows[^1].LevelKey);Check.Equal(1000U,parsed.Rows[^1].RawValue);
        Check.Equal(224,parsed.Rows[0].Columns.Length);
        foreach(string bad in new[]{source.Replace("31 0 3051","31 1 3051",StringComparison.Ordinal),
            source.Replace("3051 1000","3051 1001",StringComparison.Ordinal),source.Replace("-1\n","-2\n",StringComparison.Ordinal),
            source.Replace("41 0 3052","41 0 3051",StringComparison.Ordinal),source+"trailing"})
            Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.Parse(bad));
        return Task.CompletedTask;
    }
    private static Task Roll()
    {
        LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
        var templates=new[]{Template(3051),Template(3052)};
        var monster=new LocalDungeonMonster(12345,31,0);var room=new LocalDungeonRoom(0,0,77,[monster]);
        var definition=new LocalDungeonDefinition(99,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),UsesOrdinaryRewards=false};
        LocalDungeonState Run(LocalDungeonDefinition d)=>new(Guid.Parse("00000000-0000-0000-0000-000000000001"),1,1,
            LocalDungeonPhase.Ready,1,[],d){RunId=Guid.Parse("00000000-0000-0000-0000-000000000002"),Room=d.Start};
        var catalog=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[definition]);
        int hits=0;var run=Run(definition);
        for(uint seed=0;seed<1000;seed++)
        {
            var current=run with {Seed=seed};var rewards=catalog.Roll(current,402,monster);
            Check.True(rewards.SequenceEqual(catalog.Roll(current,402,monster)));
            if(rewards.IsEmpty)continue;
            hits++;Check.Equal(1,rewards.Length);Check.True(LocalAwakeningMaterialDropRules.IsSealReward(rewards[0]));
            Check.Equal(3051U,rewards[0].Template!.TemplateId);
        }
        Check.True(hits is >60 and <140,"Deterministic 1000-source sample must retain the approved ten-percent policy");
        foreach(byte level in new byte[]{30,31,40,41,100,101})
            Check.Equal(level is >=31 and <=40?3051U:level is >=41 and <=100?3052U:0U,LocalAwakeningMaterialDropRules.ItemForLevel(level));
        foreach(var excluded in new[]{monster with {AiScriptIndex=0},monster with {Dummy=true},monster with {BlocksRoom=false},monster with {Level=30},monster with {Level=101}})
        {
            var otherRoom=room with {Monsters=[excluded]};var other=definition with {Start=otherRoom,Rooms=[otherRoom]};
            var denied=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[other]);
            Check.True(denied.Roll(Run(other),402,excluded).IsEmpty);
        }
        foreach(var excluded in new[]{definition with {DisableDrops=true},definition with {Tournament=new(77,75,[],3329)}})
        {
            var denied=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[excluded]);
            Check.True(denied.Roll(Run(excluded),402,monster).IsEmpty);
        }
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,403,monster));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=definition with {ResourceHash=new('C',64)}},402,monster));
        Check.True(!LocalAwakeningMaterialDropRules.IsSealReward(new(0,Template(3051) with {FirstBagSlot=65})));
        Check.Equal(new string('A',64),LocalAwakeningMaterialDropRules.CombineHash(new('A',64),""));
        Check.True(LocalAwakeningMaterialDropRules.CombineHash(new('A',64),catalog.Hash)!=LocalAwakeningMaterialDropRules.CombineHash("",catalog.Hash));
        return Task.CompletedTask;
    }
    internal static void ActualResources(PvfResourceProvider provider)
    {
        var items=new LocalPvfItemTemplates(provider);
        items.Prepare(LocalAwakeningMaterialDropCatalog.PrepareIds);
        foreach(uint id in LocalAwakeningMaterialDropCatalog.PrepareIds)
        {
            var template=items.Get(id)??throw new InvalidDataException("Actual awakening seal template is unsupported: "+id);
            Check.True(LocalAwakeningMaterialDropRules.IsSealReward(new(0,template)));
        }
        var parsed=LocalAwakeningMaterialDropCatalog.Parse(provider.ReadText("etc/worlddrop.etc",1024*1024));
        Check.Equal(10,parsed.Rows.Count(row=>row.Item==3051));
        Check.Equal(60,parsed.Rows.Count(row=>row.Item==3052));
        Check.True(parsed.Rows.All(row=>row.RawValue==1000));
    }
    internal static ImmutableArray<(uint Dungeon,uint Map,byte Level,uint Material)> ActualReachableDefinitions(LocalDungeonCatalog catalog)
    {
        var representatives=ImmutableArray.CreateBuilder<(uint Dungeon,uint Map,byte Level,uint Material)>(2);
        var definitions=catalog.PreparedDefinitions();
        foreach(uint material in new uint[]{3051,3052})
        {
            var candidates=definitions.SelectMany(definition=>definition.Rooms.SelectMany(room=>room.Monsters.Select(monster=>
                (Definition:definition,Room:room,Monster:monster))))
                .Where(row=>LocalAwakeningMaterialDropRules.ItemForLevel(row.Monster.Level)==material
                    &&LocalAwakeningMaterialDropRules.Eligible(LocalDungeonState.Empty with {Definition=row.Definition,Room=row.Room},row.Monster))
                .OrderBy(row=>row.Monster.Level).ThenBy(row=>row.Definition.Id).ThenBy(row=>row.Room.MapId).ToArray();
            Check.True(candidates.Length!=0,"Prepared playable definitions lack an eligible seal source: "+material);
            var first=candidates[0];
            representatives.Add((first.Definition.Id,first.Room.MapId,first.Monster.Level,material));
            Console.WriteLine($"Awakening seal source: material={material}, dungeon={first.Definition.Id}, maze={first.Definition.MazeIndex}, map={first.Room.MapId}, monster={first.Monster.Code}, level={first.Monster.Level}");
        }
        return representatives.MoveToImmutable();
    }
}
