using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalCountedDungeon
{
    public const uint Disaster=5340,Revelation=100000548,WeeklyRift=400000096;
    public const string Prefix="special-entry:";
    public const byte RevelationDaily=2,RevelationWeekly=6;
    /// <summary>启示之夜恢复券收据。入场和奖励券同时恢复两项，所以另记一类。</summary>
    internal static string TicketPrefix(bool reward)=>Prefix+(reward?"reward-ticket:":"ticket:");
    private static int Count(IEnumerable<string> keys,string prefix)=>keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
    /// <summary>一个角色在该周（可限定某天）占用的启示之夜入场次数，已扣掉恢复券。</summary>
    public static int RevelationEntries(IEnumerable<string> keys,long week,long? day=null)
    {
        string period=week+":"+(day is {} d?d+":":"");
        return keys.Sum(k=>!k.StartsWith(Prefix,StringComparison.Ordinal)?0
            :k.StartsWith($"{Prefix}{Revelation}:{period}",StringComparison.Ordinal)?1
            :k.StartsWith(TicketPrefix(false)+period,StringComparison.Ordinal)||k.StartsWith(TicketPrefix(true)+period,StringComparison.Ordinal)?-1:0);
    }
    private static int RevelationRewards(IEnumerable<string> keys,long week)=>Count(keys,$"{Prefix}reward:{week}:")-Count(keys,$"{TicketPrefix(true)}{week}:");
    /// <summary>入场每日按角色、每周按账号，奖励每周按账号。</summary>
    internal static (int Daily,int Weekly,int Reward) RevelationUsed(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> account,LocalOculusPeriods period)
    {
        var others=account.Where(r=>r.Character!=assets.CharacterId).Select(r=>r.Receipts.Keys).Append(assets.Receipts.Keys).ToArray();
        return (Math.Max(0,RevelationEntries(assets.Receipts.Keys,period.Week,period.Day)),
            Math.Max(0,others.Sum(keys=>RevelationEntries(keys,period.Week))),Math.Max(0,others.Sum(keys=>RevelationRewards(keys,period.Week))));
    }
    public static (byte Daily,byte Weekly,byte Reward) RevelationRemaining(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> account,DateTimeOffset now)
    {
        var used=RevelationUsed(assets,account,LocalOculusEntryRules.Periods(now));
        static byte Left(byte limit,int spent)=>(byte)Math.Max(0,limit-spent);
        return LocalPlayPolicy.Current.UnlimitedEntries?(RevelationDaily,RevelationWeekly,Left(RevelationWeekly,used.Reward))
            :(Left(RevelationDaily,used.Daily),Left(RevelationWeekly,used.Weekly),Left(RevelationWeekly,used.Reward));
    }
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
            var used=RevelationUsed(assets,account,period);
            return used.Daily>=RevelationDaily?LocalDungeonRejection.DailyEntriesExhausted
                :used.Weekly>=RevelationWeekly?LocalDungeonRejection.WeeklyEntriesExhausted:LocalDungeonRejection.None;
        }
        int daily=guild?3:0;
        if(daily!=0&&Count(assets.Receipts.Keys,day)>=daily)return LocalDungeonRejection.DailyEntriesExhausted;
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
        string weekly=Prefix+"reward:"+LocalOculusEntryRules.Periods(now).Week+":";
        string key=weekly+run.RunId.ToString("N");
        if(RevelationUsed(assets,account,LocalOculusEntryRules.Periods(now)).Reward>=RevelationWeekly)
            return (actor,assets,0);
        int roll=(int)(BitConverter.ToUInt32(run.RunId.ToByteArray())%10000);
        var selected=map.RevelationRewards.First(r=>(roll-=r.Weight)<0);
        var delivery=LocalMailboxRules.DeliverOrdinaryRaid(actor,key,193,selected.Box,1,now);
        if(!delivery.Created)throw new InvalidDataException("Duplicate Revelation delivery");
        return (actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}},
            LocalReceiptAdditions.Append(assets,new(key,candidates[0],"delivered")),delivery.MailId);
    }
}
