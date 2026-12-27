using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

// 自循环商店：玩家用 GM 上架的材料换点券、金币或物品。货架、流水和冻结都在独立的 self-loop.db，
// 只认账号 UID。底线是宁可玩家丢也不能复制：先占住兑换编号，再一次性扣和发，最后标记完成；结果不明的编号永久作废，不补发不重试。

/// <summary>Gear 只用在回收配方的材料里：Item 是 0–7 的品质，或者一件指定装备的编号。</summary>
public enum LocalSelfLoopKind : byte { Item,Gold,Cera,Gear }
public enum LocalSelfLoopLimit : byte { None,Daily,Weekly,Monthly,Lifetime }
public enum LocalSelfLoopState : byte { Pending,Done,Failed,Handled }

public sealed record LocalSelfLoopLine(LocalSelfLoopKind Kind,uint Item,string Name,uint Count);
/// <summary>Version 随每次修改加一。玩家按旧货架兑换会被拒绝，不会按新价格扣。</summary>
public sealed record LocalSelfLoopOffer(long Id,uint Version,bool OnSale,int Sort,LocalSelfLoopLine Cost,LocalSelfLoopLine Reward,
    LocalSelfLoopLimit Limit,uint LimitCount)
{
    /// <summary>GM 自建标签的编号，0 是没有分类。</summary>
    public long Tag {get;init;}
    /// <summary>能用这件商品的职业，每个职业占一位，全是 1 就是不分职业。</summary>
    public ushort Jobs {get;init;}=ushort.MaxValue;
    /// <summary>回收配方只出现在“回收”窗口，可以有几种材料，也可以有概率；商店商品只有一种，必定成功。</summary>
    public bool Recipe {get;init;}
    /// <summary>第一种以外的材料。</summary>
    public ImmutableArray<LocalSelfLoopLine> Extra {get;init;}=[];
    /// <summary>成功概率，单位是万分之一。没成功也会收走材料。</summary>
    public uint Chance {get;init;}=LocalSelfLoopRules.Certain;
    public ImmutableArray<LocalSelfLoopLine> Costs=>[Cost,..Extra];
}
public sealed record LocalSelfLoopTag(long Id,string Name);
public sealed record LocalSelfLoopExchange(Guid Id,long Uid,long Cid,string Account,string Character,long Offer,uint Version,uint Times,
    LocalSelfLoopLine Cost,LocalSelfLoopLine Reward,LocalSelfLoopState State,string Reason,DateTimeOffset Created)
{
    public ImmutableArray<LocalSelfLoopLine> Extra {get;init;}=[];
    public ImmutableArray<LocalSelfLoopLine> Costs=>[Cost,..Extra];
}
/// <summary>包里只有这四样。价格、限购、归属都由服务端决定。</summary>
public sealed record LocalSelfLoopCommand(Guid Id,uint Offer,uint Version,uint Times) : SessionCommand
{
    /// <summary>回收时由服务端按玩家点的那一格填好，包里不带。</summary>
    public ImmutableArray<LocalItemAsset> Gear {get;init;}=[];
}

/// <summary>可以直接给玩家看的拒绝原因。</summary>
public sealed class LocalSelfLoopRejectedException(string message) : Exception(message);

public interface ILocalSelfLoopStore
{
    /// <summary>账号和角色在存档里的固定编号，改名不变。</summary>
    (long Uid,long Cid)? Identity(string account,ushort character);
    LocalSelfLoopExchange? Find(Guid id);
    /// <summary>开关、冻结、上架、版本、限购都通过才返回商品，否则抛 <see cref="LocalSelfLoopRejectedException"/>。</summary>
    LocalSelfLoopOffer Check(long uid,LocalSelfLoopCommand command);
    /// <summary>在同一事务里再检查一遍并占住编号。返回后必须已经落盘。</summary>
    void Reserve(LocalSelfLoopExchange exchange);
    void Finish(Guid id);
    void Fail(Guid id,string reason);
    void Freeze(long uid,Guid exchange,string reason);
}

public static class LocalSelfLoopRules
{
    public const uint MaximumTimes=9999,MaximumPieces=100,Certain=10000;
    public const int MaximumMaterials=6;
    public static readonly ImmutableArray<string> Grades=["普通","高级","稀有","神器","史诗","勇者","传说","神话"];

