namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    public static IEnumerable<(uint TemplateId,byte Upgrade,bool UpgradedGift)> Notices(LocalCommerceOutcome outcome)
    {
        if(outcome is not {Result:LocalCommerceStatus.PackageOpened,Apply:true,Assets:{} assets,OpenedBoxTemplate:>0})
            yield break;

        // Stack rewards may already have merged into a shared inventory. For equipment,
        // read only this commit's new instances, never a matching item owned before opening.
        HashSet<(uint,byte)> sent=[];
        Dictionary<Guid,byte>? upgrades=null;
        foreach(var reward in outcome.GiftRewards)
        {
            if(reward.Wallet is not null || !reward.Broadcast && reward.BroadcastUpgrade is null)continue;
            if(reward.Template is not {Kind:LocalItemKind.Equipment or LocalItemKind.Weapon})
            {
                if(reward.Broadcast && sent.Add((reward.TemplateId,0)))yield return (reward.TemplateId,0,false);
                continue;
            }
            upgrades??=LocalItemRules.All(assets).ToDictionary(item=>item.InstanceId,item=>item.Attributes.Reinforcement);
            foreach(var grant in outcome.Grants)
            {
                if(grant.TemplateId!=reward.TemplateId || !upgrades.TryGetValue(grant.InstanceId,out byte level))continue;
                bool upgraded=reward.BroadcastUpgrade is {} minimum && level>=minimum;
                if((reward.Broadcast || upgraded) && sent.Add((reward.TemplateId,level)))
                    yield return (reward.TemplateId,level,upgraded);
            }
        }
    }
}
