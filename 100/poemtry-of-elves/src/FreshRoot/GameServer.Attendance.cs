using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FreshRoot;

internal enum AttendanceAction { View, Clear, Week, Total, Flower, Milestone }

// V34 total attendance: progress starts at first participation and shares the
// existing Thursday 06:00 account reset. Toggling visibility never clears receipts.
internal sealed class WeeklyAttendance
{
    public int StartedWeek {get;set;}
    public int Week {get;set;}
    public int Clears {get;set;}
    public bool CheckedWeek {get;set;}
    public int Completed {get;set;}
    public int BonusUsed {get;set;}
    public int Totals {get;set;}
    private static readonly (int Goal,int Item,long Count)[] Prizes = [(3,490022662,1),(6,490022661,2)];
    private int CurrentWeek => Math.Min(7,Week-StartedWeek+1);
    private int Limit => CheckedWeek ? 20 : 24;
    private bool BonusAvailable => BonusUsed<2 && Completed<CurrentWeek-(CheckedWeek?0:1);
    private bool Ready => Completed<7 && (CheckedWeek ? BonusAvailable && Clears>=20 : Clears>=4);
    private bool Pending(int goal) => Completed>=goal && (Totals & 1<<goal)==0;
    internal bool Valid(int week) => StartedWeek>0 && StartedWeek<=Week && Week<=week &&
        Clears>=0 && Clears<=Limit && Completed>=0 && Completed<=CurrentWeek &&
        BonusUsed is >=0 and <=2 && BonusUsed<=Completed && (Totals & ~72)==0;
    internal void Advance(int week)
    {
        Week=week;
        Clears=0;
        CheckedWeek=false;
    }
    internal bool Clear()
    {
        if(Completed>=7 || Clears>=Limit)return false;
        Clears++;
        return true;
    }
    internal bool Claim(JsonObject root,bool total)
    {
        if(total)
        {
            bool granted=false;
            foreach(var (goal,item,count) in Prizes)
            {
                if(!Pending(goal))continue;
                Totals|=1<<goal;
                CharStore.AttendanceMail(root,$"attendance2208:total:{goal}","周周惊喜乐开怀",item,count);
                granted=true;
            }
            return granted;
        }
        if(!Ready)return false;
        Clears-=CheckedWeek?20:4;
        if(CheckedWeek)BonusUsed++;
        CheckedWeek=true;
        Completed++;
        CharStore.AttendanceMail(root,$"attendance2208:week:{Completed}","周周惊喜乐开怀",490022651+Completed,1);
        return true;
    }
    internal byte[] View()
    {
        byte[] body=new byte[459];
        void Write(int offset,int value) => BitConverter.TryWriteBytes(body.AsSpan(offset,4),value);
        Write(4,Completed);
        Write(8,Totals);
        for(int i=0;i<Completed;i++)body[412+i]=(byte)(i+1);
        Write(436,Clears);
        Write(444,BonusUsed);
        Write(448,CheckedWeek?1:0);
        Write(452,CurrentWeek);
        body[456]=(byte)(Ready?1:0);
        body[457]=(byte)(BonusAvailable?1:0);
        body[458]=(byte)(Array.Exists(Prizes,p=>Pending(p.Goal))?1:0);
        return body;
    }
}