    /// <summary>批量处理只碰普通装备栏里没锁定、没打造、没附魔、没限时、没开封过的装备。一键出售、分解和回收共用。</summary>
    public static bool Untouched(LocalItemAsset row)
        =>row.Location==0&&row.Slot is >=9 and <=64&&row.Count==1&&row.Template.Kind!=LocalItemKind.Stackable
            &&row.Attributes is {Locked:false,NativeSortLocked:false,Reinforcement:0,Forge:0,AmplificationType:0,AmplificationValue:0,Enchantment:0,ExpiresAt:null}
            &&(!row.Template.InitialSealed||row.Attributes.Binding!=0)
            &&row.Raw119[10]==0&&row.Raw119[19]==0&&row.Raw119[20]==0&&row.Raw119[21]==0&&row.Raw119[0x57]==0;

    public static LocalSelfLoopLine Total(LocalSelfLoopLine line,uint times)
    {
        ulong total=(ulong)line.Count*times;
        if(total==0||total>int.MaxValue)throw new LocalSelfLoopRejectedException("一次兑换的数量太多。");
        return line with {Count=(uint)total};
    }
    public static string Text(LocalSelfLoopLine line)=>line is {Kind:LocalSelfLoopKind.Item or LocalSelfLoopKind.Gear,Count:1}?line.Name:$"{line.Name} ×{line.Count:N0}";
    public static string Text(IEnumerable<LocalSelfLoopLine> lines)=>string.Join('+',lines.Select(Text));
    /// <summary>每一次单独掷，返回成功了几次。</summary>
    public static uint Roll(uint chance,uint times)
    {
        if(chance>=Certain)return times;
        uint won=0;for(uint n=0;n<times;n++)if(RandomNumberGenerator.GetInt32((int)Certain)<chance)won++;
        return won;
    }
    /// <param name="reward">数量为 0 就是没成功，只收材料。</param>
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,IReadOnlyList<LocalSelfLoopLine> costs,LocalSelfLoopLine reward,
        Func<uint,LocalItemTemplate?> items,Func<uint,LocalGiftSpecialProduct?>? specials,DateTimeOffset now,out LocalCharacter character,ImmutableArray<LocalItemAsset> gear=default)
    {
        character=account.Selected!;
        var debits=Recycled(before,costs,gear);long gold=0,cera=0;
        foreach(var cost in costs)switch(cost.Kind)
        {
            case LocalSelfLoopKind.Gold:if(before.Gold<cost.Count)throw Short(cost);gold-=cost.Count;break;
            case LocalSelfLoopKind.Cera:if(before.Cera<cost.Count)throw Short(cost);cera-=cost.Count;break;
            case LocalSelfLoopKind.Item:debits=debits.AddRange(Debits(before,cost,now));break;
        }
        var grants=ImmutableArray<LocalAssetGrant>.Empty;
        if(reward.Count!=0)switch(reward.Kind)
        {
            case LocalSelfLoopKind.Gold:gold+=reward.Count;break;
            case LocalSelfLoopKind.Cera:cera+=reward.Count;break;
            default:
                if(items(reward.Item) is {} template)grants=Grants(template,reward.Count,now);
                else if(specials?.Invoke(reward.Item) is {} special)
                    character=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,Specials(character,special,reward.Count,now))};
                else throw new LocalSelfLoopRejectedException("这件商品暂时不能发放，请联系 GM。");
                break;
        }
        return LocalAssetMutations.PlanChange(account,before,debits,grants,new(Gold:gold,Cera:cera),null,character);
    }
    private static LocalSelfLoopRejectedException Short(LocalSelfLoopLine cost)=>new($"{cost.Name}不够，需要 {cost.Count}。");
    /// <summary>只从背包里扣，仓库、上锁和过期的不算；快到期的先扣。</summary>
    private static ImmutableArray<LocalAssetDebit> Debits(LocalAssetsSnapshot before,LocalSelfLoopLine cost,DateTimeOffset now)
    {
        var result=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint left=cost.Count;
        foreach(var row in LocalItemRules.All(before).Where(row=>row.Template.TemplateId==cost.Item&&row.Template.Kind==LocalItemKind.Stackable
                &&row.Location==(row.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(row.Template))
                &&!row.Attributes.Locked&&(row.Attributes.ExpiresAt is not {} end||end>now.ToUnixTimeSeconds()))
            .OrderBy(row=>row.Attributes.ExpiresAt??long.MaxValue).ThenBy(row=>row.Slot))
        {
            uint take=Math.Min(left,row.Count);result.Add(new(row.InstanceId,take,row));
            if((left-=take)==0)return result.ToImmutable();
        }
        throw Short(cost);
    }
    /// <summary>只扣玩家当时看到的那几件，换过格子或者动过都整单拒绝。</summary>
    private static ImmutableArray<LocalAssetDebit> Recycled(LocalAssetsSnapshot before,IReadOnlyList<LocalSelfLoopLine> costs,ImmutableArray<LocalItemAsset> gear)
    {
        var wanted=costs.Where(row=>row.Kind==LocalSelfLoopKind.Gear).ToArray();
        if(gear.IsDefault)gear=[];
        // 品质由“回收”窗口挑好，指定装备再核对一遍件数。
        if(wanted.FirstOrDefault(cost=>cost.Item>=Grades.Length&&gear.Count(row=>row.Template.TemplateId==cost.Item)!=cost.Count) is {} missing)throw Short(missing);
        if(gear.Length!=wanted.Sum(cost=>cost.Count))throw new LocalSelfLoopRejectedException("装备要在“回收”窗口里交。");
        var rows=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);
        if(!gear.All(row=>Untouched(row)&&rows.TryGetValue(row.InstanceId,out var now)&&LocalItemRules.Same(now,row)))
            throw new LocalSelfLoopRejectedException("背包刚刚变过，没有回收，请重新选。");
        return gear.Select(row=>new LocalAssetDebit(row.InstanceId,1,row)).ToImmutableArray();
    }
    private static uint Quality()=>(uint)RandomNumberGenerator.GetInt32(1,999_999_999);
    private static void Pieces(uint count)
    {if(count>MaximumPieces)throw new LocalSelfLoopRejectedException($"装备、时装和宠物一次最多兑换 {MaximumPieces} 件。");}
    private static ImmutableArray<LocalAssetGrant> Grants(LocalItemTemplate template,uint count,DateTimeOffset now)
    {
        LocalAssetGrant One(uint amount,uint quality)=>template.PvfGiftItem||template.CashPackage||template.CashPackageReward
            ?LocalGiftBoxRules.Grant(template,amount,now,quality):new(template,amount,new(quality,template.MaximumDurability));
        if(template.Kind==LocalItemKind.Stackable)return [One(count,0)];
        Pieces(count);
        return Enumerable.Range(0,(int)count).Select(_=>One(1,Quality())).ToImmutableArray();
    }
    private static ImmutableArray<LocalSpecialAssetGrant> Specials(LocalCharacter character,LocalGiftSpecialProduct product,uint count,DateTimeOffset now)
    {
        Pieces(count);
        // 放不下时整单拒绝，不拆开发。
        var bag=LocalSpecialAssetsRules.Bag(product.Template.Kind,character.Gameplay.SpecialAssets.AvatarExpansion);
        if(count>bag.Last-bag.First+1-character.Gameplay.SpecialAssets.Items.Count(row=>row.Location==bag.List&&row.Slot>=bag.First&&row.Slot<=bag.Last))
            throw new LocalSelfLoopRejectedException("背包放不下，请先整理。");
        byte ability=0;
        if(product.Template.Kind==LocalSpecialItemKind.Avatar)
            ability=product.Abilities.Where(row=>row.Key!=255&&(row.Value&product.Template.UsableJobs)!=0).OrderBy(row=>row.Key)
                .Select(row=>(byte?)row.Key).FirstOrDefault()??throw new LocalSelfLoopRejectedException("这件时装暂时不能发放，请联系 GM。");
        return Enumerable.Range(0,(int)count).Select(_=>LocalGiftSpecialRewards.Create(product,ability,now,Quality())).ToImmutableArray();
    }

    /// <summary>提交前的总账：全部货币和每一种物品的总数，变化必须正好等于这次的扣和发。</summary>
    public static bool Balanced(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAccountSnapshot nextAccount,LocalAssetsSnapshot next,
        IReadOnlyList<LocalSelfLoopLine> costs,LocalSelfLoopLine reward,ImmutableArray<LocalItemAsset> gear=default)
    {
        var change=Totals(nextAccount,next);
        foreach(var row in Totals(account,before))change[row.Key]=change.GetValueOrDefault(row.Key)-row.Value;
        void Undo(LocalSelfLoopLine line,long sign)
        {var key=(line.Kind.ToString(),line.Kind==LocalSelfLoopKind.Item?line.Item:0u);change[key]=change.GetValueOrDefault(key)+sign*line.Count;}
        if(!gear.IsDefault)foreach(var row in gear)Undo(new(LocalSelfLoopKind.Item,row.Template.TemplateId,"",1),1);
        foreach(var cost in costs)if(cost.Kind!=LocalSelfLoopKind.Gear)Undo(cost,1);
        Undo(reward,-1);
        return change.Values.All(value=>value==0);
    }
    private static Dictionary<(string,uint),long> Totals(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        var total=new Dictionary<(string,uint),long>
        {
            [(nameof(LocalSelfLoopKind.Gold),0)]=assets.Gold,[(nameof(LocalSelfLoopKind.Cera),0)]=assets.Cera,[("Coin",0)]=assets.Coin,
            [("CargoGold",0)]=assets.AccountCargoGold,[("Mileage",0)]=assets.Mileage
        };
        void Add(uint id,long count)=>total[(nameof(LocalSelfLoopKind.Item),id)]=checked(total.GetValueOrDefault((nameof(LocalSelfLoopKind.Item),id))+count);
        foreach(var row in LocalItemRules.All(assets))Add(row.Template.TemplateId,row.Count);
        foreach(var row in account.Selected!.Gameplay.SpecialAssets.Items)Add(row.Template.TemplateId,1);
        return total;
    }
}

