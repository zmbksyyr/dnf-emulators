using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

// 商城积分（账号级钱包字段 LocalAssetsSnapshot.Mileage）。
// 成品服抓包 20261217-145343：点券消费按实际扣除额 1% 向下取整返还；积分商店 C64 首字节 01 按目录价扣积分；
// 积分魔袋（[action type] `[add mileage]` N）经 C507 action72 使用后 +N。
public sealed record LocalMileageOffer(uint Sku,uint TemplateId,uint Count,uint Price)
{
    public ImmutableArray<LocalMileageLimit> Limits {get;init;}=[];
}
/// <summary>账号限购。Key 是 [buy restrict item] 的限制编号；[purchasing limit] 没有编号，用 SKU 当键，终身有效。</summary>
public sealed record LocalMileageLimit(uint Key,LocalCashPurchasePeriod Period,uint Count);
public interface ILocalMileageCatalog
{
    LocalMileageOffer? Find(uint sku);
    /// <summary>物品的 [add mileage] 数值；不是积分魔袋返回 0。</summary>
    uint BagAmount(uint templateId);
}
public sealed record LocalMileageBuyCommand(ushort Sequence,ImmutableArray<uint> Skus,string OperationId) : SessionCommand;
public sealed record LocalMileageBagCommand(ushort Sequence,ushort Slot,string OperationId) : SessionCommand;
public sealed record LocalMileageStageCommand(ushort Sequence,int Stage,string OperationId,int? Achievement=null) : SessionCommand;
// 37.9.13.0 RVA 001FCF40. 独立成就按已领档数读取下一组目标和积分。
public sealed record LocalMileageAchievement(int Id,int Progress,int Claimed);
public sealed record LocalMileageAchievementRule(int Id,int Objective,ImmutableArray<(int Goal,int Mileage)> Rewards);
/// <summary>账号积分任务：每行进度、已领任务位、已领里程碑位。</summary>
public sealed record LocalMileageMissionState(ImmutableArray<int> Progress,int Claimed,int Stages)
{
    public ImmutableArray<LocalMileageAchievement> Achievements {get;init;}=[];
    public int Points=>Enumerable.Range(0,LocalMileageRules.MissionPoints.Length).Where(i=>(Claimed>>i&1)!=0).Sum(i=>LocalMileageRules.MissionPoints[i]);
    public bool CanClaimStage(int stage)=>stage>=0&&stage<LocalMileageRules.Stages.Length&&(Stages>>stage&1)==0
        &&Points>=LocalMileageRules.Stages[stage].Points;
}
public interface ILocalMileageStageStore
{
    Task<LocalMileageMissionState> ReadMileageStateAsync(LocalAccountSnapshot account,CancellationToken token);
    int AchievementReward(LocalMileageMissionState state,int id,int stage);
    ValueTask<IPreparedLocalAssetsWrite> PrepareMileageAchievementAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,int id,int stage,CancellationToken token);
    /// <summary>里程碑领取位与钱包积分在同一事务内提交。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareMileageStageAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,int stage,CancellationToken token);
}
public enum LocalMileageStatus { Bought,BagUsed,StageClaimed,Rejected,InsufficientMileage,LeaseLost,PersistenceFailure }
public sealed record LocalMileageOutcome(LocalMileageStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    long Before=0,long After=0,string? Reason=null,bool Apply=false) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool RefreshSpecialAssets {get;init;}
    public LocalAssetsSnapshot? BeforePurchase {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:[Account,Assets];
}
internal sealed record LocalMileageAudit(string Version,string Account,ushort Character,string Kind,ImmutableArray<uint> Skus,
    ImmutableArray<uint> Templates,long Before,long Delta);

