using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Guild and Chester have no per-character quota in FreshRoot. Count only
    // settlements published since installation. These display fields never
    // participate in admission, drops or the guild-wide purification gauge.
    private const string WeeklyReportKey="adventure_weekly_clears";
    internal CharRow RecordWeeklyDungeon(GameSession s,DateTimeOffset now)
    {
        int slot=s.DungeonId switch
        {
            100000176=>10,100000177=>11,100000178=>12,>=100000179 and <=100000181=>13,
            _=>GuildDungeon.Find(s.DungeonId)!=null ? 8 : -1
        };
        if(slot<0 || !s.SettlementStarted || !s.SettlementPublished || s.DungeonEnteredAt==default)return null;
        lock(_gate)
        {
            var row=s.Selected;
            if(row==null || row.AccountId!=s.Account)return null;
            var root=JsonNode.Parse(row.StateJson).AsObject();
            root[WeeklyReportKey]??=new JsonObject();
            var counters=root[WeeklyReportKey].AsObject();
            long stamp=s.DungeonEnteredAt.UtcTicks;
            if(stamp<=(counters["last"]?.GetValue<long>()??0))return null;
            counters["last"]=stamp;
            if(counters["week"]?.GetValue<string>()!=DungeonCountsWeek(now))
            {
                counters["week"]=DungeonCountsWeek(now);
                counters["guild"]=0;
            }
            if(counters["day"]?.GetValue<string>()!=DungeonCountsDay(now))
            {
                counters["day"]=DungeonCountsDay(now);
                for(int i=10;i<=13;i++)counters[$"chester{i}"]=0;
            }
            string key=slot==8?"guild":$"chester{slot}";
            counters[key]=Math.Min(int.MaxValue,(long)ReadCount(counters,key)+1);
            return CommitCharacterState(row,root.ToJsonString());
        }
    }
}
