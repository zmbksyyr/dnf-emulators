using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    private static LocalItemTemplate SpecificMaterial(uint id=222)=>new(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,CommonHash);
    private static LocalDungeonSpecificCardSource Specific(string text,IEnumerable<LocalItemTemplate> templates,uint id=3,string? hash=null)
        =>LocalDungeonSpecificCardSource.Parse([(id,text,hash??CommonHash)],templates);

    private static Task SpecificItemSource()
    {
        var equipment=EquipmentRow(11).Template!;var material=SpecificMaterial();
        var source=Specific("[item]\n11 20 -2 30 222 50\n[/item]",[equipment,material]);
        Check.Equal(1,source.DungeonCount);
        for(uint roll=0;roll<100;roll++)
        {
            uint? expected=roll<20?11u:roll<50?null:222u;
            Check.Equal(expected,source.Select(3,roll)?.TemplateId);
        }
        Check.True(source.Select(4,0) is null);Check.Throws<InvalidDataException>(()=>source.Select(3,100));
        // Item0 is ignored; zero-weight duplicate map keys keep the first
        // value; missing templates and an uncovered domain are not rerolled.
        var sparse=Specific("[item]\n0 99 11 20 222 0 999 20\n[/item]",[equipment]);
        Check.Equal(11U,sparse.Select(3,19)!.TemplateId);
        foreach(uint roll in new uint[]{20,39,40,99})Check.True(sparse.Select(3,roll) is null);
        var excess=Specific("[item]\n11 150 222 50\n[/item]",[equipment]);
        Check.Equal(11U,excess.Select(3,99)!.TemplateId);
        Check.Equal(0,Specific("[clear reward item]\n11 100\n[/clear reward item]",[]).DungeonCount);
        foreach(string bad in new[]{"[item]\n11", "[item]\n11 -1", "[item]\n-3 10", "[item]\n11 20\n[/item]\n[item]\n11 80\n[/item]"})
            Check.Throws<InvalidDataException>(()=>Specific(bad,[]));
        Check.Throws<InvalidDataException>(()=>Specific("[item]\n11 100",[equipment],hash:"bad"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecificCardSource.Parse([(3U,"[item]\n11 100",CommonHash),(3U,"[item]\n11 100",CommonHash)],[equipment]));
        Check.True(source.Hash!=Specific("[item]\n11 21 -2 29 222 50\n[/item]",[equipment,material]).Hash);
        Check.True(source.Hash!=Specific("[item]\n11 20 -2 30 222 50\n[/item]",[equipment]).Hash);
        return Task.CompletedTask;
    }

    private static Task DropKindSelection()
    {
        var run=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var specific=Specific("[item]\n222 100\n[/item]",[SpecificMaterial()]);
        LocalDungeonCardRewardCatalog With(string kind,LocalDungeonSpecificCardSource? source)
            =>LocalDungeonCardRewardCatalog.ParseNative(Common,
                EquipmentClear.Replace("[drop kind prob]\n10000 0","[drop kind prob]\n"+kind,StringComparison.Ordinal),
                CommonHash,ClearHash,[EquipmentRow()],specificItems:source);
        foreach(string kind in new[]{"0 10000","0 0","0 2500"})
        {
            var catalog=With(kind,specific);var plan=catalog.Plan(run,12);var item=plan.Items.Single();
            Check.Equal(222U,item.Template.TemplateId);Check.Equal(1U,item.StackCount!.Value);
            Check.Equal(0U,item.Attributes.QualitySeed);Check.True(plan.Gold>0);
            LocalDungeonSettlementRules.ValidateFreePlan(plan);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.Equal(10U,With("10000 9999",specific).Plan(run,12).Items.Single().Template.TemplateId);
        Check.True(With("0 10000",null).Plan(run,12).Items.IsDefaultOrEmpty);
        var unavailable=Specific("[item]\n999 100\n[/item]",[]);
        Check.True(With("0 10000",unavailable).Plan(run,12).Items.IsDefaultOrEmpty);
        var partial=With("2500 1",specific);var counts=new Dictionary<uint,int>();
        for(uint seed=0;seed<256;seed++)
        {
            var plan=partial.Plan(run with {Seed=seed},12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            uint item=plan.Items.Single().Template.TemplateId;Check.True(item is 10 or 222);
            counts[item]=counts.GetValueOrDefault(item)+1;
        }
        Check.True(counts[10] is >25 and <110&&counts[222]>140,"The second kind value must not normalize or remove the specific branch");
        var equipSource=Specific("[item]\n11 100\n[/item]",[EquipmentRow(11).Template!]);
        var damaged=LocalDungeonCardRewardCatalog.ParseNative(Common,
            EquipmentClear.Replace("[drop kind prob]\n10000 0","[drop kind prob]\n0 10000",StringComparison.Ordinal),
            CommonHash,ClearHash,[],equipmentGeneration:LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n50",CommonHash),specificItems:equipSource);
        var values=new HashSet<ushort>();
        for(uint seed=0;seed<32;seed++)
        {
            var plan=damaged.Plan(run with {Seed=seed},12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            var item=plan.Items.Single();Check.Equal(11U,item.Template.TemplateId);values.Add(item.Attributes.Durability);
            Check.True(item.Attributes.Durability is >=23 and <=45);Check.Equal((byte)0,item.Attributes.Reinforcement);
            Check.True(!item.Attributes.InitialAmplification);
        }
        Check.True(values.Count>2);
        return Task.CompletedTask;
    }
}
