using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LostLandShopTests
{
    private static async Task EquipmentDrawing()
    {
        // Combine fixed-slot material, two rows of the same material and a wallet debit.
        var f=await Buyer("equipment-drawing");
        const uint refund=10150748;
        var recipe=new LocalDrawingRecipe(10304545,100050696,100050697,[(3262,20),(3167,5),(3167,7),(0,200)])
            {SuccessRate=1000,Failure=[(100050696,1),(refund,1)],RetainSockets=true,
                Profession="wrist",MakingLevel=1,SkillRules=new([(0,1),(20,20)],1,2)};
        LocalItemTemplate Item(uint id)=>id switch
        {
            3262 or 3167 or refund=>Template(id) with {FirstBagSlot=121,LastBagSlot=176,StackLimit=9999},
            _=>Template(id)
        };
        var raw=new byte[119];raw[10]=9;raw[19]=2;raw[20]=42;
        await Commit(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new(Item(recipe.Paper),2,new(0,0)),new(Item(recipe.Source),1,new(5000,27,9,0,2,42)
                {InitialAmplification=true},raw.ToImmutableArray()),new(Item(3262),40,new(0,0)),new(Item(3167),24,new(0,0))],
            new(Gold:400)));
        var before=f.Assets;
        var now=DateTimeOffset.UtcNow;
        var source=before.Items.Single(i=>i.Template.TemplateId==recipe.Source);
        ushort slot=before.Items.Single(i=>i.Template.TemplateId==recipe.Paper).Slot;
        var crystal=before.Items.Single(i=>i.Template.TemplateId==3262);
        Check.True(LocalSharedMaterialRules.IsShared(crystal));
        (LocalAssetsSnapshot Assets,LocalEquipmentAssembly Result) Plan(LocalAssetsSnapshot assets,int roll)=>
            LocalDrawingCraft.PlanEquipmentAssembly(f.Account,assets,null,slot,recipe,Item,now,roll);
        Check.Throws<InvalidDataException>(()=>Plan(before with {Gold=199},0));
        Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.Replace(crystal,
            crystal with {Attributes=crystal.Attributes with {Locked=true}})},0));
        var success=Plan(before,999);
        Check.True(success.Result.Success&&success.Result.Spent.Contains((crystal.Slot,20u)));
        Check.True(success.Result.Spent.Select(s=>s.Count).SequenceEqual([1u,1u,20u,12u,200u]));
        var failed=Plan(before,1000);
        Check.True(!failed.Result.Success&&failed.Result.Spent.All(s=>s.Slot!=source.Slot));
        Check.True(LocalItemRules.Same(source,failed.Assets.Items.Single(i=>i.InstanceId==source.InstanceId)));
        Check.Equal(1u,failed.Assets.Items.Single(i=>i.Template.TemplateId==refund).Count);
        var proof=new LocalEquipmentAssemblyProof(slot,id=>id==recipe.Paper?recipe:null,Item,now,failed.Result.Roll);
        Check.Throws<InvalidDataException>(()=>proof.Verify(f.Account,before,success.Assets));
        using(var write=await f.Store.PrepareEquipmentAssemblyAsync(f.Account,before,failed.Assets,proof,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var paid=f.Assets;
        Check.True(f.Account.Selected!.Gameplay.DrawingExperience is null);
        Check.Equal(before.Gold-200,paid.Gold);
        Check.Equal(20u,paid.Items.Single(i=>i.Template.TemplateId==3262).Count);
        Check.Equal(12u,paid.Items.Single(i=>i.Template.TemplateId==3167).Count);
        var core=source.Raw119.ToArray();core[14]=19;core[60]=1;core[61]=12;Array.Fill(core,(byte)255,65,4);
        var socketed=source with {Attributes=source.Attributes with {Enchantment=19},Raw119=core.ToImmutableArray()};
        var sample=paid with {Items=paid.Items.Replace(paid.Items.Single(i=>i.InstanceId==source.InstanceId),socketed)};
        var grade=LocalDrawingCraft.PlanEquipmentAssembly(f.Account,sample,null,slot,recipe with {GradeEnchant=true},Item,now,999);
        var gradeItem=grade.Assets.Items.Single(i=>i.InstanceId==source.InstanceId);
        Check.True(gradeItem.Attributes is {Reinforcement:0,AmplificationType:0,AmplificationValue:0,Enchantment:19,QualitySeed:5000});
        Check.True(gradeItem.Raw119.AsSpan(60,9).SequenceEqual(core.AsSpan(60,9)));
        success=Plan(paid,999);
        using(var write=await f.Store.PrepareEquipmentAssemblyAsync(f.Account,paid,success.Assets,proof with {Roll=999},default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(1,f.Account.Selected!.Gameplay.DrawingExperience!["wrist"]);
        Check.True(LocalItemRules.Same(source with {Template=Item(recipe.Product)},
            f.Assets.Items.Single(i=>i.InstanceId==source.InstanceId)));
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId!=recipe.Paper&&i.Template.TemplateId is not (3262 or 3167)));
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==refund).Count);
    }
}
