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
        new(2613,"强者之路·胆魄",Featured,"N108/专属频道","etc/dpl.etc","在强者之路频道挑战普通或试炼模式。",Default:false),
        new(2631,"魂·异界－彼方次元",Featured,"专属频道","town/sainthorn_2022.twn","依赖魂异界城镇和六个副本。",Default:false),
        new(2646,"圣域降临",Featured,"城镇 155","0526_Pre_Sanctus_Bellum","依赖圣域场景、巴恩与任务资源。",Default:false),
        new(4180,"精灵战歌",Featured,"C1953–1955","elventowerdefense.evt","布阵、研究和防守。",Default:false),
        new(4181,"精灵宝戒",Featured,"C681/4179","jewelcraft.evt","控制制作、锻造和宝戒入口。",Default:false),
        new(4182,"精灵传说·世界树",Featured,"C681/4182","7th_aniv_spec.evt","世界树任务和累计奖励。",Default:false),
        new(4188,"精灵之森大冒险",Featured,"精灵之森","30secdungeon.evt","依赖精灵城镇和森林关卡。",Default:false),
        new(10003,"精灵城镇",Regular,"城镇 156","7th_ElvenTown.map","精灵之森的前置城镇。",Default:false,Calendar:false),
        new(320,"利刃之影",Attendance,"N108/N1340/C680/C1405","live/event/kor/2021/0624_bladespoiler/dailygiftevent.evt","每日领取本版预热礼包。"),
        new(2370,"赛丽亚的瑰丽花篮",Attendance,"N108/N1198/C681/C1288","490025771","推荐地下城签到、周末双倍和四档花篮。"),
        new(2637,"萌萌熊猫对对胖",Featured,"N108/C681/N2166","490026238","限时翻牌配对，通关五次推荐地下城可重置一次。"),
        new(389,"与土罐携手·阿拉德流浪之旅",Featured,"N108/N1292/N1785/C681","490026073","旅程进度和挑战任务，同时控制 312。"),
        new(615,"土罐的特别袖珍罐商店",Featured,"N108/N2134/C680","490026073","开罐和能量奖励。"),
        new(2636,"土罐的笔记本",Featured,"N108/C208/C1956","490711013","笔记本、钥匙和幸运盒。"),
        new(427,"奇迹缝纫机",Featured,"N108/C208","stackable/cash/chn_490708342.stk","消耗一台缝纫机和两个奇迹线团，按本版分组奖池抽取装扮或礼盒。"),
        new(2528,"公会庆典",Featured,"N108/C21/C507/C1776/C1777","town/guildagit_2019.twn","在公会大厅找希曼·斯特拉购券参加庆典。"),
        new(2107,"刃影之歌",Featured,"N108/C680/C681/N1588/N2085","event/songofbladespeceventscript.evt","刃影活动角色绑定与成长任务，同时控制 368、851。"),
        new(2532,"阿拉德谋略战第二季",Featured,"N108/C1760/N1812–1816","event/gcontents/200114_monstermockbattle/monstermockbattle.evt","怪物召唤、编队、剧情与试炼。同步控制配套标志 2565。"),
        new(601,"像素勇士大创造",Featured,"N108/C680/C681/N1940","event/chn_event/210311_bitandfigther/bitandfightereventinfo.evt","像素城镇建设、制作与探险。"),
        new(2557,"飞空艇传说",Featured,"N108/C680/C681/N2072","live/event/chn/2021/0617_flyingshipstory/mission.evt","飞空艇航行、建设与贸易。"),
        new(2208,"累计签到",Attendance,"N108/C1107/C681/N1084","event/chn_event/chn_totalattendance.evt","推荐地下城通关、签到与累计奖励。"),
        new(2365,"骑士大竞猜",Featured,"N108/C1285–1287/N1232/C21","event/chn_event/chn_joust.evt","骑士竞猜、支援、结算与活动商店。"),
        new(2403,"黄金之沙 神秘之瞳",Featured,"N108/C43/C1443/N1565/C21","event/chn_event/chn_harvest2017.evt","推荐地下城收集、眼瞳祈愿、累计奖励和真理之光兑换。"),
        new(2347,"消暑果汁机",Attendance,"N108/322/C680","event/juicemakeevent.evt","每日四档水果礼盒，十种原版配方。"),
        new(313,"累积在线得好礼",Attendance,"N108/C680/N1294","event/honeytime.evt","在线时间与累计天数奖励。"),
        new(4170,"地下城采矿大亨",Featured,"N108/C681","event/chn_event/aiolitemining.evt","矿区采集、熔炉抽取与兑换。"),
        new(374,"最强大作战",Featured,"N108/N1616/C680","event/properdungeonmissionevent.evt","每周推荐地下城与阶段补给。"),
        new(4171,"命运的抉择Ⅱ：混沌的余响",Featured,"N108/C681/C707","event/chn_event/eventfate.evt","关卡挑战与奖励兑换。"),
        new(2585,"机智的畅玩探索",Featured,"N108/N2035/C1873","live/event/chn/2021/0914_wisednflife/","每日、每周与累计探索任务。"),
        new(143,"裂缝注视者快车道",Featured,"N108/C614/N538","event/specevent.evt","通行证与通关累计奖励。"),
        new(2531,"迎冒险家回归 多重好礼大派送",Featured,"N108/N1811/N1935/C1759","ui/event/chn_event_2020/returnevent/","回归签到和推荐地下城任务。"),
        new(2615,"每周任务改版",Featured,"N108/C1917/N2110","etc/adventurersystem/weeklymission.etc","周常任务与账号角色绑定。"),
        new(2484,"DNF优享礼遇特权",Regular,"N108/N1632/C1632/C1633/C1769","etc/chn_privilegeservice.etc","控制主入口和租赁窗口，实际使用仍需账号特权和当日资格。",Calendar:false),
        new(2520,"阿拉德探险记 第7季",Featured,"N108/N1850/C1767/C1768","etc/aradpass_season7.etc","赛季任务和探险奖励。"),
        new(2554,"圣者遗物箱",Featured,"N108/EV2554","etc/randombox.etc","封印遗物和礼盒。"),
        new(2583,"城镇氛围与定时调度",Regular,"N108","etc/townscheduler.etc","城镇节庆与活动 NPC 排班。",Calendar:false),
        new(2602,"积分商城任务与成就",Regular,"N108/N2091/N2092/C1911","etc/chn_mileageshopmission.etc","日常任务、四档积分里程碑和独立成就。成就内容取决于当前版本的活动表。",Calendar:false),
        new(387,"周末/每周累计在线站街",Attendance,"N108/N1761/C680","event/periodconnectionkeepingevent.evt","累计在线时间与分期奖励。",true,true,"ev387"),
        new(2586,"每日签到·再次相逢",Attendance,"N108/N2047/C1877","event/chn_event/chn_youcomeagaindailyattendance.evt","28 天签到记录。",true,true,"ev2586"),
        new(228,"网吧在线站街时间点",Attendance,"N108/C624/N948/C1542/C1629","etc/pcroomtimepoint.etc","网吧在线时间、每日和周期奖励。网吧等级特权单独设置。",true,false,"pcroom"),
        new(115,"燃烧疲劳活动","增益活动","N108/C554/N476","etc/burningfatiguebanarea.etc","开启后在适用地下城内双倍消耗疲劳、获得双倍打怪经验。入场时确定本局是否生效。",true,false)
    ];
    internal static string ActivityName(ushort id)=>Activities.Single(a=>a.Id==id).Title;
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
        string day=DateTimeOffset.FromUnixTimeSeconds(db.Now).ToOffset(China).AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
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
                        ResetPc(db,uid.Value,day,scope,rebaseOnlineTime);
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
                bool applied=route=="event-center/pc-room/reset"||route=="event-center/activities/reset"&&Number(edit,"eventId") is 228 or 387 or 2586;
                return new {success=true,replay=false,configVersion=version,gameplayApplied=applied,
                    message=applied?"已重置该账号所选活动的进度。":Stored};
            }
        }
        uid??=db.Value("SELECT min(id) FROM account HAVING count(*)=1") as long?;
        return EventView(db,config,uid,day,body!=null,route is "event-center/activities" or "event-center/pc-room");
    }

    private static void ResetActivity(Store db,long uid,string day,long id,Action<JsonObject>? rebaseOnlineTime)
    {
        switch(id)
        {
            case 387:
                var doc=db.Doc(uid,"period_connection")??new JsonObject();
                doc["Edition"]=2;doc["CurrentPeriod"]=1;doc["OnlineSeconds"]=0;doc["ReachedMask"]=0;
                doc["ClaimedMask"]=0;doc["SignedCount"]=0;doc["ObservedAt"]=db.Now;
                doc.Remove("S9SignedWeek");
                doc.Remove("S9WeekStart");
                doc["ClearedRunIds"]=null;doc["Runs"]=new JsonArray();
                rebaseOnlineTime?.Invoke(doc);
                db.Save(uid,"period_connection",doc);
                break;
            case 2586:
                db.Save(uid,"daily_attendance",new JsonObject
                {
                    ["Edition"]=2,["StartDay"]=DateTimeOffset.FromUnixTimeSeconds(db.Now).ToOffset(China).AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),["ClaimedDaysMask"]=0,["ComeAgainClaimed"]=false,["ObservedAt"]=db.Now
                });
                break;
            case 228:ResetPc(db,uid,day,"timepoint",rebaseOnlineTime);break;
            default:throw new InvalidDataException("该活动没有可重置的进度。");
        }
    }

    private static void ResetPc(Store db,long uid,string day,string scope,Action<JsonObject>? rebaseOnlineTime)
    {
        var progress=db.Doc(uid,"pcroom_state")??new JsonObject();
        bool daily=scope is "daily" or "all" or "timepoint"||Field(progress,"DayKey","")!=day;
        bool period=scope is "period" or "all" or "timepoint";
        progress["DayKey"]=day;
        if(daily)rebaseOnlineTime?.Invoke(progress);
        if(scope is "rental" or "all"||Field(progress,"LegendaryRentalDay","")!=day)progress.Remove("S9RentalCharacters");
        foreach(string key in new[]{"OnlineSeconds","QqClaimedMask","TimePointDailyClaimedMask"})
            if(daily||progress[key]==null)progress[key]=0;
        foreach(string key in new[]{"TimePointPeriodProgress","TimePointPeriodClaimedMask"})
            if(period||progress[key]==null)progress[key]=0;
        if(scope is "login" or "all"||progress["LoginRewardDay"]==null)progress["LoginRewardDay"]="";
        if(scope is "rental" or "all")
            db.Write("DELETE FROM native_pcroom_rental_day WHERE account_id=@p0 AND day=@p1",uid,day);
        if(scope is "rental" or "all"||progress["LegendaryRentalDay"]==null)progress["LegendaryRentalDay"]="";
        progress["ObservedAt"]=db.Now;
        db.Save(uid,"pcroom_state",progress);
    }

    private static object EventView(Store db,Config cfg,long? uid,string day,bool edited,bool routeApplied)
    {
        var entries=cfg.Overrides();
        int tier=Field(cfg.Doc,"PcRoomTier",0),fatigueBonus=Field(cfg.Doc,"PcRoomFatigueBonus",0);
        var info=PcTiers[tier];
        var tiers=PcTiers.Select((t,i)=>new {tier=i,name=t.Name,premiumType=t.Type,buffIndex=t.Buff,expPercent=t.Exp,
            summary=i==0?"关闭网吧特权。":$"普通地下城打怪经验加成 {t.Exp}%。"}).ToArray();
        var pc=uid is {} owner?db.Doc(owner,"pcroom_state"):null;
        bool today=Field(pc,"DayKey","")==day;
        long seconds=today?Field(pc,"OnlineSeconds",0L):0;
        int daily=today?Field(pc,"TimePointDailyClaimedMask",0):0,period=Field(pc,"TimePointPeriodClaimedMask",0),
            steps=Field(pc,"TimePointPeriodProgress",0);
        var progress=uid==null?null:new {accountId=uid,dayKey=day,onlineSeconds=seconds,
            reachedQqStages=tier is 1 or 2?Serve100.Game.LocalPcRoomRules.ReachedQqStages(seconds):0,qqClaimedMask=today?Field(pc,"QqClaimedMask",0):0,
            timePointReachedStages=Serve100.Game.LocalPcRoomRules.ReachedStages(seconds),timePointDailyClaimedMask=daily,timePointPeriodProgress=steps,timePointPeriodClaimedMask=period,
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
            accountId=uid,pcRoom,activities,gameplayApplied=edited&&routeApplied,message="重新选角刷新活动入口。回归、优享和探险记仍需满足各自条件。网吧等级及疲劳配置在重新选角后刷新。"};
    }
}
