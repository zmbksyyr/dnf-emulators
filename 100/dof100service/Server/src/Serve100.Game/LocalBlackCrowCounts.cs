using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBlackCrowTicketCommand(ushort Sequence,ushort Slot,uint Action):SessionCommand
{
    // C507 only selects the expected PVF action. The actor must also verify
    // the template in the real bag slot. Other dungeons share action 198.
    public uint Item=>Action switch
    {
        282=>LocalBlackCrowCounts.EntryTicket,283=>LocalBlackCrowCounts.BothTicket,
        198=>LocalBlackCrowCounts.CardTicket,_=>0
    };
}
public sealed record LocalBlackCrowTicketReplay(Guid Owner,long Epoch,ushort Character,LocalBlackCrowTicketCommand Request):IModuleState;
public sealed record LocalBlackCrowTicketOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalBlackCrowTicketReplay? Replay=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

/// <summary>黑鸦四个模式共用日/周入场和周翻牌次数。恢复券只增加抵扣收据，永不删除原挑战的收据。</summary>
public readonly record struct LocalBlackCrowCounts(byte DailyRemaining,byte WeeklyRemaining,byte RewardRemaining)
{
    // PVF dungeonspecialreward.etc 黑鸦行 0/1/1：周翻牌奖励 1 次（旧值误用周入场 2 次覆盖）。
    // 日/周入场次数由 dungeonincountinfo.etc 的 100000521/100000526/100000527/100002663 组解析（默认 1/2）。
    public static byte DailyLimit {get;private set;}=1;
    public static byte WeeklyLimit {get;private set;}=2;
    public static void SetEntryLimits(long daily,long weekly)
    {
        if(daily is <=0 or >255||weekly is <=0 or >255)
            throw new InvalidDataException("Black Purgatory entry limits are outside 1..255");
        DailyLimit=(byte)daily;WeeklyLimit=(byte)weekly;
    }
    public const byte RewardLimit=1;
    public const uint EntryTicket=10319668,BothTicket=10319669,CardTicket=490709260;
    public static readonly ImmutableArray<uint> Dungeons=[LocalBlackCrowRules.PartyDungeonId,LocalBlackCrowRules.GuideDungeonId,
        LocalBlackCrowRules.SquadDungeonId,LocalBlackCrowRules.DungeonId];
    public string? Refusal=>DailyRemaining==0?"DailyLimit":WeeklyRemaining==0?"WeeklyLimit":null;
    private const string Entry="crow-entry:",Card="crow-card:",Ticket="crow-restore:";
    public static bool Handles(uint item)=>item is EntryTicket or BothTicket or CardTicket;

    private static string Key(string type,Guid id,DateTimeOffset now)
    {
        var p=LocalOculusEntryRules.Periods(now);
        return $"{type}{p.Week}:{p.Day}:{id:N}";
    }
    public static string EntryKey(Guid challenge,DateTimeOffset now)=>Key(Entry,challenge,now);

    public static LocalBlackCrowCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var used=Used(assets,LocalOculusEntryRules.Periods(now));
        // 不限次数时按满额显示，客户端才不会拦住入场。
        bool unlimited=LocalPlayPolicy.Current.UnlimitedEntries;
        static byte Left(byte cap,int spent)=>(byte)Math.Clamp(cap-spent,0,cap);
        return new(unlimited?DailyLimit:Left(DailyLimit,used.Daily),unlimited?WeeklyLimit:Left(WeeklyLimit,used.Weekly),Left(RewardLimit,used.Card));
    }

    internal static string RestoreKey(uint item,LocalOculusPeriods p)=>$"{Ticket}{item}:{p.Week}:{p.Day}:";
    internal static LocalReceiptCount Cards(long week)
        =>new($"{Card}{week}:",$"{Ticket}{CardTicket}:{week}:",$"{Ticket}{BothTicket}:{week}:");
    /// <summary>扣掉恢复券后的已用次数。</summary>
    internal static (int Daily,int Weekly,int Card) Used(LocalAssetsSnapshot assets,LocalOculusPeriods p)
    {
        string entries=$"{Entry}{p.Week}:",today=$"{entries}{p.Day}:";
        string entryTicket=$"{Ticket}{EntryTicket}:{p.Week}:",bothTicket=$"{Ticket}{BothTicket}:{p.Week}:";
        string entryToday=RestoreKey(EntryTicket,p),bothToday=RestoreKey(BothTicket,p);
        var cards=Cards(p.Week);
        int daily=0,weekly=0;
        foreach(var (key,receipt) in assets.Receipts)
        {
            if(key.StartsWith(entries,StringComparison.Ordinal))
            {
                weekly++;
                if(key.StartsWith(today,StringComparison.Ordinal))daily++;
            }
            cards.Observe(key,receipt.Key);
            if(!receipt.Key.StartsWith(Ticket,StringComparison.Ordinal))continue;
            bool both=receipt.Key.StartsWith(bothTicket,StringComparison.Ordinal);
            if(both||receipt.Key.StartsWith(entryTicket,StringComparison.Ordinal))
            {
                weekly--;
                if(receipt.Key.StartsWith(both?bothToday:entryToday,StringComparison.Ordinal)&&receipt.Result=="restore-daily")daily--;
            }
        }
        return (Math.Max(0,daily),Math.Max(0,weekly),cards.Used);
    }

    public static (LocalAssetsSnapshot Next,ImmutableArray<LocalExileGrant> Grants,LocalCharacter Character,long MailId)? PlanClear(
        LocalExileRewards cards,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,Guid challenge,ILocalItemTemplates templates,Func<uint> random,DateTimeOffset now)
    {
        string id=challenge.ToString("N");
        bool Has(string type)=>assets.Receipts.Keys.Any(k=>k.StartsWith(type,StringComparison.Ordinal)&&k.EndsWith(id,StringComparison.Ordinal));
        if(challenge==Guid.Empty||!Has(Entry)||account.Selected is not {} character)throw new InvalidDataException("Black Purgatory challenge not admitted");
        if(Has(Card)||Read(assets,now).RewardRemaining==0)return null;
        var items=cards.RollCards(random);
        if(items.IsEmpty)throw new InvalidDataException("Black Purgatory card is empty");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var g in items.GroupBy(i=>i.Item))
        {
            if(templates.Get(g.Key) is not {StackLimit:>0} template||template.TemplateId!=g.Key)
                throw new InvalidDataException("Black Purgatory reward template missing: "+g.Key);
            for(uint left=checked((uint)g.Sum(i=>(long)i.Count));left>0;)
            {
                uint count=Math.Min(left,template.StackLimit);
                grants.Add(LocalGiftBoxRules.Grant(template,count,now));left-=count;
            }
        }
        var receipt=new LocalRewardReceipt(Key(Card,challenge,now),cards.Hash,string.Join(',',items.Select(i=>$"{i.Item}x{i.Count}")));
        var recipient=character with {Revision=checked(character.Revision+1)};
        long mailId=0;
        LocalAssetsSnapshot next;
        try{next=LocalAssetMutations.PlanChange(account,assets,[],grants.ToImmutable(),new(),receipt);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason
            ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            (recipient,mailId)=LocalMailboxRules.DeliverSemiRaid(recipient,receipt.Key,"黑鸦之境通关奖励",grants.ToImmutable(),now);
            next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),receipt,recipient);
        }
        return (next,items,recipient,mailId);
    }

    public static LocalAssetsSnapshot PlanTicket(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalBlackCrowTicketCommand request,DateTimeOffset now)
    {
        if(!assets.Current(account))throw new LocalEntryLeaseException();
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Gameplay.Initialized:true} c
            ||!Handles(request.Item))throw new InvalidDataException("Invalid Black Purgatory ticket");
        var item=assets.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==request.Slot)
            ??throw new InvalidDataException("Missing Black Purgatory ticket");
        if(item.Template.TemplateId!=request.Item||item.Template.Kind!=LocalItemKind.Stackable||item.Count==0
            ||item.InstanceId==Guid.Empty||item.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(item,assets)
            ||!LocalItemRules.OrdinaryNew(item)||!item.Detail.IsEmpty||item.Template.MinimumLevel>c.Level
            ||item.Attributes.ExpiresAt<=now.ToUnixTimeSeconds()||item.Template.ResourceExpiration<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Unavailable Black Purgatory ticket");
        var counts=Read(assets,now);
        if(request.Item!=CardTicket&&counts.WeeklyRemaining>=WeeklyLimit||
            request.Item!=EntryTicket&&counts.RewardRemaining>=RewardLimit)
            throw new InvalidDataException("No matching Black Purgatory allowance spent");
        var key=Key($"{Ticket}{request.Item}:",item.InstanceId,now)+":"+assets.Revision;
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Ticket already spent");
        return LocalAssetMutations.PlanChange(account,assets,[new(item.InstanceId,1,item)],[],new(),
            new(key,$"item={request.Item};slot={request.Slot}",counts.DailyRemaining==0?"restore-daily":"restored"));
    }

    internal static async ValueTask<CommandEffect> Use(LocalBlackCrowTicketCommand request,CommandContext context,
        ILocalAssetsStore? store,DateTimeOffset now,CancellationToken token)
    {
        var s=context.Snapshot;
        var a=s.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var channel=s.Get<LocalChannelState>();
        CommandEffect Fail(string why)=>new("LocalBlackCrowTicket",new LocalBlackCrowTicketOutcome(why,a));
        if(!LocalEntryRules.Owns(a,context.SessionId)||a.Selected is not {} c||store is null)return Fail("Scene");
        var replay=new LocalBlackCrowTicketReplay(a.OwnerGuid,a.Epoch,c.Id,request);
        if(request.Sequence!=0&&replay==s.Get<LocalBlackCrowTicketReplay>())return Fail("Replay");
        try
        {
            var assets=s.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(a))assets=await store.ReadAssetsAsync(a,token);
            if(request.Action==198&&!assets.Items.Any(i=>i.Location==0&&i.Slot==request.Slot&&i.Template.TemplateId==CardTicket))
                return Fail("Other");
            if(channel is not {Kind:LocalChannelKind.Town}
                ||s.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}||!LocalAssetsRules.CanMove(a,null,s.Get<LocalTownRecovery>())
                ||s.Get<LocalExileState>() is {Phase:not (LocalExilePhase.Recruiting or LocalExilePhase.Failed)} ex&&ex.Current(a,channel)
                ||s.Get<LocalEvildomWarState>() is {Phase:not (LocalEvildomWarPhase.Recruiting or LocalEvildomWarPhase.Failed)} war&&war.Current(a,channel)
                ||s.Get<LocalBlackCrowState>() is {Active:true} crow&&crow.Current(a,channel))return Fail("Scene");
            var plan=PlanTicket(a,assets,request,now);
            var write=await store.PrepareGameplayChangeAsync(a,assets,c,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,a,assets,c,plan);
                var restored=new LocalBlackCrowTicketOutcome("Restored",write.ProposedAccount,write.ProposedAssets,replay);
                return new("LocalBlackCrowTicket",Prepared:new LocalDungeonPreparedEffect(write,new("LocalBlackCrowTicket",restored),Fail("Rollback")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return Fail("Unavailable");}
        catch(LocalEntryLeaseException){return Fail("Owner");}
        catch(LocalEntryPersistenceException){return Fail("Persistence");}
    }
}
