using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>双方确认的是放入交易栏时看到的实例，不能用同格、同模板的另一件装备替换。</summary>
public sealed record LocalTradeOfferItem(LocalItemAsset Source,uint Count)
{
    public ushort Slot=>Source.Slot;
}
/// <summary>一方放进交易栏的全部东西：物品与金币。</summary>
public sealed record LocalTradeOffer(ImmutableArray<LocalTradeOfferItem> Items,uint Gold)
{
    public static LocalTradeOffer Empty { get; }=new([],0);
}
public enum LocalTradeError { None,Invalid,ItemChanged,NotTradable,ItemLocked,Timed,InsufficientGold,ReceiverFull,ReceiverGoldLimit,ReceiverWeight }
public sealed class LocalTradeRejectedException(LocalTradeError error,string reason) : Exception(reason)
{
    public LocalTradeError Error { get; }=error;
}
/// <summary>交易两侧在同一 SQLite 事务里提交时，一侧的输入（会话当前快照 + 要给出的东西）。</summary>
public sealed record LocalTradeSideInput(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalTradeOffer Give);
public sealed record LocalTradeSideResult(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
/// <summary>跨账号交易的唯一持久化入口：两侧扣除与入账在一个事务里，要么全成要么全不变，不会复制或丢失物品。</summary>
public interface ILocalTradeStore
{
    Task<(LocalTradeSideResult A,LocalTradeSideResult B)> CommitTradeAsync(LocalTradeSideInput a,LocalTradeSideInput b,CancellationToken token);
}

public static class LocalTradeRules
{
    public const int MaximumItems=24;
    /// <summary>能否放进交易栏：只允许背包里普通、无绑定、未锁、无时限、PVF 允许自由交易的物品。</summary>
    public static LocalTradeError Tradable(LocalItemAsset row,ILocalPlayerMailPolicy policy)
    {
        if(row.Location!=0 || LocalSharedMaterialRules.IsShared(row) || LocalItemRules.BagLocation(row.Template)!=0
            || row.Template.AccountCommonInventory || row.Template.FateCollection || row.Template.CashPackage || row.Template.CashPackageReward)
            return LocalTradeError.NotTradable;
        var definition=policy.Attachment(row.Template.TemplateId);
        if(definition is null || definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash)
            return LocalTradeError.NotTradable;
        if(row.Attributes.Locked)return LocalTradeError.ItemLocked;
        if(row.Attributes.ExpiresAt is not null || definition.LifetimeRestricted)return LocalTradeError.Timed;
        // 跨账号：只有 PVF 无交易限制的物品；账号绑定（Account）只能同账号邮寄，不能交易。
        if(!row.Detail.IsEmpty || row.Attributes.Binding!=0 || definition.Rule!=LocalMailAttachmentRule.Free)return LocalTradeError.NotTradable;
        return LocalTradeError.None;
    }

    /// <summary>
    /// 纯计算：A 给出 giveA、B 给出 giveB 后两侧的完整资产。给出的物品从来源背包扣除（拆分堆叠保留余量），
    /// 收到的物品按 PlanMailTransfer 同样的规则先叠加同类堆叠、再放进模板分类的第一个空格；
    /// 转移的实例一律换新身份（allocate），两侧可在同一事务里先删后插而不撞 UID。
    /// </summary>
    public static (LocalAssetsSnapshot A,LocalAssetsSnapshot B) Plan(LocalAccountSnapshot accountA,LocalAssetsSnapshot assetsA,LocalTradeOffer giveA,
        LocalAccountSnapshot accountB,LocalAssetsSnapshot assetsB,LocalTradeOffer giveB,ILocalPlayerMailPolicy policy,Func<Guid> allocate)
    {
        if(!assetsA.Current(accountA) || !assetsB.Current(accountB))throw new LocalEntryLeaseException();
        if(accountA.Selected!.Id==accountB.Selected!.Id && accountA.Account==accountB.Account)
            throw Reject(LocalTradeError.Invalid,"A character cannot trade with itself");
        var (restA,movingA)=Take(assetsA,giveA,policy);
        var (restB,movingB)=Take(assetsB,giveB,policy);
        var nextA=Finish(accountA,assetsA,restA,movingB,giveA.Gold,giveB.Gold,allocate);
        var nextB=Finish(accountB,assetsB,restB,movingA,giveB.Gold,giveA.Gold,allocate);
        return(nextA,nextB);
    }

    /// <summary>成交后每个交易格的物品落在哪个背包格。同格先占新建的行，叠加进旧堆的指向那一堆。</summary>
    public static (ushort TradeSlot,ushort BagSlot)[] Placed(LocalAssetsSnapshot before,LocalAssetsSnapshot after,
        IEnumerable<KeyValuePair<ushort,LocalTradeOfferItem>> received)
    {
        var held=LocalItemRules.All(before).Select(row=>row.InstanceId).ToHashSet();
        var bag=LocalItemRules.All(after).Where(row=>row.Location==0&&!LocalSharedMaterialRules.IsShared(row)).OrderBy(row=>row.Slot).ToArray();
        var used=new HashSet<ushort>();var result=new List<(ushort,ushort)>();
        foreach(var (slot,offer) in received)
        {
            var rows=bag.Where(row=>row.Template.TemplateId==offer.Source.Template.TemplateId).ToArray();
            var row=rows.FirstOrDefault(row=>!held.Contains(row.InstanceId)&&!used.Contains(row.Slot))
                ??rows.FirstOrDefault(row=>row.Template.Kind==LocalItemKind.Stackable);
            if(row is null)continue;
            used.Add(row.Slot);result.Add((slot,row.Slot));
        }
        return [..result];
    }

    private static (List<LocalItemAsset> Remaining,List<LocalItemAsset> Moving) Take(LocalAssetsSnapshot assets,LocalTradeOffer give,ILocalPlayerMailPolicy policy)
    {
        if(give.Items.IsDefault || give.Items.Length>MaximumItems || give.Items.Any(x=>x is null))throw Reject(LocalTradeError.Invalid,"Trade offer is malformed");
        if(give.Gold>assets.Gold)throw Reject(LocalTradeError.InsufficientGold,"Offered gold exceeds the wallet");
        var rows=LocalItemRules.All(assets).ToList();var moving=new List<LocalItemAsset>();
        foreach(var group in give.Items.GroupBy(x=>x.Slot))
        {
            var row=rows.SingleOrDefault(x=>x.Location==0 && x.Slot==group.Key);
            long total=group.Sum(x=>(long)x.Count);
            if(row is null || group.Any(x=>!LocalItemRules.Same(x.Source,row) || x.Count==0) || total>row.Count
                || row.Template.Kind!=LocalItemKind.Stackable && total!=1)
                throw Reject(LocalTradeError.ItemChanged,"Offered item no longer matches the held instance");
            var tradable=Tradable(row,policy);
            if(tradable!=LocalTradeError.None)throw Reject(tradable,"Offered item cannot be traded");
            rows.Remove(row);
            if(total<row.Count)rows.Add(row with {Count=checked(row.Count-(uint)total)});
            moving.Add(row with {Count=(uint)total});
        }
        return(rows,moving);
    }

    private static LocalAssetsSnapshot Finish(LocalAccountSnapshot account,LocalAssetsSnapshot before,List<LocalItemAsset> rows,
        List<LocalItemAsset> received,uint goldOut,uint goldIn,Func<Guid> allocate)
    {
        var added=new List<Guid>();
        foreach(var given in received)
        {
            // 整理锁按原主人的角色和格子保存，不随物品转移；带着走会与读回的行不一致，整笔回滚。
            var source=given.Attributes.NativeSortLocked?given with {Attributes=given.Attributes with {NativeSortLocked=false}}:given;
            uint left=source.Count;
            if(source.Template.Kind==LocalItemKind.Stackable)
                foreach(var row in rows.Where(x=>x.Location==0 && !LocalSharedMaterialRules.IsShared(x) && x.Slot<=LocalItemRules.BagLastSlot(x,before)
                    && LocalItemRules.Stack(x,source) && x.Count<LocalItemRules.StackCapacity(x.Template)).OrderBy(x=>x.Slot).ToArray())
                {
                    uint take=Math.Min(left,LocalItemRules.StackCapacity(row.Template)-row.Count);
                    rows[rows.IndexOf(row)]=row with {Count=checked(row.Count+take)};left-=take;if(left==0)break;
                }
            while(left>0)
            {
                ushort first=LocalItemRules.BagFirstSlot(source.Template),last=LocalItemRules.BagLastSlot(source.Template,before);
                int slot=first>last?-1:Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(x=>x.Location!=0 || x.Slot!=n),-1);
                if(slot<0)throw Reject(LocalTradeError.ReceiverFull,"Receiver inventory category is full");
                uint take=Math.Min(left,LocalItemRules.StackCapacity(source.Template));
                var placed=source with {InstanceId=allocate(),Location=0,Slot=checked((ushort)slot),Count=take};
                rows.Add(placed);added.Add(placed.InstanceId);left-=take;
            }
        }
        long gold=checked(before.Gold-goldOut+goldIn);
        if(gold<0 || gold>uint.MaxValue)throw Reject(LocalTradeError.ReceiverGoldLimit,"Trade gold overflows the wallet");
        var next=LocalItemRules.WithItems(before,rows) with {Gold=gold};
        foreach(var row in LocalItemRules.All(next).Where(x=>added.Contains(x.InstanceId)))LocalItemRules.Validate(row,next);
        try{LocalAssetCarryingRules.ValidateTransition(account,before,next);}
        catch(InvalidDataException ex) when(ex.Data.Contains(nameof(LocalAssetLimitKind)))
        {
            throw Reject(ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Gold?LocalTradeError.ReceiverGoldLimit:LocalTradeError.ReceiverWeight,ex.Message);
        }
        return next;
    }
    private static LocalTradeRejectedException Reject(LocalTradeError error,string reason)=>new(error,reason);
}

