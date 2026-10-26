using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private static Task PaidCardLuck()
    {
        var definition=Definition();var rows=Enumerable.Range(0,3).Select(r=>Candidate((uint)(10+r),Equipment.Replace("[rarity]\n0","[rarity]\n"+r,StringComparison.Ordinal))).ToArray();
        var catalog=Catalog(definition,rows,clear:Clear.Replace("1000000 1000000 1000000 1000000","500000 900000 1000000 1000000",StringComparison.Ordinal));
        var low=LocalDungeonCardRewardCatalogTests.LuckCharacter(0,22);var high=LocalDungeonCardRewardCatalogTests.LuckCharacter(99999,22);
        var policy=new LocalDungeonCardRewardCatalogTests.CardLuckPolicy();int normal=0,lucky=0;
        // Real production wrapper must preserve character context through ordinary delegation.
        var wrapper=new LocalGhentPremiumCardRewardCatalog(null,null,catalog);
        for(uint seed=0;seed<512;seed++)
        {
            var run=Run(definition,seed:seed);var a=catalog.Plan(run,12,low,policy);var b=wrapper.Plan(run,12,high,policy);
            Check.Equal(a.Cost,b.Cost);Check.Equal(a.Gold,b.Gold);
            Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,12).Items),JsonSerializer.Serialize(a.Items));
            LocalDungeonSettlementRules.ValidatePaidPlan(b);
            int ar=a.Luck!.Items.Single().Rarity,br=b.Luck!.Items.Single().Rarity;Check.True(br>=ar);
            if(ar==2)normal++;if(br==2)lucky++;
        }
        Check.True(normal is >20 and <90&&lucky is >205 and <305&&lucky>normal*3);
        Check.Equal(99999,high.Gameplay.Progression.LuckPoints);
        // An unsupported fixed item category still has zero price and no reroll/debit.
        var unsupported=Catalog(definition,rows,clear:Clear.Replace("0 10000 0 0","10000 0 0 0",StringComparison.Ordinal));
        var miss=unsupported.Plan(Run(definition),12,high,policy);Check.Equal(0U,miss.Cost);Check.True(miss.Items.IsEmpty&&miss.Luck!.Items.IsEmpty);
        var source=LocalDungeonSpecificCardSource.Parse([(3U,"[item]\n12 100",CommonHash)],[rows[2].Template!],[new(12,22,2)]);
        var specific=LocalDungeonPaidCardRewardCatalog.ParseNative(Common,"[drop kind prob]\n0 10000\n"+Clear,CommonHash,ClearHash,rows,[definition],source);
        var plan=specific.Plan(Run(definition),12,high,policy);Check.Equal(12U,plan.Items.Single().Template.TemplateId);Check.Equal(2,plan.Luck!.Items.Single().Rarity);
        var premiumDefinition=PremiumDefinition();
        var fallback=Catalog(premiumDefinition,rows);
        var premium=LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource.Replace("500 50000","0 50000",StringComparison.Ordinal),
            PremiumBooster,PremiumMaterial(),[premiumDefinition],fallback);
        var missed=premium.Plan(Run(premiumDefinition),12,high,policy);
        Check.True(!missed.Surprise&&missed.Luck is not null);Check.Equal(99999,missed.Luck!.Points);
        var challengeDefinition=Definition() with {Id=100000214,Difficulty=4,SelectableDifficulties=[4],ChallengeStages=[1,2]};
        var challengeFallback=Catalog(challengeDefinition,rows);
        const string challengeSource="[dungeon premium card reward challenge]\n100000214 2 10317871 1 100000\n[/dungeon premium card reward challenge]";
        var challenge=LocalGhentPremiumCardRewardCatalog.ParseChallenge(challengeSource,FarmingPremiumBooster([(10312874,5,1)]),
            [FarmingPremiumTemplate(10312874)],[challengeDefinition],challengeFallback,100000214,2);
        var challengeMiss=Enumerable.Range(0,32).Select(seed=>challenge.Plan(Run(challengeDefinition with {ChallengeStage=2},seed:(uint)seed),12,high,policy)).First(plan=>!plan.Surprise);
        Check.True(!challengeMiss.Surprise&&challengeMiss.Luck is not null);Check.Equal(99999,challengeMiss.Luck!.Points);
        return Task.CompletedTask;
    }
}
