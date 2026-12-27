using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal long AdventureCreated(string account)
    {
        if (!PostgresUp)
        {
            lock (_gate) return _file.Accounts.FirstOrDefault(a => a.Id == account)?.Created ?? 0;
        }
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        using var cmd = new NpgsqlCommand("SELECT created FROM accounts WHERE id=@id", db);
        cmd.Parameters.AddWithValue("id", account);
        return cmd.ExecuteScalar() is long ts ? ts : 0;
    }

    internal string? AdventureGalleryRead(string account)
    {
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-18831", db);
        cmd.Parameters.AddWithValue("a", account);
        return cmd.ExecuteScalar() is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
    }

    internal void AdventureGallerySave(string account, string json)
    {
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        using var cmd = new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,-18831,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", db);
        cmd.Parameters.AddWithValue("a", account);
        cmd.Parameters.AddWithValue("b", Encoding.UTF8.GetBytes(json));
        cmd.ExecuteNonQuery();
    }
}

public sealed partial class GameServer
{
    // Client adventurersystem2018.etc, expert list. The two special jobs share category 14.
    private static readonly byte[] AdventureCategories = [0,3,4,7,8,5,10,2,6,14,14,1,11,12,9,13];
    private static readonly byte[] AdventureBranches = [5,4,5,5,4,4,4,4,5,1,1,5,4,4,4,4];
    private const byte AdventureServer = 1;
    private readonly object _adventureLock = new();
    private sealed class AdventureRecord
    {
        public int Days {get;set;}
        public int LastDate {get;set;}
        public Dictionary<int,int> Picks {get;set;} = new();
    }

    private static int AdventureDate(DateTimeOffset at)
    {
        var day=at.ToOffset(TimeSpan.FromHours(8));
        return day.Year*10000+day.Month*100+day.Day;
    }

    private static bool AdventureEligible(CharRow row, int key)
    {
        var grow=CharStore.GetGrowType(row);
        return row.Job>=0 && row.Job<16 && row.Job==key/16 && (key&15)>0 &&
            (key&15)<=AdventureBranches[row.Job] && (grow&15)==(key&15) &&
            ((grow>>4)&7) is 2 or 3 && row.Level>=90 && row.Id>0 &&
            !string.IsNullOrEmpty(row.Name) && !row.Name.Contains('\0') &&
            Encoding.GetEncoding(54936).GetByteCount(row.Name)<=29;
    }

    private static byte[] AdventureCharacter(CharRow row, bool candidate)
    {
        var data=new byte[52];
        int grow=CharStore.GetGrowType(row);
        data[candidate?0:42]=AdventureServer;
        if(candidate) BitConverter.GetBytes(row.Id).CopyTo(data,12);
        else { data[0]=(byte)row.Job; data[1]=(byte)(grow&15); }
        BitConverter.GetBytes((int)row.Level).CopyTo(data,candidate?8:48);
        Encoding.GetEncoding(54936).GetBytes(row.Name).CopyTo(data,candidate?20:12);
        data[candidate?50:44]=(byte)((grow>>4)&7);
        return data;
    }

    private byte[] AdventureProfile(CharRow actor,byte[] name,int date,int count,
        int days,SortedDictionary<int,CharRow> picks)
    {
        // Fixed 7524-byte native block. No shop credits, capsule XP or rewards are synthesized.
        var raw=new byte[7524];
        _store.AdventureSnapshot(actor.AccountId).Project(raw);
        BitConverter.GetBytes(days).CopyTo(raw,20);
        BitConverter.GetBytes(checked((ushort)count)).CopyTo(raw,68);
        int index=0;
        foreach(var row in picks.Values)
        {
            AdventureCharacter(row,false).CopyTo(raw,72+52*index++);
            raw[7361+3*AdventureCategories[row.Job]]++;
        }
        for(byte group=0;group<20;group++)
        {
            int pos=7360+3*group;
            raw[pos]=group;
            int total=Enumerable.Range(0,16).Where(j=>AdventureCategories[j]==group).Sum(j=>(int)AdventureBranches[j]);
            if(total>0 && raw[pos+1]==total)raw[pos+2]=1;
        }
        var data=new List<byte>(7600);
        Wire.PutU16(data,(ushort)actor.Id);
        Wire.PutU32(data,(uint)date);
        data.AddRange(new byte[8]);
        Wire.PutU32(data,(uint)raw.Length);
        data.AddRange(raw);
        Wire.PutU32(data,(uint)name.Length);
        data.AddRange(name);
        data.AddRange(new byte[9]); // empty keyed ledger, mark and background
        return data.ToArray();
    }

