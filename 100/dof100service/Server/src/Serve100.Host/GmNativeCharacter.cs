using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

// 修改只使用传入的连接与事务。EditSaveAsync 负责选择在线会话或离线存档并提交。
internal static partial class GmNativeCharacter
{
    public static object? Handle(SqliteConnection db,SqliteTransaction tx,long cid,long uid,string route,JsonElement? body)
    {
        int query=route.IndexOf('?');
        string action=query<0?route:route[..query];
        var store=new Store(db,tx,cid,uid);
        if(body is not { } data)
            return action switch
            {
                "wedding"=>Wedding(store),
                "premiums"=>Premiums(store),
                "expertjob"=>Expert(store),
                "mercenary"=>Mercenary(store),
                "dungeon-difficulty"=>Difficulty(store,DungeonId(route)),
                _=>null
            };
        return action switch
        {
            "wedding"=>SetLove(store,data),
            "premium"=>Grant(store,data,false),
            "black-diamond"=>Grant(store,data,true),
            "expertjob"=>SetExpert(store,data),
            "unlock-special-slots"=>OpenSlots(store),
            "pvp-exp" or "pvp-rank"=>SetPvp(store,data,action=="pvp-rank"),
            "adventure-exp"=>AdventureExp(store,data),
            "dungeon-difficulty"=>Unlock(store,data),
            _=>null
        };
    }

    private static long Integer(JsonElement data,string key,long min,long max)
    {
        if(data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty(key,out var raw)
            ||raw.ValueKind!=JsonValueKind.Number||!raw.TryGetInt64(out long n)||n<min||n>max)
            throw new InvalidDataException($"{key} 应为 {min} 到 {max} 之间的整数。");
        return n;
    }

    private sealed class Store(SqliteConnection db,SqliteTransaction tx,long cid,long uid)
    {
        public long CharacterId=>cid;
        public long AccountId=>uid;
        public DateTimeOffset Now { get; }=DateTimeOffset.UtcNow;
        public string Stamp=>Now.UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
        private bool verified;
        private string? account;

        private SqliteCommand Command(string sql,params object[] args)
        {
            if(!verified)
            {
                using var guard=db.CreateCommand();
                guard.Transaction=tx;
                guard.CommandText="SELECT 1 FROM character WHERE id=$c AND account_id=$a";
                guard.Parameters.AddWithValue("$c",cid);
                guard.Parameters.AddWithValue("$a",uid);
                if(guard.ExecuteScalar() is null) throw new InvalidDataException("角色不存在或所属账号已变化。");
                verified=true;
            }
            var cmd=db.CreateCommand();
            cmd.Transaction=tx;
            cmd.CommandText=sql;
            if(sql.Contains("$c",StringComparison.Ordinal))cmd.Parameters.AddWithValue("$c",cid);
            if(sql.Contains("$a",StringComparison.Ordinal))cmd.Parameters.AddWithValue("$a",uid);
            if(sql.Contains("$owner",StringComparison.Ordinal))
                cmd.Parameters.AddWithValue("$owner",account??=GmWebService.AccountKey(db,tx,uid)
                    ??throw new InvalidDataException("未找到对应的游戏账号。"));
            for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$p"+i,args[i]);
            return cmd;
        }

        public T[] Rows<T>(string sql,Func<SqliteDataReader,T> read,params object[] args)
        {
            using var cmd=Command(sql,args);
            using var rows=cmd.ExecuteReader();
            var result=new List<T>();
            while(rows.Read())result.Add(read(rows));
            return result.ToArray();
        }

        public object? Scalar(string sql,params object[] args)
        {
            using var cmd=Command(sql,args);
            return cmd.ExecuteScalar();
        }

        public int Execute(string sql,params object[] args)
        {
            using var cmd=Command(sql,args);
            return cmd.ExecuteNonQuery();
        }

        public long Revision=>(long?)Scalar("SELECT revision FROM native_inventory WHERE character_id=$c")??0;
        public JsonObject Document(string domain,bool account=false)
        {
            string sql=account
                ?"SELECT payload FROM native_account_doc WHERE account_id=$a AND domain=$p0"
                :"SELECT payload FROM native_character_doc WHERE character_id=$c AND domain=$p0";
            if(Scalar(sql,domain) is not string text)return new();
            try
            {
                return JsonNode.Parse(text) as JsonObject??throw new InvalidDataException($"存档的 {domain} 数据类型异常。");
            }
            catch(JsonException e){throw new InvalidDataException($"存档的 {domain} 数据无法解析。",e);}
        }

        public void Save(string domain,JsonObject doc)
        {
            Execute("""
                INSERT INTO native_character_doc(character_id,domain,payload,updated_utc) VALUES($c,$p0,$p1,$p2)
                ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,domain,doc.ToJsonString(),Stamp);
        }
    }
}
