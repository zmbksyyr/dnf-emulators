using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalDrawingAssembly(ImmutableArray<(ushort Slot,uint Count)> Spent,bool Success);

public static partial class LocalDrawingCraft
{
    // 只制作新物品。继承类须走原位换模，在保存事务内重新校验原装备 UID。
    public static (LocalAssetsSnapshot Assets,LocalDrawingAssembly Result) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalLostLandRun? run,ushort slot,LocalDrawingRecipe recipe,
        Func<uint,LocalItemTemplate?> templates,DateTimeOffset now,Func<int,int>? draw=null)
    {
        LocalLostLandShop.RequireScene(account,before,run);
        LocalDrawingMastery.Require(account.Selected!,recipe);
        if(recipe.Source!=0||recipe.ProductCount==0||recipe.SuccessRate>10000)
            throw new InvalidDataException("设计图的产物或成功率不正确。");
        var (debits,wallet,spent)=PlanDrawingCosts(before,slot,recipe,now);
        LocalAssetGrant Grant(uint id,uint count)
        {
            if(templates(id) is not {} template||template.TemplateId!=id||LocalItemRules.GrantLocation(template)!=0)
                throw new InvalidDataException($"设计图的产物 {id} 暂不可制作。");
            return LocalGiftBoxRules.Grant(template,count,now);
        }
        LocalAssetsSnapshot Place(ImmutableArray<LocalAssetGrant> grants,bool success)
        {
            var actor=LocalDrawingMastery.Advance(account.Selected!,recipe,success);
            var next=LocalAssetMutations.PlanChange(account,before,debits,grants,wallet,nextCharacter:actor,preferQuickSlots:false);
            if(Products(before,next,spent).Length>byte.MaxValue)
                throw new InvalidDataException("产物槽位过多，请先整理背包。");
            return next;
        }
        // 成品和失败补偿先分别试放，任一分支无法入包时都不能扣款或抽成功率。
        var product=Grant(recipe.Product,recipe.ProductCount);
        if(recipe.RemodelRandom&&(product.Template.Kind==LocalItemKind.Stackable||product.Count!=1
            ||recipe.RemodelWeights.IsDefaultOrEmpty||recipe.RemodelWeights.Any(p=>p.Weight<0||p.Level is <0 or >31)
            ||recipe.RemodelWeights.Sum(p=>p.Weight)<=0))
            throw new InvalidDataException("设计图缺少有效的随机改造等级表。");
        var made=Place([product],true);
        draw??=RandomNumberGenerator.GetInt32;
        if(recipe.SuccessRate<10000)
        {
            var failed=Place([..recipe.Failure.Select(p=>Grant(p.Id,p.Count))],false);
            if(draw(10000)>=recipe.SuccessRate)return (failed,new(spent,false));
        }
        if(recipe.RemodelRandom)
        {
            int roll=draw(recipe.RemodelWeights.Sum(p=>p.Weight));
            byte level=checked((byte)recipe.RemodelWeights.First(p=>(roll-=p.Weight)<0).Level);
            var gain=Products(before,made,spent).Single();
            made=LocalItemRules.WithItems(made,LocalItemRules.All(made).Select(row=>row.InstanceId==gain.InstanceId
                ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=level}):row));
        }
        return (made,new(spent,true));
    }

    // ACK25 先扣再加。原堆若先扣 400 又返 100，净变化虽为 -300，产物行仍必须报告 +100。
    public static ImmutableArray<LocalAssetGrantResult> Products(LocalAssetsSnapshot before,LocalAssetsSnapshot after,
        ImmutableArray<(ushort Slot,uint Count)> spent)
    {
        var costs=spent.ToDictionary(p=>p.Slot,p=>p.Count);
        var remaining=LocalItemRules.All(before).Where(r=>r.Location==0)
            .ToDictionary(r=>r.InstanceId,r=>checked(r.Count-costs.GetValueOrDefault(r.Slot)));
        var products=ImmutableArray.CreateBuilder<LocalAssetGrantResult>();
        foreach(var row in LocalItemRules.All(after).Where(r=>r.Location==0).OrderBy(r=>r.Slot))
        {
            uint held=remaining.GetValueOrDefault(row.InstanceId);
            if(row.Count>held)products.Add(new(row.InstanceId,row.Template.TemplateId,row.Location,row.Slot,row.Count-held));
        }
        return products.ToImmutable();
    }
}
