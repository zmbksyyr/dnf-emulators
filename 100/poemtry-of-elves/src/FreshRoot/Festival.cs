using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

// These ids are server configuration keys only. They are never sent as native event ids.
internal static class Festival
{
    internal const ushort Autumn=62001, Spring=62002, Dawn=62003, Road=62004, Other=62005,
        Tiger=62006, Explore=62007, Mining=62008, Strong=62009, Watch=62010, Blade=62012, Summer=62013;
    internal static bool IsMaterial(long id)=> id is >=490023243 and <=490023248 or 490023251 or 490023471 or 490023476 or 490023487 or 490023697 or >=490023731 and <=490023733 or 490023767 or 490023768 or 490023771 or 490023775 or 490024517 or 490024518 or 490024538 or 490024893 or 490024952 or 490025076 or 490025194 or 490709161 or 490709628 or 490709629 or 490710480;
    internal static bool Owns(ushort id) => id is >=Autumn and <=Watch or Blade or Summer;
    internal static bool IsRoad(uint id)=>id is 400002062 or 400002063;
    internal static bool IsOther(uint id)=>id is >=100000734 and <=100000739;
    internal static bool IsDaily(uint id)=>id is 100000002 or >=100000176 and <=100000181;
    internal static bool IsStore(uint code)=>code is 1999003 or 1999006 or 1999007;
    internal static ushort StoreKey(uint code)=>code switch {1999006=>Autumn,1999003=>Spring,1999007=>Summer,_=>0};
    internal static int Bump(CharStore.SeasonState st,string key,int n=1)
    {
        int next=checked(st.Counts.GetValueOrDefault(key)+n);
        st.Counts[key]=next;
        return next;
    }
    internal static void Light(CharStore.SeasonState s,int id,int qty) =>
        s.WatcherGauge[id]=Math.Min(300000,s.WatcherGauge.GetValueOrDefault(id)+qty);

