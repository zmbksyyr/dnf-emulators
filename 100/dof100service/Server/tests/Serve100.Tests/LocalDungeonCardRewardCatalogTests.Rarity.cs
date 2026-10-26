using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    private static Task FullRarityDomain()
    {
        const string original="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        LocalDungeonCardRewardCatalog Source(int rarity,params LocalDungeonDropCandidate[] rows)
        {
            string thresholds=string.Join(' ',Enumerable.Range(0,8).Select(index=>index<rarity?"0":"1000000"));
            return LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace(original,thresholds,StringComparison.Ordinal),
                CommonHash,ClearHash,rows.ToImmutableArray());
        }
        var ready=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        // Prepared-template support remains authoritative. A hypothetical
        // unsupported upper-rarity item stays empty, never downgraded/rerolled.
        for(int rarity=0;rarity<8;rarity++)
        {
            var row=EquipmentRow((uint)(100+rarity)) with {Rarity=rarity};
            if(rarity==7)row=row with {Template=null};
            var catalog=Source(rarity,row);int hits=0;
            for(uint seed=0;seed<64;seed++)
            {
                var run=ready with {Seed=seed};var plan=catalog.Plan(run,12);
                LocalDungeonSettlementRules.ValidateFreePlan(plan);
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
                if(plan.Items.IsDefaultOrEmpty)continue;
                hits++;var item=plan.Items.Single();Check.Equal(row.Id,item.Template.TemplateId);
                Check.Equal(1U,item.Count);Check.True(item.StackCount is null);Check.True(item.Attributes.QualitySeed is >0 and <999999999);
                Check.Equal(119,item.Raw119.Length);Check.True(item.Detail.IsEmpty);
            }
            if(rarity==7)Check.Equal(0,hits);else Check.Equal(64,hits);
        }
        var supported=EquipmentRow(201) with {Rarity=4,CreationWeight=2};
        var unsupported=supported with {Id=202,CreationWeight=6,Template=null};
        var weighted=Source(4,supported,unsupported);int produced=0,empty=0;
        for(uint seed=0;seed<256;seed++)
        {
            var plan=weighted.Plan(ready with {Seed=seed},12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            if(plan.Items.IsDefaultOrEmpty)empty++;else {produced++;Check.Equal(201U,plan.Items.Single().Template.TemplateId);}
        }
        Check.True(produced>0&&empty>produced);
        var sealedRow=LocalDungeonDropCatalog.ParseEquipment(203,Equipment.Replace("`[free]`","`[sealing]`",StringComparison.Ordinal),CommonHash) with {Rarity=4};
        var sealedPlan=Source(4,sealedRow).Plan(ready,12);LocalDungeonSettlementRules.ValidateFreePlan(sealedPlan);
        Check.True(sealedPlan.Items.Single().Template.InitialSealed);Check.Equal((byte)1,sealedPlan.Items.Single().Attributes.Binding);
        var material=new LocalDungeonDropCandidate(222,5,1,5,1,CommonHash,
            new(222,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,CommonHash),false){Recipe=true};
        foreach(string types in new[]{"10000 0 0 0","0 0 10000 0"})
        {
            string basis=string.Join(' ',Enumerable.Range(0,8).Select(index=>index<5?"0":"1000000"));
            var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace(original,basis,StringComparison.Ordinal)
                .Replace("0 10000 0 0",types,StringComparison.Ordinal),CommonHash,ClearHash,[material]);
            var plan=catalog.Plan(ready,12);LocalDungeonSettlementRules.ValidateFreePlan(plan);
            Check.Equal(222U,plan.Items.Single().Template.TemplateId);Check.Equal(1U,plan.Items.Single().StackCount!.Value);
            Check.Equal(0U,plan.Items.Single().Attributes.QualitySeed);
        }
        var artifact=new LocalSpecialTemplate(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,CommonHash);
        var special=new LocalDungeonDropCandidate(64501,5,1,4,40,CommonHash,null){Creature=true,Artifact=artifact};
        var specialSource=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace(original,"1 1 1 1 1000000 1000000 1000000 1000000",StringComparison.Ordinal)
            .Replace("0 10000 0 0","0 0 0 10000",StringComparison.Ordinal),CommonHash,ClearHash,[special]);
        var specialPlan=specialSource.Plan(ready,12);LocalDungeonSettlementRules.ValidateFreePlan(specialPlan);
        Check.Equal(artifact,specialPlan.Artifact!.Template);Check.True(specialPlan.Items.IsDefaultOrEmpty);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace(original,
            "1 3 2 1000000 1000001 1000002 1000003 1000004",StringComparison.Ordinal),CommonHash,ClearHash,[EquipmentRow()]));
        // A missing optional rarity declaration does not invent a rarity0 draw.
        var missing=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("[basis of rarity dicision]\n"+original+"\n","",StringComparison.Ordinal),
            CommonHash,ClearHash,[EquipmentRow()]);
        Check.True(missing.Plan(ready,12).Items.IsDefaultOrEmpty);
        return Task.CompletedTask;
    }
}