    private (byte[] Reply,byte[] Profile) AdventureResponse(GameSession session,ushort op,byte[] body)
    {
        (byte[],byte[]) fail=([0,3,0],null);
        var actor=session.Selected;
        if(actor==null || string.IsNullOrEmpty(session.Account) || actor.AccountId!=session.Account)return fail;
        if(op==1395 && (body.Length!=2 || BitConverter.ToUInt16(body)!=(ushort)actor.Id))return fail;
        int key=0;
        if(op is 1468 or 1469 or 1470)
        {
            if(session.Phase!="Town" || body.Length!=(op==1469?7:2))return fail;
            int job=body[^2], branch=body[^1]&15;
            if(job>=16 || (body[^1]>>4)!=2 || branch==0 || branch>AdventureBranches[job])return fail;
            key=job*16+branch;
        }
        string account=actor.AccountId;
        string groupName=_store.GetAdventureGroup(account);
        if(string.IsNullOrEmpty(groupName)||groupName.Contains('\0'))return fail;
        var name=Encoding.GetEncoding(54936).GetBytes(groupName);
        if(name.Length>16)return fail;
        var rows=_store.ListCharacters(account).Where(c=>c.AccountId==account).ToList();
        if(op==1468)
        {
            var candidates=rows.Where(c=>AdventureEligible(c,key)).ToList();
            if(candidates.Count>255)return fail;
            var list=new List<byte>{1,0};
            if(candidates.Count>0)
            {
                list[1]=1; list.Add(AdventureServer); list.Add((byte)candidates.Count);
                foreach(var c in candidates)list.AddRange(AdventureCharacter(c,true));
            }
            return (list.ToArray(),null);
        }
        var created=_store.AdventureCreated(account);
        if(created<=0)created=rows.Select(CharStore.GetCreated).Where(t=>t>0).DefaultIfEmpty(0L).Min();
        if(created<=0)return fail;
        int date=AdventureDate(DateTimeOffset.FromUnixTimeSeconds(created));
        string legacy=Path.Combine(_store.StateDir,"adventure",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)))+".json");
        lock(_adventureLock)
        {
            // 账号级图鉴进度存 settings(kind=-18831)，旧档案文件仅作为一次性迁移来源。
            string? stored=_store.PostgresUp?_store.AdventureGalleryRead(account):null;
            if(stored==null && File.Exists(legacy))stored=File.ReadAllText(legacy);
            var record=stored!=null?JsonSerializer.Deserialize<AdventureRecord>(stored):new AdventureRecord();
            if(record?.Picks==null)throw new InvalidDataException("Invalid adventure record");
            int today=AdventureDate(DateTimeOffset.UtcNow);
            bool dirty=today>record.LastDate;
            if(dirty){record.LastDate=today;record.Days++;}
            if(op==1469)
            {
                int id=BitConverter.ToInt32(body,1);
                if(body[0]!=AdventureServer || !rows.Any(c=>c.Id==id&&AdventureEligible(c,key)))return fail;
                record.Picks[key]=id;
                dirty=true;
            }
            // Negative means explicitly cleared. Old zero IDs are unassigned.
            if(op==1470){record.Picks[key]=-1;dirty=true;}
            var picks=new SortedDictionary<int,CharRow>();
            foreach(var pair in record.Picks)
            {
                var owned=rows.FirstOrDefault(c=>c.Id==pair.Value&&AdventureEligible(c,pair.Key));
                if(owned!=null)picks.Add(pair.Key,owned);
            }
            foreach(var row in rows.OrderByDescending(c=>c.Level).ThenByDescending(c=>CharStore.GetGrowType(c)).ThenBy(c=>c.Id))
            {
                int branch=row.Job*16+(CharStore.GetGrowType(row)&15);
                if(record.Picks.GetValueOrDefault(branch)<0 || !AdventureEligible(row,branch))continue;
                picks.TryAdd(branch,row);
            }
            _log.Write($"DIAG adventure-gallery char={actor.Id} entries={picks.Count} roster={rows.Count}");
            var profile=AdventureProfile(actor,name,date,rows.Count,record.Days,picks);
            byte[] reply=[1];
            if(op==1395)reply=[1,..profile];
            if(op==1469)
            {
                int offset=18+7360+3*AdventureCategories[key/16];
                reply=[1,3,0,0,0,..profile.AsSpan(offset,3),52,0,0,0,..AdventureCharacter(picks[key],false)];
            }
            if(dirty)
            {
                if(_store.PostgresUp)_store.AdventureGallerySave(account,JsonSerializer.Serialize(record));
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
                    File.WriteAllText(legacy+".tmp",JsonSerializer.Serialize(record));
                    File.Move(legacy+".tmp",legacy,true);
                }
            }
            return (reply,profile);
        }
    }

    private async Task SendAdventureAsync(Stream stream,GameSession session,ushort op,byte[] body)
    {
        if(op==1395 && CurrentPlayer(session) && body.Length==2 && BitConverter.ToUInt16(body)!=session.Selected.Id &&
            _online.TryGetValue(BitConverter.ToUInt16(body),out var peer) && CurrentPlayer(peer) && SharesTown(session,peer))
        {
            var visit=AdventureResponse(peer,op,body);
            await SendAsync(stream,session,1,1395,visit.Reply,"adventure-visit");
            if(visit.Profile!=null)
            {
                session.ChallengeVisitor=true;
                await PublishChallengesAsync(stream,session,true,peer.Account);
            }
            return;
        }
        (byte[] Reply,byte[] Profile) result;
        try { result=AdventureResponse(session,op,body); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NpgsqlException or ArgumentException or OverflowException)
        {
            _log.Write($"adventure data error char={session.Selected?.Id} op={op} {ex.GetType().Name}");
            result=([0,3,0],null);
        }
        if(op!=1331)
            await SendAsync(stream,session,1,op,result.Reply,$"adventure-response char={session.Selected?.Id} ok={result.Reply[0]} target={(op==1395&&body.Length==2?BitConverter.ToUInt16(body):-1)}");
        if(result.Profile!=null && op is 1395 or 1331 && CurrentPlayer(session))
        {
            session.ChallengeVisitor=false;
            _store.ChallengeProgress(session.Selected,login:op==1331);
            await PublishChallengesAsync(stream,session);
        }
        if(result.Profile!=null && op!=1395)
            await SendAsync(stream,session,0,1331,result.Profile,"adventure-profile1331");
    }
}
