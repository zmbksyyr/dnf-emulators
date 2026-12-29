using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Serve100.Host;

internal static partial class GmNativeGlobal
{
    private sealed record Activity(int Id,string Title,string Group,string Protocol,string Source,string Description,
        bool Default=true,bool Calendar=true,string? Reset=null);
    private const string Featured="同期主打活动",Regular="常驻配套事件",Attendance="原生站街与签到";
    private static readonly Activity[] Activities=
    [
        new(4170,"地下城采矿大亨",Featured,"N108/C681","event/chn_event/aiolitemining.evt","矿区采集、熔炉抽取与兑换。"),
        new(374,"最强大作战",Featured,"N108/N1616/C680","event/properdungeonmissionevent.evt","每周推荐地下城与阶段补给。"),
        new(4171,"命运的抉择Ⅱ：混沌的余响",Featured,"N108/C681/C707","event/chn_event/eventfate.evt","关卡挑战与奖励兑换。"),
        new(2585,"机智的畅玩探索",Featured,"N108/N2078/C1873","live/event/chn/2021/0914_wisednflife/","每日、每周与累计探索任务。"),
        new(143,"裂缝注视者快车道",Featured,"N108/C613/C614/C694","event/specevent.evt","通行证与通关累计奖励。"),
        new(2531,"迎冒险家回归 多重好礼大派送",Featured,"N108/N1811/N1935/C1759","ui/event/chn_event_2020/returnevent/","回归签到和推荐地下城任务。"),
        new(2615,"每周任务改版",Featured,"N108/N1769..1771","etc/adventurersystem/weeklymission.etc","周常任务与账号角色绑定。"),
        new(2520,"阿拉德探险记 第7季",Featured,"N108/N1850/C1767/C1768","etc/aradpass_season7.etc","赛季任务和探险奖励。"),
        new(2554,"圣者遗物箱",Featured,"N108/EV2554","etc/randombox.etc","封印遗物和礼盒。"),
        new(2583,"城镇氛围与定时调度",Regular,"N108/N2035","etc/townscheduler.etc","城镇节庆与活动 NPC 排班。",Calendar:false),
        new(2602,"积分商城任务与成就",Regular,"N108/N2091/N2092/C1911","etc/chn_mileageshopmission.etc","商城积分任务及累计领取。",Calendar:false),
        new(387,"周末/每周累计在线站街",Attendance,"N108/N1761/C680","event/periodconnectionkeepingevent.evt","累计在线时间与分期奖励。",false,true,"ev387"),
        new(2586,"每日签到·再次相逢",Attendance,"N108/N2047/C1877","event/chn_event/chn_youcomeagaindailyattendance.evt","28 天签到记录。",false,true,"ev2586"),
        new(228,"网吧在线站街时间点",Attendance,"N108/C624/N948/N99","etc/pcroomtimepoint.etc","网吧在线时间、每日和周期奖励。",false,false,"pcroom"),
        new(115,"燃烧疲劳活动","增益活动","N108/C554/N476","etc/burningfatiguebanarea.etc","疲劳与副本经验加成开关。",false,false)
    ];
    private static readonly (string Name,int Type,int Buff,int Exp)[] PcTiers=
    [
        ("关闭",0,0,0),("史诗网吧特权（S级）",128,1249,20),("传说网吧特权（A级）",129,1250,20),("普通网吧特权（B级）",130,1251,10)
    ];

    private sealed record Config(long Version,JsonObject Doc)
    {
        public string Tag=>Revision(new {Version,Doc});
        public Dictionary<int,JsonObject> Overrides()
        {
            Dictionary<int,JsonObject> result=[];
            var array=Doc["ActivityOverrides"]??Doc["Overrides"];
            if(array==null)return result;
            if(array is not JsonArray values)throw new InvalidDataException("活动覆盖列表格式异常。");
            foreach(var node in values)
                if(node is not JsonObject item||Field(item,"EventId",0) is not >0||!result.TryAdd(Field(item,"EventId",0),item))
                    throw new InvalidDataException("活动覆盖列表中存在无效或重复的编号。");
            return result;
        }
    }

