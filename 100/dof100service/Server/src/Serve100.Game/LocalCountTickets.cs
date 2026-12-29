using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalCountTicketKind { SpecialReward,OculusReward,OculusEntry,Hope,Revelation,RevelationReward,Abaddon }
/// <param name="Count">一张券恢复的次数。</param>
/// <param name="DailyUses">[total usable count]，0 表示每天不限张数。</param>
public sealed record LocalCountTicket(LocalCountTicketKind Kind,uint Dungeon=0,byte Count=1,byte DailyUses=0);
public interface ILocalCountTicketCatalog { LocalCountTicket? Get(uint item); }

public sealed record LocalCountTicketCommand(ushort Slot,uint Item):SessionCommand;
public sealed record LocalCountTicketOutcome(LocalAccountSnapshot Account,LocalCountTicketKind Kind,string? Reason=null,
    LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public string Status=>Assets is null?"Rejected":"Used";
    /// <summary>启示之夜用券后的剩余入场和周奖励次数。</summary>
    public (byte Daily,byte Weekly,byte Reward) Revelation {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?[]:[Account,Assets];
}

/// <summary>次数券只新增抵扣收据，原来的入场和领奖收据都保留。没有消耗过对应次数时拒绝，券不扣。</summary>
public static class LocalCountTicketRules
{
    private static InvalidDataException Refuse(string message)=>LocalUseItemRules.Refuse(message);

    public static LocalRewardReceipt Receipt(LocalCountTicket ticket,uint item,LocalAssetsSnapshot assets,
        ImmutableArray<LocalAbaddonHistory> history,Func<uint,byte> dailyLimit,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        var id=Guid.NewGuid();
        string input=$"item={item};day={period.Day}";
        LocalRewardReceipt Restored(string prefix)=>new($"{prefix}{id:N}",input,"restored");
        void WithinDaily(string prefix)
        {
            if(ticket.DailyUses!=0&&assets.Receipts.Values.Count(r=>r.Key.StartsWith(prefix,StringComparison.Ordinal)&&r.Input==input)>=ticket.DailyUses)
                throw Refuse($"该道具每天最多使用 {ticket.DailyUses} 次，道具已保留。");
        }
        switch(ticket.Kind)
        {
            case LocalCountTicketKind.SpecialReward:
                byte limit=dailyLimit(ticket.Dungeon);
                if(limit==0)throw Refuse("该地下城没有开放每日特殊奖励，道具已保留。");
                var row=LocalDungeonSpecialRewardCredits.Read(assets,period.Day,limit,ticket.Dungeon);
                if(row.Used-(row.Limit-limit)<ticket.Count)
                    throw Refuse(ticket.Count==1?"今天还没有领取该地下城的特殊奖励，道具已保留。"
                        :$"今天领取满 {ticket.Count} 次特殊奖励后才能使用，道具已保留。");
                if(row.Limit+ticket.Count>LocalDungeonSpecialRewardCredits.MaximumLimit)throw Refuse("今天恢复的次数已达上限，道具已保留。");
                return LocalDungeonSpecialRewardCredits.Prepare(assets,period.Day,limit,ticket.Count,id,input,ticket.Dungeon);
            case LocalCountTicketKind.OculusReward:
                if(LocalOculusRewardEntitlements.Count(assets,now) is var (used,total)&&used<=total-LocalOculusRewardEntitlements.WeeklyLimit)
                    throw Refuse("本周还没有领取洞察之眼的通关奖励，道具已保留。");
                if(total>=LocalDungeonSpecialRewardCredits.MaximumLimit)throw Refuse("本周恢复的次数已达上限，道具已保留。");
                return Restored(LocalOculusRewardEntitlements.CreditPrefix(LocalOculusRewardEntitlements.Week(assets,now)));
            case LocalCountTicketKind.OculusEntry:
                var credit=LocalOculusEntryRules.Credits(assets,now,input).Where(c=>c.ReleaseWeekly).OrderByDescending(c=>c.ReleaseDaily).FirstOrDefault()
                    ??throw Refuse("本周还没有消耗洞察之眼的入场次数，道具已保留。");
                return new(LocalOculusEntryRules.CreditKey(credit.OperationId),JsonSerializer.Serialize(credit),LocalOculusEntryRules.CreditResult);
            case LocalCountTicketKind.Hope:
                WithinDaily(LocalHopeAdmission.TicketPrefix(period.Week));
                var hope=LocalHopeAdmission.Used(assets,period);
                if(hope.Weekly==0)throw Refuse("本周还没有消耗代号：希望的入场次数，道具已保留。");
                return Restored($"{LocalHopeAdmission.TicketPrefix(period.Week)}{(hope.Daily>0?period.Day:0)}:");
            case LocalCountTicketKind.Revelation or LocalCountTicketKind.RevelationReward:
                var night=LocalCountedDungeon.RevelationUsed(assets,history,period);
                if(night.Daily==0||night.Weekly==0)throw Refuse("今天还没有进入过启示之夜，道具已保留。");
                bool reward=ticket.Kind==LocalCountTicketKind.RevelationReward;
                if(reward&&night.Reward==0)throw Refuse("本周还没有领取启示之夜的通关奖励，道具已保留。");
                return Restored($"{LocalCountedDungeon.TicketPrefix(reward)}{period.Week}:{period.Day}:");
            case LocalCountTicketKind.Abaddon:
                long day=LocalAbaddonRules.Day(history,now);
                WithinDaily(LocalAbaddonRules.TicketPrefix(day));
                if(LocalAbaddonRules.Progress(history.Single(h=>h.Character==assets.CharacterId),day) is not {Charged:true,Rewarded:true})
                    throw Refuse("今天领取无相冥渊第3至5狱的通关奖励后才能使用，道具已保留。");
                return Restored(LocalAbaddonRules.TicketPrefix(day));
            default:throw new InvalidDataException("Unknown count ticket");
        }
    }
}

public sealed class LocalCountTicketExecutor(ILocalAssetsStore store,ILocalCountTicketCatalog catalog,Func<uint,byte> dailyLimit,
    ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCountTicketCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var ticket=catalog.Get(use.Item)??throw new InvalidDataException("Count ticket was routed without its definition");
        CommandEffect Fail(string? reason)=>new("LocalCountTicket",new LocalCountTicketOutcome(account,ticket.Kind,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character)throw new LocalEntryLeaseException();
        try
        {
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再使用，道具已保留。");
            var now=_time.GetUtcNow();
            var assets=await store.ReadAssetsAsync(account,token);
            var source=LocalUseItemRules.Source(assets,use.Slot,use.Item,now.ToUnixTimeMilliseconds());
            if(character.Level<source.Template.MinimumLevel)return Fail($"需要达到 {source.Template.MinimumLevel} 级才能使用。");
            ImmutableArray<LocalAbaddonHistory> history=ticket.Kind is LocalCountTicketKind.Revelation or LocalCountTicketKind.RevelationReward
                or LocalCountTicketKind.Abaddon?await store.ReadAbaddonHistoryAsync(account,token):[];
            var receipt=LocalCountTicketRules.Receipt(ticket,use.Item,assets,history,dailyLimit,now);
            var next=character with {Revision=checked(character.Revision+1)};
            var planned=LocalAssetMutations.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),receipt);
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                var outcome=new LocalCountTicketOutcome(write.ProposedAccount,ticket.Kind,Assets:write.ProposedAssets);
                if(ticket.Kind is LocalCountTicketKind.Revelation or LocalCountTicketKind.RevelationReward)
                    outcome=outcome with {Revelation=LocalCountedDungeon.RevelationRemaining(write.ProposedAssets,history,now)};
                return new("LocalCountTicket",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCountTicket",outcome),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }
}
