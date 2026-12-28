
using System;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;


internal enum WeeklyEvent {Login,Clear,Raid,Claim}

internal sealed class WeeklyFacts
{
    public int Week {get;set;}
    public int LastLogin {get;set;}=-1;
    public int[] Counts {get;set;}=new int[8];
    public Dictionary<int,uint> Claimed {get;set;}=new();
    public Dictionary<int,string> ClaimNames {get;set;}=new();
    public Dictionary<int,long> LastClear {get;set;}=new();
    public HashSet<string> Raids {get;set;}=new();
    internal int Points=>Math.Min(WeeklyRules.WeeklyPointCap,
        WeeklyRules.WeeklyMissions.Where(q=>Counts[q.Id-1]>=q.Goal).Sum(q=>q.Points));
    internal bool Valid=>Counts is {Length:8} && Claimed!=null && ClaimNames!=null &&
        LastClear!=null && Raids!=null && Claimed.Count<=WeeklyRules.WeeklyCharacterCap &&
        Claimed.All(x=>x.Key>0 && x.Value is >0 and <=31) &&
        WeeklyRules.WeeklyMissions.All(q=>Counts[q.Id-1]>=0 && Counts[q.Id-1]<=q.Goal);
}

internal sealed partial class AdventureLedger
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WeeklyFacts MissionWeek {get;set;}
}

public sealed partial class CharStore
{
    internal const string FourthPending="pending_week_raid";
    internal static void QueueFourth(JsonObject root,string receipt,string title,int item,long gold)
    {
        if(root[FourthPending]==null)root[FourthPending]=new JsonObject();
        root[FourthPending].AsObject().Add(receipt,new JsonObject{["title"]=title,["item"]=item,["gold"]=gold});
    }

    internal WeeklyFacts RecordWeek(GameSession s,WeeklyEvent action,DateTimeOffset now,out CharRow result,
        string raid=null,int tier=-1,int shown=-1)
    {
        lock(_gate)
        {
            var row=result=s.Selected;
            int day=AdventureLedger.Day(now), week=day/7;
            string raw=AdventureRead(row.AccountId);
            var ledger=Ledger(raw);
            var book=ledger.MissionWeek;
            if(book!=null && (book.Week>week || !book.Valid))return null;
            if(book==null || book.Week<week)ledger.MissionWeek=book=new WeeklyFacts{Week=week};
            string json=row.StateJson;
            bool changed=false;
            if(action==WeeklyEvent.Claim)
            {
                if(tier<0 || tier>=WeeklyRules.WeeklyPoints.Length || shown!=week || s.Phase!="Town")return null;
                var prize=WeeklyRules.WeeklyPoints[tier];
                uint mask=book.Claimed.GetValueOrDefault(row.Id);
                if(book.Points<prize.Threshold || (mask & (1u<<tier))!=0 ||
                    mask==0 && book.Claimed.Count>=WeeklyRules.WeeklyCharacterCap)return null;
                book.Claimed[row.Id]=mask | (1u<<tier);
                book.ClaimNames[row.Id]=row.Name;
                var root=JsonNode.Parse(json).AsObject();
                QueueFourth(root,$"weekly:{week}:{row.Id}:{tier}","每周任务",prize.Item,0);
                json=root.ToJsonString();
                changed=true;
            }
            else
            {
                bool login=action==WeeklyEvent.Login && day>book.LastLogin;
                long entered=s.DungeonEnteredAt.UtcTicks;
                bool clear=action==WeeklyEvent.Clear && s.SettlementStarted && s.SettlementPublished &&
                    entered>book.LastClear.GetValueOrDefault(row.Id);
                bool final=action==WeeklyEvent.Raid && !string.IsNullOrEmpty(raid) &&
                    book.Counts[2]<2 && book.Raids.Add(raid);
                if(login){book.LastLogin=day;changed=true;}
                foreach(var q in WeeklyRules.WeeklyMissions)
                {
                    if(book.Counts[q.Id-1]>=q.Goal)continue;
                    bool credit=q.Id switch
                    {
                        1 or 2 or 5 or 7=>clear && q.Ids.Contains(s.DungeonId),
                        3=>final,
                        4=>clear && Packets.SeasonRecommended(row,s.DungeonId),
                        6=>clear && s.MiangRun!=null,
                        8=>login,
                        _=>false
                    };
                    if(!credit)continue;
                    if(clear)book.LastClear[row.Id]=entered;
                    book.Counts[q.Id-1]++;
                    changed=true;
                }
            }
            if(changed)
            {
                result=AdventureSave(row,row with {StateJson=json},raw,ledger);
                if(result==null)return null;
            }
            return book;
        }
    }
}

