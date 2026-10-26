using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private static Task PaidArtifactSelection()
    {
        var definition=Definition();var template=new LocalSpecialTemplate(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,CommonHash){InitialSealed=true};
        var artifact=new LocalDungeonDropCandidate(64501,22,1,0,40,CommonHash,null){Creature=true,Artifact=template};
        LocalDungeonPaidCardRewardCatalog Source(string types,params LocalDungeonDropCandidate[] rows)
            =>Catalog(definition,rows,clear:Clear.Replace("0 10000 0 0",types,StringComparison.Ordinal));
        var fourth=Source("0 0 0 10000",artifact,Candidate());
        Check.Equal(2,fourth.PoolCount);Check.Equal(1,fourth.CreatureCandidateCount);Check.Equal(0,fourth.UnsupportedCount);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,40,1,0),fourth.CreaturePoolInfo(22,0));
        for(uint seed=0;seed<48;seed++)
        {
            var run=Run(definition,seed:seed);var plan=fourth.Plan(run,12);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            Check.True(plan.Items.IsEmpty&&plan.UnavailableReason is null);Check.Equal(template,plan.Artifact!.Template);
            Check.Equal(LocalDungeonCardArtifactRules.PaidPolicy,plan.Policy);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(fourth.Plan(run,12)));
            LocalDungeonSettlementRules.ValidatePaidPlan(JsonSerializer.Deserialize<LocalDungeonPaidCardRewardPlan>(JsonSerializer.Serialize(plan))!);
        }
        var unavailable=artifact with {Id=64502,Artifact=null,CreationWeight=120};
        var weighted=Source("0 0 0 10000",artifact,unavailable);int hits=0,misses=0;
        var both=Source("0 10000 0 0",artifact,Candidate());int creatures=0,ordinary=0;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(definition,seed:seed);var plan=weighted.Plan(run,12);
            if(plan.Artifact is null){misses++;NoCharge(plan,"paid-card-unsupported-instance:64502");}else hits++;
            var second=both.Plan(run,12);if(second.Artifact is not null)creatures++;else ordinary+=second.Items.Length;
        }
        Check.True(hits>0&&misses>hits);Check.True(creatures>0&&ordinary>0);Check.Equal(1,weighted.UnsupportedCount);
        NoCharge(Source("0 0 0 10000",artifact with {Grade=25}).Plan(Run(definition),12),"paid-card-empty-rarity-pool");
        var rarityRows=Enumerable.Range(0,3).Select(r=>artifact with {Id=(uint)(64501+r),Rarity=r,Artifact=template with {TemplateId=(uint)(64501+r)}}).ToArray();
        var neutral=Catalog(definition,rarityRows,clear:Clear.Replace("0 10000 0 0","0 0 0 10000",StringComparison.Ordinal)
            .Replace("1000000 1000000 1000000 1000000","500000 900000 1000000 1000000",StringComparison.Ordinal));
        var luck=new LocalDungeonCardRewardCatalogTests.CardLuckPolicy();
        var low=LocalDungeonCardRewardCatalogTests.LuckCharacter(0,22);var high=LocalDungeonCardRewardCatalogTests.LuckCharacter(99999,22);
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(definition,seed:seed);var a=neutral.Plan(run,12,low,luck);var b=neutral.Plan(run,12,high,luck);
            Check.Equal(JsonSerializer.Serialize(a with {Luck=null}),JsonSerializer.Serialize(b with {Luck=null}));
            Check.True(b.Luck!.Items.IsEmpty);var claim=LocalDungeonCardLuckRules.Claim(high,b.Luck,b.Items,luck);
            Check.Equal(99999,claim.Character.Gameplay.Progression.LuckPoints);Check.True(claim.Proof!.Debits.IsEmpty);
        }
        var valid=fourth.Plan(Run(definition),12);
        foreach(string policy in new[]{LocalDungeonCardArtifactRules.PaidPolicy,
            "LocalGhentResourcePremium/v1;ordinary="+LocalDungeonCardArtifactRules.PaidPolicy,
            "LocalFarmingChallengeResourcePremium/v1/100000214/1;ordinary="+LocalDungeonCardArtifactRules.PaidPolicy})
            LocalDungeonSettlementRules.ValidatePaidPlan(valid with {Policy=policy});
        foreach(var invalid in new[]{valid with {Artifact=null},valid with {Cost=0},valid with {Gold=1},valid with {Surprise=true},
            valid with {Items=[PaidItemForArtifactRefusal()]},valid with {Policy="Unknown;ordinary="+LocalDungeonCardArtifactRules.PaidPolicy},
            valid with {Policy="LocalFarmingChallengeResourcePremium/v1/100000214/6;ordinary="+LocalDungeonCardArtifactRules.PaidPolicy},
            valid with {Artifact=valid.Artifact! with {QualitySeed=0}},
            valid with {Artifact=valid.Artifact! with {Template=template with {DailyDeletion=true}}}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(invalid));
        Check.True(!JsonSerializer.Serialize(Catalog(definition,[Candidate()]).Plan(Run(definition),12)).Contains("Artifact",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
    private static LocalDungeonPaidCardItemReward PaidItemForArtifactRefusal()
    {
        var template=Candidate().Template!;var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,12345);
        return new(template,grant.Attributes,grant.Raw119,[]);
    }
}
