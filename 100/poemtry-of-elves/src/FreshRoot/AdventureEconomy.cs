using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

internal sealed record AdventureHire(uint Id,byte Grade,byte Job,byte Grow);

internal sealed partial class AdventureLedger
{
    public AdventureCampaign Campaign {get;set;}=new();
    public ConquestBook Conquest {get;set;}=new();
    public int Level {get;set;}=1;
    public long Experience {get;set;}
    public long Tenths {get;set;}
    public long Growth {get;set;}
    public int CrystalProgress {get;set;}
    public int[] Points {get;set;}=new int[4];
    public Dictionary<int,int> Bought {get;set;}=new();
    public List<AdventureHire> Hires {get;set;}=new();
    public int Capsules {get;set;}
    public Dictionary<int,AdventureTraining> Training {get;set;}=new();
    public int GoldPicks {get;set;}
    public bool FreeUsed {get;set;}
    public int Week {get;set;}
    public int Month {get;set;}
    public int LastReward {get;set;}
    internal int Claimable=>Growth>=11691495?1000000:0;
    internal static int Day(DateTimeOffset now)=>(int)now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date.Subtract(DateTime.UnixEpoch).TotalDays;
    internal void Refresh(DateTimeOffset now)
    {
        int day=Day(now),week=day/7;
        if(Gabriel!=null)AradGabriel.RollOver(Gabriel,day); // epoch is Thursday
        var date=DateTime.UnixEpoch.AddDays(day);
        int month=date.Year*100+date.Month;
        if(week>Week){Week=week; GoldPicks=0; Growth=0;}
        if(month>Month){Month=month; Bought.Clear(); Points[1]=Points[2]=Points[3]=0;}
    }
    internal void Earn(long amount,bool capped)
    {
        long scaled=checked(amount*3+Tenths);
        Experience=checked(Experience+scaled/10);
        Tenths=scaled%10;
        while(Level<40 && Experience>=AdventureRules.Next[Level])Experience-=AdventureRules.Next[Level++];
        Experience=Math.Min(Experience,AdventureRules.Next[Level]);
        if(!capped)return;
        Growth=Math.Min(1169149500,Growth+amount);
        long progress=CrystalProgress+amount;
        Points[0]=(int)Math.Min(250,Points[0]+progress/15000000);
        CrystalProgress=(int)(progress%15000000);
    }
    internal void Project(byte[] raw)
    {
        BitConverter.GetBytes(Level).CopyTo(raw,0);
        BitConverter.GetBytes(Experience).CopyTo(raw,8);
        for(int i=0;i<4;i++)BitConverter.GetBytes(Points[i]).CopyTo(raw,5272+i*8);
        BitConverter.GetBytes(CrystalProgress).CopyTo(raw,5276);
        int pos=5312;
        foreach(var (id,n) in Bought.OrderBy(x=>x.Key)){
            BitConverter.GetBytes(id).CopyTo(raw,pos);
            BitConverter.GetBytes(n).CopyTo(raw,pos+4);pos+=8;
        }
        BitConverter.GetBytes(Growth).CopyTo(raw,7424);
        BitConverter.GetBytes(Claimable).CopyTo(raw,7432);
    }
    internal byte[] Draw(int count)
    {
        var ack=new List<byte>{1};Wire.PutU32(ack,(uint)count);
        for(int i=0;i<count;i++){
            int roll=RandomNumberGenerator.GetInt32(10000);
            byte grade=(byte)(roll<8100?0:roll<9820?1:roll<9970?2:3);
            var pool=grade==3?AdventureRules.Special:AdventureRules.Normal;
            var (job,grow)=pool[RandomNumberGenerator.GetInt32(pool.Length)];
            var row=Hires.FirstOrDefault(h=>h.Grade==grade&&h.Job==job&&h.Grow==grow);
            bool duplicate=row!=null;
            if(duplicate)Capsules=Math.Min(10000,Capsules+new[]{1,4,8,12}[grade]);
            else {row=new AdventureHire((uint)Hires.Count+1,grade,job,grow);Hires.Add(row);}
            Wire.PutU32(ack,row.Id);Wire.PutU32(ack,grade);Wire.PutU32(ack,job);Wire.PutU32(ack,grow);
            ack.Add((byte)(duplicate?1:0));
        }
        return ack.ToArray();
    }
    internal byte[] Roster()
    {
        var bytes=new byte[8+69*Hires.Count];
        BitConverter.GetBytes(Hires.Count).CopyTo(bytes,4);
        int pos=8;
        foreach(var h in Hires){
            BitConverter.GetBytes(h.Id).CopyTo(bytes,pos+5);
            bytes[pos+39]=h.Grade; bytes[pos+43]=h.Job; bytes[pos+44]=h.Grow; bytes[pos+45]=1;
            BitConverter.GetBytes(new[]{5363,5750,6157,6550}[h.Grade]).CopyTo(bytes,pos+53);
            Training?.GetValueOrDefault(-(int)h.Id)?.Write(bytes,pos,h.Grade);
            pos+=69;
        }
        return bytes;
    }
}

