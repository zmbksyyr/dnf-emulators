using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task FreeCardBlankStackValidation()
    {
        var template=new LocalItemTemplate(10313060,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64));
        var reward=new LocalDungeonCardRewardPlan("PVFFreeCard/v2",new string('B',64),1,
            [new(template,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]){StackCount=2}]);
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(
            reward with {Items=[reward.Items[0] with {StackCount=101}]}));
        return Task.CompletedTask;
    }
}
