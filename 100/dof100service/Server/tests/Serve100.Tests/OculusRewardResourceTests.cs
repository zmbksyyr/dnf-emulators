using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OculusRewardResourceTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly uint[] Dungeons=[LocalOculusRewardRules.Normal,LocalOculusRewardRules.Guide,LocalOculusRewardRules.Single];
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-18T00:00:00Z");
    private static readonly (uint Id,int Index)[] Cards=[(10312955,526),(10312957,527),(10312959,528),
        (10312985,530),(10312987,529),(10312989,532),(10312991,531),(10312993,533),(10312995,534)];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus reward resources retain every raw kind weight and canonical identity without choosing a period",Pools);
        yield return("Oculus reward planning preserves weighted boundaries complete gear quality and defers durable UIDs",Planning);
        yield return("Oculus reward graph rejects unsupported unchosen outcomes aliases cycles and random ranges",Rejects);
        yield return("Oculus nine monster cards retain profession storage fresh trade metadata and strict resource identity",MonsterCards);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Oculus PVF prepares every cycle1 pool container recipe card material and complete grant",ActualResources);}

    private static Task Pools()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepared.Length);
        foreach(uint id in Dungeons)
        {
            var source=catalog.Get(id)!;Check.Equal(id,source.DungeonId);Check.Equal(LocalOculusRewardRules.Normal,source.CounterDungeonId);
            Check.Equal((byte)1,source.Limit);Check.Equal(1,source.CycleRaw);Check.Equal(5,source.Rows.Length);
            Check.True(source.Rows.Select(row=>row.Weight).SequenceEqual(new uint[]{2,1,10000,10000,10000}));
            Check.True(source.Rows.Select(row=>row.Pool.Kind).SequenceEqual(new byte[]{0,0,4,1,1}));
            Check.True(source.Rows[3].RawColumns.SequenceEqual(new[]{103,1,4,10000,0,1,1}));
            Check.True(source.Rows[4].RawColumns.SequenceEqual(new[]{104,1,4,10000,0,1,2}));
            Check.Equal(5,source.Containers.Count);Check.Equal(2,source.Templates.Count);
        }
        Check.Equal(3,catalog.Prepared.Select(row=>row.ResourceHash).Distinct().Count());
        Check.True(catalog.Get(100000179) is null);
        return Task.CompletedTask;
    }
    private static Task Planning()
    {
        var catalog=Catalog();var definition=catalog.Get(LocalOculusRewardRules.Normal)!.Definitions[0];
        var values=new Queue<uint>(new uint[]{0,3,777});
        var plan=catalog.Plan(definition,new(0,4),upper=>values.Dequeue(),Now);
        Check.Equal(0,values.Count);Check.Equal(100U,plan.Container);Check.Equal(600U,plan.Items.Single().Template.TemplateId);
        var gear=plan.Items.Single();Check.Equal(778U,gear.Attributes.QualitySeed);Check.Equal((ushort)16,gear.Attributes.Durability);
        Check.Equal(119,gear.Raw119.Length);Check.True(gear.Detail.IsEmpty);LocalOculusRewardRules.Validate(plan);
        var replayValues=new Queue<uint>(new uint[]{0,3,777});
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(definition,new(0,4),_=>replayValues.Dequeue(),Now)));
        Check.Equal(101U,catalog.Plan(definition,new(0,4),upper=>upper-1,Now).Container);
        Check.Equal(102U,catalog.Plan(definition,new(4,4),_=>0,Now).Container);
        Check.Equal(103U,catalog.Plan(definition,new(1,4,1),_=>0,Now).Container);
        Check.Equal(104U,catalog.Plan(definition,new(1,4,2),_=>0,Now).Container);
        Check.True(LocalOculusRewardRules.Grants(plan).All(grant=>grant.PreserveIdentity==Guid.Empty));
        var character=TownRouteCatalogTests.Character(100);var owner=Guid.Parse("76543210-1234-1234-1234-123456789012");
        var account=new LocalAccountSnapshot("oculus",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var proposed=LocalAssetMutations.PlanChange(account,assets,[],LocalOculusRewardRules.Grants(plan),new());
        Check.True(LocalItemRules.All(proposed).All(item=>item.InstanceId==Guid.Empty));
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        string text=Special();
        foreach(string changed in new[]{text.Replace("0 1 1\n","0 1 0\n",StringComparison.Ordinal),
            text.Replace("0 1 1\n","0 2 1\n",StringComparison.Ordinal),
            text.Replace("400000389 100000007","400000389 100002669",StringComparison.Ordinal),
            text.Replace("100 0 4 2 0 1","100 0 4 2 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(special:changed));
        // The bad item need never win: preparation still rejects the whole original graph.
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==600?Source(id) with
            {Text=Source(id).Text+"[random option]\n1\n"}:Source(id)));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==600?throw new InvalidDataException("Missing equipment script"):Source(id)));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==104?Source(id) with
            {Text="[stackable type]\n`[booster]` 0\n[booster info]\n[equipment]\n1 600 1 1\n[/equipment]\n[/booster info]\n"}:Source(id)));
        var catalog=Catalog();var dungeon=catalog.Get(LocalOculusRewardRules.Normal)!.Definitions[0];int calls=0;
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon with {ResourceHash=new string('B',64)},new(0,4),_=>{calls++;return 0;},Now));
        Check.Equal(0,calls);
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon,new(1,4,3),_=>0,Now));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon,new(0,4),upper=>upper,Now));
        return Task.CompletedTask;
    }
    private static Task MonsterCards()
    {
        foreach(var (id,index) in Cards)
        {
            string text=Card(index);var template=LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
            Check.Equal((ushort)233,template.FirstBagSlot);Check.Equal((ushort)288,template.LastBagSlot);
            Check.True(template.PvfGiftItem&&template.AccountAfterFirstTrade);
            var grant=LocalGiftBoxRules.Grant(template,1,Now);Check.True(grant.Raw119.All(value=>value==0));
            foreach(string changed in new[]{text.Replace($"{index}\n[/int data]","999\n[/int data]",StringComparison.Ordinal),
                text.Replace("`[material expert job]` 1","`[material expert job]` 0",StringComparison.Ordinal),
                text.Replace("`[material expert job]` 1","`[waste]` 0",StringComparison.Ordinal),
                text.Replace("1 `[account]`","2 `[account]`",StringComparison.Ordinal),
                text+"[usable period]\n7\n",text+"[daily delete item]\n1\n",
                text+"[weekly delete item]\n0\n",text+"[trade limit max]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,changed,Hash));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10312954,false,Card(526),Hash));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        // Full only: the caller explicitly supplies Program.Root; no fixtures or historical DLL substitute for current PVF.
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var modes=new LocalOculusCatalog(resources);Check.Equal(3,modes.Prepare());
        var catalog=new LocalOculusRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        Check.Equal(21,catalog.Prepare(modes.Modes));var visited=new HashSet<uint>();var evidence=new List<object>();
        foreach(uint id in Dungeons)
        {
            var source=catalog.Get(id)!;bool guide=id==LocalOculusRewardRules.Guide;
            uint[] expected=guide?new uint[]{8100,1000,500,395,5,10000,10000,10000}
                :new uint[]{3000,3000,3000,300,195,500,5,10000,10000,10000};
            Check.True(source.Rows.Select(row=>row.Weight).SequenceEqual(expected));Check.Equal((byte)1,source.Limit);
            Check.Equal(1,source.CycleRaw);Check.Equal(LocalOculusRewardRules.Normal,source.CounterDungeonId);
            var definition=modes.Modes.Single(mode=>mode.Dungeon.Id==id).Dungeon;
            foreach(var row in source.Rows)
            {
                uint topTicket=checked((uint)source.Rows.Where(candidate=>candidate.Pool==row.Pool&&candidate.Index<row.Index)
                    .Sum(candidate=>(long)candidate.Weight));
                var groups=source.Containers[row.Container].Groups;
                for(int groupIndex=0;groupIndex<groups.Length;groupIndex++)
                    for(int choiceIndex=0;choiceIndex<groups[groupIndex].Choices.Length;choiceIndex++)
                    {
                        uint innerTicket=checked((uint)groups[groupIndex].Choices.Take(choiceIndex).Sum(choice=>(long)choice.Weight));
                        int call=0;
                        uint Draw(uint upper)
                        {
                            int at=call++;return at==0?topTicket:at==groupIndex+1?innerTicket:0;
                        }
                        var plan=catalog.Plan(definition,row.Pool,Draw,Now);Check.Equal(row.Index,plan.SelectedRow);
                        LocalOculusRewardRules.Validate(plan);Check.Equal(row.Container,plan.Container);
                        foreach(var item in plan.Items)
                        {
                            visited.Add(item.Template.TemplateId);Check.Equal(119,item.Raw119.Length);
                            Check.True(LocalOculusRewardRules.Grants(plan).All(grant=>grant.PreserveIdentity==Guid.Empty));
                            if(Cards.Any(card=>card.Id==item.Template.TemplateId))
                            {
                                Check.Equal((ushort)233,item.Template.FirstBagSlot);Check.Equal((ushort)288,item.Template.LastBagSlot);
                                Check.True(item.Template.PvfGiftItem&&item.Template.AccountAfterFirstTrade&&item.Raw119.All(value=>value==0));
                            }
                        }
                    }
            }
            evidence.Add(new{source.DungeonId,source.CounterDungeonId,source.Limit,source.CycleRaw,source.ResourceHash,
                Rows=source.Rows,Containers=source.Containers.Values,TemplateIds=source.Templates.Keys.Order().ToArray(),ClientUI="NOT_OBSERVED"});
        }
        Check.Equal(21,visited.Count);Check.True(Cards.All(card=>visited.Contains(card.Id)));
        Check.True(Enumerable.Range(10313442,8).All(id=>visited.Contains((uint)id)));
        Check.True(new uint[]{10313058,10313061,490023245,490023246}.All(visited.Contains));
        Check.Equal(21,catalog.Prepare(modes.Modes));
        File.WriteAllText(Path.Combine(Program.Work,"oculus-reward-resource-evidence.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }

    private static LocalOculusRewardCatalog Catalog(string? special=null,Func<uint,LocalOculusRewardCatalog.Source>? read=null)
        =>LocalOculusRewardCatalog.Parse(special??Special(),Definitions(),read??Source);
    private static LocalDungeonDefinition[] Definitions()=>Dungeons.Select(id=>new LocalDungeonDefinition(id,100,0,0,0,new(0,0,1,[]))
        {Difficulty=4,SelectableDifficulties=[4],ResourceHash=Hash,UsesOrdinaryRewards=false,DisableClearReward=true}).ToArray();
    private static string Special()=>"[dungeon special reward add]\n"+string.Concat(Dungeons.Select(id=>$"[dungeon]\n{id} 0 1 1\n"
        +"100 0 4 2 0 1 101 0 4 1 1 1 102 4 4 10000 0 1 103 1 4 10000 0 1 1 104 1 4 10000 0 1 2\n[/dungeon]\n"))
        +"[/dungeon special reward add]\n[dungeon special reward count share]\n400000389 100000007 100002669 100000007\n[/dungeon special reward count share]\n";
    private static LocalOculusRewardCatalog.Source Source(uint id)=>id switch
    {
        >=100 and <=104=>new(false,$"stackable/synthetic-{id}.stk","[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 "
            +(id==100?"500 3 2 600 1 1":"500 1 3")+"\n[/etc]\n[/booster info]\n",Hash),
        500=>new(false,"stackable/material.stk","[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[material]` 0\n",Hash),
        600=>new(true,"equipment/coat.equ","[minimum level]\n100\n[usable job]\n`[all]`\n[/usable job]\n[equipment type]\n`[coat]`\n[durability]\n16\n",Hash),
        _=>throw new InvalidDataException("Unknown synthetic Oculus dependency "+id)
    };
    private static string Card(int index)=>$"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +$"[stackable type]\n`[material expert job]` 1\n[sub type]\n1\n[int data]\n{index}\n[/int data]\n"
        +"[item category]\n`monster card`\n[/item category]\n[trade limit]\n1 `[account]`\n";
}
