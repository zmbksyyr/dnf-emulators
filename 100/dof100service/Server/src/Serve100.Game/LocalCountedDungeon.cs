using System.Collections.Immutable;

namespace Serve100.Game;

// 每日入场属于角色，周入场和周奖励属于账号。保留原入场、发奖和邮件凭据，用券只冲减已用量。
public readonly record struct LocalRevelationUsage(int Daily,int Weekly,int Rewards)
{
    public const int DailyLimit=2,WeeklyLimit=6;
    public const string Restore=LocalCountedDungeon.Prefix+"restore:";
    public static string Entries(long week)=>$"{LocalCountedDungeon.Prefix}{LocalCountedDungeon.Revelation}:{week}:";
    public static string Awards(long week)=>$"{LocalCountedDungeon.Prefix}reward:{week}:";
    public static string Credits(long week)=>$"{Restore}{week}:";

    public static LocalRevelationUsage Read(IEnumerable<string> keys,LocalOculusPeriods period)
    {
        string entries=Entries(period.Week),today=entries+period.Day+":",awards=Awards(period.Week);
        string credits=Credits(period.Week),dailyCredits=credits+period.Day+":";
        int day=0,week=0,rewards=0;
        foreach(string key in keys)
        {
            if(key.StartsWith(entries,StringComparison.Ordinal))
            {
                week++;
                if(key.StartsWith(today,StringComparison.Ordinal))day++;
            }
            else if(key.StartsWith(awards,StringComparison.Ordinal))rewards++;
            else if(key.StartsWith(credits,StringComparison.Ordinal))
            {
                week--;
                if(key.StartsWith(dailyCredits,StringComparison.Ordinal))day--;
                if(key.EndsWith(":reward",StringComparison.Ordinal))rewards--;
            }
        }
        return new(day,week,rewards);
    }

    public static LocalRevelationUsage Read(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> account,LocalOculusPeriods period)
    {
        var own=Read(assets.Receipts.Keys,period);
        var other=Read(account.Where(row=>row.Character!=assets.CharacterId).SelectMany(row=>row.Receipts.Keys),period);
        return new(own.Daily,own.Weekly+other.Weekly,own.Rewards+other.Rewards);
    }

    public void RequireSpent(bool restoreReward)
    {
        if(Daily is <=0 or >DailyLimit||Weekly is <=0 or >WeeklyLimit
            ||Rewards<0||Rewards>WeeklyLimit||restoreReward&&Rewards==0)
            throw new InvalidDataException("No spent Revelation allowance for this voucher");
    }
    public static LocalRewardReceipt Credit(LocalItemAsset source,LocalOculusPeriods period,bool restoreReward)
    {
        string kind=restoreReward?"reward":"entry";
        return new($"{Credits(period.Week)}{period.Day}:{source.InstanceId:N}:{kind}",source.Template.ResourceHash,"credited");
    }
}

public static class LocalCountedDungeon
{
    public const uint Disaster=5340,Revelation=100000548,WeeklyRift=400000096;
    public const string Prefix="special-entry:";
    public static bool Guild(uint id)=>id is 8500 or 8503 or 8504 or 8505 or 8507 or 8508;
    public static bool UsesLimit(uint id)=>id is >=5341 and <=5345 or Revelation or WeeklyRift||Guild(id);
    public static bool Eligible(int gate,uint id,LocalCharacter actor,bool weeklyEnabled)
    {
        bool Done(ushort q)=>actor.Gameplay.Quests.Cleared.GetValueOrDefault(q)>0;
        return actor.Gameplay.Initialized&&((gate,id) switch
        {
            (49,Disaster)=>actor.Level>=93&&Done(6146),
            (193,Revelation)=>actor.Level>=100&&Done(12380),
            (114,WeeklyRift)=>weeklyEnabled&&actor.Level>=50&&Done(8709),
            (37,_)=>Guild(id)&&actor.Level>=50,
            _=>false
        });
    }

    public static LocalDungeonRejection Check(uint id,LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> account,
        DateTimeOffset now,Guid run,out LocalRewardReceipt admission)
    {
        if(!UsesLimit(id)||run==Guid.Empty)throw new InvalidDataException("Missing dungeon admission identity");
        bool guild=Guild(id);
        uint owner=guild?8500u:id is >=5341 and <=5345?Disaster:id;
        var period=LocalOculusEntryRules.Periods(now);
        string week=$"{Prefix}{owner}:{period.Week}:",day=week+period.Day+":";
        admission=new(day+run.ToString("N"),id.ToString(System.Globalization.CultureInfo.InvariantCulture),"admitted");
        if(!guild&&!account.Any(r=>r.Character==assets.CharacterId))
            throw new InvalidDataException("Account entry history is unavailable");
        if(LocalPlayPolicy.Current.UnlimitedEntries)return LocalDungeonRejection.None;
        if(id==Revelation)
        {
            var usage=LocalRevelationUsage.Read(assets,account,period);
            if(usage.Daily>=LocalRevelationUsage.DailyLimit)return LocalDungeonRejection.DailyEntriesExhausted;
            return usage.Weekly>=LocalRevelationUsage.WeeklyLimit?LocalDungeonRejection.WeeklyEntriesExhausted:LocalDungeonRejection.None;
        }
        int Count(IEnumerable<string> keys,string prefix)=>keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
        if(guild&&Count(assets.Receipts.Keys,day)>=3)return LocalDungeonRejection.DailyEntriesExhausted;
        int total=Count(assets.Receipts.Keys,week);
        if(!guild)total+=account.Where(r=>r.Character!=assets.CharacterId).Sum(r=>Count(r.Receipts.Keys,week));
        int weekly=owner switch {WeeklyRift=>3,Disaster=>10,_=>6};
        return total>=weekly?LocalDungeonRejection.WeeklyEntriesExhausted:LocalDungeonRejection.None;
    }

    public static (LocalCharacter,LocalAssetsSnapshot,long) CompleteRevelation(LocalCharacter actor,LocalAssetsSnapshot assets,
        LocalDungeonState run,ImmutableArray<LocalAbaddonHistory> account,DateTimeOffset now)
    {
        string prefix=Prefix+Revelation+":",suffix=":"+run.RunId.ToString("N");
        var candidates=assets.Receipts.Keys.Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)&&k.EndsWith(suffix,StringComparison.Ordinal)).ToArray();
        if(candidates.Length!=1||run.Definition is not {Id:Revelation,RevelationRewards.Length:>0} map
            ||!run.DungeonCleared||!account.Any(r=>r.Character==actor.Id))
            throw new InvalidDataException("Revelation admission or reward pool is missing");
        var period=LocalOculusEntryRules.Periods(now);
        string key=LocalRevelationUsage.Awards(period.Week)+run.RunId.ToString("N");
        if(assets.Receipts.ContainsKey(key)||LocalRevelationUsage.Read(assets,account,period).Rewards>=LocalRevelationUsage.WeeklyLimit)
            return (actor,assets,0);
        int roll=(int)(BitConverter.ToUInt32(run.RunId.ToByteArray())%10000);
        var selected=map.RevelationRewards.First(r=>(roll-=r.Weight)<0);
        var delivery=LocalMailboxRules.DeliverOrdinaryRaid(actor,key,193,selected.Box,1,now);
        if(!delivery.Created)throw new InvalidDataException("Duplicate Revelation delivery");
        return (actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}},
            LocalReceiptAdditions.Append(assets,new(key,candidates[0],"delivered")),delivery.MailId);
    }
}
