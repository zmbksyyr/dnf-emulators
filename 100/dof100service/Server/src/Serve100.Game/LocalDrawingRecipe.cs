using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalDrawingRecipe(uint Paper,uint Source,uint Product,ImmutableArray<(uint Id,uint Count)> Materials)
{
    public uint ProductCount {get;init;}=1;
    public uint SuccessRate {get;init;}=10000;
    public ImmutableArray<(uint Id,uint Count)> Failure {get;init;}=[];
    public bool RetainSockets {get;init;}
    public bool GradeEnchant {get;init;}
    public bool RemodelRandom {get;init;}
    public ImmutableArray<(int Level,int Weight)> RemodelWeights {get;init;}=[];
    public LocalDrawingSkillRules? SkillRules {get;init;}
    public ushort JobMask {get;init;}=ushort.MaxValue;
    public byte MinimumLevel {get;init;}=1;
    public string Profession {get;init;}="";
    public int MakingLevel {get;init;}
}
public sealed record LocalEquipmentAssembly(Guid Equipment,ImmutableArray<(ushort Slot,uint Count)> Spent,int Roll,bool Success);
public sealed record LocalEquipmentAssemblyProof(ushort Slot,Func<uint,LocalDrawingRecipe?> Drawings,
    Func<uint,LocalItemTemplate?> Templates,DateTimeOffset Now,int Roll)
{
    public (Guid? Upgraded,LocalCharacter Character) Verify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(before.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==Slot) is not {} paper
            ||Drawings(paper.Template.TemplateId) is not {} recipe||recipe.Paper!=paper.Template.TemplateId)
            throw new InvalidDataException("Equipment drawing is no longer available");
        var (expected,result)=LocalDrawingCraft.PlanEquipmentAssembly(account,before,null,Slot,recipe,Templates,Now,Roll);
        if(!LocalItemRules.SameAssets(expected,next)||next.LastMove!=expected.LastMove
            ||next.Owner!=expected.Owner||next.Epoch!=expected.Epoch||next.CharacterId!=expected.CharacterId
            ||next.Revision!=expected.Revision)
            throw new InvalidDataException("Equipment drawing differs from its payment or product");
        return (result.Success?result.Equipment:null,LocalDrawingMastery.Advance(account.Selected!,recipe,result.Success));
    }
}

public static partial class LocalDrawingCraft
{
    // C25 只指定图纸，费用按 [input item] 顺序从真实槽位取用。装备供体另做原位转换。
    public static (ImmutableArray<LocalAssetDebit> Debits,LocalWalletChange Wallet,ImmutableArray<(ushort Slot,uint Count)> Spent)
        PlanDrawingCosts(LocalAssetsSnapshot before,ushort slot,LocalDrawingRecipe recipe,DateTimeOffset now)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var spent=ImmutableArray.CreateBuilder<(ushort Slot,uint Count)>();
        LocalLostLandShop.Pay(debits,before,recipe.Paper,1,now,slot);
        spent.Add((slot,1));
        long gold=0;
        var rows=LocalItemRules.All(before);
        foreach(var group in recipe.Materials.GroupBy(m=>m.Id))
        {
            uint id=group.Key;
            uint left=group.Aggregate(0u,(sum,m)=>checked(sum+m.Count));
            if(left==0||id==recipe.Paper||recipe.Source!=0&&id==recipe.Source)
                throw new InvalidDataException("图纸的材料数量或类型不正确。");
            if(id==0)
            {
                if(before.Gold<left)throw new InvalidDataException("制作所需金币不足。");
                gold=left;spent.Add((0,left));
                continue;
            }
            var candidates=rows.Where(r=>r.Template.TemplateId==id&&r.Location==0).OrderBy(r=>r.Slot).ToArray();
            if(candidates.Length>left&&candidates.Any(r=>r.Template.Kind!=LocalItemKind.Stackable))
                throw new InvalidDataException("背包中有多件相同装备，请只保留要消耗的装备。");
            foreach(var row in candidates)
            {
                if(!LocalItemQuickSlots.OpenInventory(row,before)&&!LocalSharedMaterialRules.IsShared(row)
                    ||row.Attributes.Locked||row.Attributes.ExpiresAt is {} end&&end<=now.ToUnixTimeSeconds()
                    ||!LocalItemRules.OrdinaryNew(row)
                    ||row.Template.Kind!=LocalItemKind.Stackable&&row.Attributes.NativeSortLocked)continue;
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                spent.Add((row.Slot,take));
                left-=take;
                if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException($"背包中可用的制作材料不足，材料 {id} 还缺 {left} 个。");
        }
        if(spent.Count+(recipe.Source==0?0:1)>byte.MaxValue)
            throw new InvalidDataException("制作材料占用的槽位过多，请整理背包。");
        return (debits.ToImmutable(),new(Gold:-gold),spent.ToImmutable());
    }

