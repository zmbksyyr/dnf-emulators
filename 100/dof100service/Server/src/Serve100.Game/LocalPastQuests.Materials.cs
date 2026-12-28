using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalPastQuestsRules
{
    // 只结转跳过主线后还要交付的永久任务栏物品。领取材料、选择奖励和普通背包奖励不由跳过生成。
    public static ImmutableArray<LocalAssetGrant> PlanStoryMaterials(LocalCharacter before,LocalCharacter after,
        LocalAssetsSnapshot assets,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items)
    {
        var prior=before.Gameplay.Quests.Cleared;
        var cleared=after.Gameplay.Quests.Cleared;
        if(ReferenceEquals(prior,cleared))return [];
        int grow=after.Gameplay.Progression.GrowType&15,awakening=after.Gameplay.Progression.GrowType>>4;
        bool RemainingBranch(LocalQuestDefinition q)=>(q.Job<0||q.Job==after.Job)&&(q.Grow<0||q.Grow==grow)
            &&(q.GrowNumber<0||q.GrowNumber==awakening)
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(after)))&&!q.NonTargets.Any(t=>t.Matches(after))
            &&(q.Parent==0||cleared.GetValueOrDefault(q.Parent)==0)
            &&!q.Collisions.Any(id=>cleared.GetValueOrDefault(id)!=0)
            &&!q.Answers.Any(a=>cleared.TryGetValue(a.Quest,out byte flag)&&flag!=0&&flag!=a.Answer+1);

        var balances=new Dictionary<uint,(long Total,long Skipped,long Needed)>();
        foreach(var q in quests.All)
        {
            if(q.Grade is not ("epic" or "sub")||q.UnsupportedReason is not null)continue;
            if(cleared.GetValueOrDefault(q.Id)==0)
            {
                if(q.Materials.IsEmpty||!RemainingBranch(q))continue;
                foreach(var material in q.Materials)
                {
                    var balance=balances.GetValueOrDefault(material.Template);
                    balance.Needed+=material.Count;
                    balances[material.Template]=balance;
                }
                continue;
            }
            bool skipped=prior.GetValueOrDefault(q.Id)==0;
            void Add(uint code,long count)
            {
                var balance=balances.GetValueOrDefault(code);
                balance.Total+=count;
                if(skipped)balance.Skipped+=count;
                balances[code]=balance;
            }
            if(q.RewardRows.IsEmpty)
                foreach(var reward in q.Rewards)Add(reward.Template,reward.Count);
            else
                foreach(var row in q.RewardRows)
                    if(row.Job==-1||row.Job==after.Job&&(row.Grow==-1||row.Grow==grow))Add(row.Item.Template,row.Item.Count);
            foreach(var material in q.Materials)Add(material.Template,-(long)material.Count);
        }
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var held=LocalItemRules.All(assets);
        foreach(var (code,balance) in balances.OrderBy(p=>p.Key))
        {
            if(balance.Skipped<=0||balance.Total<=0||balance.Needed<=0)continue;
            if(items(code) is not {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,
                AccountCommonInventory:false,FateCollection:false,ResourceExpiration:null,RelativeLifetimeSeconds:0,
                DailyDeletion:false,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false} template
                ||template.TemplateId!=code||!LocalItemRules.ValidTemplate(template))continue;
            // 锁定物品解锁后仍可交付。分批跳过时已有库存只抵总缺口，不能再次抵扣本轮净产出。
            long existing=held.Where(i=>i.Location==0&&i.Template.TemplateId==code
                &&!(i.Attributes.ExpiresAt<=now)&&!(i.Template.ResourceExpiration<=now)).Sum(i=>(long)i.Count);
            long missing=Math.Min(balance.Total,balance.Needed)-existing;
            long amount=Math.Min(balance.Skipped,missing);
            if(amount<=0)continue;
            if(amount>uint.MaxValue)throw new InvalidDataException("Past quest material count exceeds inventory bounds");
            grants.Add(new(template,(uint)amount,new(0,0)));
        }
        return grants.ToImmutable();
    }
}
