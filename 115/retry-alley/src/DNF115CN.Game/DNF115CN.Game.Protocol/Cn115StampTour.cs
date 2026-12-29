#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StampTour
{
    public const string Path="live/event/chn/2022/0120_stamptour/eventstamptour.evt";
    private readonly SqliteStampTourStore store;
    private readonly SqliteConnectionFactory database;
    private readonly Func<uint,uint,IReadOnlyList<MailAttachment>?> planner;
    private readonly TimeProvider time;
    private readonly Func<DateTimeOffset,MainMissionPeriod> period;
    private readonly StampTourMission[] missions;
    private readonly StampTourGroup[] groups;
    public Func<GameConnectionState,int> PartyMembers { get; init; } = _=>0;
    public Func<GameConnectionState,int?> ChannelType { get; init; } = _=>null;
    public IReadOnlyList<StampTourMission> Missions=>Array.AsReadOnly(missions);
    public Cn115StampTour(PvfGameContent live,SqliteConnectionFactory database,Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,
        Func<DateTimeOffset,MainMissionPeriod> period,TimeProvider? time=null)
    {
        this.database=database;this.planner=planner;this.period=period;this.time=time??TimeProvider.System;store=new(database);
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline)throw new InvalidDataException("Unknown stamp source");
        var all=live.Source.Read(Path).ToArray();
        static int N(PvfToken t)=>t.IsInteger && t.Bits>=0?t.Bits:throw new InvalidDataException("Stamp integer missing");
        static int Index(PvfToken[] a,string label)=>Array.FindIndex(a,t=>t.Label==label);
        static int Field(PvfToken[] a,string label,int fallback=0){int i=Index(a,label);return i<0?fallback:N(a[i+1]);}
        static int[] Values(PvfToken[] a,string label)
        {
            int start=Index(a,label);if(start<0)return Array.Empty<int>();
            int end=Array.FindIndex(a,start+1,t=>t.Label=="/"+label);if(end<0)throw new InvalidDataException("Unclosed stamp "+label);
            return a[(start+1)..end].Select(N).ToArray();
        }
        var rows=new List<StampTourMission>();var groupRows=new List<StampTourGroup>();int group=-1;
        for(int i=0;i<all.Length;i++)
        {
            if(all[i].Label=="group")
            {
                group=N(all[i+1]);int end=Array.FindIndex(all,i+2,t=>t.Label=="mission");
                if(end<0)throw new InvalidDataException("Stamp group has no missions");
                groupRows.Add(new(group,Values(all[(i+2)..end],"buff").Where(n=>n!=0).ToArray()));
            }
            if(all[i].Label!="mission")continue;
            int last=Array.FindIndex(all,i+1,t=>t.Label=="/mission");if(last<0)throw new InvalidDataException("Unclosed stamp mission");
            var row=all[(i+1)..last];i=last;
            int type=Index(row,"type"),item=Index(row,"item");
            if(type<0 || item<0 || group is <0 or >3)throw new InvalidDataException("Stamp mission missing fields");
            int goal=Field(row,"goal count");
            rows.Add(new(group,Field(row,"id"),row[type+1].Label??throw new InvalidDataException("Stamp kind"),goal,
                Field(row,"daily_limit"),Field(row,"weekly_limit"),Values(row,"condition"),
                new(goal,(uint)N(row[item+1]),(uint)N(row[item+2]),Field(row,"stamp"))));
        }
        missions=rows.ToArray();groups=groupRows.ToArray();
        if(missions.Length!=15 || missions.Select(m=>m.Key).Distinct().Count()!=15 || groups.Length!=4 ||
            missions.Single(m=>m.Key==0).Prize!=new StampTourPrize(1,490025195,1,0) ||
            missions.Single(m=>m.Key==32).Prize!=new StampTourPrize(25,0,0,1) ||
            !groups.SelectMany(g=>g.Buffs).SequenceEqual(new[]{1338,1339,1340,1341}) || Field(all,"item")!=490024939)
            throw new InvalidDataException("Unrecognized tiger stamp definitions");
        foreach(uint item in missions.Select(m=>m.Prize.Item).Append(490024939u).Where(i=>i!=0))
            if(live.Items.FindStackable(item)==null)throw new InvalidDataException("Missing stamp reward");
    }
    public StampTourView Login(long owner,long role,Action check)=>Run(owner,role,true,null,null,check).View;
    public StampTourDetail Detail(long owner,long role,Action check)=>Run(owner,role,false,null,null,check);
    public static bool Reserved(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","集章",..];
    public string Command(long owner,long role,string text,Action check)
    {
        var t=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(!Reserved(text))throw new ArgumentException("Not a private stamp action");
        StampTourOperation? op=null;bool detail=t.Length==3 && t[2]=="明细";
        static bool Number(string s,out int n)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out n);
        if(t.Length!=2 && !detail)
        {
            if(t.Length<4 || t[2].Length!=8 || !Number(t[2],out int key))return Help;
            if(t.Length==4 && t[3] is "礼包" or "追加" or "总奖")
                op=t[3] switch{"礼包"=>new(key,"claim",0,0),"追加"=>new(key,"claim",3,2),_=>new(key,"final")};
            else if(t.Length==5 && t[3]=="组" && Number(t[4],out int g))op=new(key,"group",g);
            else if(t.Length==6 && t[3] is "领取" or "补章" && Number(t[4],out int a) && Number(t[5],out int b))
                op=new(key,t[3]=="领取"?"claim":"stamp",a,b);
            else return Help;
        }
        var d=Run(owner,role,false,op,null,check);var x=d.View;
        if(detail)return $"[畅玩集章明细] 期次 {x.Edition} "+string.Join(" | ",d.Missions.Select(m=>$"{m.Group}-{m.Id} {m.Count}/{m.Goal} 领{(m.Claimed?1:0)}"))+
            $" | 组 {string.Join(",",d.Groups)} 增益 {string.Join(",",d.ActiveBuffs)} 总奖 {(d.Complete?1:0)} 图章 {x.Stamps}";
        return $"[畅玩集章] 期次 {x.Edition} 登录 {x.Logins} 天 礼包 {(x.GiftReceived?1:0)} 追加 {x.Stamps} {x.Outcome}";
    }
    public StampTourDetail Native(long owner,long role,uint action,byte group,byte index,Action check)
    {
        // The native request supplies coordinates and an action only. All progress and rewards stay authoritative.
        string kind=action switch{1=>"claim",2=>"group",3=>"final",4=>"stamp",_=>throw new InvalidDataException("Unsupported stamp action")};
        if((action is 1 or 4) && !missions.Any(m=>m.Group==group && m.Id==index)
            || action==2 && (index!=0 || !groups.Any(g=>g.Group==group && g.Buffs.Count>0))
            || action==3 && (group!=0 || index!=0))
            throw new InvalidDataException("Invalid stamp coordinates");
        var current=Detail(owner,role,check);
        return Run(owner,role,false,new(current.View.Edition,kind,group,index),null,check);
    }
    private const string Help="[畅玩集章] 用法 !畅玩 集章 明细 或 期次 礼包/追加/总奖/领取 组 任务/补章 组 任务/组 序号";
    public void Record(long owner,long role,StampTourSignal signal,Action check)=>Run(owner,role,false,null,new[]{signal},check);
    public void Business(long owner,long role,MainMissionSignal fact,Action check)
    {
        var signals=new List<StampTourSignal>();
        void Add(string kind,int value=0)=>signals.Add(new(fact.Key+":"+kind,kind,fact.Amount,value));
        // [SERVER_POLICY V5-ST-2] Linked retired minigames have local, committed gameplay equivalents.
        // Disassembly counts real equipment. Proper dungeon clears substitute the event-only dungeon index list.
        if(fact.Kind=="disjoint equip")Add("event_851_disjoint_event_item");
        if(fact.Kind=="dungeon clear" && fact.Proper){Add("clear_proper_dungon");Add("clear_dungeon_index",400001401);}
        if(fact.Kind=="raid")Add("clear_raid",2);
        if(signals.Count!=0)Run(owner,role,false,null,signals,check);
    }
    private StampTourDetail Run(long owner,long role,bool login,StampTourOperation? operation,IReadOnlyList<StampTourSignal>? signals,Action check)
    {
        var at=time.GetUtcNow();var p=period(at);var day=new DateOnly(p.Day/10000,p.Day/100%100,p.Day%100);
        void Check(){check();if(period(time.GetUtcNow())!=p)throw new InvalidDataException("Game day changed");}
        var facts=new List<StampTourSignal>(signals??Array.Empty<StampTourSignal>());
        using(var db=database.Open())
        using(var q=db.CreateCommand())
        {
            q.Parameters.AddWithValue("$a",owner);q.Parameters.AddWithValue("$c",role);
            q.CommandText="SELECT level FROM character WHERE account_id=$a AND character_id=$c";
            object? raw=q.ExecuteScalar();if(raw is null or DBNull)throw new InvalidDataException("Stamp owner missing");
            int level=Convert.ToInt32(raw);
            // [SERVER_POLICY V5-ST-3] Existing characters qualify for local linked-event level milestones.
            // These are current character levels, not a claim that retired minigame levels were reconstructed.
            if(level>=21)facts.Add(new($"local-level:{role}:{level}:neo","level_up_neodimension",1,Math.Min(level,60)));
            if(level>=7)facts.Add(new($"local-level:{role}:{level}:851","event_851_level_up",1,7));
            if(level>=30)facts.Add(new($"local-level:{role}:{level}:2585","event_2585_level_up",1,30));
            q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='main_mission_claim'";
            if(Convert.ToInt32(q.ExecuteScalar())==1)
            {
                q.Parameters.AddWithValue("$since",at.ToUnixTimeSeconds()-56L*86400);
                q.CommandText="SELECT character_id,cycle,period,mission,credited,claimed_at FROM main_mission_claim WHERE account_id=$a AND mission>=0 AND claimed_at>=$since ORDER BY claimed_at,character_id,cycle,mission";
                using var reader=q.ExecuteReader();
                while(reader.Read())
                {
                    int d=period(DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(5))).Day;
                    string key=$"mission-claim:{reader.GetInt64(0)}:{reader.GetInt32(1)}:{reader.GetInt32(2)}:{reader.GetInt32(3)}";
                    void Add(string type,int count=1)=>facts.Add(new(key+":"+type,type,count,Day:d));
                    // [SERVER_POLICY V5-ST-4] Linked daily/weekly minigame objectives consume committed
                    // local main-mission reward receipts. Local credited points replace event-2619 coins.
                    if(reader.GetInt32(1)==0){Add("event_2585_clear_daily_mission");Add("event_2282_clear_daily_mission");Add("event_2500_clear_daily_mission");}
                    else {Add("event_2500_clear_weekly_mission");Add("event_2585_clear_weekly_mission");}
                    int points=reader.GetInt32(4);if(points>0)Add("event_2619_get_coin",points);
                }
            }
        }
        return store.Run(owner,role,day,p.Week,at.ToUnixTimeSeconds(),login,missions,groups,operation,facts,planner,Check);
    }
}