internal static class LocalSelfLoopExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,ILocalSelfLoopStore? shop,Func<uint,LocalItemTemplate?> items,
        Func<uint,LocalGiftSpecialProduct?>? specials,LocalSelfLoopCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status,string reason)=>new("LocalSelfLoop",new LocalGmOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {Gameplay.Initialized:true} character)
            return Result(LocalGmStatus.LeaseLost,"请先选择角色进入游戏。");
        if(shop is null)return Result(LocalGmStatus.Rejected,"自循环商店没有开放。");
        try
        {
            if(command.Id==Guid.Empty||command.Times is 0 or >LocalSelfLoopRules.MaximumTimes)
                return Result(LocalGmStatus.Rejected,"兑换数量无效。");
            if(shop.Identity(account.Account,character.Id) is not {} who)return Result(LocalGmStatus.Rejected,"当前存档不支持自循环商店。");
            if(shop.Find(command.Id) is {} prior)
            {
                if(prior.Uid!=who.Uid||prior.Cid!=who.Cid||prior.Offer!=command.Offer||prior.Version!=command.Version||prior.Times!=command.Times)
                    return Result(LocalGmStatus.Rejected,"兑换编号重复，请重新打开商店。");
                return prior.State switch
                {
                    LocalSelfLoopState.Done=>Result(LocalGmStatus.Replay,"这次兑换已经完成，不会重复发放。"),
                    LocalSelfLoopState.Handled=>Result(LocalGmStatus.Rejected,"这次兑换已经由 GM 处理。"),
                    LocalSelfLoopState.Failed=>Result(LocalGmStatus.Rejected,"这次兑换没有成功，也没有扣东西，请重新兑换。"),
                    _=>Result(LocalGmStatus.Rejected,"这次兑换的结果待核对，请联系 GM，编号 "+Short(command.Id)+"。")
                };
            }
            var offer=shop.Check(who.Uid,command);
            if(account.Phase!=LocalEntryPhase.TownReady||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Result(LocalGmStatus.Rejected,"请在城镇里兑换。");
            var costs=offer.Costs.Select(row=>LocalSelfLoopRules.Total(row,command.Times)).ToImmutableArray();var reward=LocalSelfLoopRules.Total(offer.Reward,command.Times);
            assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
            var now=DateTimeOffset.UtcNow;
            // 先按全部成功算一遍，背包放不下就整单拒绝，不会先收走材料；然后才掷概率。
            var planned=LocalSelfLoopRules.Plan(account,assets,costs,reward,items,specials,now,out var next,command.Gear);
            uint won=LocalSelfLoopRules.Roll(offer.Chance,command.Times);
            if(won<command.Times)
            {
                reward=reward with {Count=offer.Reward.Count*won};
                planned=LocalSelfLoopRules.Plan(account,assets,costs,reward,items,specials,now,out next,command.Gear);
            }
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            Write? guarded=null;
            try
            {
                bool balanced=LocalSelfLoopRules.Balanced(account,assets,write.ProposedAccount,write.ProposedAssets,costs,reward,command.Gear);
                if(balanced)
                    try{LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);}
                    catch(InvalidDataException){balanced=false;}
                if(!balanced)
                {
                    write.Dispose();
                    shop.Freeze(who.Uid,command.Id,$"提交前对账不符：商品 {offer.Id}，{LocalSelfLoopRules.Text(costs)} 换 {LocalSelfLoopRules.Text(reward)}。已取消，没有扣也没有发。");
                    return Result(LocalGmStatus.Rejected,"兑换已暂停，请联系 GM。");
                }
                shop.Reserve(new(command.Id,who.Uid,who.Cid,account.Account,character.Name,offer.Id,offer.Version,command.Times,costs[0],reward,
                    LocalSelfLoopState.Pending,"",now){Extra=costs[1..]});
                guarded=new(write,shop,command.Id);
                var success=new CommandEffect("LocalSelfLoop",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,
                    Id:reward.Item,Count:reward.Count,Reason:won==0?$"没有成功，材料已经收走：{LocalSelfLoopRules.Text(costs)}。"
                        :$"{(offer.Recipe?"回收":"兑换")}成功{(won<command.Times?$" {won}/{command.Times} 次":"")}：{LocalSelfLoopRules.Text(costs)} → {LocalSelfLoopRules.Text(reward)}。",Apply:true)
                    {RefreshSpecialAssets=!ReferenceEquals(next,character)});
                return new("LocalSelfLoop",Prepared:new LocalDungeonPreparedEffect(guarded,success,
                    Result(LocalGmStatus.PersistenceFailure,"没有兑换成功，也没有扣东西，请稍后再试。")));
            }
            catch{if(guarded is null)write.Dispose();else guarded.Dispose();throw;}
        }
        catch(LocalSelfLoopRejectedException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost,"角色状态已变化，请重新兑换。");}
        catch(LocalEntryPersistenceException){return Result(LocalGmStatus.PersistenceFailure,"没有兑换成功，也没有扣东西，请稍后再试。");}
        catch(InvalidDataException error)
        {return Result(LocalGmStatus.Rejected,error.Message==LocalAssetMutations.DestinationFullReason?"背包放不下，请先整理。":"超出携带上限，没有兑换，也没有扣东西。");}
        // 走到这里都还没有提交存档，商店库读写失败只会少换一次。
        catch(System.Data.Common.DbException)
        {return Result(LocalGmStatus.PersistenceFailure,"商店暂时用不了，没有兑换，也没有扣东西。");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"一次兑换的数量太多。");}
    }
    public static string Short(Guid id)=>id.ToString("N")[..8].ToUpperInvariant();

    /// <summary>存档提交与流水状态的先后。提交结果不明时保持“待核对”，绝不标成失败，更不重发。</summary>
    private sealed class Write(IPreparedLocalAssetsWrite inner,ILocalSelfLoopStore shop,Guid id) : IPreparedLocalAssetsWrite
    {
        private bool attempted,disposed;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>inner.BattlePassProgress;
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public void Commit()
        {
            attempted=true;
            try{inner.Commit();}
            catch(LocalEntryPersistenceException){Settle(()=>shop.Fail(id,"存档没有写入，已退回。"));throw;}
            Settle(()=>shop.Finish(id));
        }
        // 流水写不进去时留在“待核对”，不能影响已经定下来的存档结果。
        private static void Settle(Action write){try{write();}catch(Exception){ }}
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            try{inner.Dispose();}
            finally{if(!attempted)Settle(()=>shop.Fail(id,"兑换中断，没有写入存档。"));}
        }
    }
}
