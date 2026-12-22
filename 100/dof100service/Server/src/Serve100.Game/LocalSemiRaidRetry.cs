using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Only the server's pending disconnect queue emits this command. A C42 retreat,
/// a routine challenge timeout, or an unpaid attempt never creates a retry.</summary>
public sealed record LocalSemiRaidRetryCommand(string Account,ushort CharacterId,int Gate,ushort Mode,Guid Challenge,
    DateTimeOffset Started,DateTimeOffset Disconnected):SessionCommand
{
    public const int WaitSeconds=300;
    public const uint ExileTicket=10318001;
    public static string Key(int gate,Guid challenge)=>$"semiraid-retry:{gate}:{challenge:N}";
    internal uint Item=>Gate switch
    {
        // SoloAdmission, not the capacity of the chosen mode, is decisive.
        LocalExileRules.Gate when Mode is 0 or 2 or 6=>ExileTicket,
        LocalEvildomWarRules.Gate when Mode is 0 or 1 or 2 or 6=>LocalEvildomWarAdmission.Ticket,
        LocalBlackCrowRules.Gate when Mode is 0 or 2 or 5 or 6=>LocalBlackCrowCounts.EntryTicket,
        _=>0
    };

    private int LimitSeconds=>Gate switch
    {
        LocalExileRules.Gate=>3600+LocalExileRules.CountdownSeconds,
        LocalEvildomWarRules.Gate=>LocalEvildomWarRules.LimitSeconds+LocalEvildomWarRules.CountdownSeconds,
        LocalBlackCrowRules.Gate=>LocalBlackCrowRules.LimitSeconds,
        _=>0
    };
    private static string Prefix(int gate)=>gate switch
    {
        LocalExileRules.Gate=>"exile-entry:",
        LocalEvildomWarRules.Gate=>"evildom-entry:",
        LocalBlackCrowRules.Gate=>"crow-entry:",
        _=>throw new InvalidDataException("Invalid retry admission type")
    };
    internal string Entry
    {
        get
        {
            var period=LocalOculusEntryRules.Periods(Started);
            return $"{Prefix(Gate)}{period.Week}:{period.Day}:{Challenge:N}";
        }
    }
    internal bool EligibleTime(DateTimeOffset now)=>Item!=0&&Challenge!=Guid.Empty&&Started.Year is >=2000 and <=9998
        &&Disconnected>=Started&&Disconnected-Started<TimeSpan.FromSeconds(LimitSeconds)
        &&LocalOculusEntryRules.Periods(Started).Week==LocalOculusEntryRules.Periods(now).Week;

    // Credits compensate a debit; they do not delete it. An entry-ticket receipt
    // later than this admission, but not a card/boss ticket, retires this job.
    private static bool Restored(int gate,string key)=>gate switch
    {
        LocalExileRules.Gate=>key.StartsWith("exile-entry-ticket:",StringComparison.Ordinal),
        LocalBlackCrowRules.Gate=>key.StartsWith($"crow-restore:{LocalBlackCrowCounts.EntryTicket}:",StringComparison.Ordinal)
            ||key.StartsWith($"crow-restore:{LocalBlackCrowCounts.BothTicket}:",StringComparison.Ordinal),
        _=>false
    };

    public bool Unsettled(LocalAssetsSnapshot assets)
    {
        if(Item==0||Challenge==Guid.Empty||assets.CharacterId!=CharacterId)return false;
        var source=Entry;
        if(!assets.Receipts.TryGetValue(source,out var paid)||paid.Key!=source||paid.Revision<=0||paid.Revision>assets.Revision
            ||paid.Input!=$"mode={Mode}"||paid.Result!="admitted"||assets.Receipts.ContainsKey(Key(Gate,Challenge))
            ||assets.Receipts.ContainsKey("evildom-credit:"+source))return false;
        string suffix=$":{Challenge:N}",prefix=Prefix(Gate);
        foreach(var (key,value) in assets.Receipts)
        {
            if(value.Revision>paid.Revision&&(key.StartsWith(prefix,StringComparison.Ordinal)||Restored(Gate,key)))return false;
            if(key.EndsWith(suffix,StringComparison.Ordinal)
                &&(key.StartsWith("exile-card:",StringComparison.Ordinal)||key.StartsWith("exile-boss:",StringComparison.Ordinal)
                ||key.StartsWith("crow-card:",StringComparison.Ordinal)||key.StartsWith("evildom-war:",StringComparison.Ordinal)
                ||key.StartsWith("evildom-boss:",StringComparison.Ordinal)))return false;
        }
        return true;
    }

    /// <summary>WeeklyRetry.TakeRetryCredit. The caller still checks solo, daily and
    /// weekly eligibility. The next committed admission (any mode) consumes this
    /// credit by superseding the old admission. A failed start consumes nothing.</summary>
    public static bool Prepaid(LocalAssetsSnapshot assets,int gate,ushort mode,DateTimeOffset now)
    {
        if(gate is not (LocalExileRules.Gate or LocalBlackCrowRules.Gate))return false;
        var period=LocalOculusEntryRules.Periods(now);
        string today=$"{Prefix(gate)}{period.Week}:{period.Day}:";
        uint ticket=gate==LocalExileRules.Gate?ExileTicket:LocalBlackCrowCounts.EntryTicket;
        var paid=assets.Receipts.Values.Where(r=>r.Key.StartsWith(today,StringComparison.Ordinal)).MaxBy(r=>r.Revision);
        if(paid is null||paid.Revision<=0||paid.Input!=$"mode={mode}"||paid.Result!="admitted"
            ||!Guid.TryParseExact(paid.Key.AsSpan(today.Length),"N",out var challenge)||challenge==Guid.Empty
            ||!assets.Receipts.TryGetValue(Key(gate,challenge),out var sent)||sent.Input!=paid.Key
            ||sent.Result!=$"ticket={ticket}"||sent.Revision<=paid.Revision||sent.Revision>assets.Revision)return false;
        return assets.Receipts.Values.Any(r=>r.Revision>sent.Revision&&r.Revision<=assets.Revision
            &&Restored(gate,r.Key)&&r.Key.Contains($":{period.Week}:{period.Day}:",StringComparison.Ordinal)
            &&r.Result==(gate==LocalExileRules.Gate?"restored":"restore-daily"));
    }
}

