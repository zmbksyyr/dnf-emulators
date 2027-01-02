using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>只从提交成功的本次开盒结果生成流水。重放可能携带全部奖励和 Apply=true，必须同时判定结果类型。</summary>
public sealed record LocalBoxEvent(string Kind,uint Template,int Count,string RewardsJson)
{
    private sealed record Reward([property:JsonIgnore(Condition=JsonIgnoreCondition.Never)] uint TemplateId,
        uint Count,bool Limited=false,bool Mailed=false,string? Currency=null);
    private static readonly JsonSerializerOptions Options=new(){DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingDefault};

    public static LocalBoxEvent? From(SessionCommand command,IModuleOutcome? outcome)
    {
        switch((command,outcome))
        {
            case (LocalSewingCommand,LocalSewingOutcome {Status:"Opened",Assets:not null} sewing):
                return Create("Sewing",LocalSewingRules.Machine,1,
                    [new(sewing.Avatar?.Template.TemplateId??sewing.Box!.Template.TemplateId,1)]);
            case (LocalRandomBoxOpenCommand request,LocalRandomBoxOutcome
                {Result:LocalRandomBoxStatus.Opened,Assets:not null,Replay:{} replay,Rewards.IsDefaultOrEmpty:false} opened) when replay.Request==request:
                // Rewards 是本次新增量，合并前已有的堆叠数量不属于本次开箱。
                return Create("RandomBox",request.SourceTemplateId,request.Count,
                    opened.Rewards.Select(row=>new Reward(row.Template.TemplateId,row.Count)));
            case (LocalAncientHeroLuckyBoxOpenCommand request,LocalAncientHeroLuckyBoxOutcome
                {Result:LocalAncientHeroLuckyBoxStatus.Opened,Assets:not null,Replay:{} replay,Results.IsDefaultOrEmpty:false} opened) when replay.Request==request:
                var rewards=new List<Reward>(opened.Results.Length);
                foreach(var row in opened.Results)
                {
                    rewards.Add(new(row.TemplateId,row.Count,Mailed:opened.Mailed));
                    if(row.LimitedCount>0)rewards.Add(new(row.LimitedTemplateId,row.LimitedCount,Limited:true,Mailed:opened.Mailed));
                }
                return Create("LuckyBox",request.SourceTemplateId,opened.Results.Length,rewards);
            case (LocalCashPackageOpenCommand request,LocalCommerceOutcome
                {Result:LocalCommerceStatus.PackageOpened,Apply:true,Assets:not null} opened):
                return Create("GiftBox",opened.OpenedBoxTemplate,request.OpenCount,GiftRewards(opened));
            case (LocalAvatarBoxCommand,LocalCommerceOutcome
                {Result:LocalCommerceStatus.AvatarBoxOpened,Apply:true,Assets:not null} opened):
                return Create("AvatarBox",opened.OpenedBoxTemplate,1,GiftRewards(opened));
            case (LocalFateBoxCommand,LocalFateBoxOutcome {Result:LocalFateBoxStatus.Opened,Apply:true,Assets:not null} opened):
                return Create("FateBox",opened.SourceTemplate,opened.Consumed,[new(opened.RewardTemplate,opened.RewardCount)]);
            default:return null;
        }
    }

    private static IEnumerable<Reward> GiftRewards(LocalCommerceOutcome opened)
    {
        // 共享库存、契约和钱包都在抽取结果中。不能同时再记背包增量。
        if(!opened.GiftRewards.IsDefaultOrEmpty)
        {
            foreach(var row in opened.GiftRewards)
                yield return new(row.TemplateId,row.Count,Currency:row.Wallet switch
                {
                    {Gold:>0}=>"Gold",{Coin:>0}=>"Coin",{EventCera:>0}=>"EventCera",_=>null
                });
            yield break;
        }
        // 固定商城包和时装自选包分别保留本次授予的普通物品与特殊栏位。
        if(!opened.Grants.IsDefaultOrEmpty)
            foreach(var row in opened.Grants)yield return new(row.TemplateId,row.Granted);
        foreach(var row in opened.GiftSpecialGrants)yield return new(row.Template.TemplateId,1);
        if(opened.CargoStageGiftApplied)yield return new(LocalCargoStageGiftRules.ServiceId,1);
    }

    private static LocalBoxEvent? Create(string kind,uint template,long count,IEnumerable<Reward> rewards)
    {
        if(template==0||count is <=0 or >int.MaxValue)return null;
        var rows=rewards.ToArray();
        return rows.Length==0?null:new(kind,template,(int)count,JsonSerializer.Serialize(rows,Options));
    }
}
