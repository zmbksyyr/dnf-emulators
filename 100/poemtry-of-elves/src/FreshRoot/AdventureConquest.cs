using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

internal sealed record ConquestRule(int Area,int Dungeon,int Duration,int Teams,int Monster,int Box,int Gems,int[] Needs);
internal sealed record ConquestTrip(int Dungeon,long Start,long End,byte[] Members);
internal sealed class ConquestBook
{
    // V34 aradadventure/conquer/*.con and dungeon/30001..30014.dgn
    internal static readonly ConquestRule[] Rules = [
        new(1,30001,43200,1,50001,10318825,3,[]),
        new(1,30002,43200,1,50002,10318825,3,[]),
        new(1,30003,43200,1,50003,10318824,5,[30001,30002]),
        new(1,30004,43200,1,50004,10318824,5,[30001,30002]),
        new(1,30005,43200,1,50005,10318827,7,[30001,30002,30003,30004]),
        new(1,30006,43200,1,50006,10318827,7,[30001,30002,30003,30004]),
        new(1,30007,86400,2,50008,10318828,10,[30001,30002,30003,30004,30005,30006]),
        new(2,30008,43200,1,50010,10321117,3,[]),
        new(2,30009,43200,1,50011,10321117,3,[]),
        new(2,30010,43200,1,50010,10321118,5,[30008,30009]),
        new(2,30011,43200,1,50011,10321118,5,[30008,30009]),
        new(2,30012,43200,1,50012,10321119,7,[30008,30009,30010,30011]),
        new(2,30013,43200,1,50013,10321119,7,[30008,30009,30010,30011]),
        new(2,30014,86400,2,50014,10321120,10,[30008,30009,30010,30011,30012,30013]),
    ];
    public Dictionary<int,ConquestTrip> Trips {get;set;}=new();
    public HashSet<int> Cleared {get;set;}=new();
    public int ResetWeek {get;set;}

    internal void Refresh(DateTimeOffset now)
    {
        int week=AdventureLedger.Day(now)/7;
        // Preserve dispatched teams and uncollected rewards across maintenance.
        if(week>ResetWeek){Cleared.Clear();ResetWeek=week;}
    }

    private static IEnumerable<(int Hire,int Server,int Character)> Members(byte[] block)
    {
        for(int i=0;i<96;i+=12)
            {
                int hire=BitConverter.ToInt32(block,i),server=BitConverter.ToInt32(block,i+4),id=BitConverter.ToInt32(block,i+8);
                // Both 0 and 1 mean the local world. Use one identity for the busy check.
                yield return (hire,hire==0 && id>0 && server==0 ? 1 : server,id);
            }
    }

    internal bool Start(ConquestRule rule,byte[] members,long now,AdventureLedger ledger,List<CharRow> owned)
    {
        if(members.Length!=96 || Trips.ContainsKey(rule.Dungeon)||Cleared.Contains(rule.Dungeon)||
           !rule.Needs.All(Cleared.Contains) || Rules.Count(r=>r.Area==rule.Area&&Trips.ContainsKey(r.Dungeon))>=2)return false;
        var busy=Trips.Values.SelectMany(t=>Members(t.Members)).ToHashSet();
        int index=0,mask=0;
        foreach(var unit in Members(members)){
            int team=index++/4;
            if(unit==default)continue;
            if(team>=rule.Teams || !busy.Add(unit))return false;
            if(unit.Hire!=0){
                if(unit.Character!=0||unit.Server!=0||unit.Hire<1||!ledger.Hires.Any(h=>h.Id==unit.Hire))return false;
            }else if(unit.Server is not (0 or 1)||unit.Character<=0||!owned.Any(c=>c.Id==unit.Character&&CanList(c)))return false;
            mask|=1<<team;
        }
        if(mask!=(1<<rule.Teams)-1)return false;
        Trips.Add(rule.Dungeon,new(rule.Dungeon,now,now+rule.Duration,members));
        return true;
    }

    internal static bool CanList(CharRow c)=>c.Id>0&&c.Job is >=0 and <16&&
        (CharStore.GetGrowType(c)&15) is >=1 and <=5&&c.Level>0&&
        !string.IsNullOrEmpty(c.Name)&&!c.Name.Contains('\0')&&Encoding.GetEncoding(54936).GetByteCount(c.Name)<30;

    internal static byte[] Characters(IEnumerable<CharRow> roster, AdventureLedger ledger=null)
    {
        var rows=roster.Where(CanList).ToArray();
        var b=new byte[8+69*rows.Length];Put(b,4,rows.Length);
        int pos=8;
        foreach(var c in rows){
            b[pos]=1;Put(b,pos+1,c.Id);
            Encoding.GetEncoding(54936).GetBytes(c.Name).CopyTo(b,pos+9);
            b[pos+43]=(byte)c.Job;b[pos+44]=(byte)(CharStore.GetGrowType(c)&15);
            Put(b,pos+45,c.Level);
            ledger?.Training?.GetValueOrDefault(c.Id)?.Write(b,pos,4);
            pos+=69;
        }
        return b;
    }

    private static void Put(byte[] b,int pos,int n)=>BitConverter.GetBytes(n).CopyTo(b,pos);