public sealed record LocalSemiRaidRetryOutcome(string Status,LocalAccountSnapshot Account,uint Item,
    LocalAssetsSnapshot? Assets=null,long MailId=0,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?[]:[Account,Assets];
}

public sealed class LocalSemiRaidRetryExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSemiRaidRetryCommand retry)return await inner.ExecuteAsync(command,context,token);
        var s=context.Snapshot;
        var a=s.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(string status,string reason)=>new("LocalSemiRaidRetry",new LocalSemiRaidRetryOutcome(status,a,retry.Item,Reason:reason));
        if(!LocalEntryRules.Owns(a,context.SessionId)||a.Account!=retry.Account||a.Selected?.Id!=retry.CharacterId)
            return Result("Retry","Selection");
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        if(!retry.EligibleTime(now))return Result("Rejected","Period");
        if(now-retry.Disconnected<TimeSpan.FromSeconds(LocalSemiRaidRetryCommand.WaitSeconds))return Result("Retry","Waiting");
        var channel=s.Get<LocalChannelState>();
        if(a.Phase!=LocalEntryPhase.TownReady||a.Selected is not {Gameplay.Initialized:true} c
            ||channel is not {Kind:LocalChannelKind.Town}||s.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||s.Get<LocalTownRecovery>()?.Current(a)==true
            ||s.Get<LocalExileState>() is {Phase:not (LocalExilePhase.Recruiting or LocalExilePhase.Failed)} exile&&exile.Current(a,channel)
            ||s.Get<LocalEvildomWarState>() is {Phase:not (LocalEvildomWarPhase.Recruiting or LocalEvildomWarPhase.Failed)} war&&war.Current(a,channel)
            ||s.Get<LocalBlackCrowState>() is {Active:true} crow&&crow.Current(a,channel))return Result("Retry","Scene");
        try
        {
            var before=await store.ReadAssetsAsync(a,token);
            string key=LocalSemiRaidRetryCommand.Key(retry.Gate,retry.Challenge);
            if(before.Receipts.ContainsKey(key)||c.Gameplay.Mailbox.DeliveryReceipts.ContainsKey(key))return Result("Already","Delivered");
            // Do not trust a timer queued before a resume. Re-check its exact
            // disconnect and the paid admission against the same write base.
            if(!LocalSemiRaidCheckpoint.Pending(a,before,now).Any(h=>h.Retry(a.Account)==retry))
                return Result("Rejected","Admission");
            if(templates.Get(retry.Item) is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true,WeeklyDeletionDay:4,StackLimit:1} row
                ||row.TemplateId!=retry.Item)return Result("Retry","Template");
            var grant=LocalGiftBoxRules.Grant(row,1,now);
            var receipt=new LocalRewardReceipt(key,retry.Entry,$"ticket={retry.Item}");
            LocalAssetsSnapshot planned;
            LocalCharacter recipient=c;
            long mail=0;
            try{planned=LocalAssetMutations.PlanChange(a,before,[],[grant],new(),receipt,preferQuickSlots:false);}
            catch(InvalidDataException e) when(e.Message==LocalAssetMutations.DestinationFullReason
                ||e.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
            {
                if(!LocalMailboxRules.CanReceiveRetry(c.Gameplay.Mailbox))return Result("Retry","MailboxFull");
                (recipient,mail)=LocalMailboxRules.DeliverRetry(c,key,grant,now);
                planned=LocalAssetMutations.PlanChange(a,before,[],[],new(),receipt,recipient);
            }
            var write=await store.PrepareGameplayChangeAsync(a,before,recipient,planned,token);
            try
            {
                if(mail==0)LocalPreparedGameplayProof.Validate(write,a,before,recipient,planned);
                else LocalCommerceExecutor.ValidatePrepared(a,before,recipient,
                    LocalBattlePassGameplayProgress.Normalize(write,a,before,recipient,planned),write.ProposedAccount,write.ProposedAssets);
                var delivered=new LocalSemiRaidRetryOutcome("Delivered",write.ProposedAccount,retry.Item,write.ProposedAssets,mail);
                return new("LocalSemiRaidRetry",Prepared:new LocalDungeonPreparedEffect(write,new("LocalSemiRaidRetry",delivered),
                    Result("Retry","Rollback")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result("Retry","Lease");}
        catch(LocalEntryPersistenceException){return Result("Retry","Persistence");}
        catch(InvalidDataException){return Result("Retry","InvalidPlan");}
    }
}

public static partial class LocalMailboxRules
{
    internal static bool CanReceiveRetry(LocalMailboxState before)
        =>before.Mails.Count(m=>!m.Deleted)<100
            &&before.Mails.Sum(m=>m.Deleted?0:Math.Max(1,m.Attachments.Count(a=>!a.Claimed)))<255;

    internal static (LocalCharacter,long) DeliverRetry(LocalCharacter c,string key,LocalAssetGrant grant,DateTimeOffset now)
    {
        var delivery=DeliverCore(c.Id,c.Gameplay.Mailbox,key,new("冒险家公会","地下城断线补偿",
            "断线后未能在等待时间内重新进入地下城，已补发入场券。请在周四早上6点前使用。",0,[grant]),
            checked((uint)now.ToUnixTimeSeconds()),false,true);
        if(!delivery.Created)throw new InvalidDataException("Retry mail already delivered");
        return (c with {Revision=checked(c.Revision+1),Gameplay=c.Gameplay with {Mailbox=delivery.Next}},delivery.MailId);
    }
}
