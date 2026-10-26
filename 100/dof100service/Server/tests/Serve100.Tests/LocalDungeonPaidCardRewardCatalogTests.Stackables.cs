using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private static Task PaidStackableSelection()
    {
        var definition=Definition();
        LocalDungeonDropCandidate Row(uint id,uint weight,bool recipe=false)=>new(id,22,1,0,weight,CommonHash,
            new(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,CommonHash),false){Recipe=recipe};
        var material=Row(222,2);var recipe=Row(223,6,true);var unsupported=Row(224,16) with {Template=null};
        LocalDungeonPaidCardRewardCatalog Source(string types,params LocalDungeonDropCandidate[] rows)
            =>Catalog(definition,rows,clear:Clear.Replace("0 10000 0 0",types,StringComparison.Ordinal));
        var first=Source("10000 0 0 0",material,recipe,unsupported,Candidate());
        var third=Source("0 0 10000 0",material,recipe,Candidate());
        Check.Equal(new LocalDungeonPaidCardPoolInfo(3,24,2,16),first.ItemTypePoolInfo(22,0,1));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,6,1,0),third.ItemTypePoolInfo(22,0,3));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,2,1,0),first.PoolInfo(22,0));
        Check.Equal(3,first.StackableCandidateCount);int materials=0,recipes=0,empty=0;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(definition,seed:seed);var plan=first.Plan(run,12);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            if(plan.UnavailableReason is not null){empty++;NoCharge(plan,"paid-card-unsupported-instance:224");}
            else
            {
                Check.Equal(LocalDungeonSettlementRules.RandomPaidStackablePolicy,plan.Policy);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);
                var item=plan.Items.Single();Check.Equal(1U,item.StackCount!.Value);Check.Equal(0U,item.Attributes.QualitySeed);
                Check.Equal((ushort)0,item.Attributes.Durability);Check.Equal(119,item.Raw119.Length);Check.True(item.Detail.IsEmpty);
                if(item.Template.TemplateId==222)materials++;else {Check.Equal(223U,item.Template.TemplateId);recipes++;}
            }
            var only=third.Plan(run,12);LocalDungeonSettlementRules.ValidatePaidPlan(only);
            Check.Equal(223U,only.Items.Single().Template.TemplateId);Check.Equal(1U,only.Items.Single().Count);
            Check.Equal(JsonSerializer.Serialize(only),JsonSerializer.Serialize(third.Plan(run,12)));
        }
        Check.True(materials>0&&recipes>materials&&empty>recipes);
        NoCharge(Source("0 0 10000 0",material).Plan(Run(definition),12),"paid-card-empty-rarity-pool");
        NoCharge(Source("0 0 10000 0",recipe with {Grade=25}).Plan(Run(definition),12),"paid-card-empty-rarity-pool");
        var valid=third.Plan(Run(definition),12);
        foreach(string policy in new[]{LocalDungeonSettlementRules.RandomPaidStackablePolicy,
            "LocalGhentResourcePremium/v1;ordinary="+LocalDungeonSettlementRules.RandomPaidStackablePolicy,
            "LocalFarmingChallengeResourcePremium/v1/100000214/1;ordinary="+LocalDungeonSettlementRules.RandomPaidStackablePolicy})
            LocalDungeonSettlementRules.ValidatePaidPlan(valid with {Policy=policy});
        foreach(var invalid in new[]{valid with {Policy=LocalDungeonPaidCardRewardCatalog.Policy},valid with {Gold=1},
            valid with {Items=[]},valid with {Surprise=true},valid with {Items=[valid.Items[0] with {StackCount=2}]},
            valid with {Items=[valid.Items[0] with {StackCount=null}]},
            valid with {Policy="Unknown;ordinary="+LocalDungeonSettlementRules.RandomPaidStackablePolicy}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(invalid));
        Check.True(Source("10000 0 0 0",material).Hash!=Source("10000 0 0 0",material with {Recipe=true}).Hash);
        Check.Throws<InvalidDataException>(()=>first.ItemTypePoolInfo(22,0,5));
        return Task.CompletedTask;
    }
}
