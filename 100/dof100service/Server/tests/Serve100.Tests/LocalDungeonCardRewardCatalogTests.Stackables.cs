using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    private static Task FreeStackableSelection()
    {
        LocalDungeonDropCandidate Row(uint id,uint weight,bool recipe=false)=>new(id,5,1,0,weight,CommonHash,
            new(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,CommonHash),false){Recipe=recipe};
        var material=Row(222,2);var recipe=Row(223,6,true);var unsupported=Row(224,16) with {Template=null};
        LocalDungeonCardRewardCatalog Source(string types,params LocalDungeonDropCandidate[] rows)
            =>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("0 10000 0 0",types,StringComparison.Ordinal),CommonHash,ClearHash,rows.ToImmutableArray());
        var first=Source("10000 0 0 0",material,recipe,unsupported,EquipmentRow());
        var third=Source("0 0 10000 0",material,recipe,EquipmentRow());
        int materials=0,recipes=0,empty=0;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var plan=first.Plan(run,12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            Check.True(plan.Artifact is null);Check.True(plan.Gold>0);
            if(plan.Items.IsDefaultOrEmpty)empty++;
            else
            {
                var item=plan.Items.Single();Check.Equal(1U,item.Count);Check.Equal(1U,item.StackCount!.Value);
                Check.Equal(0U,item.Attributes.QualitySeed);Check.Equal((ushort)0,item.Attributes.Durability);
                Check.Equal(119,item.Raw119.Length);Check.True(item.Detail.IsEmpty);
                if(item.Template.TemplateId==222)materials++;else {Check.Equal(223U,item.Template.TemplateId);recipes++;}
            }
            var only=third.Plan(run,12);LocalDungeonSettlementRules.ValidateFreePlan(only);
            Check.Equal(223U,only.Items.Single().Template.TemplateId);Check.Equal(1U,only.Items.Single().Count);
            Check.Equal(JsonSerializer.Serialize(only),JsonSerializer.Serialize(third.Plan(run,12)));
        }
        Check.True(materials>0&&recipes>materials&&empty>recipes);
        Check.Equal(1,first.EquipmentCandidateCount);Check.Equal(3,first.StackableCandidateCount);
        var ready=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        Check.True(Source("0 0 10000 0",material).Plan(ready,12).Items.IsDefaultOrEmpty);
        Check.True(Source("0 0 10000 0",recipe with {Grade=8}).Plan(ready,12).Items.IsDefaultOrEmpty);
        Check.True(Source("0 0 10000 0",recipe with {CreationWeight=0}).Plan(ready,12).Items.IsDefaultOrEmpty);
        Check.True(Source("10000 0 0 0",material).Hash!=Source("10000 0 0 0",material with {Recipe=true}).Hash);
        var luck=new CardLuckPolicy();var low=LuckCharacter(0);var high=LuckCharacter(99999);
        var rarityRows=Enumerable.Range(0,3).Select(r=>recipe with {Id=(uint)(223+r),Rarity=r,Template=recipe.Template! with {TemplateId=(uint)(223+r)}}).ToImmutableArray();
        var rarity=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("0 10000 0 0","0 0 10000 0",StringComparison.Ordinal)
            .Replace("1000000 1000000 1000000 1000000","500000 900000 1000000 1000000",StringComparison.Ordinal),CommonHash,ClearHash,rarityRows);
        for(uint seed=0;seed<64;seed++)
        {
            var run=ready with {Seed=seed};var a=rarity.Plan(run,12,0,low,luck);var b=rarity.Plan(run,12,0,high,luck);
            Check.Equal(JsonSerializer.Serialize(a with {Luck=null}),JsonSerializer.Serialize(b with {Luck=null}));
            Check.True(b.Luck!.Items.IsEmpty);
        }
        return Task.CompletedTask;
    }
}