    private static Config ReadConfig(Store db)
    {
        var cfg=db.Read("SELECT version,document FROM native_event_center_config WHERE id=1",
            row=>new Config(row.GetInt64(0),Document(row.GetString(1)))).SingleOrDefault()??new Config(0,new JsonObject());
        if(cfg.Version<0||Field(cfg.Doc,"ConfigVersion",cfg.Version)!=cfg.Version||Field(cfg.Doc,"PcRoomTier",0) is <0 or >3
            ||Field(cfg.Doc,"PcRoomFatigueBonus",0) is <0 or >156)
            throw new InvalidDataException("原生活动版本或网吧配置异常。");
        return cfg;
    }

    private static void ChangeActivities(JsonElement request,Dictionary<int,JsonObject> entries,long now)
    {
        if(Flag(request,"restoreDefaults"))
        {
            foreach(var item in Activities)entries.Remove(item.Id);
            return;
        }
        if(Optional(request,"items") is not {ValueKind:JsonValueKind.Array} changes||changes.GetArrayLength()<1
            ||changes.GetArrayLength()>Activities.Length)throw new InvalidDataException("请选择要调整的活动。");
        HashSet<int> changed=[];
        foreach(var item in changes.EnumerateArray())
        {
            int id=(int)Number(item,"eventId",1,int.MaxValue);
            var activity=Activities.SingleOrDefault(e=>e.Id==id)??throw new InvalidDataException("未知活动编号。");
            if(!changed.Add(id))throw new InvalidDataException("同一活动只能设置一次。");
            string mode=Text(item,"mode");
            if(mode is not ("default" or "on" or "off" or "scheduled"))throw new InvalidDataException("活动模式无效。");
            long? begin=null,end=null;
            if(mode=="scheduled")
            {
                begin=Number(item,"startUnix",1,253402300799);
                end=Number(item,"endUnix",1,253402300799);
                if(end<=begin)throw new InvalidDataException("活动结束时间必须晚于开始时间。");
            }
            string? title=Optional(item,"customTitle")!=null?Text(item,"customTitle").Trim():null;
            if(title?.Length==0)title=null;
            if(title is {Length:>32}||title?.Any(char.IsControl)==true)throw new InvalidDataException("活动标题含控制字符或超过 32 字。");
            bool? show=Optional(item,"showInCalendar")!=null?Flag(item,"showInCalendar"):null;
            if(show==activity.Calendar)show=null;
            if(mode=="default"&&title==null&&show==null){entries.Remove(id);continue;}
            var row=entries.GetValueOrDefault(id)??new JsonObject();
            row["EventId"]=id;row["Mode"]=mode;row["StartUnix"]=begin;row["EndUnix"]=end;
            row["CustomTitle"]=title;row["ShowInCalendar"]=show;row["UpdatedAt"]=now;
            entries[id]=row;
        }
    }