    private static readonly int[] Costs=[0,0,10,20,20,20,35,35,40,40,40,60,60,60,60,60,90,90,90,90,90,120,120,120,150,150,150,180,180,180,210,210,210,240,240,240,280,280,280,310,310,310,340,340,340,370,370,370,380,380,380];
    private static readonly int[] DimensionCosts=[100000,106000,112360,119102,126248,133823,141852,150363,159385,168948,179085,189830,201220,213293,226090,239656,254035,269277,285434,302560,320714,339956,360354,381975,404893,429187,454938,482235,511169,541839,574349,608810,645339,684059,725103,768609,814725,863609,915425,970351,1028572,1090286,1155703,1225045,1298548,1376461,1459049,1546592,1639387,1737750,1842015,1952536,2069689,2193870,2325502,2465032,2612934,2769710,2935893,3112046];
    internal static readonly int[][] Goals=[
        [1],
        [2],
        [1200],
        [5],
        [4],
        [3],
        [20],
        [7200],
        [20],
        [2],
        [2],
        [1,2,3,4,5,7,9,11,13,16,19,22,25,29,33],
        [20,35,70,120,190,275,375,495,630,780,950,1120,1290,1460,1630],
        [156,286,456,666,916,1256,1756,2436,3436,4706,6406,8106,9806,11506,13206],
        [3600,9600,18600,30600,45600,66600,94200,130800,176400,231000,298200,377400,467400,575400,701400],
        [5,10,15,25,35,45,60,75,90,105,130,155,195,235,305],
        [500,1100,1950,3220,5220,8220,12220,17320,24120,32620,41120,49620,58120,66620,75120],
        [8,15,28,49,76,110,144,185,226,273,321,375,430,484,538],
        [50,90,130,210,290,410,530,700,870,1080,1290,1540,1790,2040,2290],
        [20,45,70,110,150,215,280,380,480,600,720,890,1060,1230,1400],
        [20,45,70,135,200,290,380,505,630,810,990,1205,1420,1635,1850],
        [2,3,4,5,6,7,8,9,10,11,14,16,18,20,22],
        [20,35,50,75,100,140,180,240,299,379,479,579,679,779,879]];
    private static readonly int[][] Experience=[
        [10],
        [10],
        [10],
        [10],
        [30],
        [70],
        [70],
        [70],
        [70],
        [70],
        [70],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60],
        [5,10,20,30,35,40,45,50,55,60,60,60,60,60,60]];
    internal static readonly string[] ProgressKeys=[
        "d/explore/login","d/fest/proper","d/fest/minutes","d/fest/guide","d/fest/tasks",
        "w/fest/login","w/fest/proper","w/fest/minutes","w/fest/guide","w/fest/weekly","w/raid",
        "fest/challenge/login","fest/challenge/proper","fest/challenge/fatigue","fest/challenge/online",
        "fest/challenge/lucky","fest/challenge/kills","fest/challenge/special","fest/challenge/gear",
        "fest/challenge/disjoint","fest/challenge/route","fest/challenge/weekly","fest/challenge/raid"];
    private static readonly string[] PaidKeys=["d/explore/login","d/explore/proper","d/explore/minutes","d/explore/guide","d/explore/all",
        "w/explore/login","w/explore/proper","w/explore/minutes","w/explore/guide","w/explore/weekly","w/explore/raid"];
    internal static int Progress(CharStore.SeasonState st,int i){
        int n=st.Counts.GetValueOrDefault(ProgressKeys[i]);
        return (int)Math.Clamp((long)n*(i is 2 or 7 or 14?60:1),0,Goals[i][^1]);
    }
    internal static int Paid(CharStore.SeasonState st,int i)=>i<11?
        (i==4&&st.Counts.GetValueOrDefault("d/fest/tasks")>=4?1:st.Counts.GetValueOrDefault(PaidKeys[i])):
        st.Counts.GetValueOrDefault("fest/paid-challenge/"+i);
    internal static int Level(int xp)=>LevelProgress(xp,out _);
    internal static int LevelProgress(int xp,out int left){
        int level=1;
        while(level<50 && xp>=Costs[level+1])xp-=Costs[++level];
        left=level==50?0:Math.Max(0,xp);return level;
    }
    internal static void Dimension(CharStore.SeasonState st)
    {
        int level=Math.Clamp(st.Counts.GetValueOrDefault("fest/dimension-level"),1,60);
        int xp=st.Counts.GetValueOrDefault("fest/dimension-xp");
        if(level<60)xp+=level switch {<=10=>101507,<=20=>112404,<=30=>128099,_=>351992};
        while(level<60&&xp>=DimensionCosts[level-1])xp-=DimensionCosts[level++-1];
        st.Counts["fest/dimension-level"]=level;
        st.Counts["fest/dimension-xp"]=level==60?0:xp;
        if(level==60)st.Take("fest/other-maxlevel");
        // This build's six legacy maps have a free difficulty selector.
        // Progress one dimension tier per qualifying clear within the rank.
        int rankLimit=level switch {<=10=>3,<=20=>6,<=30=>9,_=>13};
        int tier=Math.Clamp(st.Counts.GetValueOrDefault("fest/dimension-tier")+1,1,rankLimit);
        st.Counts["fest/dimension-tier"]=tier;
        if(tier==13)st.Take("fest/other-level13");
    }
    internal static void Points(CharStore.SeasonState st,int xp)
    {
        int old=Level(st.Counts.GetValueOrDefault("fest/xp"));
        int level=Level(Bump(st,"fest/xp",xp));
        for(int i=old+1;i<=level;i++)
            st.Take("fest/explore-ready/"+i);
    }
    internal static bool ClaimExploreLevel(CharStore.SeasonState st,int i)
    {
            if(i<1 || i>Level(st.Counts.GetValueOrDefault("fest/xp")) ||
                !st.Counts.Remove("fest/explore-ready/"+i))return false;
            switch(i)
            {
                case 5:case 10:st.Grant(490024893,100);break;
                case 18:case 25:st.Grant(490024893,140);break;
                case 32:case 38:st.Grant(490024893,170);break;
                case 8:case 23:st.Grant(490024884);break;
                case 9:case 26:st.Grant(490024889);break;
                case 11:case 43:case 48:st.Grant(490024890);break;
                case 19:case 39:st.Grant(10313061,100);break;
                case 40:st.Grant(490024881);break;
                case 42:case 45:case 49:st.Grant(490024882);break;
                case 50:st.Grant(490024880);break;
                // Filtering buffs require the retired client selector. Substitute exploration coins.
                default: st.Grant(490024893,10);break;
            }
            return true;
    }
    internal static void ExploreTask(CharStore.SeasonState st,string period,string task,int coins,int xp)
    {
        if(!st.Take(period+"/explore/"+task))return;
        if(period=="w")Bump(st,"fest/tiger-weekly");
        
        st.Grant(490024893,coins);
        Points(st,xp);
        if(period=="d" && Bump(st,"d/fest/tasks")==4)
        {
            Bump(st,"fest/daily");Bump(st,"fest/tiger-task-days");st.Grant(490024893,10);Points(st,30);
        }
    }
    internal static void Milestone(CharStore.SeasonState st,string key,int amount,int step)
    {
        if(amount<1)return;
        Bump(st,"fest/challenge/"+key,amount);
    }
    internal static int ClaimAllExplore(CharStore.SeasonState st)
    {
        // Settle already completed challenges first, then freshly unlocked
        // level rewards. Paid counters and ready flags make repeats harmless.
        int earned=0;
        for(int i=11;i<Goals.Length;i++)
            while(ClaimChallenge(st,i))earned++;
        int level=Level(st.Counts.GetValueOrDefault("fest/xp"));
        for(int i=1;i<=level;i++)
            if(ClaimExploreLevel(st,i))earned++;
        return earned;
    }
    internal static bool ClaimChallenge(CharStore.SeasonState st,int i)
    {
        if(i<11 || i>=Goals.Length)return false;
        int paid=Paid(st,i);
        if(paid<0||paid>=Goals[i].Length||Progress(st,i)<Goals[i][paid])return false;
        Bump(st,"fest/paid-challenge/"+i);
        Points(st,Experience[i][paid]);return true;
    }
    // The last group grants replacement stamps, not normal prize boxes.
    internal static readonly int[] TigerRewards=[490025195,490024925,490024928,490024931,
        490024932,490024929,490024938,490024926,490024930,490024933,490024927,490024934];
    internal static readonly int[] TigerGoals=[1,3,15,1,1,160,3,15,1,20,1,20,300,8,25];
    internal static readonly string[] TigerPaid=["fest/stamp/0","fest/stamp/1","fest/tiger-gear-paid","fest/stamp/2",
        "fest/tiger-rank-paid","fest/tiger-road-paid","fest/tiger-checkin-paid","fest/tiger-weekly-reward",
        "fest/tiger-upgrade-paid","fest/stamp/3","fest/stamp/4","fest/tiger-coin-paid",
        "fest/stamp/5","fest/tiger-extra/1","fest/tiger-extra/2"];
    internal static void SyncTigerBlade(CharStore.SeasonState st, BladeJournal journal)
    {
        st.Counts["fest/tiger-blade-disjoint"]=journal.Counts.GetValueOrDefault(20);
        st.Counts["fest/tiger-blade-clears"]=journal.Counts.GetValueOrDefault(2);
        st.Counts["fest/tiger-blade-level"]=journal.Level;
    }
    internal static int TigerProgress(CharStore.SeasonState st,int i){
        int N(string key)=>st.Counts.GetValueOrDefault("fest/"+key);
        if(st.Counts.ContainsKey(TigerPaid[i]))return TigerGoals[i];
        int n=i switch {
            0=>N("ready-stamp/0"),1=>N("daily"),2=>N(Blade2021.Enabled?"tiger-blade-disjoint":"disjoint"),3=>N("other-weeks"),
            4=>N("dimension-level")>=21?1:0,5=>N(Blade2021.Enabled?"tiger-blade-clears":"event-clears"),6=>N("tiger-logins"),7=>N("tiger-weekly"),
            8=>N(Blade2021.Enabled?"tiger-blade-level":"upgrades")>=7?1:0,9=>N("dimension-days"),10=>Level(N("xp"))>=30?1:0,11=>N("tiger-coins"),
            12=>N("proper"),13=>N("tiger-raid"),14=>N("tiger-logins"),_=>0
        };
        return Math.Clamp(n,0,TigerGoals[i]);
    }
    internal static int TigerGroups(CharStore.SeasonState st){
        int mask=0;
        for(int g=0;g<3;g++)if(TigerPaid.Skip(4*g).Take(4).All(st.Counts.ContainsKey))mask|=1<<g;
        return mask;
    }
    internal static void Stamps(ActivityControl control,CharStore.SeasonState st){
        if(control.Active(Tiger)&&!st.Counts.ContainsKey("fest/stamp/0"))st.Take("fest/ready-stamp/0");
    }

    internal static bool Login(ActivityControl ctrl,CharRow row,CharStore.SeasonState st,bool blade)
    {
        bool changed=false;
        if(ctrl.Active(Explore)&&st.Take("fest/season2")){
            // Before this revision challenge tiers were paid on settlement.
            int logins=st.Counts.GetValueOrDefault("fest/challenge/login");
            if(logins>0)st.Counts["fest/paid-challenge/11"]=Math.Min(logins,15);
            int xp=st.Counts.GetValueOrDefault("fest/xp");
            // Tier entitlements already delivered under the old XP curve stay paid.
            int remaining=xp;
            int old=1;
            while(old<50){
                int cost=(old+1) switch {2=>20,<=5=>30,<=10=>50,<=15=>70,<=20=>100,<=23=>130,
                    <=26=>160,<=29=>190,<=32=>220,<=35=>250,<=38=>280,<=41=>310,<=44=>340,<=47=>370,_=>380};
                if(remaining<cost)break;
                remaining-=cost;old++;
            }
            for(int i=old+1;i<=Level(xp);i++)st.Take("fest/explore-ready/"+i);
            st.Take("fest/explore-ready/1");changed=true;
        }
        if(ctrl.Active(Mining)&&st.Mines.Zones.Count==0){
            st.Mines.Initialize(st);
            changed=true;
        }
        if(ctrl.Active(Blade)&&blade&&row.Level>=95&&!st.Counts.ContainsKey("fest/blade")
            &&st.Take("fest/blade-ready"))changed=true;
        if(ctrl.Active(Watch)&&st.Take("d/fest/watch-login"))
        {st.Grant(490023471,5);changed=true;}
        if(ctrl.Active(Explore)&&!st.Counts.ContainsKey("d/explore/login"))
        {
            ExploreTask(st,"d","login",5,10);
            Milestone(st,"login",1,1);
            if(Bump(st,"w/fest/login")==3)ExploreTask(st,"w","login",10,70);
            changed=true;
        }
        if(ctrl.Active(Road)&&row.Level>=100)
        {
            if(st.Counts.GetValueOrDefault("fest/road-weeks")<4&&st.Take("w/fest/attendance"))
            {
                int weeks=Bump(st,"fest/road-weeks");
                st.Take("fest/road-attend/"+weeks);
                changed=true;
            }
            // Keep earned rewards when the weekly counter goes back to zero.
            for(int i=1;i<=3;i++)
                if(st.Counts.GetValueOrDefault("w/fest/road")<i*10&&st.Counts.Remove("fest/road-ready/"+i))
                {st.Grant(490023773);changed=true;}
        }
        if(ctrl.Active(Tiger)&&st.Take("d/fest/tiger-login")){Bump(st,"fest/tiger-logins");changed=true;}
        int before=st.Counts.Count;
        Stamps(ctrl,st);
        return changed || st.Counts.Count!=before || st.Pending.Count>0;
    }

    internal static void Cleared(ActivityControl ctrl,CharRow row,CharStore.SeasonState st,uint id,bool proper,int difficulty)
    {
        bool guide=id is 100000151 or 100002511 or 100002512;
        if(ctrl.Active(Tiger)&&IsRoad(id))Bump(st,"fest/event-clears");
        if(proper && (ctrl.Active(Tiger)||ctrl.Active(Explore)||ctrl.Active(Strong))) Bump(st,"fest/proper");
        if(ctrl.Active(Explore))
        {
            if(proper)Milestone(st,"proper",1,20);
            if(guide||id==100002512||Packets.IsStorm(id))Milestone(st,"route",1,20);
            if(IsDaily(id))Milestone(st,"special",1,8);
            if(proper && Bump(st,"d/fest/proper")==2)ExploreTask(st,"d","proper",2,10);
            if(proper && Bump(st,"w/fest/proper")==20)ExploreTask(st,"w","proper",10,70);
            if(guide && Bump(st,"d/fest/guide")==5)ExploreTask(st,"d","guide",5,10);
            if(guide && Bump(st,"w/fest/guide")==20)ExploreTask(st,"w","guide",10,70);
        }
        if(ctrl.Active(Strong)&&proper && Bump(st,"w/strong/clear")==3)
        {
            int weeks=Bump(st,"fest/strong");
            if(weeks<=4)st.Take("fest/strong-ready/"+(weeks-1));
            else st.Grant(490023680);
        }
        if(ctrl.Active(Watch) && id==100002511)
        {
            st.Grant(10312874,9);
            int runs=Bump(st,"d/fest/watcher");
            if(runs==5)st.Take("d/watch-ready/1");
            if(runs==10)
            {
                st.Take("d/watch-ready/2");
                int days=Bump(st,"fest/fastdays");
                if(days==5 || days==20)st.Take("fest/watch-ready/"+days);
            }
            if(Bump(st,"w/fest/watcher")==50)st.Take("w/watch-ready/3");
        }
        if(ctrl.Active(Dawn) && IsDaily(id) && row.Level>=96)
        {
            uint key=id>=100000179 ? 100000179u:id;
            if(st.Take($"d/dawn/{row.Id}/{key}",key==100000002?6:2))
            {
                bool adv=difficulty>0;
                if(key==100000002)st.Grant(490023243,Random.Shared.Next(21,25));
                else if(key<=100000177)st.Grant(490023244,adv?Random.Shared.Next(11,14):Random.Shared.Next(9,12));
                else st.Grant(490023245,adv?Random.Shared.Next(16,21):Random.Shared.Next(13,18));
            }
        }
        if(ctrl.Active(Road)&&row.Level>=100&&(IsRoad(id)||guide||id==100002512))
        {
            // Removed client selectors: existing abyss runs also count for road missions.
            int n=Bump(st,"w/fest/road");
            st.Grant(490023767,IsRoad(id)?10:1);
            if(n is 10 or 20 or 30)
            {
                st.Take("fest/road-ready/"+n/10);
                if(n==30 && Bump(st,"fest/road")==6)st.Take("fest/road-final-ready");
            }
            if(IsRoad(id))
            {
                if(Random.Shared.Next(100)<(id==400002063?35:15))
                    st.Grant(checked((int)DungeonRewards.RollWisdomEquipment(Random.Shared.Next(100)==0)));
                st.Grant(490023768,10);
            }
        }
        if(ctrl.Active(Other)&&row.Level>=100 && (CharStore.GetGrowType(row)>>4)>=2 &&
            (IsOther(id)||id is >=400000897 and <=400000916))
        {
            int which=IsOther(id)?(int)(id-100000734):(int)(id-400000897)%6;
            if(st.Take("d/fest/other/"+which))
            {
                Bump(st,"fest/other");Dimension(st);
                if(Bump(st,"d/other-clears")==3){
                    Bump(st,"fest/dimension-days");
                    if(Bump(st,"w/other-days")==3)Bump(st,"fest/other-weeks");
                }
                st.Grant(490024518,10);
                if(st.Take("d/fest/essence",3))st.Grant(490024569);
                if(Bump(st,"fest/other/"+which)==3)
                    st.Grant(new[]{490025233,490025234,490025235,490025238,490025236,490025237}[which]);
            }
        }
        Stamps(ctrl,st);
    }
}