    public static (LocalAssetsSnapshot Assets,LocalEquipmentAssembly Result) PlanEquipmentAssembly(
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalLostLandRun? run,ushort slot,
        LocalDrawingRecipe recipe,Func<uint,LocalItemTemplate?> template,DateTimeOffset now,int? roll=null)
    {
        LocalLostLandShop.RequireScene(account,assets,run);
        LocalDrawingMastery.Require(account.Selected!,recipe);
        if(recipe.Source==0||recipe.Source==recipe.Product||recipe.ProductCount!=1||recipe.SuccessRate>10000
            ||roll is <0 or >=10000)throw new InvalidDataException("装备升级配方不正确。");
        var sources=LocalItemRules.All(assets).Where(r=>r.Location==0&&r.Template.TemplateId==recipe.Source).ToArray();
        if(sources.Length!=1)throw new InvalidDataException("请在背包中只保留一件图纸指定的原装备。");
        var source=sources[0];
        if(!LocalItemQuickSlots.OpenInventory(source,assets)||!LocalEquipmentCraftRules.Available(source)
            ||!LocalEquipmentCraftRules.Ordinary(source)||source.Attributes.Amalgamation!=0||source.Attributes.ChangeAbility!=0)
            throw new InvalidDataException("请检查原装备的道具锁、期限和属性。");
        if(template(recipe.Source)?.ResourceHash!=source.Template.ResourceHash
            ||template(recipe.Product) is not {} product||product.TemplateId!=recipe.Product
            ||product.Kind!=source.Template.Kind||product.WornSlot!=source.Template.WornSlot
            ||product.MaximumDurability!=source.Template.MaximumDurability)
            throw new InvalidDataException("原装备与设计图的装备资料不符。");
        var upgraded=source with {Template=product};
        if(recipe.GradeEnchant)
            upgraded=LocalEquipmentCraftRules.WithAttributes(upgraded,source.Attributes with
                {Reinforcement=0,Reinforce11=0,Reinforce12=0,AmplificationType=0,AmplificationValue=0,InitialAmplification=false});
        if(!recipe.RetainSockets&&source.Raw119[60]!=0)
            throw new InvalidDataException("这张图纸不保留徽章孔，请更换未开孔的原装备。");
        LocalItemRules.Validate(upgraded,assets);
        var (debits,wallet,spent)=PlanDrawingCosts(assets,slot,recipe,now);
        var character=LocalDrawingMastery.Advance(account.Selected!,recipe,true);
        var next=LocalAssetMutations.PlanChange(account,assets,debits,[],wallet,nextCharacter:character);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?upgraded:row));
        LocalAssetCarryingRules.ValidateTransition(account,assets,next,character);
        // 失败时不移除原装备。预检返还材料能否入包，再抽一次并在两次存档验证中复用同一结果。
        LocalAssetsSnapshot? failed=null;
        if(recipe.SuccessRate<10000)
        {
            var refunds=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            foreach(var (id,count) in recipe.Failure)
            {
                if(id==recipe.Source&&count==1)continue;
                if(template(id) is not {Kind:LocalItemKind.Stackable} material||material.TemplateId!=id)
                    throw new InvalidDataException("图纸的失败返还材料不正确。");
                refunds.Add(LocalGiftBoxRules.Grant(material,count,now));
            }
            failed=LocalAssetMutations.PlanChange(account,assets,debits,refunds.ToImmutable(),wallet,
                nextCharacter:LocalDrawingMastery.Advance(account.Selected!,recipe,false));
        }
        int draw=roll??(failed is null?0:RandomNumberGenerator.GetInt32(10000));
        if(draw>=recipe.SuccessRate)return (failed!,new(source.InstanceId,spent,draw,false));
        // 客户端按 ACK25 先减原装备，再在同一槽位安装成品，服务端保留 UID 和换装登记。
        return (next,new(source.InstanceId,spent.Insert(1,(source.Slot,1u)),draw,true));
    }
}