public sealed partial class CharStore
{
    // Account balance and actor inventory are saved in a single commit.
    private string? AdventureRead(string account)
    {
        if(!PostgresUp){lock(_gate)return _file.AdventureLedgers.GetValueOrDefault(account);}
        using var db=new NpgsqlConnection(_cfg.ConnectionString); db.Open();
        using var query=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-18830",db);
        query.Parameters.AddWithValue("a",account);
        return query.ExecuteScalar() is byte[] bytes?Encoding.UTF8.GetString(bytes):null;
    }
    private static AdventureLedger Ledger(string? raw)
    {
        var data=raw==null?new AdventureLedger():JsonSerializer.Deserialize<AdventureLedger>(raw);
        if(data?.Campaign?.Valid!=true||data.Conquest?.Trips==null||data.Conquest.Cleared==null||data.Level is <1 or >40||data.Points?.Length!=4||data.Bought==null||data.Bought.Count>256||data.Hires==null||data.Hires.Count>1024)
            throw new InvalidDataException("Invalid adventure ledger");
        data.Refresh(DateTimeOffset.UtcNow);
        return data;
    }
    internal AdventureLedger AdventureSnapshot(string account)=>Ledger(AdventureRead(account));
    private CharRow? AdventureSave(CharRow actor,CharRow next,string? before,AdventureLedger data)
    {
        if(_startedOnPostgres!=PostgresUp)return null;
        next=next with {StateJson=EnsureMythOptions(next.StateJson)};
        string key=actor.AccountId, after=JsonSerializer.Serialize(data);
        if(!PostgresUp){
            lock(_gate){
                if(_file.AdventureLedgers.GetValueOrDefault(key)!=before)return null;
                _file.AdventureLedgers[key]=after;
                CharRow saved=null;
                try{return saved=CommitCharacterState(actor,next.StateJson,level:next.Level);}
                finally{if(saved==null){if(before==null)_file.AdventureLedgers.Remove(key);else _file.AdventureLedgers[key]=before;}}
            }
        }
        using var db=new NpgsqlConnection(_cfg.ConnectionString);db.Open();
        using var tx=db.BeginTransaction();
        using var update=new NpgsqlCommand("UPDATE characters SET state_json=@state, revision=revision+1 WHERE account_id=@a AND id=@id AND state_json=@old",db,tx);
        update.Parameters.AddWithValue("state",next.StateJson);update.Parameters.AddWithValue("a",key);
        update.Parameters.AddWithValue("id",actor.Id);update.Parameters.AddWithValue("old",actor.StateJson);
        if(update.ExecuteNonQuery()!=1)return null;
        using var save=new NpgsqlCommand(before==null?
            "INSERT INTO settings(account_id,kind,body) VALUES(@a,-18830,@b) ON CONFLICT DO NOTHING":
            "UPDATE settings SET body=@b WHERE account_id=@a AND kind=-18830 AND body=@old",db,tx);
        save.Parameters.AddWithValue("a",key);save.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(after));
        if(before!=null)save.Parameters.AddWithValue("old",Encoding.UTF8.GetBytes(before));
        if(save.ExecuteNonQuery()!=1)return null;
        tx.Commit();return next;
    }

    internal (CharRow Row,AdventureLedger Ledger,byte[] Ack) AdventureAction(CharRow actor,ushort op,byte[] body,long earned=0,bool capped=false)
    {
        (CharRow,AdventureLedger,byte[]) Fail(ushort code)=>(null,null,[0,..BitConverter.GetBytes(code)]);
        string before=AdventureRead(actor.AccountId);
        var data=Ledger(before);
        var next=actor;
        byte[] ack=[1];
        switch(op){
        case 1795: case 1798: case 1799:
            if(!data.SetAdventureOption(op,body,ListCharacters(actor.AccountId)))return Fail(19);
            if(op==1795)ack=[1,..body[..4]];
            break;
        case 1337:
            if(earned<=0||earned>uint.MaxValue)return Fail(3);
            data.Earn(earned,capped);break;
        case 1802:
        case 1836:
            if (!TrainMember(actor,data,op,body)) return Fail(19);
            break;
        case 1805:
            if(body.Length!=0)return Fail(3);
            int today=AdventureLedger.Day(DateTimeOffset.UtcNow);
            int add=data.LastReward<today?Math.Clamp(10000-Math.Max(0,data.Points[3]),0,100):0;
            data.Points[3]+=add;data.LastReward=Math.Max(today,data.LastReward);
            ack=[1,..BitConverter.GetBytes(add)];break;
        case 1803:
        {
            if(body.Length!=4 || data.Gabriel==null || data.Gabriel.Day!=AdventureServiceDay() ||
               AradGabriel.Buy(data.Gabriel,BitConverter.ToUInt32(body)) is not {} offer)return Fail(19);
            if(offer.Price<=0 || offer.Price>data.Points[3])return Fail(22);
            var available=GetInventory(actor);
            if(!PlaceInBag(actor,available,offer.Item,1,out var given) ||
               !AllowedBagPosition(actor,offer.Item,given.Slot) ||
               WriteReceivedItems(actor,actor.StateJson,available) is not {} state)return Fail(204);
            next=actor with{StateJson=state};
            data.Points[3]-=offer.Price;
            break;
        }
        case 1804:
            if(body.Length!=0 || data.Gabriel==null || !AradGabriel.Close(data.Gabriel))return Fail(19);
            break;
        case 1406:
            if(body.Length!=9||body[0]>3)return Fail(3);
            int shop=body[0]==2?3:body[0],item=BitConverter.ToInt32(body,1),qty=BitConverter.ToInt32(body,5);
            if(!AdventureRules.Products.TryGetValue(item,out var rule)||rule.Shop!=shop||qty<=0)return Fail(3);
            if(rule.Level>data.Level)return Fail(235);
            int bought=data.Bought.GetValueOrDefault(item);
            if(qty>rule.Limit-bought)return Fail(19);
            if((long)rule.Price*qty>data.Points[shop])return Fail(22);
            var bag=GetInventory(actor);
            var range=CategoryRange(item);
            int slot=FirstFreeSlot(bag.Select(x=>x.Slot).ToHashSet(),range.Start,range.End);
            if(slot<0)return Fail(204);
            bag.Add((slot,item,qty));
            next=actor with{StateJson=WithInventory(actor.StateJson,bag)};
            if(!GetInventory(next).Contains((slot,item,qty)))return Fail(204);
            data.Bought[item]=bought+qty;data.Points[shop]-=rule.Price*qty;break;
        case 1491:
            if(body.Length!=0)return Fail(3);
            if(actor.Level<50)return Fail(14);
            if(actor.Level>94)return Fail(13);
            if(data.Claimable==0)return Fail(3);
            ulong exp=checked(GetExp(actor)+(ulong)data.Claimable);
            int level=LevelForTotalExp(exp);
            if(level<actor.Level)return Fail(3);
            next=actor with{Level=level,StateJson=WithExpAndLevel(actor.StateJson,exp,level)};
            if(GetExp(next)!=exp)return Fail(3);
            data.Growth-=11691495;break;
        case 1801:
            if(body.Length!=4)return Fail(3);
            uint kind=BitConverter.ToUInt32(body);
            if(kind>2)return Fail(3);
            if(kind==1&&!data.FreeUsed)data.FreeUsed=true;
            else if(kind==2){
                if(data.GoldPicks>=1)return Fail(271);
                int gold=GetGold(actor);if(gold<100000)return Fail(8);
                next=actor with{StateJson=WithGold(actor.StateJson,gold-100000)};
                if(GetGold(next)!=gold-100000)return Fail(3);
                data.GoldPicks++;
            }else{
                int need=kind==0?1:10;
                var items=GetInventory(actor);
                foreach(int id in new[]{10319277,10316892,10316385,10316361,10316410}){
                    foreach(var entry in items.Where(e=>e.ItemId==id&&e.Count>0).OrderBy(e=>e.Slot).ToArray()){
                        int take=(int)Math.Min(need,entry.Count);
                        items.Remove(entry);
                        if(entry.Count>take)items.Add((entry.Slot,id,entry.Count-take));
                        need-=take;if(need==0)break;
                    }
                    if(need==0)break;
                }
                if(need!=0)return Fail(246);
                next=actor with{StateJson=WithInventory(actor.StateJson,items)};
                if(next.StateJson==actor.StateJson||!GetInventory(next).OrderBy(i=>i.Slot).SequenceEqual(items.OrderBy(i=>i.Slot)))return Fail(3);
            }
            ack=data.Draw(kind==0?1:11);break;
        default:return Fail(3);
        }
        var saved=AdventureSave(actor,next,before,data);
        return saved==null?Fail(3):(saved,data,ack);
    }
}

