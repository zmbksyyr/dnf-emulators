using System.Globalization;
using System.Text.Json;

namespace Serve100.Host;

internal static partial class GmNativeCharacter
{
    private sealed record Period(string Day,string Week,string UtcDay,string DayStart,string WeekStart)
    {
        public static Period At(DateTimeOffset now)
        {
            // 北京时间每天 06:00，周四 06:00。黑色魔物的痕迹另按 UTC 零点计算。
            var day=now.UtcDateTime.AddHours(2).Date;
            var week=day.AddDays(-((int)day.DayOfWeek+3)%7);
            static string Key(DateTime d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            static string Start(DateTime d)=>d.AddHours(-2).ToString("O",CultureInfo.InvariantCulture);
            return new(Key(day),Key(week),Key(now.UtcDateTime),Start(day),Start(week));
        }
    }

    private sealed record Quota(string Key,string Category,string Name,int DailyUsed,int DailyLimit,int WeeklyUsed,
        int? WeeklyLimit,int RewardUsed,int? RewardLimit,bool ActiveRun,string Summary,string ProtectedNote,
        int? ExtraUsed=null,int? ExtraLimit=null,string? ExtraLabel=null)
    {
        public string Scope=>"character";
        public string ResetCycle=>Key=="daily:dark_trace"?"UTC 00:00":Category=="daily_special"?"日 06:00":"日 06:00 / 周四 06:00";
    }

    private static readonly (int Kind,string Name)[] RaidTypes=[(2,"超时空漩涡"),(3,"普雷·伊希斯"),(6,"希洛克攻坚战"),(7,"奥兹玛攻坚战")];
    private static readonly (string Id,string Name)[] WeeklyTypes=[("black1","黑鸦之境（周常）"),("exile","流放者山脉"),("evildomwar","魔界大战"),("oculus","洞察之眼")];
    private static readonly (string Id,string Name,int Limit,int[] Groups)[] DailyTypes=
    [
        ("gent","根特皇宫（每日特奖）",6,[100000002]),
        ("legendary","记忆之地 / 无底坑道",6,[100000176,100000177]),
        ("epic","痛苦地下室 / 暗黑神殿",4,[100000178,100000179,100000180,100000181]),
        ("black_daily","黑鸦之境（日常四图）",4,[100000522,100000523,100000524,100000525]),
        ("dark_trace","黑色魔物的痕迹",5,[9650])
    ];

    private static Quota Raid(Store s,Period p,int kind,string name)
    {
        string table=kind==7?"native_raid3_run":"native_raid2_run";
        var stats=s.Rows($"""
            SELECT count(*) FILTER (WHERE julianday(started_utc)>=julianday($p1)),
                   count(*) FILTER (WHERE julianday(cleared_utc)>=julianday($p1)),
                   count(*) FILTER (WHERE julianday(cleared_utc)>=julianday($p2)),
                   count(*) FILTER (WHERE julianday(cleared_utc)>=julianday($p2) AND mode=3),
                   count(*) FILTER (WHERE closed=0)
            FROM {table} WHERE character_id=$c AND kind=$p0
            """,r=>(entered:r.GetInt32(0),day:Math.Min(1,r.GetInt32(1)),week:Math.Min(2,r.GetInt32(2)),
                hard:Math.Min(1,r.GetInt32(3)),active:r.GetInt32(4)>0),kind,p.DayStart,p.WeekStart).Single();
        string summary=$"今日入场 {stats.entered} · 今日通关 {stats.day}/1 · 本周通关 {stats.week}/2";
        if(kind==6)summary+=$" · 困难 {stats.hard}/1";
        return new("raid:"+kind,"raid",name,stats.day,1,stats.week,2,0,null,stats.active,summary,"保留攻坚局、永久成就和请求回执。",
            kind==6?stats.hard:null,kind==6?1:null,kind==6?"困难周通关":null);
    }