public sealed partial class GameServer
{
    private readonly Dictionary<string,long> _exploreMinute=new();
    private async Task FestivalClockAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s)||s.Account!=s.Selected?.AccountId||!Activities.Active(Festival.Explore))return;
        var now=DateTimeOffset.UtcNow;
        long sec=now.ToUnixTimeSeconds();
        if(!_exploreMinute.TryGetValue(s.Account,out long start)||sec-start>100||sec<start)
        {_exploreMinute[s.Account]=sec;return;}
        if(sec-start<60)return;
        _exploreMinute[s.Account]=sec;
        var st=_store.GetSeason(s.Account);st.Reset(now);
        if(st.Counts.GetValueOrDefault("w/fest/minutes")>=120&&st.Counts.GetValueOrDefault("d/fest/minutes")>=20 && Festival.Progress(st,14)>=Festival.Goals[14][^1])return;
        Festival.Milestone(st,"online",1,60);
        if(Festival.Bump(st,"d/fest/minutes")==20)Festival.ExploreTask(st,"d","minutes",2,10);
        if(Festival.Bump(st,"w/fest/minutes")==120)Festival.ExploreTask(st,"w","minutes",10,70);
        Festival.Stamps(Activities,st);
        if(await CommitSeasonAsync(stream,s,st)&&s.Phase=="Town")
        {
            await PublishFestivalPanelsAsync(stream,s,st,Festival.Explore);
            await PublishFestivalPanelsAsync(stream,s,st,Festival.Tiger);
        }
    }
}