    internal byte[] Snapshot(long now)
    {
        // N1969 has two fixed area blocks, each with ten 200-byte dungeon records.
        var b=new byte[4+2*4008];
        for(int area=1;area<=2;area++){
            int offset=4+(area-1)*4008;
            Put(b,offset,area);
            int p=offset+8;
            foreach(var r in Rules.Where(r=>r.Area==area)){
                Put(b,p,r.Area);Put(b,p+8,r.Dungeon);Put(b,p+32,r.Monster);
                Put(b,p+40,Cleared.Contains(r.Dungeon)?1:0);
                if(Trips.TryGetValue(r.Dungeon,out var trip)){
                    bool ready=now>=trip.End;
                    Put(b,p+12,(int)trip.Start);Put(b,p+16,(int)trip.End);
                    Put(b,p+20,(int)now);Put(b,p+24,(int)now);
                    Put(b,p+68,ready?2:1);
                    trip.Members.CopyTo(b,p+72);
                    if(ready){
                        Put(b,p+176,r.Box);Put(b,p+188,1);
                        Put(b,p+180,10316361);Put(b,p+192,r.Gems);
                    }
                }
                p+=200;
            }
        }
        return b;
    }
}

public sealed partial class CharStore
{
    private static CharRow GrantConquest(CharRow actor,ConquestRule rule)
    {
        var items=GetInventory(actor);
        var used=items.Select(i=>i.Slot).ToHashSet();
        foreach(var (id,n) in new[]{(rule.Box,1),(10316361,rule.Gems)}){
            var (start,end)=CategoryRange(id);
            int existing=items.FindIndex(i=>i.ItemId==id&&i.Slot>=start&&i.Slot<=end&&i.Count>0&&i.Count<=999-n);
            if(existing>=0){
                var item=items[existing];
                items[existing]=(item.Slot,id,item.Count+n);
            }else{
                int slot=FirstFreeSlot(used,start,end);
                if(slot<0)return null;
                used.Add(slot);items.Add((slot,id,n));
            }
        }
        var next=actor with{StateJson=WithInventory(actor.StateJson,items)};
        return GetInventory(next).OrderBy(x=>x.Slot).SequenceEqual(items.OrderBy(x=>x.Slot))?next:null;
    }

    internal (CharRow Row,ConquestBook Book) ConquestAction(CharRow actor,ushort op,byte[] body,DateTimeOffset time)
    {
        if(op is not (1833 or 1834 or 1835)||body.Length!=(op==1833?104:8))return default;
        var area=BitConverter.ToInt32(body,0);
        var id=BitConverter.ToInt32(body,4);
        var rule=ConquestBook.Rules.FirstOrDefault(r=>r.Area==area&&r.Dungeon==id);
        if(rule==null)return default;
        string previous=AdventureRead(actor.AccountId);
        var data=Ledger(previous);
        var book=data.Conquest;
        book.Refresh(time);
        long now=time.ToUnixTimeSeconds();
        var next=actor;
        if(op==1833){
            var roster=ListCharacters(actor.AccountId).Where(c=>c.AccountId==actor.AccountId).ToList();
            if(!book.Start(rule,body[8..],now,data,roster))return default;
        }else{
            if(!book.Trips.TryGetValue(id,out var trip)||now<trip.Start)return default;
            if(op==1834){
                if(now>=trip.End)return default;
            }else{
                if(now<trip.End||!book.Cleared.Add(id))return default;
                next=GrantConquest(actor,rule);
                if(next==null)return default;
            }
            book.Trips.Remove(id);
        }
        var saved=AdventureSave(actor,next,previous,data);
        return saved==null?default:(saved,book);
    }
}

public sealed partial class GameServer
{
    private async Task PublishConquestAsync(Stream stream,GameSession s,ConquestBook book,DateTimeOffset time)
    {
        long now=time.ToUnixTimeSeconds();
        book.Refresh(time);
        await SendAsync(stream,s,0,1969,book.Snapshot(now),$"adventure-conquest1969 char={s.Selected.Id} trips={book.Trips.Count}");
        s.ConquestWake=book.Trips.Values.Where(t=>t.End>now).Select(t=>t.End).DefaultIfEmpty(0L).Min();
    }

    private async Task RefreshConquestAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null||s.Account!=s.Selected.AccountId||s.Phase!="Town")return;
        try{
            if(string.IsNullOrEmpty(_store.GetAdventureGroup(s.Account)))return;
            var data=_store.AdventureSnapshot(s.Account);
            await PublishConquestAsync(stream,s,data.Conquest,DateTimeOffset.UtcNow);
        }catch(Exception e) when(e is JsonException or InvalidDataException or NpgsqlException){
            _log.Write($"adventure-conquest-read char={s.Selected.Id} {e.GetType().Name}");
        }
    }

    private async Task HandleConquestAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var now=DateTimeOffset.UtcNow;
        (CharRow Row,ConquestBook Book) result=default;
        if(s.Selected!=null&&s.Selected.AccountId==s.Account&&s.Phase=="Town"&&CurrentPlayer(s)){
            try{
                bool busy=op==1833 && body.Length==104 && s.AdventureBattle is {Difficulty:0 or 1} run &&
                    AdventureRun.Overlap(run.TeamRequest,body[8..]);
                if(!busy && !string.IsNullOrEmpty(_store.GetAdventureGroup(s.Account)))
                    result=_store.ConquestAction(s.Selected,op,body,now);
            }catch(Exception e) when(e is JsonException or InvalidDataException or NpgsqlException or IOException){
                _log.Write($"adventure-conquest-store char={s.Selected.Id} {e.GetType().Name}");
            }
        }
        if(result.Row==null){
            await SendAsync(stream,s,1,op,[0,3,0],$"conquest-rejected char={s.Selected?.Id} length={body.Length} dungeon={(body.Length>=8?BitConverter.ToInt32(body,4):0)}");
            return;
        }
        ApplyTicketRow(s,result.Row);
        // The start callback consults the already published active row.
        await PublishConquestAsync(stream,s,result.Book,now);
        await SendAsync(stream,s,1,op,[1],$"conquest-ok char={s.Selected.Id} dungeon={BitConverter.ToInt32(body,4)}");
        if(op==1835)await SendItemMain13Async(stream,s);
    }
}