    private static object Raids(Store s)
    {
        var p=Period.At(s.Now);
        var raids=RaidTypes.Select(type=>
        {
            var q=Raid(s,p,type.Kind,type.Name);
            return new {type.Kind,name=type.Kind==3?"伊希斯攻坚战":type.Name,dailyClears=q.DailyUsed,
                weeklyClears=q.WeeklyUsed,q.WeeklyLimit,weeklyHardClears=q.ExtraUsed,hardWeeklyLimit=q.ExtraLimit};
        }).ToArray();
        return new {s.AccountId,s.CharacterId,updatedAt=s.Now,p.Day,p.Week,raids};
    }

    // 表名仅由本地白名单生成，角色、账号、分组、周期和模式值均不从请求拼入 SQL。
    private static Quota Weekly(Store s,Period p,string id,string name)
    {
        string t="native_"+id;
        bool active=s.Scalar($"SELECT 1 FROM {t}_run WHERE character_id=$c AND closed=0 LIMIT 1")!=null;
        string filter=id=="oculus"?" AND mode<>3":"";
        var (day,week)=s.Rows($"""
            SELECT count(*) FILTER (WHERE day_key=$p0),count(*) FILTER (WHERE week_key=$p1)
            FROM {t}_entry WHERE character_id=$c AND account_id=$a {filter}
            """,r=>(r.GetInt32(0),r.GetInt32(1)),p.Day,p.Week).Single();
        int limit=id=="evildomwar"?1:2;
        int reward=id=="evildomwar"?0:Convert.ToInt32(s.Scalar($"SELECT count(*) FROM {t}_reward WHERE character_id=$c AND week_key=$p0 {filter}",p.Week));
        int? extra=id=="oculus"?Convert.ToInt32(s.Scalar("SELECT count(*) FROM native_oculus_reward WHERE character_id=$c AND mode=3 AND day_key=$p0",p.Day)):null;
        string summary=$"日入场 {day}/1 · 周入场 {week}/{limit}";
        if(id!="evildomwar")summary+=$" · 周特奖 {reward}/1";
        if(extra!=null)summary+=$" · 恶念日奖 {extra}/1";
        return new("weekly:"+id,"weekly",name,day,1,week,limit,reward,id=="evildomwar"?null:1,active,summary,
            "保留历史局账本与请求回执。",extra,extra==null?null:1,extra==null?null:"恶念日奖");
    }

    private static Quota Special(Store s,Period p,bool hope)
    {
        string filter=hope?"group_id=8523":"group_id IN (5349,291100320,291100322)";
        var (day,week)=s.Rows($"""
            SELECT coalesce(sum(count) FILTER(WHERE day=$p0),0),coalesce(sum(count),0)
            FROM native_dungeon_special_entry WHERE character_id=$c AND week=$p1 AND {filter}
            """,r=>(r.GetInt32(0),r.GetInt32(1)),p.Day,p.Week).Single();
        if(hope)return new("weekly:hope","weekly","代号：希望",day,2,week,6,0,null,false,
            $"日入场 {day}/2 · 周入场 {week}/6","仅清本周期入场计数。");
        int Read(string kind,string period)=>Convert.ToInt32(s.Scalar("""
            SELECT count FROM native_dungeon_legacy_count WHERE character_id=$c AND group_id=5349 AND kind=$p0 AND period=$p1
            """,kind,period));
        int entered=Read("entry",p.Day),clear=Read("clear",p.Day),reward=Read("week",p.Week);
        day=Math.Max(day,entered);
        week=Math.Max(week,entered);
        return new("weekly:tayberrs","weekly","泰波尔斯",day,5,week,10,reward,6,false,
            $"入场 日 {day}/5 · 周 {week}/10，奖励 日 {clear}/3 · 周 {reward}/6","清除本周期入场与共享组 5349 的计数，保留角色绑定。");
    }

    private static List<Quota> ReadQuotas(Store s,Period p)
    {
        var list=RaidTypes.Select(t=>Raid(s,p,t.Kind,t.Name)).ToList();
        list.AddRange(WeeklyTypes.Select(t=>Weekly(s,p,t.Id,t.Name)));
        list.Add(Special(s,p,false));
        list.Add(Special(s,p,true));
        foreach(var t in DailyTypes)
        {
            int count=t.Groups.Sum(g=>Convert.ToInt32(s.Scalar("""
                SELECT count FROM native_dungeon_daily_reward_v2 WHERE character_id=$c AND group_id=$p0 AND day=$p1
                """,g,t.Id=="dark_trace"?p.UtcDay:p.Day)));
            list.Add(new("daily:"+t.Id,"daily_special",t.Name,count,t.Limit,0,null,count,t.Limit,false,
                $"今日已领 {count}/{t.Limit}","保留历史领奖审计。"));
        }
        return list;
    }