/// <summary>
/// 跨两个 GameSession 的成交协调：两侧各提交一条 <see cref="LocalTradeParkCommand"/>，命令在各自会话的串行
/// 循环里“停住”并交出当前快照；协调者确认双方都停住后执行单事务提交，再把新快照交还两侧发布。
/// 停住期间两个会话都不会执行别的资产命令，所以提交前读到的快照就是会话内最新状态。
/// </summary>
public sealed class LocalTradeCommit
{
    public sealed record Parked(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
    public static readonly TimeSpan ResultTimeout=TimeSpan.FromSeconds(30);
    private readonly TaskCompletionSource<Parked?>[] _parked=
        [new(TaskCreationOptions.RunContinuationsAsynchronously),new(TaskCreationOptions.RunContinuationsAsynchronously)];
    private readonly TaskCompletionSource<LocalTradeSideResult[]?> _result=new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<LocalTradeSideResult?> ParkAsync(int side,LocalAccountSnapshot account,LocalAssetsSnapshot assets,CancellationToken token)
    {
        _parked[side].TrySetResult(new(account,assets));
        var results=await _result.Task.WaitAsync(ResultTimeout,token);
        return results?[side];
    }
    public void Refuse(int side)=>_parked[side].TrySetResult(null);
    public async Task<Parked?[]> WaitParkedAsync(TimeSpan timeout)
    {
        try
        {
            var a=await _parked[0].Task.WaitAsync(timeout);var b=await _parked[1].Task.WaitAsync(timeout);
            return [a,b];
        }
        catch(TimeoutException){return [null,null];}
    }
    public void Complete(LocalTradeSideResult a,LocalTradeSideResult b)=>_result.TrySetResult([a,b]);
    public void Abort()=>_result.TrySetResult(null);
}
public sealed record LocalTradeParkCommand(LocalTradeCommit Commit,int Side) : SessionCommand;
public enum LocalTradeStatus { Committed,Aborted,Rejected }
public sealed record LocalTradeOutcome(LocalTradeStatus Result,LocalAccountSnapshot? Account,LocalAssetsSnapshot? Assets,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply && Account is not null && Assets is not null?[Account,Assets]:[];
}
public sealed class LocalTradeExecutor(ILocalAssetsStore store,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalTradeParkCommand park)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account is null || assets is null || !LocalEntryRules.Owns(account,context.SessionId)
            || !LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
        {
            park.Commit.Refuse(park.Side);
            return new("LocalTrade",new LocalTradeOutcome(LocalTradeStatus.Rejected,account,assets,Reason:"Trade requires the selected ready town owner"));
        }
        try
        {
            // 走路保存坐标只推进角色修订号，会话里的背包快照会落后，停住前按当前角色重读。
            if(!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            var result=await park.Commit.ParkAsync(park.Side,account,assets,token);
            return result is null
                ?new("LocalTrade",new LocalTradeOutcome(LocalTradeStatus.Aborted,account,assets))
                :new("LocalTrade",new LocalTradeOutcome(LocalTradeStatus.Committed,result.Account,result.Assets,Apply:true));
        }
        catch{park.Commit.Refuse(park.Side);throw;}
    }
}
