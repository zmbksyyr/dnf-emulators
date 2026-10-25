using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private static readonly LocalDungeonDefinition SpecificDefinition=Definition();
    private static LocalItemTemplate SpecificMaterial()=>new(222,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,CommonHash);
    private static LocalDungeonSpecificCardSource SpecificSource(string items,IEnumerable<LocalItemTemplate> templates,uint dungeon=3)
        =>LocalDungeonSpecificCardSource.Parse([(dungeon,"[item]\n"+items+"\n[/item]",CommonHash)],templates);
    private static LocalDungeonPaidCardRewardCatalog SpecificCatalog(string kinds,LocalDungeonSpecificCardSource? source,
        string? clear=null,LocalDungeonEquipmentGenerationParameters? generation=null)
        =>LocalDungeonPaidCardRewardCatalog.ParseNative(Common,"[drop kind prob]\n"+kinds+"\n[/drop kind prob]\n"+(clear??Clear),
            CommonHash,ClearHash,[Candidate()],[SpecificDefinition],specificItems:source,equipmentGeneration:generation);

    private static Task SpecificKind()
    {
        var run=Run(SpecificDefinition);var source=SpecificSource("222 100",[SpecificMaterial()]);
        string blockedRandom=Clear.Replace("`default` 1 200 10000 0","`default` 1 200 0 100",StringComparison.Ordinal)
            .Replace("[gold card create rate]\n1","[gold card create rate]\n0",StringComparison.Ordinal)
            .Replace("0 10000 0 0","10000 0 0 0",StringComparison.Ordinal);
        foreach(string kinds in new[]{"0 10000","0 0","0 2500"})
        {
            var catalog=SpecificCatalog(kinds,source,blockedRandom);var plan=catalog.Plan(run,12);
            Check.Equal(LocalDungeonSettlementRules.SpecificPaidPolicy,plan.Policy);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);
            Check.True(!plan.Surprise&&plan.UnavailableReason is null);var item=plan.Items.Single();
            Check.Equal(222U,item.Template.TemplateId);Check.Equal(1U,item.StackCount!.Value);
            Check.Equal(0U,item.Attributes.QualitySeed);Check.Equal((ushort)0,item.Attributes.Durability);
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.Equal(10U,SpecificCatalog("10000 9999",source).Plan(run,12).Items.Single().Template.TemplateId);
        foreach(var missing in new LocalDungeonSpecificCardSource?[]{null,SpecificSource("999 100",[]),SpecificSource("222 100",[SpecificMaterial()],4)})
        {
            var plan=SpecificCatalog("0 10000",missing).Plan(run,12);
            Check.Equal("paid-card-specific-unavailable",plan.UnavailableReason!);Check.Equal(0U,plan.Cost);Check.True(plan.Items.IsEmpty);
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
        }
        var mixed=SpecificCatalog("2500 1",source);var counts=new Dictionary<uint,int>();
        var sparse=SpecificCatalog("0 10000",SpecificSource("222 20 -2 30 999 25",[SpecificMaterial()]));int available=0,empty=0;
        for(uint seed=0;seed<256;seed++)
        {
            var plan=mixed.Plan(run with {Seed=seed},12);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            uint id=plan.Items.Single().Template.TemplateId;Check.True(id is 10 or 222);counts[id]=counts.GetValueOrDefault(id)+1;
            var partial=sparse.Plan(run with {Seed=seed},12);LocalDungeonSettlementRules.ValidatePaidPlan(partial);
            if(partial.UnavailableReason is null){available++;Check.Equal(222U,partial.Items.Single().Template.TemplateId);}
            else {empty++;Check.Equal(0U,partial.Cost);Check.True(partial.Items.IsEmpty);}
        }
        Check.True(counts[10] is >25 and <110&&counts[222]>140,"Kind threshold must retain its fixed10000 domain");
        Check.True(available is >15 and <90&&empty>160,"Uncovered, empty and unavailable source weights must not reroll");
        foreach(string kinds in new[]{"","1","1 2 3","-1 0","0 -1","4294967296 0"})
            Check.Throws<InvalidDataException>(()=>SpecificCatalog(kinds,source));
        return Task.CompletedTask;
    }

    private static Task SpecificQualification()
    {
        var equipment=Candidate(11).Template!;var source=SpecificSource("11 100",[equipment]);
        var damaged=SpecificCatalog("0 10000",source,generation:LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n50",CommonHash));
        var run=Run(SpecificDefinition);var values=new HashSet<ushort>();
        for(uint seed=0;seed<32;seed++)
        {
            var plan=damaged.Plan(run with {Seed=seed},12);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            var item=plan.Items.Single();Check.Equal(11U,item.Template.TemplateId);Check.True(item.StackCount is null);
            Check.True(item.Attributes.QualitySeed is >0 and <999999999);Check.True(item.Attributes.Durability is >=23 and <=45);
            Check.Equal((byte)0,item.Attributes.Reinforcement);Check.True(!item.Attributes.InitialAmplification);values.Add(item.Attributes.Durability);
        }
        Check.True(values.Count>2);
        var material=SpecificCatalog("0 10000",SpecificSource("222 100",[SpecificMaterial()])).Plan(run,12);
        foreach(var invalid in new[]{material with {Policy=LocalDungeonPaidCardRewardCatalog.Policy},material with {Gold=1},material with {Surprise=true},
            material with {Items=material.Items.Add(material.Items.Single())},
            material with {Items=[material.Items.Single() with {StackCount=2}]},
            material with {Items=[material.Items.Single() with {StackCount=null}]},
            material with {Items=[material.Items.Single() with {Attributes=new(1,0)}]}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(invalid));
        var original=SpecificCatalog("0 10000",source);
        Check.True(original.Hash!=SpecificCatalog("0 10000",SpecificSource("11 99",[equipment])).Hash);
        Check.True(original.Hash!=SpecificCatalog("0 10000",SpecificSource("11 100",[])).Hash);
        Check.Throws<InvalidDataException>(()=>original.Plan(run with {Definition=run.Definition! with {ResourceHash=ClearHash}},12));
        Check.Throws<InvalidDataException>(()=>original.Plan(run with {DungeonCleared=false},12));
        return Task.CompletedTask;
    }
}
