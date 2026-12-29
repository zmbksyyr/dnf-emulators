using System.Collections.Immutable;

namespace Serve100.Game;

// 37.9.13.0 chn_harvest2017.evt and FreshRoot Activities03/GoldenDust.Pvf.cs.
public static class LocalGoldenDustRules
{
    public const ushort Event=2403;
    public const uint Shop=400000030,Npc=20472,Light=490009751,Sand=490009248;
    private const uint BlackEye=490009250;
    private static readonly uint[] Pairs=[
        490009736,490009737,490009738,490009739,490009740,
        490009737,490009741,490009742,490009743,490009744,
        490009738,490009742,490009745,490009746,490009747,
        490009739,490009743,490009746,490009748,490009749,
        490009740,490009744,490009747,490009749,490009750];
    public static uint Milestone(int count)=>count switch
    {
        5=>490009802,10=>490009803,20=>490009804,40=>490009805,70=>490009770,100=>490009771,_=>0
    };
    public static IEnumerable<uint> RewardTemplates=>Enumerable.Range(490009248,7).Append(490009487).Concat(Enumerable.Range(490009736,70))
        .Select(id=>(uint)id);

    public static uint Prize(uint first,uint second)
    {
        if(first is <BlackEye or >490009254||second is <BlackEye or >490009254)
            throw LocalUseItemRules.Refuse("请选择两颗狮身人面像的眼瞳。");
        return Pairs[5*(first-BlackEye)+second-BlackEye];
    }

    public static uint OpenCost(uint id)=>id switch {Sand=>9,>=490009772 and <=490009786=>4,_=>1};

    // The stock material and quota ledger handles C21 including weekly reset, retries and inventory projection.
    public static void RequireShop(LocalCharacter actor,LocalNpcPurchaseProof proof,LocalNpcOffer offer)
    {
        var buy=proof.Request;
        if(buy.Shop!=Shop||buy.Npc!=Npc||buy.Kind!=0||proof.Dungeon!=null||!LocalSideEvents.InEventInn(actor)
            ||!LocalFestivalCalendar.Active(Event,proof.PurchasedAt.ToUnixTimeSeconds()))
            throw LocalUseItemRules.Refuse("请在活动期间前往赛丽亚房间找探险迷妹兑换。");
        if(buy.Count>999||buy.Count==0&&!offer.Equipment)
            throw LocalUseItemRules.Refuse("请检查兑换数量。");
        (uint cost,uint limit,bool weekly)=buy.Template switch
        {
            400390008=>(40u,1u,false),490009752=>(20u,3u,false),490009753=>(20u,2u,false),
            490009754=>(15u,2u,false),490009755=>(10u,1u,true),490009756=>(3u,2u,true),490009759=>(1u,0u,false),
            _=>throw LocalUseItemRules.Refuse("该商品不属于探险迷妹的商店。")
        };
        var period=weekly?LocalCashPurchasePeriod.Weekly:LocalCashPurchasePeriod.Lifetime;
        if(offer.TemplateId!=buy.Template||offer.Equipment!=(buy.Template==400390008)
            ||offer.Purchase is not {Payments:[{Template.TemplateId:Light} payment]} rule||payment.Count!=cost
            ||rule.Limit!=(limit==0?null:new LocalNpcPurchaseLimit(true,period,limit))||!rule.AdditionalLimits.IsEmpty)
            throw LocalUseItemRules.Refuse("兑换商品的材料或限购配置不完整。");
    }
}

public sealed record LocalGoldenDustState(int Prayers,string Version);
public sealed record LocalGoldenDustCommand(ushort Sequence,int First,int Second,bool Query=false):SessionCommand;
// FreshRoot GoodsReplay.cs keeps successful requests until the 16-bit sequence can wrap.
// Other purchases and prayers change the inventory revision but cannot invalidate this history.
public sealed record LocalGoldenDustReplay(long Epoch):IModuleState
{
    private ImmutableDictionary<(ushort Actor,LocalGoldenDustCommand Request),long> Seen {get;init;}
        =ImmutableDictionary<(ushort,LocalGoldenDustCommand),long>.Empty;
    internal LocalGoldenDustReplay Record(ushort actor,LocalGoldenDustCommand request,long frame)
    {
        var key=(actor,request);
        if(Seen.TryGetValue(key,out long prior)&&frame-prior<=ushort.MaxValue)
            throw LocalUseItemRules.Refuse("该次祈愿已完成。");
        var current=Seen.RemoveRange(Seen.Where(row=>frame-row.Value>ushort.MaxValue).Select(row=>row.Key));
        return this with {Seen=current.Add(key,frame)};
    }
}
public sealed record LocalGoldenDustOutcome(string Status,int Prayers=0,uint Prize=0,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null,LocalGoldenDustReplay? Replay=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account!=null&&Assets!=null&&Replay!=null?[Account,Assets,Replay]:[];
}

