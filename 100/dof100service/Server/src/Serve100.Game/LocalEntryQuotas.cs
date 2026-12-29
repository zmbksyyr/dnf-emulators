using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEntryQuota(string Key,string Category,string Name,string ResetCycle,int DailyUsed,int? DailyLimit,
    int? WeeklyUsed,int? WeeklyLimit,int? RewardUsed=null,int? RewardLimit=null,string ProtectedNote="")
{
    public string Scope=>"character";
    public bool Empty=>DailyUsed<=0&&WeeklyUsed is null or <=0&&RewardUsed is null or <=0;
    public string Summary
    {
        get
        {
            static string Of(int used,int? limit)=>limit is {} max?$"{used}/{max}":used.ToString();
            return $"今日已用 {Of(DailyUsed,DailyLimit)}"+(WeeklyUsed is {} week?$" · 本周已用 {Of(week,WeeklyLimit)}":"")
                +(RewardUsed is {} reward?$" · 周奖励 {Of(reward,RewardLimit)}":"");
        }
    }
}

/// <summary>GM 查看和恢复角色的入场、领奖次数。只读写副本自己判断次数用的凭证，没有第二份计数。</summary>
public static class LocalEntryQuotas
{
    public const uint Rift=316;
    private const string Cycle="日 06:00 / 周四 06:00";
    private static readonly (string Id,string Name,string Prefix)[] Raids=
        [("fiendwar","超时空漩涡","fiendwar:"),("prey","普雷·伊希斯","prey:"),("siroco","希洛克攻坚战","siroco:"),("ozma","奥兹玛攻坚战","ozma-normal:")];
    private static readonly (uint Dungeon,string Name)[] Specials=
    [
        (LocalDungeonSpecialRewardRules.Ghent,"根特皇宫"),(LocalDungeonSpecialRewardRules.MineOfAbyss,"无底坑道"),
        (LocalDungeonSpecialRewardRules.MemoryLand,"记忆之地"),(LocalDungeonSpecialRewardRules.CryptOfPain,"痛苦地下室"),
        (LocalDungeonSpecialRewardRules.DarkTemple,"暗黑神殿")
    ];