public sealed partial class GameServer
{
    // Mail receipts survive a failure between mailbox persistence and character cleanup.
    private async Task DeliverFourthMailAsync(GameSession s)
    {
        if(!CurrentPlayer(s) || !s.Selected.StateJson.Contains(CharStore.FourthPending,StringComparison.Ordinal))return;
        var state=await EnsureAuctionStateAsync();
        bool delivered=false;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s))return;
            var row=s.Selected;
            var root=JsonNode.Parse(row.StateJson).AsObject();
            if(root[CharStore.FourthPending] is not JsonObject pending)return;
            foreach(var (key,node) in pending.ToArray())
            {
                string title=node["title"].GetValue<string>();
                int item=node["item"].GetValue<int>();
                long gold=node["gold"].GetValue<long>();
                long count=node["count"]?.GetValue<long>()??1;
                if(!QueueThirdMail(state,row,key,title,title,item>0?[(item,count)]:[],gold))break;
                pending.Remove(key);
                delivered=true;
            }
            if(!delivered)return;
            if(pending.Count==0)root.Remove(CharStore.FourthPending);
            var saved=row with {StateJson=root.ToJsonString()};
            if(_store.CommitPartyStates([row],[saved]))ApplyTicketRow(s,saved);
        }
        finally{_auctionLock.Release();}
        if(delivered)await AlarmMailboxAsync(s.Selected.Id);
    }

    private static byte[] WeeklyMissionView(GameSession s,CharRow row,WeeklyFacts log)
    {
        var body=new byte[225];
        void Write(int at,int value) => BitConverter.TryWriteBytes(body.AsSpan(at,4),value);
        Write(0,log.Points);
        uint mask=log.Claimed.GetValueOrDefault(row.Id);
        for (int tier=0;tier<WeeklyRules.WeeklyPoints.Length;tier++)
            body[4+tier]=(byte)((mask>>tier)&1);
        foreach (var task in WeeklyRules.WeeklyMissions)
        {
            int pos=9+12*(task.Id-1);
            Write(pos,task.Id);
            Write(pos+4,Math.Clamp(log.Counts[task.Id-1],0,task.Goal));
        }
        int slot=0;
        foreach (var claim in log.Claimed)
        {
            if (claim.Key<=0 || claim.Value==0 || slot>=WeeklyRules.WeeklyCharacterCap) continue;
            int pos=105+40*slot++;
            Write(pos+4,claim.Key);
            // Compare with the current roster first to pick up renames.
            // A removed character's slot is still reserved for this week.
            string name=claim.Key==row.Id ? row.Name :
                s.Roster.FirstOrDefault(c=>c.Id==claim.Key && c.AccountId==row.AccountId)?.Name
                ?? log.ClaimNames?.GetValueOrDefault(claim.Key);
            if (string.IsNullOrEmpty(name)) continue;
            var bytes=Encoding.GetEncoding(54936).GetBytes(name);
            if (bytes.Length<=31) bytes.CopyTo(body,pos+8);
        }
        return body;
    }


    private async Task WeeklyProgressAsync(Stream stream,GameSession s,WeeklyEvent action,string raid=null)
    {
        if(action==WeeklyEvent.Clear && CurrentPlayer(s) && _store.RecordWeeklyDungeon(s,DateTimeOffset.UtcNow) is {} updated)
            ApplyTicketRow(s,updated);
        if(action is WeeklyEvent.Login or WeeklyEvent.Clear)
            await AttendanceProgressAsync(stream,s,action==WeeklyEvent.Clear);
        if(!CurrentPlayer(s) || !Activities.Active(2615)){s.WeeklyView=null;return;}
        long revision=Activities.Read().Revision;
        if(_store.RecordWeek(s,action,DateTimeOffset.UtcNow,out var saved,raid) is not {} book)return;
        if(saved!=s.Selected)ApplyTicketRow(s,saved);
        await SendAsync(stream,s,0,2110,WeeklyMissionView(s,saved,book),"weekly-2110");
        s.WeeklyView=(saved.Id,book.Week,revision,book.LastLogin);
    }

    private async Task ClaimWeeklyButtonAsync(Stream stream,GameSession s,byte[] body)
    {
        int tier=body.Length==21 && BitConverter.ToInt32(body,13)==0 ? BitConverter.ToInt32(body,17) : -1;
        if(Activities.Active(2615) && s.WeeklyView is {} view && view.Character==s.Selected.Id &&
            view.Revision==Activities.Read().Revision && s.Phase=="Town" &&
            _store.RecordWeek(s,WeeklyEvent.Claim,DateTimeOffset.UtcNow,out var saved,tier:tier,shown:view.Week)!=null)
        {
            ApplyTicketRow(s,saved);
            byte[] reply=new byte[13];reply[0]=1;
            BitConverter.TryWriteBytes(reply.AsSpan(5,4),tier);
            await SendAsync(stream,s,1,1919,reply,"weekly-1919");
            await DeliverFourthMailAsync(s);
        }
        else await SendAsync(stream,s,1,1919,Packets.Fail(20),"weekly-denied");
        await WeeklyProgressAsync(stream,s,WeeklyEvent.Login);
    }
}