public sealed partial class GameServer
{
    private async Task AdventureProgressAsync(Stream stream,GameSession s,AdventureLedger data)
    {
        var b=new byte[50];
        BitConverter.GetBytes((ushort)s.Selected.Id).CopyTo(b,0);
        b[2]=40;
        BitConverter.GetBytes(data.Level).CopyTo(b,6);
        BitConverter.GetBytes(data.Experience).CopyTo(b,14);
        BitConverter.GetBytes(AdventureRules.Next[data.Level]).CopyTo(b,22);
        BitConverter.GetBytes(data.Growth).CopyTo(b,30);
        BitConverter.GetBytes(data.Claimable).CopyTo(b,38);
        await SendAsync(stream,s,0,1337,b,"adventure-progress1337");
    }

    private async Task AdventureTokenAsync(Stream stream,GameSession s,int balance)
    {
        byte[] token=Packets.UpdateItem14(0,balance>0?10316360L:uint.MaxValue,balance);
        token[0]=44;
        await SendAsync(stream,s,0,14,token,"adventure-token14");
    }

    // PVF adventurerexpeditionsystem.etc: ALL RANDOM contains IDs 1..23.
    // Share each region's draw across sessions and restarts until 06:00 China time.
    internal static byte[] AdventureRegions(int day)=>RegionSnapshot(day,new AdventureCampaign());
    internal static byte[] RegionSnapshot(int day,AdventureCampaign progress)
    {
        var packet=new byte[20+8*15];
        // World selection compares the highest open region with the world's first region.
        int Open(int cleared)=>Math.Min(AdventureCampaign.Regions,cleared/AdventureCampaign.Size+1);
        BitConverter.GetBytes(Open(progress.Normal)).CopyTo(packet,8);
        BitConverter.GetBytes(progress.Normal==AdventureCampaign.Total?Open(progress.Hard):0).CopyTo(packet,12);
        packet[16]=8;
        for(int region=1;region<=8;region++){
            int pos=20+(region-1)*15;
            packet[pos]=(byte)region;
            BitConverter.GetBytes(progress.Cleared(region,0)).CopyTo(packet,pos+4);
            BitConverter.GetBytes(progress.Cleared(region,1)).CopyTo(packet,pos+8);
            var pool=Enumerable.Range(1,23).ToArray();
            var rng=new Random(unchecked(day*7919+region*104729));
            for(int j=0;j<3;j++){
                int k=rng.Next(j,pool.Length);
                (pool[j],pool[k])=(pool[k],pool[j]);
                packet[pos+12+j]=(byte)pool[j];
            }
        }
        return packet;
    }