public static class LocalMileageRules
{
    public const string ReceiptPrefix="mileage:";
    public const uint BagAction=72;
    // chn_mileageshopmission.etc：十个任务的点数，以及累计点数里程碑（点数、积分）。
    public static readonly ImmutableArray<int> MissionPoints=[100,150,120,50,150,120,100,150,80,150];
    public static readonly ImmutableArray<(int Points,int Mileage)> Stages=[(200,50),(400,100),(600,150),(800,200)];
    // PVF 的限制编号都是几百以内的小数，积分商品 SKU 从一百万起，两者不会撞。
    public static bool IsProductKey(uint key)=>key is >=1_000_000 and <=int.MaxValue;
    /// <summary>限购计数变化是否由本次新增的积分购买回执带来。</summary>
    public static bool Purchased(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
        =>LocalReceiptAdditions.Enumerate(before,next,prefix:ReceiptPrefix).Any();
    public static ImmutableDictionary<uint,LocalCashPurchaseCount> Count(ImmutableDictionary<uint,LocalCashPurchaseCount> purchases,
        LocalMileageOffer offer,DateTimeOffset now)
    {
        foreach(var limit in offer.Limits)
        {
            var window=LocalCashPurchaseLimits.Resolve(limit.Period,now,purchases.GetValueOrDefault(limit.Key));
            if(window.Future)throw new InvalidDataException("Mileage purchase period cannot move backwards");
            if(window.Used>=limit.Count)throw new InvalidDataException("Mileage purchase limit is reached");
            purchases=purchases.SetItem(limit.Key,new(window.Start,checked(window.Used+1)));
        }
        return purchases;
    }
    public static long Earn(long ceraSpent)=>ceraSpent<=0?0:ceraSpent/100;

    /// <summary>通用资产校验：积分只能按点券消费返还，或由本次新增的积分审计回执说明。</summary>
    public static void ValidateTransition(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(next.Mileage==before.Mileage)return;
        if(next.Mileage is <0 or >int.MaxValue)throw new InvalidDataException("Mileage is outside its native range");
        long delta=next.Mileage-before.Mileage;
        var audits=LocalReceiptAdditions.Enumerate(before,next,prefix:ReceiptPrefix).ToArray();
        if(audits.Length==0)
        {
            if(delta>0&&next.Cera<before.Cera&&delta==Earn(before.Cera-next.Cera))return;
            throw new InvalidDataException("Mileage changes require CERA spending or their dedicated mileage audit");
        }
        if(audits.Length!=1)throw new InvalidDataException("Mileage change carries more than one audit");
        var audit=JsonSerializer.Deserialize<LocalMileageAudit>(audits[0].Value.Input)
            ??throw new InvalidDataException("Mileage audit input is absent");
        if(audit.Before!=before.Mileage||audit.Delta!=delta||next.Cera!=before.Cera)
            throw new InvalidDataException("Mileage audit differs from the planned wallet change");
    }
}

/// <summary>积分商店购买与积分魔袋：扣/加积分与发放道具在同一个资产事务内提交，带审计回执防重放。</summary>
public sealed class LocalMileageExecutor(ILocalAssetsStore store,ILocalMileageCatalog catalog,Func<uint,LocalItemTemplate?> items,
    Func<uint,LocalGiftSpecialProduct?> specialItems,ICommandExecutor inner,Func<DateTimeOffset>? clock=null) : ICommandExecutor
{
    private const string Version="LocalMileage/v1";
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalMileageBuyCommand or LocalMileageBagCommand or LocalMileageStageCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalMileageStatus status,string? reason=null)=>new("LocalMileage",
            new LocalMileageOutcome(status,account,before,before?.Mileage??0,before?.Mileage??0,reason));
        try
        {
            if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalMileageStatus.LeaseLost);
            if(account.Selected is not {Gameplay.Initialized:true} character||before is null||!before.Current(account)||account.Phase!=LocalEntryPhase.TownReady)
                return Result(LocalMileageStatus.Rejected,"Mileage requires a loaded town character");
            var now=(clock??(()=>DateTimeOffset.UtcNow))();
            string operation=command switch{LocalMileageBuyCommand b=>b.OperationId,LocalMileageStageCommand s=>s.OperationId,
                _=>((LocalMileageBagCommand)command).OperationId};
            if(!Guid.TryParse(operation,out Guid operationId)||operationId==Guid.Empty)return Result(LocalMileageStatus.Rejected,"Mileage intent has no identity");
            string key=LocalMileageRules.ReceiptPrefix+operationId.ToString("N");
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var specials=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
            var debits=ImmutableArray<LocalAssetDebit>.Empty;long delta;string kind;ImmutableArray<uint> skus=[];var purchases=before.CashPurchases;var templates=ImmutableArray.CreateBuilder<uint>();
            if(command is LocalMileageBuyCommand buy)
            {
                kind="buy";skus=buy.Skus;
                if(skus.IsDefaultOrEmpty||skus.Length>16)return Result(LocalMileageStatus.Rejected,"Mileage cart is empty or too large");
                long price=0;int n=0;
                foreach(uint sku in skus)
                {
                    var offer=catalog.Find(sku);if(offer is null)return Result(LocalMileageStatus.Rejected,$"Unknown mileage product {sku}");
                    purchases=LocalMileageRules.Count(purchases,offer,now);
                    price=checked(price+offer.Price);templates.Add(offer.TemplateId);
                    if(items(offer.TemplateId) is {} template)
                    {
                        if(!LocalItemRules.ValidTemplate(template))return Result(LocalMileageStatus.Rejected,"Mileage product template is invalid");
                        grants.Add(template.PvfGiftItem||template.CashPackage||template.CashPackageReward
                            ?LocalGiftBoxRules.Grant(template,offer.Count,now,Quality(operationId,template,n))
                            :new(template,offer.Count,new(Quality(operationId,template,n),template.MaximumDurability)));
                    }
                    else if(specialItems(offer.TemplateId) is {} product)
                    {
                        var special=product.Template;
                        if(!LocalSpecialAssetsRules.ValidTemplate(special))return Result(LocalMileageStatus.Rejected,"Mileage special product is invalid");
                        byte ability=0;
                        if(special.Kind==LocalSpecialItemKind.Avatar)
                        {
                            var abilities=product.Abilities.Where(row=>row.Key!=255&&(row.Value&special.UsableJobs)!=0).OrderBy(row=>row.Key).ToArray();
                            if(abilities.Length==0)return Result(LocalMileageStatus.Rejected,"Mileage avatar has no legal ability for this job");
                            ability=abilities[0].Key;
                        }
                        for(uint i=0;i<offer.Count;i++)specials.Add(LocalGiftSpecialRewards.Create(product,ability,now,Quality(operationId,null,n*64+(int)i)));
                    }
                    else return Result(LocalMileageStatus.Rejected,$"Mileage product {offer.TemplateId} is not in this PVF");
                    n++;
                }
                if(before.Mileage<price)return new("LocalMileage",new LocalMileageOutcome(LocalMileageStatus.InsufficientMileage,account,before,before.Mileage,before.Mileage,"Insufficient mileage"));
                delta=-price;
            }
            else if(command is LocalMileageStageCommand {Achievement:int id} achievement)
            {
                var ledger=(ILocalMileageStageStore)store;
                var state=await ledger.ReadMileageStateAsync(account,token);
                delta=ledger.AchievementReward(state,id,achievement.Stage);
                kind=$"achievement:{id}:{achievement.Stage}";
            }
            else if(command is LocalMileageStageCommand claim)
            {
                if(claim.Stage<0||claim.Stage>=LocalMileageRules.Stages.Length)return Result(LocalMileageStatus.Rejected,"Unknown mileage stage");
                kind="stage";delta=LocalMileageRules.Stages[claim.Stage].Mileage;
            }
            else
            {
                var bag=(LocalMileageBagCommand)command;kind="bag";
                var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==bag.Slot)
                    ??throw new InvalidDataException("Mileage bag source is absent");
                if(source.Attributes.Locked)return Result(LocalMileageStatus.Rejected,"Mileage bag is locked");
                uint amount=catalog.BagAmount(source.Template.TemplateId);
                if(amount==0||source.Count==0)return Result(LocalMileageStatus.Rejected,"Item is not a mileage bag");
                if(source.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds())return Result(LocalMileageStatus.Rejected,"Mileage bag has expired");
                templates.Add(source.Template.TemplateId);
                debits=[new(source.InstanceId,1,source)];delta=amount;
            }
            long after=checked(before.Mileage+delta);
            if(after is <0 or >int.MaxValue)return Result(LocalMileageStatus.Rejected,"Mileage would leave its native range");
            string input=JsonSerializer.Serialize(new LocalMileageAudit(Version,account.Account,character.Id,kind,skus,templates.ToImmutable(),before.Mileage,delta));
            string result=JsonSerializer.Serialize(new{after});
            if(before.Receipts.ContainsKey(key))return Result(LocalMileageStatus.Rejected,"Mileage intent was already committed");
            var nextCharacter=specials.Count==0?character:character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,specials.ToImmutable())};
            var planned=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),new(),new(key,input,result),nextCharacter) with {Mileage=after,CashPurchases=purchases};
            var write=command is LocalMileageStageCommand {Achievement:int achievementId} reward
                ?await ((ILocalMileageStageStore)store).PrepareMileageAchievementAsync(account,before,planned,achievementId,reward.Stage,token)
                :command is LocalMileageStageCommand row
                ?await ((ILocalMileageStageStore)store).PrepareMileageStageAsync(account,before,planned,row.Stage,token)
                :await store.PrepareGameplayChangeAsync(account,before,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,nextCharacter,planned);
                var status=command switch{LocalMileageBuyCommand=>LocalMileageStatus.Bought,LocalMileageStageCommand=>LocalMileageStatus.StageClaimed,_=>LocalMileageStatus.BagUsed};
                var success=new CommandEffect("LocalMileage",new LocalMileageOutcome(status,write.ProposedAccount,write.ProposedAssets,before.Mileage,after,Apply:true)
                    {RefreshSpecialAssets=specials.Count!=0,BeforePurchase=status==LocalMileageStatus.Bought?before:null});
                return new("LocalMileage",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalMileageStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalMileageStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalMileageStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalMileageStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalMileageStatus.Rejected,"Mileage overflow");}
    }
    private static uint Quality(Guid operation,LocalItemTemplate? template,int index)
    {
        if(template is {Kind:LocalItemKind.Stackable})return 0;
        byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"mileage:{operation:N}:{template?.ResourceHash}:{index}"));
        return 1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
    }
}