    internal static long ResetAccount(JsonElement body)=>Number(body,"accountId");
    private static object Events(Store db,NameValueCollection query,JsonElement? body,string route,Action<JsonObject>? rebaseOnlineTime=null)
    {
        long? uid=body is {} args&&Optional(args,"accountId")!=null?Number(args,"accountId"):QueryId(query,"accountId");
        if(uid!=null)db.Account(uid.Value);
        string day=DateTimeOffset.FromUnixTimeSeconds(db.Now).ToOffset(China).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var config=ReadConfig(db);
        bool reset=route.EndsWith("/reset",StringComparison.Ordinal);
        if(body is {} edit)
        {
            if(!reset||Optional(edit,"revision")!=null)Verify(edit,config.Tag);
            var document=config.Doc;
            var entries=config.Overrides();
            int tier=Field(document,"PcRoomTier",0),bonus=Field(document,"PcRoomFatigueBonus",0);
            switch(route)
            {
                case "event-center/pc-room":
                    tier=(int)Number(edit,"tier",0,3);
                    bonus=(int)Number(edit,"fatigueBonus",0,156);
                    break;
                case "event-center/activities":
                    ChangeActivities(edit,entries,db.Now);
                    break;
                default:
                    if(uid==null)throw new InvalidDataException("请指定需要重置的账号。");
                    if(route=="event-center/pc-room/reset")
                    {
                        string scope=Text(edit,"scope");
                        if(scope is not ("daily" or "period" or "login" or "rental" or "all"))
                            throw new InvalidDataException("网吧重置范围无效。");
                        ResetPc(db,uid.Value,day,scope);
                    }
                    else ResetActivity(db,uid.Value,day,Number(edit,"eventId"),rebaseOnlineTime);
                    break;
            }
            var records=new JsonArray(entries.OrderBy(p=>p.Key).Select(p=>p.Value.DeepClone()).ToArray());
            long version=checked(config.Version+1);
            document["PcRoomTier"]=tier;
            document["PcRoomFatigueBonus"]=bonus;
            document["ConfigVersion"]=version;
            document["UpdatedAt"]=db.Now;
            document["ActivityOverrides"]=records;
            document["Overrides"]=records.DeepClone();
            document["IsDefault"]=tier==0&&bonus==0&&records.Count==0;
            db.Write("""
                INSERT INTO native_event_center_config(id,document,version) VALUES(1,@p0,@p1)
                ON CONFLICT(id) DO UPDATE SET document=excluded.document,version=excluded.version
                """,document.ToJsonString(),version);
            config=ReadConfig(db);
            if(config.Version!=version||!JsonNode.DeepEquals(document,config.Doc))throw new InvalidDataException("活动配置回读不符。");
            if(reset)
            {
                bool applied=route=="event-center/activities/reset"&&Number(edit,"eventId")==387;
                return new {success=true,replay=false,configVersion=version,gameplayApplied=applied,
                    message=applied?"已重置账号的累计在线时长与签到进度。":Stored};
            }
        }
        uid??=db.Value("SELECT min(id) FROM account HAVING count(*)=1") as long?;
        return EventView(db,config,uid,day,body!=null);
    }

    private static void ResetActivity(Store db,long uid,string day,long id,Action<JsonObject>? rebaseOnlineTime)
    {
        switch(id)
        {
            case 387:
                var doc=db.Doc(uid,"period_connection")??new JsonObject();
                doc["Edition"]=2;doc["CurrentPeriod"]=1;doc["OnlineSeconds"]=0;doc["ReachedMask"]=0;
                doc["ClaimedMask"]=0;doc["SignedCount"]=0;doc["ObservedAt"]=db.Now;
                doc["ClearedRunIds"]=null;doc["Runs"]=new JsonArray();
                rebaseOnlineTime?.Invoke(doc);
                db.Save(uid,"period_connection",doc);
                break;
            case 2586:
                db.Save(uid,"daily_attendance",new JsonObject
                {
                    ["Edition"]=2,["StartDay"]=day,["ClaimedDaysMask"]=0,["ComeAgainClaimed"]=false,["ObservedAt"]=db.Now
                });
                break;
            case 228:ResetPc(db,uid,day,"timepoint");break;
            default:throw new InvalidDataException("该活动没有可重置的进度。");
        }
    }

    private static void ResetPc(Store db,long uid,string day,string scope)
    {
        var progress=db.Doc(uid,"pcroom_state")??new JsonObject();
        bool daily=scope is "daily" or "all" or "timepoint"||Field(progress,"DayKey","")!=day;
        bool period=scope is "period" or "all" or "timepoint";
        progress["DayKey"]=day;
        foreach(string key in new[]{"OnlineSeconds","QqClaimedMask","TimePointDailyClaimedMask"})
            if(daily||progress[key]==null)progress[key]=0;
        foreach(string key in new[]{"TimePointPeriodProgress","TimePointPeriodClaimedMask"})
            if(period||progress[key]==null)progress[key]=0;
        if(scope is "login" or "all"||progress["LoginRewardDay"]==null)progress["LoginRewardDay"]="";
        if(scope is "rental" or "all")
            db.Write("DELETE FROM native_pcroom_rental_day WHERE account_id=@p0 AND day=@p1",uid,day);
        if(scope is "rental" or "all"||progress["LegendaryRentalDay"]==null){progress["LegendaryRentalDay"]="";progress["RentalCharacters"]=new JsonArray();}
        progress["ObservedAt"]=db.Now;
        db.Save(uid,"pcroom_state",progress);
    }

