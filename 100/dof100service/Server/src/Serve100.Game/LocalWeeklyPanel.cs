using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeeklyPanelCommand(ushort Opcode,ImmutableArray<string> Names,ImmutableArray<byte> Selection):SessionCommand
{
    public bool RosterRead(LocalAccountSnapshot account)=>Opcode is 781 or 782
        &&account is {Phase:LocalEntryPhase.CharacterList,Selected:null};
}
public sealed record LocalWeeklyColumn(byte Column,int Week,int Day);
public sealed record LocalWeeklyCharacter(LocalCharacter Actor,bool Selected,ImmutableArray<LocalWeeklyColumn> Counts);
public sealed record LocalWeeklyPanelResult(string Status,ImmutableArray<LocalWeeklyCharacter> Members=default,
    ImmutableArray<byte> Selection=default):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>[];
}
public interface ILocalWeeklyPanelStore
{
    Task<LocalWeeklyPanelResult> WeeklyPanelAsync(LocalAccountSnapshot account,LocalWeeklyPanelCommand command,
        ImmutableArray<byte> defaults,CancellationToken token);
}
public static class LocalWeeklyPanel
{
    // 台服 CharStore.WeeklyDungeons 和本版 weekly dungeon info config align 的 23 个有效列。
    public static bool Valid(ImmutableArray<byte> slots)
    {
        if(slots.Length!=5)return false;
        uint seen=0;
        foreach(byte id in slots)
        {
            if(id==255)continue;
            if(id is not (0 or 1 or 4 or >=6 and <=15 or 17 or >=19 and <=27)||(seen&(1u<<id))!=0)return false;
            seen|=1u<<id;
        }
        return true;
    }

    // 只读取已提交的入场、通关和领牌记录。未开放栏位由客户端显示横线。
    public static ImmutableArray<LocalWeeklyColumn> Counts(LocalCharacter actor,ImmutableDictionary<string,LocalRewardReceipt> receipts,
        int revelationWeek,DateTimeOffset now)
    {
        if(actor.Level<95)return [];
        var assets=new LocalAssetsSnapshot(Guid.Empty,0,actor.Id,actor.Revision,[]){Receipts=receipts};
        var period=LocalOculusEntryRules.Periods(now);
        var counts=ImmutableArray.CreateBuilder<LocalWeeklyColumn>();
        int Prefix(string value)=>receipts.Keys.Count(k=>k.StartsWith(value,StringComparison.Ordinal));
        void Add(byte column,int week,int day,bool limited=false)
        {
            if(limited&&LocalPlayPolicy.Current.UnlimitedEntries)week=day=0;
            counts.Add(new(column,week,day));
        }
        void Raid(byte column,string key)=>Add(column,Prefix($"{key}:week:{LocalRaid.WeeklyReceiptPeriod(now)}:"),
            receipts.ContainsKey($"{key}:day:{period.Day}")?1:0);
        Raid(0,"prey");Raid(1,"fiendwar");Raid(15,"siroco");Raid(27,"ozma-normal");
        var hope=LocalHopeAdmission.Used(assets,period);
        Add(4,hope.Weekly,hope.Daily,true);
        var tower=LocalDazzlementRules.View([new(actor.Id,actor.Name,receipts)],actor.Id,now);
        Add(6,tower.Depth,tower.ClearedToday?1:0);
        var war=LocalEvildomWarAdmission.Used(assets,period);
        Add(7,war.Weekly,war.Daily,true);
        string guild=$"{LocalCountedDungeon.Prefix}8500:{period.Week}:";
        Add(8,Prefix(guild),Prefix(guild+period.Day+":"),true);
        var oculus=LocalOculusEntryRules.Read(assets,now);
        Add(9,oculus.WeeklyUsed,oculus.DailyUsed,true);
        var exile=LocalExileCounts.Read(assets,now);
        Add(17,exile.WeeklyUsed,exile.DailyUsed,true);
        var crow=LocalBlackCrowCounts.Used(assets,period);
        Add(19,crow.Weekly,crow.Daily,true);
        string attempt=$"siroco-attempt:{period.Week}:";
        Add(20,Prefix(attempt),receipts.ContainsKey(attempt+period.Day)?1:0);
        Add(21,revelationWeek,LocalRevelationUsage.Read(receipts.Keys,period).Daily,true);
        void Card(byte column,uint id)=>Add(column,0,Math.Max(0,Prefix($"dungeon-special:{id}:{period.Day}:")
            -LocalDungeonSpecialRewardCredits.Added(receipts,period.Day,id)));
        Card(10,LocalDungeonSpecialRewardRules.MineOfAbyss);Card(11,LocalDungeonSpecialRewardRules.MemoryLand);
        Card(12,LocalDungeonSpecialRewardRules.CryptOfPain);Card(13,LocalDungeonSpecialRewardRules.DarkTemple);
        for(byte i=0;i<4;i++)Card((byte)(22+i),100000522u+i);
        return counts.ToImmutable();
    }
}
public sealed class LocalWeeklyPanelExecutor(ILocalWeeklyPanelStore store,Lazy<ImmutableArray<byte>> defaults,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeeklyPanelCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        CommandEffect Reject()=>new("WeeklyPanel",new LocalWeeklyPanelResult("Rejected"));
        if(account==null||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Selected==null&&!request.RosterRead(account))return Reject();
        try{return new("WeeklyPanel",await store.WeeklyPanelAsync(account,request,defaults.Value,token));}
        catch(LocalEntryLeaseException){return Reject();}
        catch(LocalEntryPersistenceException){return Reject();}
        catch(InvalidDataException){return Reject();}
    }
}
