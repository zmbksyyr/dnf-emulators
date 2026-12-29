#nullable enable
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110SocialCommandR125(string Verb, long Peer, long Request, string Text)
{
    public static Cn110SocialCommandR125? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#pal "u8) || title.Length > 96) return null;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string body;
        try { body=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)
            .GetString(title,5,title.Length-5); }
        catch (DecoderFallbackException) { return null; }
        string[] p=body.Split(' ',4,StringSplitOptions.RemoveEmptyEntries);
        if (p.Length < 3 || p[0] is not ("add" or "ok" or "del" or "block" or "unblock" or "note" or "group" or "msg") ||
            !long.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out long peer) || peer<=0 ||
            !long.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out long request) || request<=0) return null;
        bool text=p[0] is "note" or "group" or "msg";
        if (text != (p.Length==4) || text && (p[3].Length==0 || p[3].Length>(p[0]=="msg" ? 36 : 12)) ||
            text && Array.Exists(p[3].ToCharArray(),char.IsControl)) return null;
        return new(p[0],peer,request,text?p[3]:"");
    }
}

public sealed record Cn110SocialReplayResultR125(string Notice, string Fingerprint, bool Whisper,
    long TargetAccount, string Payload, bool Delivered);

public sealed class Cn110SocialReplayStoreR125(SqliteConnectionFactory factory, TimeProvider clock)
{
    public const string Ddl="""
CREATE TABLE IF NOT EXISTS cn110_social_receipt_r125(
 owner INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 request_id INTEGER NOT NULL CHECK(request_id>0),
 actor INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 fingerprint TEXT NOT NULL,
 verb TEXT NOT NULL,
 peer INTEGER NOT NULL REFERENCES account(account_id) ON DELETE RESTRICT,
 response TEXT NOT NULL,
 whisper_payload TEXT NOT NULL DEFAULT '',
 delivered INTEGER NOT NULL DEFAULT 0 CHECK(delivered IN (0,1)),
 delivery_owner TEXT NOT NULL DEFAULT '',
 delivery_until INTEGER NOT NULL DEFAULT 0,
 delivered_character INTEGER,
 committed_at INTEGER NOT NULL,
 delivered_at INTEGER,
 PRIMARY KEY(owner,request_id));
""";

    public static void EnsureTables(SqliteConnection db)
    {
        using var q=db.CreateCommand(); q.CommandText=Ddl; q.ExecuteNonQuery();
    }

