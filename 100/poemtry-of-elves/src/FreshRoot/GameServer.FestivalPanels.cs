using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public static partial class Packets
{
    // V34 N1616 always needs four rows. The window indexes all four on Open,
    // even on the first day and for accounts with no completed missions.
    public static byte[] StrongPanel(CharStore.SeasonState st)
    {
        int weeks=Math.Clamp(st.Counts.GetValueOrDefault("fest/strong"),0,4);
        int clear=Math.Clamp(st.Counts.GetValueOrDefault("w/strong/clear"),0,3);
        var b=new byte[26];
        b[0]=4;
        for(int i=0;i<4;i++)
            PutPanel(b,1+4*i,i<weeks ? 3 : i==weeks && clear<3 ? clear : 0);
        int claimed=(1<<weeks)-1;
        for(int i=0;i<weeks;i++)if(st.Counts.ContainsKey("fest/strong-ready/"+i))claimed&=~(1<<i);
        PutPanel(b,17,claimed);
        int bonuses=System.Numerics.BitOperations.PopCount((uint)claimed)-st.Counts.Keys.Count(k=>k.StartsWith("fest/strong-bonus/"));
        PutPanel(b,21,bonuses==4?1:0);
        b[25]=(byte)Math.Clamp(bonuses,0,4);
        return b;
    }

    // N2152 uses group-local IDs. All entries must exist before the native
    // popup asks for progress; the six legacy stamps are not a list of rows.
    public static byte[] TigerPanel(CharStore.SeasonState st)
    {
        int N(string k)=>Math.Max(0,st.Counts.GetValueOrDefault(k));
        var b=new List<byte>(89);
        Wire.PutU32(b,(uint)Math.Min(3,N("fest/tiger-spare")));
        Wire.PutU32(b,(uint)Festival.TigerGroups(st));
        b.Add((byte)(N("fest/tiger-final-paid")>0 || N("fest/stamps")>=6 && N("fest/tiger-final-ready")==0?1:0));
        b.Add(4);
        for(byte g=0;g<4;g++)
        {
            byte size=(byte)(g==3?3:4);
            b.Add(size);
            for(byte i=0;i<size;i++)
            {
                int index=g*4+i;
                b.Add(g);b.Add(i);b.Add((byte)(N(Festival.TigerPaid[index])>0?1:0));
                Wire.PutU16(b,(ushort)Festival.TigerProgress(st,index));
            }
        }
        return b.ToArray();
    }

    public static byte[] RoadPanel(CharStore.SeasonState st)
    {
        var b=new byte[25];
        int clear=Math.Clamp(st.Counts.GetValueOrDefault("w/fest/road"),0,30);
        int weeks=Math.Clamp(st.Counts.GetValueOrDefault("fest/road-weeks"),0,4);
        int total=Math.Max(0,st.Counts.GetValueOrDefault("fest/road"));
        // N2123: attendance unlocked + one-based claimed bits, then weekly
        // completed stages, runs and number of rewards already collected.
        int attendance=0;
        for(int i=1;i<=weeks;i++)
            if(!st.Counts.ContainsKey("fest/road-attend/"+i))attendance|=1<<i;
        int stages=clear/10, claimed=0;
        for(int i=1;i<=stages;i++)
            if(!st.Counts.ContainsKey("fest/road-ready/"+i))claimed++;
        PutPanel(b,0,weeks);
        PutPanel(b,4,attendance);
        PutPanel(b,8,stages);
        PutPanel(b,12,clear);
        PutPanel(b,16,claimed);
        b[20]=(byte)(total>=6&&!st.Counts.ContainsKey("fest/road-final-ready")?1:0);
        PutPanel(b,21,total);
        return b;
    }

    public static byte[] WatchPanel(CharStore.SeasonState st)
    {
        int day=Math.Clamp(st.Counts.GetValueOrDefault("d/fest/watcher"),0,10);
        int week=Math.Clamp(st.Counts.GetValueOrDefault("w/fest/watcher"),0,50);
        int days=Math.Clamp(st.Counts.GetValueOrDefault("fest/fastdays"),0,20);
        var b=new byte[41];b[0]=4;
        int[] progress=[day,day,week,days],goals=[5,10,50,days<20?5:20];
        bool[] due=[st.Counts.ContainsKey("d/watch-ready/1"),st.Counts.ContainsKey("d/watch-ready/2"),
            st.Counts.ContainsKey("w/watch-ready/3"),st.Counts.ContainsKey("fest/watch-ready/5")||st.Counts.ContainsKey("fest/watch-ready/20")];
        for(int i=0;i<4;i++)
        {
            int at=1+i*10;
            b[at]=(byte)(i+1);
            PutPanel(b,at+1,Math.Min(i==3?20:goals[i],progress[i]));
            b[at+5]=(byte)(!due[i] && progress[i]>=goals[i]?1:0);
            if(i==3)b[at+5]=(byte)((days>=5&&!st.Counts.ContainsKey("fest/watch-ready/5")?1:0)
                +(days>=20&&!st.Counts.ContainsKey("fest/watch-ready/20")?1:0));
            PutPanel(b,at+6,b[at+5]);
        }
        return b;
    }

    public static byte[] ExplorePanel(CharStore.SeasonState st)
    {
        // level, experience, 100 level flags, two counters, 30 paired mission
        // fields, variable extra records (none), then weekly attendance.
        var b=new byte[373];
        int xp=Math.Max(0,st.Counts.GetValueOrDefault("fest/xp"));
        int level=Festival.LevelProgress(xp,out int remainder);
        b[0]=(byte)level;
        PutPanel(b,1,remainder);
        for(int i=1;i<=level;i++)b[4+i]=(byte)(st.Counts.ContainsKey("fest/explore-ready/"+i)?0:1);
        for(int i=0;i<Festival.ProgressKeys.Length;i++)
        {
            PutPanel(b,113+i*8,Festival.Progress(st,i));
            PutPanel(b,117+i*8,Festival.Paid(st,i));
        }
        int logins=Math.Clamp(st.Counts.GetValueOrDefault("w/fest/login"),0,7);
        PutPanel(b,357,logins);Array.Fill(b,(byte)1,361,logins);
        return b;
    }

    public static byte[] OtherPanel(CharStore.SeasonState st)
    {
        var b=new byte[40];
        // chn_contentspromotion.evt indexes five missions, not six maps.
        for(int i=0;i<FestivalOtherMissions.Length;i++)
        {
            var m=FestivalOtherMissions[i];
            PutPanel(b,i*4,Math.Clamp(st.Counts.GetValueOrDefault(m.Counter),0,m.Goal));
            b[32+i]=(byte)(st.Counts.ContainsKey(m.Counter+"/paid")?1:0);
        }
        return b;
    }
    internal static readonly (string Counter,int Goal,int Item)[] FestivalOtherMissions=[
        ("d/other-clears",3,490025075),("w/other-days",3,490025077),("fest/other-weeks",10,490025078),
        ("fest/other-level13",1,490025079),("fest/other-maxlevel",1,490025080)];

    public static byte[] MiningPanel(CharStore.SeasonState st,long now,int clientSeconds=0,long loginMs=0)
    {
        // Two counters followed by a packed 942-byte state. Never send an
        // out-of-range factory or unit index to the native data tables.
        var b=new byte[950];var mine=st.Mines;
        // V34 derives the selected zone as openCount - 1. With no rows
        // the very first render attempts to fetch a non-existent zone.
        mine.Advance(st,now,loginMs);
        PutPanel(b,0,mine.Running?0:1);
        PutPanel(b,946,st.Counts.GetValueOrDefault("d/mine/forge"));
        b[16]=1;
        PutPanel(b,8,Math.Max(0,mine.Coal));
        for(int i=0;i<Math.Min(10,mine.Zones.Count);i++)
        {
            var z=mine.Zones[i];int at=16+72*i;
            b[at]=1;
            b[at+1]=(byte)i;
            b[at+2]=(byte)Math.Clamp(z.Factory-1,0,2+2*i);
            var special=z.Special(st,i,mine.Running?now:z.Since);
            b[at+7]=(byte)(special.Used+special.Ready);
            b[at+8]=(byte)special.Ready;
            if(mine.Running && clientSeconds>0 && special.Wait>0)PutPanel(b,at+9,clientSeconds+special.Wait);
            // Client copies this field directly to its float accumulator.
            BitConverter.TryWriteBytes(b.AsSpan(at+3), (float)Math.Clamp(z.Stored+z.Fraction,0,z.Capacity));
            for(int k=0;k<3;k++){
                if(z.BuffEnds[k]<=now)continue;
                PutPanel(b,at+48+8*k,k+1);
                PutPanel(b,at+52+8*k,(int)Math.Min(int.MaxValue,clientSeconds+z.BuffEnds[k]-now));
            }
            for(int k=0;k<Math.Min(24,z.Units.Count);k++)
                b[at+13+k]=(byte)Math.Clamp(z.Units[k]-1,0,8);
        }
        // Ten 72-byte zones, then 30 packed slots. Slot 29 is reserved.
        for(int i=0;i<29;i++){
            var row=mine.Mission(st,i);
            int at=736+i*7;
            b[at]=row.Type;
            b[at+1]=(byte)(i<4?1:0);
            b[at+2]=(byte)(row.Paid?1:0);
            PutPanel(b,at+3,Math.Clamp(row.Progress,0,row.Goal));
        }
        return b;
    }
}