    private static object EventView(Store db,Config cfg,long? uid,string day,bool edited)
    {
        var entries=cfg.Overrides();
        int tier=Field(cfg.Doc,"PcRoomTier",0),fatigueBonus=Field(cfg.Doc,"PcRoomFatigueBonus",0);
        var info=PcTiers[tier];
        var tiers=PcTiers.Select((t,i)=>new {tier=i,name=t.Name,premiumType=t.Type,buffIndex=t.Buff,expPercent=t.Exp,
            summary=i==0?"关闭网吧特权。":$"原生档位的经验加成为 {t.Exp}%。{Preview}"}).ToArray();
        var pc=uid is {} owner?db.Doc(owner,"pcroom_state"):null;
        bool today=Field(pc,"DayKey","")==day;
        long seconds=today?Field(pc,"OnlineSeconds",0L):0;
        int daily=today?Field(pc,"TimePointDailyClaimedMask",0):0,period=Field(pc,"TimePointPeriodClaimedMask",0),
            steps=Field(pc,"TimePointPeriodProgress",0);
        var progress=uid==null?null:new {accountId=uid,dayKey=day,onlineSeconds=seconds,
            reachedQqStages=seconds==0?0:(int?)null,qqClaimedMask=today?Field(pc,"QqClaimedMask",0):0,
            timePointDailyClaimedMask=daily,timePointPeriodProgress=steps,timePointPeriodClaimedMask=period,
            loginRewardClaimedToday=Field(pc,"LoginRewardDay","")==day,legendaryRentalClaimedToday=Field(pc,"LegendaryRentalDay","")==day,
            rent3thClaimedToday=db.Value("SELECT 1 FROM native_pcroom_rental_day WHERE account_id=@p0 AND day=@p1",uid,day)!=null};
        var pcRoom=new {tier,tierName=info.Name,premiumType=info.Type,buffIndex=info.Buff,fatigueBonus,maximumFatigueBonus=156,
            tiers,accountProgress=progress};
        string? Summary(int id)
        {
            if(uid==null)return null;
            if(id==387)
            {
                var data=db.Doc(uid.Value,"period_connection");
                return $"第 {Field(data,"CurrentPeriod",1)} 期，已累计 {Field(data,"OnlineSeconds",0L)/60} 分钟";
            }
            if(id==2586)
            {
                var data=db.Doc(uid.Value,"daily_attendance");
                return $"已签到 {BitOperations.PopCount(Field(data,"ClaimedDaysMask",0u))}/28 天";
            }
            return id==228?$"今日在线 {seconds/60} 分钟，累计 {steps} 步":null;
        }
        var activities=Activities.Select(a=>
        {
            var setting=entries.GetValueOrDefault(a.Id);
            var mode=Field(setting,"Mode","default");
            var title=Field<string?>(setting,"CustomTitle",null);
            long? start=setting?["StartUnix"]==null?null:Field(setting,"StartUnix",0L);
            long? end=setting?["EndUnix"]==null?null:Field(setting,"EndUnix",0L);
            bool enabled=mode switch
            {
                "on"=>true,"off"=>false,"default"=>a.Default,"scheduled"=>start<=db.Now&&db.Now<end,
                _=>throw new InvalidDataException("未知的活动状态。")
            };
            return new {eventId=a.Id,group=a.Group,name=title??a.Title,defaultName=a.Title,description=a.Description,
                defaultEnabled=a.Default,mode,effectiveEnabled=enabled,hasCalendarDetail=a.Calendar,
                showInCalendar=Field(setting,"ShowInCalendar",a.Calendar),startUnix=start,endUnix=end,customTitle=title,
                resettable=a.Reset!=null,resetScope=a.Reset,protocolSummary=a.Protocol,pvfSource=a.Source,accountProgressSummary=Summary(a.Id)};
        }).ToArray();
        return new {revision=cfg.Tag,configVersion=cfg.Version,nowUnix=db.Now,isDefault=tier==0&&fatigueBonus==0&&entries.Count==0,
            accountId=uid,pcRoom,activities,gameplayApplied=false,message=edited?Stored:Preview};
    }
}