    public Cn110SocialReplayResultR125 Execute(long owner,long actor,Cn110SocialCommandR125 command)
    {
        string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{actor}|{command.Verb}|{command.Peer}|{command.Text}")));
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$c",actor);
        q.Parameters.AddWithValue("$p",command.Peer); q.Parameters.AddWithValue("$r",command.Request);
        q.Parameters.AddWithValue("$fingerprint",fingerprint); q.Parameters.AddWithValue("$s",command.Text);
        object? One(string sql) { q.CommandText=sql; return q.ExecuteScalar(); }
        long Count(string sql)=>Convert.ToInt64(One(sql)??0,CultureInfo.InvariantCulture);
        int Write(string sql) { q.CommandText=sql; return q.ExecuteNonQuery(); }

        q.CommandText="SELECT fingerprint,response,whisper_payload,delivered,peer FROM cn110_social_receipt_r125 WHERE owner=$a AND request_id=$r";
        using (var replay=q.ExecuteReader())
        {
            if (replay.Read())
            {
                if (!string.Equals(replay.GetString(0),fingerprint,StringComparison.Ordinal))
                    return new("请求号已用于其他社交操作。",fingerprint,false,0,"",true);
                string replayPayload=replay.GetString(2);
                return new(replay.GetString(1),fingerprint,replayPayload.Length>0,replay.GetInt64(4),replayPayload,replay.GetInt64(3)!=0);
            }
        }

        if (One("SELECT name FROM character WHERE account_id=$a AND character_id=$c") is not string senderName)
            return new("当前角色已切换。",fingerprint,false,0,"",true);
        if (owner==command.Peer || Count("SELECT count(*) FROM account WHERE account_id=$p AND disabled=0")!=1)
            return new("好友号无效。",fingerprint,false,0,"",true);
        string mine=One("SELECT state FROM cn110_pal_peer WHERE owner=$a AND peer=$p") as string ?? "";
        string theirs=One("SELECT state FROM cn110_pal_peer WHERE owner=$p AND peer=$a") as string ?? "";
        string response; string payload="";
        switch (command.Verb)
        {
            case "block":
                Write(Cn110FriendsR27.RemoveBlockedCharacterPairs);
                Write("DELETE FROM cn110_pal_peer WHERE owner=$p AND peer=$a AND state<>'blocked'");
                Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'blocked') ON CONFLICT(owner,peer) DO UPDATE SET state='blocked',category=''");
                response="已加入黑名单。"; break;
            case "unblock":
                Write("DELETE FROM cn110_pal_peer WHERE owner=$a AND peer=$p AND state='blocked'");
                response="已移出自己的黑名单。"; break;
            case "add":
                if (mine=="blocked" || theirs=="blocked") return Failure("当前关系不允许此操作。");
                if (mine=="friend") return Failure("已经是好友。");
                if (theirs=="pending") return Failure("对方已申请，请用 ok 接受。");
                if (mine=="pending") return Failure("申请已在等待中。");
                if (Count("SELECT coalesce((SELECT accepts FROM cn110_pal_profile WHERE account_id=$p),1)")==0) return Failure("对方已关闭好友申请。");
                if (Count("SELECT count(*) FROM cn110_pal_peer WHERE state='pending' AND (owner=$a OR peer=$p)")>=200) return Failure("待处理申请过多。");
                Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'pending')"); response="好友申请已发送。"; break;
            case "ok":
                if (mine=="blocked" || theirs=="blocked") return Failure("当前关系不允许此操作。");
                if (theirs!="pending") return Failure("没有待接受的申请。");
                if (Write("UPDATE cn110_pal_peer SET state='friend' WHERE owner=$p AND peer=$a AND state='pending'")!=1)
                    return Failure("申请状态已变化。");
                Write("INSERT INTO cn110_pal_peer(owner,peer,state) VALUES($a,$p,'friend') ON CONFLICT(owner,peer) DO UPDATE SET state='friend'");
                response="已互为好友。"; break;
            case "del":
                Write("DELETE FROM cn110_pal_peer WHERE ((owner=$a AND peer=$p) OR (owner=$p AND peer=$a)) AND state<>'blocked'");
                response="好友或待处理申请已移除。"; break;
            case "note" when mine=="blocked" || mine=="friend" && theirs=="friend":
                Write("UPDATE cn110_pal_peer SET note=$s WHERE owner=$a AND peer=$p"); response="私人备注已保存。"; break;
            case "group" when mine=="friend" && theirs=="friend":
                Write("UPDATE cn110_pal_peer SET category=$s WHERE owner=$a AND peer=$p"); response="好友分组已保存。"; break;
            case "msg" when mine=="friend" && theirs=="friend":
                response="私信已提交。"; payload=$"好友 {senderName}（{owner}）：{command.Text}"; break;
            default: return Failure("仅可对符合当前关系的好友执行此操作。");
        }
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        q.Parameters.AddWithValue("$verb",command.Verb); q.Parameters.AddWithValue("$response",response);
        q.Parameters.AddWithValue("$payload",payload); q.Parameters.AddWithValue("$now",now);
        if (Write("""
            INSERT INTO cn110_social_receipt_r125(owner,request_id,actor,fingerprint,verb,peer,response,whisper_payload,delivered,committed_at)
            VALUES($a,$r,$c,$fingerprint,$verb,$p,$response,$payload,CASE WHEN length($payload)=0 THEN 1 ELSE 0 END,$now)
            """)!=1) throw new InvalidOperationException("Social receipt was not persisted");
        tx.Commit();
        return new(response,fingerprint,payload.Length>0,command.Peer,payload,payload.Length==0);

        Cn110SocialReplayResultR125 Failure(string text)=>new(text,fingerprint,false,0,"",true);
    }

    public int ClaimWhisper(long owner,long request,string fingerprint,string deliveryOwner)
    {
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        q.Transaction=tx; q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$r",request);
        q.Parameters.AddWithValue("$f",fingerprint); q.Parameters.AddWithValue("$owner",deliveryOwner);
        q.Parameters.AddWithValue("$now",now); q.Parameters.AddWithValue("$until",checked(now+30));
        q.CommandText="UPDATE cn110_social_receipt_r125 SET delivery_owner=$owner,delivery_until=$until WHERE owner=$a AND request_id=$r AND fingerprint=$f AND delivered=0 AND (delivery_owner='' OR delivery_until<$now OR delivery_owner=$owner)";
        if (q.ExecuteNonQuery()==1) { tx.Commit(); return 1; }
        q.CommandText="SELECT delivered FROM cn110_social_receipt_r125 WHERE owner=$a AND request_id=$r AND fingerprint=$f";
        object? state=q.ExecuteScalar(); tx.Commit();
        return state!=null && Convert.ToInt64(state,CultureInfo.InvariantCulture)==1 ? 0 : -1;
    }

    public void ReleaseWhisper(long owner,long request,string fingerprint,string deliveryOwner)
    {
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx; q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$r",request);
        q.Parameters.AddWithValue("$f",fingerprint); q.Parameters.AddWithValue("$owner",deliveryOwner);
        q.CommandText="UPDATE cn110_social_receipt_r125 SET delivery_owner='',delivery_until=0 WHERE owner=$a AND request_id=$r AND fingerprint=$f AND delivered=0 AND delivery_owner=$owner";
        q.ExecuteNonQuery(); tx.Commit();
    }

    public bool MarkDelivered(long owner,long request,string fingerprint,string deliveryOwner,long targetCharacter)
    {
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx; q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$r",request);
        q.Parameters.AddWithValue("$f",fingerprint); q.Parameters.AddWithValue("$c",targetCharacter);
        q.Parameters.AddWithValue("$owner",deliveryOwner);
        q.Parameters.AddWithValue("$now",clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText="UPDATE cn110_social_receipt_r125 SET delivered=1,delivery_owner='',delivery_until=0,delivered_character=$c,delivered_at=$now WHERE owner=$a AND request_id=$r AND fingerprint=$f AND delivered=0 AND delivery_owner=$owner AND length(whisper_payload)>0";
        int changed=q.ExecuteNonQuery(); tx.Commit(); return changed==1 || Delivered(db,owner,request,fingerprint);
    }

    public bool MutualFriends(long owner,long peer)
    {
        using var db=factory.Open(); using var q=db.CreateCommand();
        q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$p",peer);
        q.CommandText="SELECT count(*) FROM cn110_pal_peer x JOIN cn110_pal_peer y ON y.owner=x.peer AND y.peer=x.owner WHERE x.owner=$a AND x.peer=$p AND x.state='friend' AND y.state='friend'";
        return Convert.ToInt64(q.ExecuteScalar()??0,CultureInfo.InvariantCulture)==1;
    }

    public string CancelWhisper(long owner,long request,string fingerprint,string deliveryOwner,string reason)
    {
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx; q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$r",request);
        q.Parameters.AddWithValue("$f",fingerprint); q.Parameters.AddWithValue("$reason",reason);
        q.Parameters.AddWithValue("$owner",deliveryOwner);
        q.Parameters.AddWithValue("$now",clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText="UPDATE cn110_social_receipt_r125 SET response=$reason,whisper_payload='',delivered=1,delivery_owner='',delivery_until=0,delivered_at=$now WHERE owner=$a AND request_id=$r AND fingerprint=$f AND delivered=0 AND delivery_owner=$owner";
        q.ExecuteNonQuery(); tx.Commit(); return reason;
    }

    private static bool Delivered(SqliteConnection db,long owner,long request,string fingerprint)
    {
        using var q=db.CreateCommand(); q.Parameters.AddWithValue("$a",owner); q.Parameters.AddWithValue("$r",request);
        q.Parameters.AddWithValue("$f",fingerprint);
        q.CommandText="SELECT delivered FROM cn110_social_receipt_r125 WHERE owner=$a AND request_id=$r AND fingerprint=$f";
        return Convert.ToInt64(q.ExecuteScalar()??0,CultureInfo.InvariantCulture)==1;
    }
}
