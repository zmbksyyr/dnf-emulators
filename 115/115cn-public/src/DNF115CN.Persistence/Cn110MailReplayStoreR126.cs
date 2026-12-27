#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110MailReplayCommandR126(string Verb,long Request,long[] Ids)
{
    public static Cn110MailReplayCommandR126? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#mail "u8) || title.Length>192 || title.Any(b=>b<32 || b>126)) return null;
        string[] p=Encoding.ASCII.GetString(title).Split(' ',4,StringSplitOptions.RemoveEmptyEntries);
        if (p.Length!=4 || p[0]!="#mail" || p[1] is not ("claim" or "delete") ||
            !long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long request) || request<=0) return null;
        string[] raw=p[3].Split(',',StringSplitOptions.RemoveEmptyEntries);
        if (raw.Length is <1 or >20) return null;
        var ids=new long[raw.Length];
        for(int i=0;i<raw.Length;i++) if(!long.TryParse(raw[i],NumberStyles.None,CultureInfo.InvariantCulture,out ids[i]) || ids[i]<=0) return null;
        if(ids.Distinct().Count()!=ids.Length) return null;
        Array.Sort(ids);
        return new(p[1],request,ids);
    }
}

public sealed record Cn110MailPrepareR126(bool Accepted,bool Committed,string Fingerprint,string Notice);

public sealed partial class Cn110MailReplayStoreR126(SqliteConnectionFactory factory,TimeProvider clock)
{
    public const string Ddl="""
CREATE TABLE IF NOT EXISTS cn110_mail_replay_r126(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 request_id INTEGER NOT NULL CHECK(request_id>0),
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 verb TEXT NOT NULL CHECK(verb IN ('claim','delete')),
 fingerprint TEXT NOT NULL,
 mail_ids TEXT NOT NULL,
 state TEXT NOT NULL CHECK(state IN ('prepared','committed')),
 response TEXT NOT NULL,
 prepared_at INTEGER NOT NULL,
 committed_at INTEGER,
 PRIMARY KEY(account_id,request_id));
""";

    public static void EnsureTables(SqliteConnection db)
    {
        using var q=db.CreateCommand();q.CommandText=Ddl;q.ExecuteNonQuery();
    }

    public Cn110MailPrepareR126 PrepareClaim(long account,long character,Cn110MailReplayCommandR126 command)
    {
        string ids=string.Join(",",command.Ids);
        string fingerprint=Fingerprint(character,command.Verb,ids);
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();
        q.Transaction=tx;q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$r",command.Request);q.Parameters.AddWithValue("$f",fingerprint);
        q.CommandText="SELECT fingerprint,state,response FROM cn110_mail_replay_r126 WHERE account_id=$a AND request_id=$r";
        using(var replay=q.ExecuteReader())
        {
            if(replay.Read())
            {
                if(!string.Equals(replay.GetString(0),fingerprint,StringComparison.Ordinal))
                    return new(false,false,fingerprint,"请求号已用于其他邮件操作。");
                return new(true,replay.GetString(1)=="committed",fingerprint,replay.GetString(2));
            }
        }
        if(!OwnsCharacter(q)) return new(false,false,fingerprint,"当前角色已切换。");
        q.Parameters.AddWithValue("$id",0L);
        foreach(long id in command.Ids)
        {
            q.Parameters["$id"].Value=id;
            q.CommandText="SELECT status FROM character_mail WHERE mail_id=$id AND character_id=$c AND deleted_at IS NULL";
            object? status=q.ExecuteScalar();
            if(status==null || Convert.ToInt32(status,CultureInfo.InvariantCulture)==2)
                return new(false,false,fingerprint,"邮件不存在、已删除或不属于当前角色。");
        }
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        q.Parameters.AddWithValue("$verb",command.Verb);q.Parameters.AddWithValue("$ids",ids);
        q.Parameters.AddWithValue("$response",$"已领取邮件：{ids}。");q.Parameters.AddWithValue("$now",now);
        q.CommandText="INSERT INTO cn110_mail_replay_r126(account_id,request_id,character_id,verb,fingerprint,mail_ids,state,response,prepared_at) VALUES($a,$r,$c,$verb,$f,$ids,'prepared',$response,$now)";
        q.ExecuteNonQuery();tx.Commit();return new(true,false,fingerprint,$"邮件领取请求已准备：{ids}。");
    }