// V34 2022/0407_Seria_Flower. The two weekend steps consume consecutive
// rewards from the same 32-day schedule, capped at the last step.
internal sealed class FlowerBasket
{
    public int Day {get;set;}
    public int Clears {get;set;}
    public bool Claimed {get;set;}
    public int Days {get;set;}
    public int Bonuses {get;set;}
    private static readonly int[] Daily=[490025771,490025774,490025778,490025779,490025780,490025781,490025785,490025786];
    private static readonly int[] Bonus=[490025787,490025788,490025791,490025792];
    internal static bool DoubleDay(DateTime date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    private bool Ready => Days<32 && !Claimed && Clears>=2;
    private int Status(int index) => (Bonuses & 1<<index)!=0 ? 2 : Days>=(index+1)*8 ? 1 : 0;
    internal bool Valid(int day) => Day>0 && Day<=day && Days is >=0 and <=32 &&
        Clears is >=0 and <=2 && Bonuses is >=0 and <=15;
    internal void Advance(int day)
    {
        Day=day;
        Clears=0;
        Claimed=false;
    }
    internal bool Clear()
    {
        if(Claimed || Days>=32 || Clears>=2)return false;
        Clears++;
        return true;
    }
    internal bool ClaimDaily(JsonObject root)
    {
        if(!Ready)return false;
        Claimed=true;
        int last=Math.Min(32,Days+(DoubleDay(DateTime.UnixEpoch.AddDays(Day))?2:1));
        while(Days<last)
        {
            int slot=Days++%8;
            CharStore.AttendanceMail(root,$"flower2370:day:{Days}","赛丽亚的花篮",Daily[slot],slot is 2 or 3 ? 2 : 1);
        }
        return true;
    }
    internal bool ClaimBonus(JsonObject root,int index)
    {
        if(index is <0 or >3 || Status(index)!=1)return false;
        Bonuses|=1<<index;
        CharStore.AttendanceMail(root,$"flower2370:bonus:{index}","赛丽亚的花篮",Bonus[index],1);
        return true;
    }
    internal byte[] View()
    {
        byte[] body=new byte[37];
        void Write(int offset,int value) => BitConverter.TryWriteBytes(body.AsSpan(offset,4),value);
        Write(0,2370);
        Write(5,Days);
        Write(9,Status(0));
        Write(13,Status(1));
        Write(17,Status(2));
        Write(21,Clears);
        Write(25,Status(3));
        Write(29,Ready?1:0);
        Write(33,Days);
        return body;
    }
}

internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public WeeklyAttendance Attendance2208 {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public FlowerBasket Flower2370 {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int,long> LastAttendanceClear {get;set;}
}

public sealed partial class CharStore
{
    internal static void AttendanceMail(JsonObject root,string receipt,string title,int item,long count)
    {
        QueueFourth(root,receipt,title,item,0);
        if(count>1)root[FourthPending][receipt]["count"]=count;
    }

    // The account row and the durable, replayable mail queue commit together.
    internal AdventureLedger RecordAttendance(GameSession s,AttendanceAction action,DateTimeOffset now,
        bool weekly,bool flower,out CharRow saved,int index=-1)
    {
        lock(_gate)
        {
            var row=saved=s.Selected;
            if(row==null || row.AccountId!=s.Account || !weekly && !flower)return null;
            int day=AdventureLedger.Day(now),week=day/7;
            string before=AdventureRead(row.AccountId);
            var data=Ledger(before);
            bool changed=false;
            if(weekly)
            {
                var state=data.Attendance2208;
                if(state!=null && !state.Valid(week))return null;
                if(state==null || state.Week<week)
                {
                    data.Attendance2208??=new WeeklyAttendance{StartedWeek=week};
                    data.Attendance2208.Advance(week);
                    changed=true;
                }
            }
            if(flower)
            {
                var state=data.Flower2370;
                if(state!=null && !state.Valid(day))return null;
                if(state==null || state.Day<day)
                {
                    data.Flower2370??=new FlowerBasket();
                    data.Flower2370.Advance(day);
                    changed=true;
                }
            }
            string json=row.StateJson;
            if(action==AttendanceAction.Clear)
            {
                long entered=s.DungeonEnteredAt.UtcTicks;
                var last=data.LastAttendanceClear??=new();
                if(!s.SettlementStarted || !s.SettlementPublished || !Packets.SeasonRecommended(row,s.DungeonId) ||
                    entered<=last.GetValueOrDefault(row.Id))return null;
                if(weekly)changed|=data.Attendance2208.Clear();
                if(flower)changed|=data.Flower2370.Clear();
                if(!changed)return null;
                last[row.Id]=entered;
            }
            else if(action!=AttendanceAction.View)
            {
                if(s.Phase!="Town")return null;
                var root=JsonNode.Parse(json).AsObject();
                changed=action switch
                {
                    AttendanceAction.Week or AttendanceAction.Total => weekly && data.Attendance2208.Claim(root,action==AttendanceAction.Total),
                    AttendanceAction.Flower => flower && data.Flower2370.ClaimDaily(root),
                    AttendanceAction.Milestone => flower && data.Flower2370.ClaimBonus(root,index),
                    _=>false
                };
                if(!changed)return null;
                json=root.ToJsonString();
            }
            if(changed)
            {
                saved=AdventureSave(row,row with{StateJson=json},before,data);
                if(saved==null)return null;
            }
            return data;
        }
    }
}

public sealed partial class GameSession
{
    internal (int CharId,int Day,bool Weekly,bool Flower,bool Pass,long End)? AttendanceShown;
}

public sealed partial class GameServer
{
    private async Task AttendanceProgressAsync(Stream stream,GameSession s,bool clear,bool idle=false)
    {
        if(!CurrentPlayer(s))return;
        var now=DateTimeOffset.UtcNow;
        int day=AdventureLedger.Day(now);
        var (weekly,flower,pass,end)=Activities.PanelWindows(now);
        var shown=(s.Selected.Id,day,weekly,flower,pass,end);
        if(!clear)
        {
            if(idle && s.AttendanceShown==shown)return;
            if(s.AttendanceShown is {} old && old.CharId==s.Selected.Id)
            {
                if(old.Weekly!=weekly || old.Flower!=flower || old.Pass!=pass || old.End!=end || flower && old.Day!=day)
                    await SendAsync(stream,s,0,108,Wire.ZlibCompress(SelectedActivityPacket(s)),"activity-refresh108",compressed:true);
                if(old.Pass!=pass || old.Day!=day)
                {
                    s.PassCommunityRefresh=null;
                    if(pass && s.Phase=="Town")
                    {
                        // A projection refresh must not consume a contract or award another login.
                        var state=_store.GetBattlePass(s.Account);
                        BattlePassRefresh(state);
                        await SendBattlePassProjectionAsync(stream,s,state);
                        await SendAsync(stream,s,0,1863,PassCommunityView(state,day),"pass-community-refresh-day");
                    }
                }
            }
            if(!weekly && !flower){s.AttendanceShown=shown;return;}
        }
        else if(!weekly && !flower)return;
        var action=clear?AttendanceAction.Clear:AttendanceAction.View;
        if(_store.RecordAttendance(s,action,now,weekly,flower,out var saved) is not {} data)return;
        if(saved!=s.Selected)ApplyTicketRow(s,saved);
        if(weekly)await SendAsync(stream,s,0,1084,data.Attendance2208.View(),"attendance-week");
        if(flower)await SendAsync(stream,s,0,1198,data.Flower2370.View(),"attendance-flower");
        if(!clear)s.AttendanceShown=shown;
    }

    private async Task<bool> RouteAttendanceAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        int id=op switch{1107=>2208,1288=>2370,681 when body.Length>=4=>BitConverter.ToInt32(body),_=>0};
        if(id is not (2208 or 2370))return false;
        int index=op==1288 && body.Length==17 ? BitConverter.ToInt32(body,13) : -1;
        bool valid=op switch
        {
            1107=>body.Length==13,
            1288=>index is >=0 and <=3,
            681 when id==2208=>body.Length==16 && body.AsSpan(4).IndexOfAnyExcept((byte)0)<0,
            681=>body.Length==4,
            _=>false
        };
        var action=op switch
        {
            1107=>AttendanceAction.Week,1288=>AttendanceAction.Milestone,
            _=>id==2208 ? AttendanceAction.Total : AttendanceAction.Flower
        };
        if(valid && CurrentPlayer(s) && s.Phase=="Town" && Activities.Active((ushort)id) &&
            (op!=1107 || !EpicReplay(s,op,s.EpicSequence)) &&
            _store.RecordAttendance(s,action,DateTimeOffset.UtcNow,id==2208,id==2370,out var saved,index) is {} data)
        {
            ApplyTicketRow(s,saved);
            if(op==1107)RememberEpic(s,op,s.EpicSequence);
            if(op!=681)await SendAsync(stream,s,1,op,op==1107?[1,0,0,0,0]:[1,0,0,0,0,(byte)index],"attendance-accepted");
            await DeliverFourthMailAsync(s);
            if(id==2208)await SendAsync(stream,s,0,1084,data.Attendance2208.View(),"attendance-week");
            else await SendAsync(stream,s,0,1198,data.Flower2370.View(),"attendance-flower");
        }
        else if(op!=681)await SendAsync(stream,s,1,op,Packets.Fail(19),"attendance-denied");
        return true;
    }
}