public interface ILocalGoldenDustStore:ILocalAssetsStore
{
    Task<LocalGoldenDustState> ReadGoldenDustAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGoldenDustAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter actor,LocalAssetsSnapshot after,LocalGoldenDustState original,CancellationToken token);
}

public sealed class LocalGoldenDustExecutor(ILocalGoldenDustStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGoldenDustCommand request)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Reject(string reason)=>new("LocalGoldenDust",new LocalGoldenDustOutcome("Rejected",Reason:reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        if(account is not {Selected:{} actor,Phase:LocalEntryPhase.TownReady}||!LocalEntryRules.Owns(account,context.SessionId)
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
            ||!LocalFestivalCalendar.Active(LocalGoldenDustRules.Event,now.ToUnixTimeSeconds()))
            return Reject("黄金之沙活动当前不可用。");
        if(!request.Query&&!LocalSideEvents.InEventInn(actor))return Reject("请回到赛丽亚房间祈愿。");
        try
        {
            var state=await store.ReadGoldenDustAsync(account,token);
            if(request.Query)return new("LocalGoldenDust",new LocalGoldenDustOutcome("Current",state.Prayers));
            if(state.Prayers==int.MaxValue)return Reject("祈愿次数已达到上限。");
            var before=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(before==null||!before.Current(account))before=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            var prior=context.Snapshot.Get<LocalGoldenDustReplay>();
            var replay=(prior?.Epoch==account.Epoch?prior:new LocalGoldenDustReplay(account.Epoch))
                .Record(actor.Id,request,context.Snapshot.ProcessedCommands);
            LocalItemAsset Eye(int slot)
            {
                var row=before.Items.SingleOrDefault(r=>r.Location==0&&r.Slot==slot)
                    ??throw LocalUseItemRules.Refuse("请选择背包中的眼瞳。");
                return LocalUseItemRules.Source(before,row.Slot,row.Template.TemplateId,now.ToUnixTimeMilliseconds());
            }
            LocalAssetGrant Grant(uint id)=>items.Get(id) is {Kind:LocalItemKind.Stackable} item&&item.TemplateId==id
                ?LocalGiftBoxRules.Grant(item,1,now):throw LocalUseItemRules.Refuse("祈愿礼盒资源缺失，眼瞳已保留。");
            var first=Eye(request.First);
            var second=Eye(request.Second);
            uint prize=LocalGoldenDustRules.Prize(first.Template.TemplateId,second.Template.TemplateId);
            bool same=first.InstanceId==second.InstanceId;
            if(same&&first.Count<2)return Reject("同一格的眼瞳至少需要两颗。");
            ImmutableArray<LocalAssetDebit> costs=same?[new(first.InstanceId,2,first)]:
                [new(first.InstanceId,1,first),new(second.InstanceId,1,second)];
            int total=state.Prayers+1;
            uint milestone=LocalGoldenDustRules.Milestone(total);
            var recipient=actor;
            if(milestone!=0)
            {
                var delivery=LocalMailboxRules.GoldenDust(actor,total,Grant(milestone),now);
                recipient=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery}};
            }
            var after=LocalAssetsRules.PlanChange(account,before,costs,[Grant(prize)],new(),nextCharacter:recipient,preferQuickSlots:false);
            var write=await store.PrepareGoldenDustAsync(account,before,recipient,after,state,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,before,recipient,after,write.ProposedAccount,write.ProposedAssets);
                var saved=new LocalGoldenDustOutcome("Saved",total,prize,write.ProposedAccount,write.ProposedAssets,replay);
                return new("LocalGoldenDust",Prepared:new LocalDungeonPreparedEffect(write,new("LocalGoldenDust",saved),Reject("祈愿未保存。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("祈愿进度已变化，请重新打开活动。");}
        catch(LocalEntryPersistenceException e){return Reject(e.Phase);}
        catch(InvalidDataException e){return Reject(e.Message);}
    }
}

public static partial class LocalMailboxRules
{
    internal static LocalMailboxState GoldenDust(LocalCharacter actor,int total,LocalAssetGrant grant,DateTimeOffset now)
    {
        var delivery=DeliverCore(actor.Id,actor.Gameplay.Mailbox,$"golden-dust:{total}",
            new("探险迷妹","黄金之沙 神秘之瞳",$"累计祈愿 {total} 次，奖励已送达，请查收。",0,[grant]),
            checked((uint)now.ToUnixTimeSeconds()),false,true);
        if(!delivery.Created)throw new InvalidDataException("Golden dust milestone has already been mailed");
        return delivery.Next;
    }
}