    public bool CompleteClaim(long account,long character,long request,string fingerprint,string response)
    {
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();
        q.Transaction=tx;q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$r",request);q.Parameters.AddWithValue("$f",fingerprint);
        q.Parameters.AddWithValue("$response",response);q.Parameters.AddWithValue("$now",clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText="UPDATE cn110_mail_replay_r126 SET state='committed',response=$response,committed_at=$now WHERE account_id=$a AND request_id=$r AND character_id=$c AND fingerprint=$f AND state='prepared'";
        int changed=q.ExecuteNonQuery();tx.Commit();return changed==1 || Committed(db,account,request,fingerprint);
    }

    public Cn110MailPrepareR126 Delete(long account,long character,Cn110MailReplayCommandR126 command)
    {
        string ids=string.Join(",",command.Ids);
        string fingerprint=Fingerprint(character,command.Verb,ids);
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();
        q.Transaction=tx;q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$r",command.Request);q.Parameters.AddWithValue("$f",fingerprint);
        q.CommandText="SELECT fingerprint,state,response FROM cn110_mail_replay_r126 WHERE account_id=$a AND request_id=$r";
        using(var replay=q.ExecuteReader())
        {
            if(replay.Read())
            {
                if(!string.Equals(replay.GetString(0),fingerprint,StringComparison.Ordinal))
                    return new(false,false,fingerprint,"请求号已用于其他邮件操作。");
                return new(true,replay.GetString(1)=="committed",fingerprint,replay.GetString(2));
            }
        }
        if(!OwnsCharacter(q)) return new(false,false,fingerprint,"当前角色已切换。");
        q.Parameters.AddWithValue("$id",0L);
        foreach(long id in command.Ids)
        {
            q.Parameters["$id"].Value=id;
            q.CommandText="UPDATE character_mail SET status=2 WHERE mail_id=$id AND character_id=$c AND status=0 AND deleted_at IS NULL";
            if(q.ExecuteNonQuery()!=1) return new(false,false,fingerprint,"仅可删除当前角色尚未领取的有效邮件。");
        }
        long now=clock.GetUtcNow().ToUnixTimeSeconds();string response=$"已删除邮件：{ids}。";
        q.Parameters.AddWithValue("$verb",command.Verb);q.Parameters.AddWithValue("$ids",ids);
        q.Parameters.AddWithValue("$response",response);q.Parameters.AddWithValue("$now",now);
        q.CommandText="INSERT INTO cn110_mail_replay_r126(account_id,request_id,character_id,verb,fingerprint,mail_ids,state,response,prepared_at,committed_at) VALUES($a,$r,$c,$verb,$f,$ids,'committed',$response,$now,$now)";
        q.ExecuteNonQuery();tx.Commit();return new(true,true,fingerprint,response);
    }

    private bool OwnsCharacter(SqliteCommand q)
    {
        q.CommandText="SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c";
        return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)==1;
    }
    private static string Fingerprint(long character,string verb,string ids)=>Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{character}|{verb}|{ids}")));
    private static bool Committed(SqliteConnection db,long account,long request,string fingerprint)
    {
        using var q=db.CreateCommand();q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$r",request);q.Parameters.AddWithValue("$f",fingerprint);
        q.CommandText="SELECT count(*) FROM cn110_mail_replay_r126 WHERE account_id=$a AND request_id=$r AND fingerprint=$f AND state='committed'";
        return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)==1;
    }
}
