using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    // 0: production challenge-only owner on an ordinary run;
    // 1: ordinary premium miss; 2: challenge premium miss.
    internal static ILocalDungeonPaidCardRewardCatalog DelegationCatalog(LocalDungeonDefinition definition,int route,uint item=222)
    {
        var material=SpecificMaterial() with {TemplateId=item};
        var source=SpecificSource(item+" 100",[material],definition.Id);
        var ordinary=LocalDungeonPaidCardRewardCatalog.ParseNative(Common,"[drop kind prob]\n0 10000\n"+Clear,
            CommonHash,ClearHash,[Candidate()],[definition],specificItems:source);
        return route switch
        {
            0=>new LocalGhentPremiumCardRewardCatalog(null,null,ordinary,challengeOnly:true),
            1=>LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource.Replace("500 50000","0 50000",StringComparison.Ordinal),
                PremiumBooster,PremiumMaterial(),[definition],ordinary),
            2=>LocalGhentPremiumCardRewardCatalog.ParseChallenge(
                "[dungeon premium card reward challenge]\n100000214 2 10317871 1 100000\n[/dungeon premium card reward challenge]",
                FarmingPremiumBooster([(10312874,5,1)]),[FarmingPremiumTemplate(10312874)],[definition],ordinary,100000214,2),
            _=>throw new InvalidDataException("Unknown synthetic delegation route")
        };
    }
    private static Task PremiumDelegation()
    {
        var ordinaryDefinition=PremiumDefinition();
        var challengeDefinition=Definition() with {Id=100000214,Difficulty=4,SelectableDifficulties=[4],ChallengeStages=[1,2],ChallengeStage=2};
        var character=LocalDungeonCardRewardCatalogTests.LuckCharacter(99999,100);
        var luck=new LocalDungeonCardRewardCatalogTests.CardLuckPolicy();
        foreach(int route in new[]{0,1,2})
        {
            var definition=route==2?challengeDefinition:ordinaryDefinition;
            var catalog=DelegationCatalog(definition,route);
            var plan=Enumerable.Range(0,32).Select(seed=>catalog.Plan(Run(definition,100,(uint)seed),12,character,luck)).First(p=>!p.Surprise);
            Check.Equal(222U,plan.Items.Single().Template.TemplateId);Check.Equal(1U,plan.Items.Single().Count);
            Check.Equal(11980U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(plan.Luck!.Items.IsEmpty);
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonPaidCardRewardPlan>(JsonSerializer.Serialize(plan))));
            if(route==0)Check.Equal(LocalDungeonSettlementRules.SpecificPaidPolicy,plan.Policy);
            else Check.True(plan.Policy.EndsWith(";ordinary="+LocalDungeonSettlementRules.SpecificPaidPolicy,StringComparison.Ordinal));
            foreach(string invalid in new[]{"untrusted;ordinary=", "LocalGhentResourcePremium/v2;ordinary=",
                LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+"/3/2;ordinary=",
                LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+"/100000214/6;ordinary=",
                "LocalGhentResourcePremium/v1;ordinary=untrusted;ordinary="})
                Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(plan with {Policy=invalid+LocalDungeonSettlementRules.SpecificPaidPolicy}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(plan with {Surprise=true}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(plan with {Gold=1}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(plan with {Items=[plan.Items[0] with {StackCount=2}]}));
        }
        // Nested known miss decorators retain the source without rewriting the JSON.
        var basePlan=DelegationCatalog(ordinaryDefinition,1).Plan(Run(ordinaryDefinition),12);
        LocalDungeonSettlementRules.ValidatePaidPlan(basePlan with {Policy="LocalDarkTempleResourcePremium/v1;ordinary="+basePlan.Policy});
        foreach(int stage in new[]{1,2,3,4,5})
            LocalDungeonSettlementRules.ValidatePaidPlan(basePlan with {Policy=LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+
                "/100000214/"+stage+";ordinary="+LocalDungeonSettlementRules.SpecificPaidPolicy});
        return Task.CompletedTask;
    }
}
