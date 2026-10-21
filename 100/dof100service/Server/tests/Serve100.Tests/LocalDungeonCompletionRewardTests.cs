using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalDungeonCompletionRewardTests
{
    private const uint Item=LocalDungeonCompletionRewardRules.TimeGuideStone;
    private static readonly LocalItemTemplate Template=new(Item,LocalItemKind.Stackable,121,176,ushort.MaxValue,28,0,1,ushort.MaxValue,
        new string('A',64));

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon completion time-guide reward is fixed-clear, split at five and separate from daily cards",FixedSplit);
        yield return("Dungeon completion actual grants accept every split stack and reject an altered total",GrantIdentity);
    }

    private static LocalDungeonCompletionRewardPlan Plan(uint total)
    {
        var rows=ImmutableArray.CreateBuilder<LocalDungeonCompletionItemReward>();
        for(uint left=total;left>0;)
        {
            uint count=Math.Min(LocalDungeonCompletionRewardRules.MaximumStack,left);
            rows.Add(new(Template,count,new(0,0),new byte[119].ToImmutableArray(),[]));left-=count;
        }
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,new string('B',64),100000002,0,1,total,rows.ToImmutable());
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private static Task FixedSplit()
    {
        var low=Plan(23);var high=Plan(28);
        Check.Equal(5,low.Items.Length);Check.Equal(6,high.Items.Length);
        Check.True(low.Items.All(item=>item.Count<=5));Check.True(high.Items.All(item=>item.Count<=5));
        Check.Equal((uint)23,low.Items.Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Equal((uint)28,high.Items.Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.ValidateGrants(null,LocalDungeonCompletionRewardRules.Grants(low)
            .Select((_,index)=>new LocalAssetGrantResult(Guid.NewGuid(),Item,0,(ushort)(121+index),5)).ToImmutableArray()));
        return Task.CompletedTask;
    }

    private static Task GrantIdentity()
    {
        var plan=Plan(26);var actual=plan.Items.Select((item,index)=>new LocalAssetGrantResult(Guid.NewGuid(),Item,0,(ushort)(121+index),item.Count)).ToImmutableArray();
        LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,actual);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,
            actual.SetItem(0,actual[0] with {Granted=actual[0].Granted+1})));
        return Task.CompletedTask;
    }
}
