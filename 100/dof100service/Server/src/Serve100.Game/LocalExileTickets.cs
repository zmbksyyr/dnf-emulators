using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>三种次数券各自恢复一项：入场、Boss 掉落奖励、通关翻牌奖励。</summary>
public enum LocalExileTicketKind { Entry,Boss,Card }

public static class LocalExileTicketRules
{
    // C507 动作号，来自客户端标签表：[mt range of exile retry]、[mt range of exile drop count]、[add dungeon special reward count]。
    public const uint EntryAction=263,BossAction=264,CardAction=198;
    internal const string Entry="exile-entry-ticket:",Boss="exile-boss-ticket:",Card="exile-card-ticket:";

    public static uint Action(LocalExileTicketKind kind)=>kind switch
    {LocalExileTicketKind.Entry=>EntryAction,LocalExileTicketKind.Boss=>BossAction,_=>CardAction};
    private static int Count(LocalAssetsSnapshot assets,string prefix)
        =>assets.Receipts.Keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
    public static int EntryRestored(LocalAssetsSnapshot assets,long week,long? day=null)=>Count(assets,$"{Entry}{week}:"+(day is {} d?$"{d}:":""));
    public static int BossRestored(LocalAssetsSnapshot assets,long week)=>Count(assets,$"{Boss}{week}:");
    public static int CardRestored(LocalAssetsSnapshot assets,long week)=>Count(assets,$"{Card}{week}:");

    /// <summary>用券收据；对应次数本周还没消耗时返回 null，不能超过上限。</summary>
    public static LocalRewardReceipt? Receipt(LocalAssetsSnapshot assets,LocalExileTicketKind kind,uint item,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        string? key=null;
        switch(kind)
        {
            case LocalExileTicketKind.Entry:
                var used=LocalExileCounts.Read(assets,now);
                // 今天没进过时只恢复周次数，不给今天多留一次。
                if(used.WeeklyUsed>0)key=$"{Entry}{period.Week}:{(used.DailyUsed>0?period.Day:0)}:";
                break;
            case LocalExileTicketKind.Boss:
                if(LocalExileRewardRules.BossUsed(assets,now)>0)key=$"{Boss}{period.Week}:";
                break;
            case LocalExileTicketKind.Card:
                if(LocalExileRewardRules.CardUsed(assets,now)>0)key=$"{Card}{period.Week}:";
                break;
        }
        return key is null?null:new(key+Guid.NewGuid().ToString("N"),$"item={item}","restored");
    }
}

public sealed record LocalExileTicketCommand(ushort Slot,byte List,uint Action) : SessionCommand;
/// <summary>Status：Used；Rejected（Reason 说明）；Other 表示这不是流放次数券，应交给别的处理器。</summary>
public sealed record LocalExileTicketOutcome(LocalAccountSnapshot Account,string Status,LocalExileTicketKind Kind=default) : IModuleOutcome
{
    public string? Reason {get;init;}
    public LocalAssetsSnapshot? Assets {get;init;}
    public LocalExileEntryRule? Rule {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Assets is {} assets?[Account,assets]:[];
}

/// <summary>城镇里使用次数券：扣一张券并恢复一次，同一个存档事务提交。</summary>
public sealed class LocalExileTicketExecutor(LocalExileRules? rules,ILocalAssetsStore store,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalExileTicketCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalExileTicketKind kind=default;
        CommandEffect Result(string status,string? reason=null)=>new("LocalExileTicket",new LocalExileTicketOutcome(account,status,kind){Reason=reason});
        if(rules is null||rules.Tickets.IsEmpty||rules.Modes.IsEmpty||use.List!=0)return Result("Other");
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character)return Result("Rejected","Selection");
        try
        {
            var assets=await store.ReadAssetsAsync(account,token);
            var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot);
            if(source is null||!rules.Tickets.TryGetValue(source.Template.TemplateId,out kind))return Result("Other");
            if(LocalExileTicketRules.Action(kind)!=use.Action)return Result("Rejected","Action");
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Result("Rejected","Scene");
            var now=(clock??(()=>DateTimeOffset.UtcNow))();
            if(source.Count==0||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,assets)
                ||source.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds())return Result("Rejected","Item");
            if(LocalExileTicketRules.Receipt(assets,kind,source.Template.TemplateId,now) is not {} receipt)return Result("Rejected","Unused");
            var next=character with {Revision=checked(character.Revision+1)};
            var planned=LocalAssetMutations.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),receipt);
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                var success=new CommandEffect("LocalExileTicket",new LocalExileTicketOutcome(write.ProposedAccount,"Used",kind)
                    {Assets=write.ProposedAssets,Rule=rules.Modes.OrderBy(m=>m.Key).First().Value.Entry});
                return new("LocalExileTicket",Prepared:new LocalDungeonPreparedEffect(write,success,Result("Rejected","Persistence")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Result("Rejected",ex.Message);}
        catch(LocalEntryPersistenceException ex){return Result("Rejected",ex.Phase);}
    }
}
