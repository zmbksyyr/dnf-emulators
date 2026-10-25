using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    private static Task InitialDurability()
    {
        LocalDungeonCardRewardCatalog With(string ratio)=>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear,CommonHash,ClearHash,[EquipmentRow()],
            equipmentGeneration:LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n"+ratio,CommonHash));
        var half=With("50");var full=With("100");
        Check.True(half.Hash!=full.Hash&&full.Hash!=EquipmentCatalog(EquipmentRow()).Hash);
        var values=new HashSet<ushort>();
        for(uint seed=0;seed<48;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var plan=half.Plan(run,12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            var item=plan.Items.Single();Check.True(item.Attributes.Durability is >=23 and <=45);values.Add(item.Attributes.Durability);
            Check.Equal((byte)0,item.Attributes.Reinforcement);Check.True(!item.Attributes.InitialAmplification);
            Check.Equal((ushort)45,full.Plan(run,12).Items.Single().Attributes.Durability);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(half.Plan(run,12)));
            var restored=JsonSerializer.Deserialize<LocalDungeonCardRewardPlan>(JsonSerializer.Serialize(plan))!;
            Check.Equal(item.Attributes,restored.Items.Single().Attributes);
        }
        Check.True(values.Count>2&&values.Any(value=>value<45));
        return Task.CompletedTask;
    }
}

internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private static Task InitialDurability()
    {
        var definition=Definition();
        LocalDungeonPaidCardRewardCatalog With(string ratio)=>LocalDungeonPaidCardRewardCatalog.Parse(Common,Clear,CommonHash,ClearHash,[Candidate()],[definition],
            LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n"+ratio,CommonHash));
        var half=With("50");var full=With("100");
        Check.True(half.Hash!=full.Hash&&full.Hash!=Catalog(definition,[Candidate()]).Hash);
        var values=new HashSet<ushort>();
        for(uint seed=0;seed<48;seed++)
        {
            var run=Run(definition,seed:seed);var plan=half.Plan(run,12);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            var item=plan.Items.Single();Check.True(item.Attributes.Durability is >=23 and <=45);values.Add(item.Attributes.Durability);
            Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);
            Check.Equal((byte)0,item.Attributes.Reinforcement);Check.True(!item.Attributes.InitialAmplification);
            Check.Equal((ushort)45,full.Plan(run,12).Items.Single().Attributes.Durability);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(half.Plan(run,12)));
            var restored=JsonSerializer.Deserialize<LocalDungeonPaidCardRewardPlan>(JsonSerializer.Serialize(plan))!;
            Check.Equal(item.Attributes,restored.Items.Single().Attributes);
        }
        Check.True(values.Count>2&&values.Any(value=>value<45));
        return Task.CompletedTask;
    }
}
