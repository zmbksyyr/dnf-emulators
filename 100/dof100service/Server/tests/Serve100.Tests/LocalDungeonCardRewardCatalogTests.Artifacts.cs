using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    private static Task FreeArtifactSelection()
    {
        var template=new LocalSpecialTemplate(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,CommonHash){InitialSealed=true};
        var artifact=new LocalDungeonDropCandidate(64501,5,1,0,40,CommonHash,null){Creature=true,Artifact=template};
        LocalDungeonCardRewardCatalog Source(string types,params LocalDungeonDropCandidate[] rows)
            =>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("0 10000 0 0",types,StringComparison.Ordinal),
                CommonHash,ClearHash,rows.ToImmutableArray());
        var fourth=Source("0 0 0 10000",artifact,EquipmentRow());
        Check.Equal(2,fourth.EquipmentCandidateCount);Check.Equal(0,fourth.UnsupportedEquipmentCount);
        for(uint seed=0;seed<48;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var plan=fourth.Plan(run,12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            Check.True(plan.Items.IsDefaultOrEmpty);Check.Equal(template,plan.Artifact!.Template);
            Check.Equal(LocalDungeonCardArtifactRules.FreePolicy,plan.Policy);
            Check.True(plan.Artifact.QualitySeed is >0 and <999999999);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(fourth.Plan(run,12)));
            LocalDungeonSettlementRules.ValidateFreePlan(JsonSerializer.Deserialize<LocalDungeonCardRewardPlan>(JsonSerializer.Serialize(plan))!);
        }
        var rarityRows=Enumerable.Range(0,3).Select(r=>artifact with {Id=(uint)(64501+r),Rarity=r,Artifact=template with {TemplateId=(uint)(64501+r)}}).ToImmutableArray();
        var fourthLuck=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("0 10000 0 0","0 0 0 10000",StringComparison.Ordinal)
            .Replace("1000000 1000000 1000000 1000000","500000 900000 1000000 1000000",StringComparison.Ordinal),CommonHash,ClearHash,rarityRows);
        var luck=new CardLuckPolicy();var low=LuckCharacter(0);var high=LuckCharacter(99999);
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var a=fourthLuck.Plan(run,12,0,low,luck);var b=fourthLuck.Plan(run,12,0,high,luck);
            Check.Equal(JsonSerializer.Serialize(a with {Luck=null}),JsonSerializer.Serialize(b with {Luck=null}));
            Check.True(b.Luck!.Items.IsEmpty);var claim=LocalDungeonCardLuckRules.Claim(high,b.Luck,b.Items,luck);
            Check.Equal(99999,claim.Character.Gameplay.Progression.LuckPoints);Check.True(claim.Proof!.Debits.IsEmpty);
        }
        var unavailable=artifact with {Id=64502,Artifact=null,CreationWeight=120};
        var weighted=Source("0 0 0 10000",artifact,unavailable);int hits=0,misses=0;
        Check.Equal(1,weighted.UnsupportedEquipmentCount);
        var second=Source("0 10000 0 0",artifact,EquipmentRow());int artifacts=0,ordinary=0;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var plan=weighted.Plan(run,12);if(plan.Artifact is null)misses++;else hits++;
            Check.True(plan.Items.IsDefaultOrEmpty);
            var both=second.Plan(run,12);if(both.Artifact is not null)artifacts++;else ordinary+=both.Items.Length;
        }
        Check.True(hits>0&&misses>hits);Check.True(artifacts>0&&ordinary>0);
        var selectedRun=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        Check.True(Source("0 0 0 10000",EquipmentRow()).Plan(selectedRun,12).Items.IsDefaultOrEmpty);
        Check.True(Source("0 0 0 10000",artifact with {Grade=8}).Plan(selectedRun,12).Artifact is null);
        var zero=LocalDungeonCardRewardCatalog.ParseNative(Common.Replace("5 200 13","5 0 13",StringComparison.Ordinal),
            EquipmentClear.Replace("0 10000 0 0","0 0 0 10000",StringComparison.Ordinal),CommonHash,ClearHash,[artifact]).Plan(selectedRun,12);
        Check.Equal(0U,zero.Gold);Check.True(zero.Artifact is not null);LocalDungeonSettlementRules.ValidateFreePlan(zero);
        var valid=fourth.Plan(selectedRun,12);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(valid with {Artifact=valid.Artifact! with {QualitySeed=0}}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(valid with {Artifact=valid.Artifact! with {Template=template with {DailyDeletion=true}}}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(valid with {Policy="SyntheticFreeGold/v1"}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateFreePlan(valid with {Artifact=null}));
        Check.True(!JsonSerializer.Serialize(Catalog().Plan(Run(),12)).Contains("Artifact",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
