using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    internal static LocalDungeonCardRewardCatalog ZeroGoldCatalog(bool items)
        =>LocalDungeonCardRewardCatalog.ParseNative(Common.Replace("1 40 0 5 200 13 200 400 0","1 0 0 5 0 13 200 0 0",StringComparison.Ordinal),
            EquipmentClear.Replace("1 7 3","1 7 10",StringComparison.Ordinal),CommonHash,ClearHash,items?[EquipmentRow()]:[]);

    private static Task ZeroGoldResults()
    {
        var run=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        string party="\n[party member drop bonusrate]\n[dungeon type]\n-1 0 1 1 1\n[/dungeon type]\n[/party member drop bonusrate]";
        foreach(var (common,clear) in new[]{(Common.Replace("5 200 13","5 0 13",StringComparison.Ordinal),EquipmentClear),
            (Common,EquipmentClear.Replace("1.02 1.3 1.4 1.6 2","0 1.3 1.4 1.6 2",StringComparison.Ordinal)),
            (Common,EquipmentClear+party),
            (Common,EquipmentClear.Replace("1.02 1.3 1.4 1.6 2","0.01 1.3 1.4 1.6 2",StringComparison.Ordinal))})
        {
            var catalog=LocalDungeonCardRewardCatalog.ParseNative(common,clear,CommonHash,ClearHash,[EquipmentRow()]);
            var plan=catalog.Plan(run,12);Check.Equal(0U,plan.Gold);Check.Equal(10U,plan.Items.Single().Template.TemplateId);
            Check.Equal(LocalDungeonSettlementRules.ZeroGoldFreePolicy,plan.Policy);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            Check.True(plan.ResourceHash!=catalog.Hash);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(plan with {Policy="SyntheticFreeGold/v1"}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(plan with {Gold=1}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(plan with {Items=[null!]}));
        }
        var empty=ZeroGoldCatalog(false).Plan(run,12);Check.True(empty.Items.IsDefaultOrEmpty);Check.Equal(0U,empty.Gold);
        LocalDungeonSettlementRules.ValidateFreePlan(empty);
        var negative=EquipmentClear.Replace("1.02 1.3 1.4 1.6 2","-1 1.3 1.4 1.6 2",StringComparison.Ordinal);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,negative,CommonHash,ClearHash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear+party.Replace("-1 0 1 1 1","-1 -1 1 1 1",StringComparison.Ordinal),CommonHash,ClearHash));
        // Existing synthetic/legacy policies retain their original validation.
        Check.Throws<InvalidDataException>(()=>Catalog(Common.Replace("5 200 13","5 0 13",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(clear:Clear.Replace("1.02","0",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
}