    private static object Quotas(Store s)
    {
        var p=Period.At(s.Now);
        return new {s.AccountId,s.CharacterId,s.Revision,editable=true,online=false,updatedAt=s.Now,p.Day,p.Week,quotas=ReadQuotas(s,p)};
    }

    private static object Reset(Store s,JsonElement data)
    {
        if(data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty("scope",out var choice)||choice.ValueKind!=JsonValueKind.String)
            throw new InvalidDataException("请指定重置范围。");
        var scope=choice.GetString();
        var p=Period.At(s.Now);
        var all=ReadQuotas(s,p);
        var selected=all.Where(q=>scope=="all"||scope==q.Category).ToList();
        if(scope=="keys")
        {
            if(!data.TryGetProperty("keys",out var keys)||keys.ValueKind!=JsonValueKind.Array||keys.GetArrayLength()>all.Count)
                throw new InvalidDataException("请选择有效的副本项目。");
            foreach(var key in keys.EnumerateArray())
            {
                var q=key.ValueKind==JsonValueKind.String?all.Find(q=>q.Key==key.GetString()):null;
                if(q==null||selected.Contains(q))throw new InvalidDataException("选择了不支持或重复的副本项目。");
                selected.Add(q);
            }
        }
        if(selected.Count==0)throw new InvalidDataException("请选择有效的副本重置范围。");
        if(selected.Any(q=>q.ActiveRun))throw new InvalidDataException("存在进行中的副本，请先结束该局。");
        int changed=0;
        foreach(var q in selected)
        {
            string id=q.Key.Split(':')[1];
            if(q.Category=="raid")
            {
                string table=id=="7"?"native_raid3_run":"native_raid2_run";
                changed+=s.Execute($"""
                    UPDATE {table} SET started_utc=NULL,cleared_utc=NULL WHERE character_id=$c AND kind=$p0 AND closed=1
                    AND (julianday(started_utc)>=julianday($p1) OR julianday(cleared_utc)>=julianday($p1))
                    """,int.Parse(id,CultureInfo.InvariantCulture),p.WeekStart);
            }
            else if(q.Category=="daily_special")
            {
                var t=DailyTypes.Single(t=>t.Id==id);
                foreach(int group in t.Groups)
                    changed+=s.Execute("""
                        DELETE FROM native_dungeon_daily_reward_v2 WHERE character_id=$c AND group_id=$p0 AND day=$p1
                        """,group,id=="dark_trace"?p.UtcDay:p.Day);
            }
            else if(id is "hope" or "tayberrs")
            {
                int[] groups=id=="hope"?[8523]:[5349,291100320,291100322];
                foreach(int group in groups)
                    changed+=s.Execute("""
                        DELETE FROM native_dungeon_special_entry WHERE character_id=$c AND group_id=$p0 AND week=$p1
                        """,group,p.Week);
                if(id=="tayberrs")
                    changed+=s.Execute("""
                        DELETE FROM native_dungeon_legacy_count WHERE character_id=$c AND group_id=5349
                        AND ((kind IN ('entry','clear') AND period=$p0) OR (kind='week' AND period=$p1))
                        """,p.Day,p.Week);
            }
            else
            {
                string table="native_"+WeeklyTypes.Single(t=>t.Id==id).Id;
                changed+=s.Execute($"DELETE FROM {table}_entry WHERE character_id=$c AND account_id=$a AND week_key=$p0",p.Week);
                if(id!="evildomwar")
                    changed+=s.Execute($"DELETE FROM {table}_reward WHERE character_id=$c AND week_key=$p0",p.Week);
            }
        }
        return new {message=$"已核对当前角色 {selected.Count} 个项目，清理 {changed} 条周期记录。未列出的玩法与账号共用次数保持不变。",changed};
    }
}