    private async Task SendAdventureRegionsAsync(Stream stream,GameSession s,AdventureCampaign progress=null)
    {
        int day=AdventureLedger.Day(DateTimeOffset.UtcNow);
        progress ??= _store.AdventureSnapshot(s.Account).Campaign;
        await SendAsync(stream,s,0,1881,RegionSnapshot(day,progress),$"adventure-regions1881 day={day} normal={progress.Normal} hard={progress.Hard}");
        s.AdventureRegionDay=day;
    }

    private async Task PublishAdventureTeamAsync(Stream stream,GameSession s,AdventureLedger data,bool full)
    {
        // Native account-common inventory (44). Mirror the shared token balance only.
        if(full){
            await AdventureTokenAsync(stream,s,data.Points[3]);
            await PublishOptionsAsync(stream,s,data,1800);
            await SendAsync(stream,s,0,1884,Packets.AradGabrielShop(data.Gabriel??new()),"gabriel-list1884");
            await SendAsync(stream,s,0,1880,ConquestBook.Characters(_store.ListCharacters(s.Account),data),"adventure-characters1880");
            await SendAdventureRegionsAsync(stream,s,data.Campaign);
        }
        await SendAsync(stream,s,0,1882,data.Roster(),"adventure-hires1882");
        var state=new byte[11];
        BitConverter.GetBytes(data.Capsules).CopyTo(state,0);
        BitConverter.GetBytes(data.GoldPicks).CopyTo(state,4);
        // Existing ledgers persist the roster. A successful summon retires the summon guide.
        state[8]=(byte)(data.Hires.Count>0||data.FreeUsed?1:0);
        state[9]=(byte)(data.FreeUsed?1:0);
        state[10]=(byte)(data.LastReward==AdventureLedger.Day(DateTimeOffset.UtcNow)?1:0);
        await SendAsync(stream,s,0,1883,state,"adventure-team1883");
        if(full)await PublishConquestAsync(stream,s,data.Conquest,DateTimeOffset.UtcNow);
    }