public sealed partial class GameServer
{
    internal static bool BladeLoginEligible(CharRow? row) =>
        row is { Level: >= 95 } && IsBladeSongChar(row);

    private async Task PublishFestivalPanelsAsync(Stream stream,GameSession s,CharStore.SeasonState st,ushort only=0)
    {
        bool Show(ushort key)=>(only==0||only==key)&&Activities.Active(key);
        if(Show(Festival.Strong))await SendAsync(stream,s,0,1616,Packets.StrongPanel(st),"strong1616");
        if(Show(Festival.Tiger) && Blade2021.Enabled)Festival.SyncTigerBlade(st,_store.GetBladeSong(s.Account!).Journal);
        if(Show(Festival.Tiger))await SendAsync(stream,s,0,2152,Packets.TigerPanel(st),"tiger2152");
        if(Show(Festival.Blade) && BladeLoginEligible(s.Selected))await SendAsync(stream,s,0,2093,
            [(byte)(st.Counts.ContainsKey("fest/blade")?1:0)],"blade-login2093");
        if(Show(Festival.Road))await SendAsync(stream,s,0,2123,Packets.RoadPanel(st),"road2123");
        if(Show(Festival.Other))await SendAsync(stream,s,0,1748,Packets.OtherPanel(st),"other1748");
        if(Show(Festival.Watch))await SendAsync(stream,s,0,538,Packets.WatchPanel(st),"watch538");
        if(Show(Festival.Explore))await SendAsync(stream,s,0,2035,Packets.ExplorePanel(st),"explore2035");
        if(Show(Festival.Mining)){
            long tick=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await SendAsync(stream,s,0,1981,Packets.MiningPanel(st,tick,s.MiningClock(tick),s.MineLoginMs),"mining1981");
        }
    }
    private async Task FestivalPanelActionAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s)||s.Selected.AccountId!=s.Account)return;
        int I(int at)=>body.Length>=at+4?BitConverter.ToInt32(body,at):-1;
        ushort key=op switch {
            680 when I(0)==374=>Festival.Strong,680=>Festival.Road,681=>Festival.Mining,
            613 or 614=>Festival.Watch,1710=>Festival.Other,1873=>Festival.Explore,1913=>Festival.Blade,1949=>Festival.Tiger,_=>0
        };
        bool enabled=Activities.Active(key);
        var now=DateTimeOffset.UtcNow;
        var st=_store.GetSeason(s.Account);st.Reset(now);
        if(op==1949 && Blade2021.Enabled)Festival.SyncTigerBlade(st,_store.GetBladeSong(s.Account).Journal);
        int Count(string name)=>st.Counts.GetValueOrDefault(name);
        // Only the automatic exploration status query can follow tutorial entry outside town.
        bool ok=enabled && op==1873 && body.Length==25 && I(13)==4 && I(17)==0 && I(21)==0 &&
            (s.Phase is "DungeonSelect" or "Dungeon") && TutorialCatalog.IsTutorial(s.DungeonId);
        int mineItem=0,watchItem=0;ushort watchQty=0;
        // Claim only server-earned entitlements. Legacy auto-paid records
        // have no pending entitlement and cannot be claimed again.
        if(enabled && s.Phase=="Town")
        {
            switch(op)
            {
                case 680 when key==Festival.Strong:
                    if(I(4)==1 && body.Length==12 && I(8) is >=0 and <4 && I(8)<Count("fest/strong")
                        && st.Counts.Remove("fest/strong-ready/"+I(8)))
                    {
                        st.Grant(490023680);
                        st.Take("fest/strong-bonus/"+I(8));
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    else if(I(4)==2 && body.Length==8)
                    {
                        int bonuses=Packets.StrongPanel(st)[25];
                        int due=Enumerable.Range(0,4).FirstOrDefault(i=>Count("fest/strong-bonus/"+i)>0,-1);
                        if(due<0||bonuses>=4)break;
                        st.Counts.Remove("fest/strong-bonus/"+due);
                        st.Grant(490023684+2*bonuses);
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    break;
                case 680 when key==Festival.Road:
                    if(s.Selected.Level<100)break;
                    if(body.Length==12 && I(4)==1 && I(8) is >=1 and <=4 && I(8)<=Count("fest/road-weeks"))
                    {
                        // C680 action 1 names the clicked attendance batch.
                        int batch=I(8);
                        if(!st.Counts.Remove("fest/road-attend/"+batch))break;
                        st.Grant(batch==1?490023770:490023772);
                    }
                    else if(body.Length==8 && I(4)==2)
                    {
                        // Action 2 has no index. Grant only the next earned weekly stage.
                        int stages=Math.Clamp(Count("w/fest/road")/10,0,3);
                        int next=Enumerable.Range(1,stages).FirstOrDefault(i=>st.Counts.ContainsKey("fest/road-ready/"+i));
                        if(next==0)break;
                        st.Counts.Remove("fest/road-ready/"+next);
                        st.Grant(490023773);
                    }
                    else if(body.Length==8 && I(4)==3 && Count("fest/road")>=6 && st.Counts.Remove("fest/road-final-ready"))
                        st.Grant(490024387);
                    else break;
                    ok=await CommitSeasonAsync(stream,s,st);
                    break;
                case 681:
                    (ok,mineItem)=await FestivalMineActionAsync(stream,s,st,body,now);
                    break;
                case 1913 when body.Length==21:
                    if(BladeLoginEligible(s.Selected)&&st.Counts.Remove("fest/blade-ready")&&st.Take("fest/blade"))
                    {
                        st.Grant(490023014);
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    break;
                case 1710 when body.Length==17:
                    if(I(13)<0 || I(13)>=Packets.FestivalOtherMissions.Length)break;
                    var missionRow=Packets.FestivalOtherMissions[I(13)];
                    if(Count(missionRow.Counter)<missionRow.Goal || !st.Take(missionRow.Counter+"/paid"))break;
                    st.Grant(missionRow.Item);
                    ok=await CommitSeasonAsync(stream,s,st);
                    break;
                case 613:
                    ok=body.Length>=1 && body[0]<=4 && body.Length==1+body[0]*2;
                    break;
                case 614 when body.Length==1:
                    switch(body[0])
                    {
                        case 1 when st.Counts.Remove("d/watch-ready/1"):
                            watchItem=490023471;watchQty=5;break;
                        case 2 when st.Counts.Remove("d/watch-ready/2"):
                            watchItem=490023472;watchQty=1;break;
                        case 3 when st.Counts.Remove("w/watch-ready/3"):
                            watchItem=490023473;watchQty=1;break;
                        case 4 when st.Counts.Remove("fest/watch-ready/5"):
                            watchItem=490023474;watchQty=2;break;
                        case 4 when st.Counts.Remove("fest/watch-ready/20"):
                            watchItem=490023474;watchQty=3;break;
                        default:break;
                    }
                    if(watchItem!=0)
                    {
                        st.Grant(watchItem,watchQty);
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    break;
                case 1873 when body.Length==25:
                    if(I(13)==4 && I(17)==0 && I(21)==0)ok=true;
                    else if(I(13)==1 && Festival.ClaimExploreLevel(st,I(17)))
                        ok=await CommitSeasonAsync(stream,s,st);
                    else if(I(13)==7 && I(17)==0 && I(21)==0)
                    {
                        int earned=Festival.ClaimAllExplore(st);
                        if(earned>0)Festival.Stamps(Activities,st);
                        ok=earned==0 || await CommitSeasonAsync(stream,s,st);
                        if(ok && earned>0)await PublishFestivalPanelsAsync(stream,s,st,Festival.Explore);
                        _log.Write($"DIAG explore-claim-all char={s.Selected.Id} claimed={earned} saved={ok}");
                    }
                    else if(I(13)==3)ok=true;
                    else if(I(13)==2 && Festival.ClaimChallenge(st,I(17))){
                        Festival.Stamps(Activities,st);
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    else if(I(13)==2 && I(17) is >=0 and <11)ok=Festival.Paid(st,I(17))>0;
                    else if(I(13)==0 && I(17)==0 && I(21)==0)ok=true;
                    break;
                case 1949 when body.Length==19:
                    int action=I(13),group=body[17],mission=body[18];
                    if(action==3 && Packets.TigerPanel(st)[8]==0 &&
                        (Festival.TigerGroups(st)==7 || st.Counts.ContainsKey("fest/tiger-final-ready")) && st.Take("fest/tiger-final-paid"))
                    {
                        st.Counts.Remove("fest/tiger-final-ready");st.Grant(490024939);
                        ok=await CommitSeasonAsync(stream,s,st);
                    }
                    else if(action==4)ok=group<4 && mission<=1;
                    else if(action is 1 or 2 && group<4 && mission<(group==3?3:4))
                        ok=await ClaimTigerMissionAsync(stream,s,st,group,mission,action==2);
                    break;
            }
        }
        if(op is 1873 or 1949 or 1710)
            _log.Write($"DIAG festival panel={key} op={op} action={I(13)} row={I(17)} arg={I(21)} success={ok}");
        if(op==681 && ok){
            var reply=new byte[45];
            reply[0]=1;
            BitConverter.GetBytes(4170).CopyTo(reply,1);
            BitConverter.GetBytes(mineItem==0?1:3).CopyTo(reply,5);
            BitConverter.GetBytes(I(4)).CopyTo(reply,9);
            if(mineItem!=0){
                BitConverter.GetBytes(mineItem).CopyTo(reply,13);
                BitConverter.GetBytes(1).CopyTo(reply,17);
            }
            await SendAsync(stream,s,1,681,reply,"mining-reply681");
        }
        else if(op is 680 or 681)
            await SendBladeSongReplyAsync(stream,s,op,ok,eventId:(uint)I(0));
        else if(op==614)
            await SendAsync(stream,s,1,op,ok ? [1,body[0],0,..BitConverter.GetBytes(watchItem),..BitConverter.GetBytes(watchQty)] : Packets.Fail(19),"watch-reply614");
        else
            await SendAsync(stream,s,1,op,ok ? (op is 1949 or 613 ? Packets.Ack():Packets.AckU32(0)) :
                new byte[]{0,19,0,0,0,0,0},"festival-reply"+op);
        // Status notifications are sent automatically on opening the panel. Do
        // not feed a full panel back into it on every load.
        if(enabled && s.Phase=="Town" && !(op==1873 && I(13) is 3 or 4 or 7) && !(op==1949 && I(13)==4))
        {
            var current=_store.GetSeason(s.Account);current.Reset(now);
            await PublishFestivalPanelsAsync(stream,s,current,key);
            if(ok && key is Festival.Explore or Festival.Other or Festival.Mining or Festival.Road)
                await PublishFestivalPanelsAsync(stream,s,current,Festival.Tiger);
        }
    }

    private async Task<bool> ClaimTigerMissionAsync(Stream stream,GameSession s,CharStore.SeasonState st,int group,int mission,bool useSpare)
    {
        int index=group*4+mission;
        if(st.Counts.ContainsKey(Festival.TigerPaid[index]))return false;
        if(Festival.TigerProgress(st,index)<Festival.TigerGoals[index]){
            if(!useSpare || group==3 || st.Counts.GetValueOrDefault("fest/tiger-spare")<=0)return false;
            st.Counts["fest/tiger-spare"]--;
        }
        if(!st.Take(Festival.TigerPaid[index]))return false;
        if(group==3)Festival.Bump(st,"fest/tiger-spare");
        else {
            st.Grant(Festival.TigerRewards[index]);
            if(index==0)st.Counts.Remove("fest/ready-stamp/0");
        }
        return await CommitSeasonAsync(stream,s,st);
    }

    private async Task<(bool Ok,int Item)> FestivalMineActionAsync(Stream stream,GameSession s,CharStore.SeasonState st,byte[] body,DateTimeOffset now)
    {
        if(body.Length is not (12 or 16 or 20)||BitConverter.ToInt32(body)!=4170)return default;
        int action=BitConverter.ToInt32(body,4);
        int clock=BitConverter.ToInt32(body,8);
        int zone=body.Length>=16?BitConverter.ToInt32(body,12):0;
        int unit=body.Length==20?BitConverter.ToInt32(body,16):0;
        var mine=st.Mines;
        // The third word is for client countdowns only. Never use it to produce ore.
        if(clock>=0 && clock<int.MaxValue-3600){
            s.MineClockSeconds=clock;
            s.MineClockAt=now.ToUnixTimeSeconds();
        }
        if(action==8)return (body.Length==12,0);
        if(action==7 && body.Length==16)
            return (mine.Claim(st,zone) && await CommitSeasonAsync(stream,s,st),0);
        string code=action switch {
            0 when body.Length==12=>"mine-start",
            1 when body.Length==12=>"mine-stop",
            2 when body.Length==20=>"mine-collect",
            3 when body.Length==16=>"mine-up",
            4 when body.Length==20=>"mine-unit",
            5 when body.Length==16 && zone==mine.Zones.Count=>"mine-unlock",
            6 when body.Length==20=>"mine-buff",
            9 when body.Length==16=>"mine-special",
            10 when body.Length==12=>"mine-all",
            11 when body.Length==16=>"mine-smelt",
            _=>null
        };
        if(code==null)return default;
        if(action==5)zone--;
        try{
            int item=mine.Run(st,code,zone,unit,now.ToUnixTimeSeconds(),s.MineLoginMs);
            return (await CommitSeasonAsync(stream,s,st),item);
        }
        catch(InvalidDataException){return default;}
    }
}
