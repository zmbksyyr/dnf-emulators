namespace Serve100.Game;

// 以角色资产的入场收据为唯一计数源。06:00 日切，PVF special weekly reset day 4（周四）。
public static class LocalHopeAdmission
{
    public static string WeekPrefix(long week)=>$"hope-entry:v1:{week}:";
    /// <summary>入场券抵扣收据。后接恢复的日期，0 表示只恢复周次数。</summary>
    internal static string TicketPrefix(long week)=>$"hope-ticket:{week}:";
    private static string EntryKey(LocalOculusPeriods period,Guid run)=>$"{WeekPrefix(period.Week)}{period.Day}:{run:N}";
    private static string EntryInput(LocalDungeonState run)=>$"{run.CharacterId}:{run.Definition!.MazeIndex}:{run.Definition.ResourceHash}";
    private static string AreaKey(LocalDungeonState run,byte area)=>$"hope-area:v1:{run.RunId:N}:{area}";

    internal static (LocalReceiptCount Daily,LocalReceiptCount Weekly) Counters(LocalOculusPeriods period)
    {
        string week=WeekPrefix(period.Week),ticket=TicketPrefix(period.Week);
        return (new($"{week}{period.Day}:",$"{ticket}{period.Day}:"),new(week,ticket));
    }

    public static (int Daily,int Weekly) Used(LocalAssetsSnapshot assets,LocalOculusPeriods period)
    {
        var (daily,weekly)=Counters(period);
        foreach(var key in assets.Receipts.Keys)
        {
            daily.Observe(key);weekly.Observe(key);
        }
        return (daily.Used,weekly.Used);
    }

    public static (byte Daily,byte Weekly) Remaining(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var used=Used(assets,LocalOculusEntryRules.Periods(now));
        return Remaining(used.Daily,used.Weekly);
    }
    internal static (byte Daily,byte Weekly) Remaining(int daily,int weekly)
        =>LocalPlayPolicy.Current.UnlimitedEntries?(LocalOperationHope.DailyLimit,LocalOperationHope.WeeklyLimit)
            :((byte)Math.Max(0,LocalOperationHope.DailyLimit-daily),(byte)Math.Max(0,LocalOperationHope.WeeklyLimit-weekly));

    public static LocalDungeonRejection Enter(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalCharacter character,
        DateTimeOffset now,ref LocalDungeonState run,out LocalAssetsSnapshot result)
    {
        result=assets;
        if(!run.Current(account)||run.RunId==Guid.Empty||run.Gate!=LocalOperationHope.Gate
            ||run.Definition is not {Id:LocalOperationHope.Dungeon,Hope:not null,EntryFatigueCost:0,RoomFatigueCost:0}
            ||!LocalOperationHope.Allowed(character)||character.Id!=run.CharacterId)
            throw new InvalidDataException("Invalid Operation Hope admission");
        if(character.Gameplay.Progression.Fatigue<LocalPlayPolicy.Current.FatigueCost(LocalOperationHope.Fatigue))
            return LocalDungeonRejection.FatigueUnavailable;
        var period=LocalOculusEntryRules.Periods(now);
        var used=Used(assets,period);
        if(!LocalPlayPolicy.Current.UnlimitedEntries)
        {
            if(used.Weekly>=LocalOperationHope.WeeklyLimit)return LocalDungeonRejection.WeeklyEntriesExhausted;
            if(used.Daily>=LocalOperationHope.DailyLimit)return LocalDungeonRejection.DailyEntriesExhausted;
        }
        run=run with {HopePeriod=period};
        result=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
            new(EntryKey(period,run.RunId),EntryInput(run),"admitted"),character);
        return LocalDungeonRejection.None;
    }

    public static bool HasEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
        =>run.HopePeriod is {} period&&run.Definition is {Id:LocalOperationHope.Dungeon,Hope:not null}
            &&assets.Receipts.TryGetValue(EntryKey(period,run.RunId),out var entry)
            &&entry.Result=="admitted"&&entry.Input==EntryInput(run);

    // 仅在 [Use Fatigue] 房记费，和角色疲劳、移房结果同一事务提交。每区同一局只有一个键。
    public static LocalAssetsSnapshot PayArea(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalCharacter next,
        LocalDungeonState before,LocalDungeonRoom room)
    {
        var d=before.Definition!;
        if(!HasEntry(assets,before)||!LocalOperationHope.Paid(d,room)
            ||LocalOperationHope.Destination(before,room.X,room.Y).MapId!=room.MapId)
            throw new InvalidDataException("Operation Hope area is outside its current run");
        string key=AreaKey(before,LocalOperationHope.Area(d,room));
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Operation Hope area already charged");
        return LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,room.MapId.ToString(),"paid"),next);
    }

    public static bool CanClear(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!HasEntry(assets,run)||!LocalOperationHope.Won(run))return false;
        var d=run.Definition!;
        int paid=0;
        foreach(var room in d.Rooms)
        {
            if(!run.Visited.Contains((room.X,room.Y))||!LocalOperationHope.Paid(d,room))continue;
            if(!assets.Receipts.TryGetValue(AreaKey(run,LocalOperationHope.Area(d,room)),out var proof)
                ||proof.Result!="paid"||proof.Input!=room.MapId.ToString())return false;
            paid++;
        }
        return paid==4;
    }
}