    private async Task AdventureEconomyAsync(Stream stream,GameSession s,ushort op,byte[] body,long earned=0,bool capped=false)
    {
        var actor=s.Selected;
        bool earn=op==1337;
        if(earn&&earned==0)return;
        async Task Fail(ushort code){
            if(!earn)await SendAsync(stream,s,1,op,[0,..BitConverter.GetBytes(code)],$"adventure-rejected code={code}");
        }
        // The client sends the roster request after auto-entering the tutorial, before loading completes.
        bool tutorialList=op==1800 && body is [0] && s.Authed &&
            (s.Phase is "DungeonSelect" or "Dungeon") && TutorialCatalog.IsTutorial(s.DungeonId);
        if(actor==null||s.Account!=actor.AccountId||(!earn&&s.Phase!="Town"&&!tutorialList)){await Fail(19);return;}
        AdventureLedger data;
        byte[] ack;
        CharRow saved;
        try{
            if(string.IsNullOrEmpty(_store.GetAdventureGroup(s.Account))){await Fail(3);return;}
            if(op==1800){
                if(body.Length!=1||body[0]!=0){await Fail(195);return;}
                data=_store.AdventureSnapshot(s.Account);
                await PublishAdventureTeamAsync(stream,s,data,true);
                await SendAsync(stream,s,1,op,[1],"adventure-list1800");return;
            }
            (saved,data,ack)=_store.AdventureAction(actor,op,body,earned,capped);
        }
        catch(Exception e) when(e is IOException or JsonException or NpgsqlException or OverflowException or InvalidDataException){
            _log.Write($"adventure-store op={op} char={actor.Id} error={e.GetType().Name}");
            await Fail(3);return;
        }
        if(saved==null){await Fail(BitConverter.ToUInt16(ack,1));return;}
        if(earn){
            await AdventureProgressAsync(stream,s,data);
            if(capped && data.CrystalProgress<earned)
                await SendAdventureAsync(stream,s,1331,Array.Empty<byte>());
            return;
        }
        if(op is 1795 or 1798 or 1799)
        {
            RememberEpic(s,op,s.EpicSequence);
            await PublishOptionsAsync(stream,s,data,op);
            foreach(var peer in SixPeers(s))
                await NotifyOptionsPeerAsync(peer,data,op);
        }
        if(op is 1802 or 1836)RememberEpic(s,op,s.EpicSequence);
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,op,ack,$"adventure-ok char={actor.Id}");
        if(op==1491){
            await SendAsync(stream,s,0,37,Packets.ExpBody((byte)saved.Level,CharStore.GetExp(saved),(ushort)AvailableSp(s,saved.Level),(ushort)AvailableTp(s)),"adventure-capsule37");
            await AdventureProgressAsync(stream,s,data);
        }
        if(op is 1406 or 1801 or 1803)await SendItemMain13Async(stream,s);
        if(op is 1803 or 1804)await PublishGabrielAsync(stream,s,data);
        if(op is 1802 or 1836)
        {
            foreach (var peer in _online.Values.Where(p=>p!=s && p.Account==s.Account && p.Phase=="Town" && CurrentPlayer(p)).ToArray())
            {
                try { await PublishAdventureTeamAsync(peer.Stream,peer,data,true); }
                catch(Exception e) when(e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
                { _log.Write($"adventure roster peer disconnected id={peer.Selected?.Id}"); }
            }
            await PublishAdventureTeamAsync(stream,s,data,true);
        }
        if(op is 1801 or 1805)await PublishAdventureTeamAsync(stream,s,data,op==1805);
        if(op is 1406 or 1805){
            int category=op==1805||body[0]==2?3:body[0];
            if(category==3&&op==1406)await AdventureTokenAsync(stream,s,data.Points[3]);
            int delta=op==1805?BitConverter.ToInt32(ack,1):-AdventureRules.Products[BitConverter.ToInt32(body,1)].Price*BitConverter.ToInt32(body,5);
            if(delta!=0){
                int balance=data.Points[category];
                await SendAsync(stream,s,0,1343,[..BitConverter.GetBytes(balance-delta),..BitConverter.GetBytes(balance),(byte)category],"adventure-points1343");
            }
        }
        await SendAdventureAsync(stream,s,1331,Array.Empty<byte>());
    }
}