    public static ImmutableArray<LocalEntryQuota> Read(LocalAssetsSnapshot assets,DateTimeOffset now,Func<uint,byte>? specialLimit=null)
    {
        var p=LocalOculusEntryRules.Periods(now);long day=LocalProgressionRules.DayKey(now);
        int Count(string prefix)=>assets.Receipts.Keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal));
        var rows=ImmutableArray.CreateBuilder<LocalEntryQuota>();
        var raidWeek=LocalRaid.WeeklyReceiptPeriod(now);
        foreach(var raid in Raids)
            rows.Add(new("raid:"+raid.Id,"raid",raid.Name,"日 06:00 / 周六 06:00",Count($"{raid.Prefix}day:{p.Day}"),1,
                Enumerable.Range(1,2).Count(n=>assets.Receipts.ContainsKey($"{raid.Prefix}week:{raidWeek}:{n}")),2,ProtectedNote:"按通关计次；重置后可再次通关并领取奖励。"));
        var war=LocalEvildomWarAdmission.Used(assets,p);
        var hope=LocalHopeAdmission.Used(assets,p);
        rows.Add(new("weekly:hope","weekly","代号：希望",Cycle,hope.Daily,LocalOperationHope.DailyLimit,hope.Weekly,LocalOperationHope.WeeklyLimit));
        rows.Add(new("weekly:evildomwar","weekly","魔界大战",Cycle,war.Daily,1,war.Weekly,1));
        var crow=LocalBlackCrowCounts.Used(assets,p);
        rows.Add(new("weekly:black1","weekly","黑鸦之境",Cycle,crow.Daily,LocalBlackCrowCounts.DailyLimit,crow.Weekly,
            LocalBlackCrowCounts.WeeklyLimit,crow.Card,LocalBlackCrowCounts.RewardLimit,"周奖励为通关翻牌，一起重置。"));
        var exile=LocalExileCounts.Read(assets,now);
        rows.Add(new("weekly:exile","weekly","流放者山脉",Cycle,exile.DailyUsed,1,exile.WeeklyUsed,2,
            Math.Max(exile.BossUsed,LocalExileRewardRules.CardUsed(assets,now)),LocalExileRewardRules.WeeklyRewards,"周奖励为首领掉落和通关翻牌，一起重置。"));
        var (specialUsed,specialTotal)=LocalOculusRewardEntitlements.Count(assets,now,out var oculus);
        rows.Add(new("weekly:oculus","weekly","洞察之眼",Cycle,oculus.DailyUsed,1,oculus.WeeklyUsed,2,
            ProtectedNote:$"只重置入场；本周特奖 {specialUsed}/{specialTotal} 不重置。"));
        rows.Add(new("weekly:rift","weekly","魔界裂缝","日 06:00",Count($"rift-entry:v1:{Rift}:{day}:"),null,null,null));
        foreach(var row in Specials)
            rows.Add(new("daily:"+row.Dungeon,"daily_special",row.Name,"日 06:00",
                Math.Max(0,LocalDungeonSpecialRewardRules.Used(assets,day,row.Dungeon)-LocalDungeonSpecialRewardCredits.Added(assets.Receipts,day,row.Dungeon)),
                specialLimit?.Invoke(row.Dungeon) is >0 and var limit?limit:null,null,null,ProtectedNote:"每日特奖次数。"));
        return rows.ToImmutable();
    }

    /// <summary>有恢复券的玩法补一张恢复凭证，没有的删掉本周期计数；历史通关凭证都保留。</summary>
    public static LocalAssetsSnapshot Reset(LocalAssetsSnapshot assets,IEnumerable<string> keys,DateTimeOffset now)
    {
        var p=LocalOculusEntryRules.Periods(now);long day=LocalProgressionRules.DayKey(now);
        var current=assets;
        void Add(string key,string input,string result)
        {
            long revision=checked(current.Revision+1);
            current=current with {Revision=revision,Receipts=current.Receipts.Add(key,new LocalRewardReceipt(key,input,result){Revision=revision})};
        }
        void Restore(int count,string key,string result)
        {for(;count>0;count--)Add(key+Guid.NewGuid().ToString("N"),"gm",result);}
        void Remove(params string[] prefixes)
            =>current=current with {Revision=checked(current.Revision+1),Receipts=current.Receipts.RemoveRange(
                current.Receipts.Keys.Where(k=>prefixes.Any(prefix=>k.StartsWith(prefix,StringComparison.Ordinal))).ToArray())};
        foreach(string key in keys)
        {
            string id=key.Split(':')[^1];
            if(key.StartsWith("raid:",StringComparison.Ordinal))
            {
                string prefix=Raids.Single(row=>row.Id==id).Prefix;
                Remove($"{prefix}day:{p.Day}",$"{prefix}week:{LocalRaid.WeeklyReceiptPeriod(now)}:");
            }
            else if(key.StartsWith("daily:",StringComparison.Ordinal))Remove($"dungeon-special:{id}:{day}:",$"dungeon-special-credit:{id}:{day}:");
            else if(id=="rift")Remove($"rift-entry:v1:{Rift}:{day}:");
            else if(id=="hope")Remove(LocalHopeAdmission.WeekPrefix(p.Week),LocalHopeAdmission.TicketPrefix(p.Week));
            else if(id=="evildomwar")
                foreach(string entry in LocalEvildomWarAdmission.Restores(current,p))Add(entry,"gm","restored");
            else if(id=="black1")
            {
                var used=LocalBlackCrowCounts.Used(current,p);
                Restore(used.Daily,LocalBlackCrowCounts.RestoreKey(LocalBlackCrowCounts.EntryTicket,p),"restore-daily");
                Restore(used.Weekly-used.Daily,LocalBlackCrowCounts.RestoreKey(LocalBlackCrowCounts.EntryTicket,p),"restored");
                Restore(used.Card,LocalBlackCrowCounts.RestoreKey(LocalBlackCrowCounts.CardTicket,p),"restored");
            }
            else if(id=="exile")
            {
                var used=LocalExileCounts.Read(current,now);
                Restore(used.DailyUsed,$"exile-entry-ticket:{p.Week}:{p.Day}:","restored");
                Restore(used.WeeklyUsed-used.DailyUsed,$"exile-entry-ticket:{p.Week}:0:","restored");
                Restore(used.BossUsed,$"exile-boss-ticket:{p.Week}:","restored");
                Restore(LocalExileRewardRules.CardUsed(current,now),$"exile-card-ticket:{p.Week}:","restored");
            }
            else if(id=="oculus")
                foreach(var credit in LocalOculusEntryRules.Credits(current,now,"GM 重置入场次数"))
                    Add(LocalOculusEntryRules.CreditKey(credit.OperationId),JsonSerializer.Serialize(credit),LocalOculusEntryRules.CreditResult);
            else throw new InvalidDataException("选择了不支持的副本项目。");
        }
        return current;
    }

    /// <summary>正在打的那一局依赖入场凭证，结束前不能重置。</summary>
    public static string? Busy(SessionSnapshot snapshot,Func<string,bool> selected)
    {
        if(snapshot.Get<LocalRaidState>() is {Timer.Running:true} raid)
        {
            string? key=raid.Options?.Raid switch {2=>"raid:fiendwar",3=>"raid:prey",6=>"raid:siroco",7=>"raid:ozma",_=>null};
            if(key!=null?selected(key):Raids.Any(r=>selected("raid:"+r.Id)))
                return "本次重置包含正在进行的攻坚，请先结束这一局或只选择其他副本。";
        }
        return selected("weekly:hope")&&snapshot.Get<LocalDungeonState>() is {Definition.Hope:not null,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}
            ||selected("weekly:evildomwar")&&snapshot.Get<LocalEvildomWarState>()?.Phase is LocalEvildomWarPhase.Countdown or LocalEvildomWarPhase.Running
            ||selected("weekly:black1")&&snapshot.Get<LocalBlackCrowState>()?.Phase is LocalBlackCrowPhase.Running
            ||selected("weekly:exile")&&snapshot.Get<LocalExileState>()?.Phase is LocalExilePhase.Countdown or LocalExilePhase.Running
            ||selected("weekly:oculus")&&snapshot.Get<LocalOculusState>()?.Phase is LocalOculusPhase.Starting or LocalOculusPhase.Running
            ?"本次重置包含正在进行的周常，请先结束这一局或只选择其他副本。":null;
    }
}
