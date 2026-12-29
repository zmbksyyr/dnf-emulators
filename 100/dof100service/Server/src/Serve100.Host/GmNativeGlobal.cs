using System.Collections.Specialized;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// EditSaveAsync owns the transaction and publication of account changes.
internal static partial class GmNativeGlobal
{
    private const string Stored="仅更新原生存档，本服尚未接入对应玩法，未向游戏内推送。";
    private const string Preview="仅展示原生存档中的设置，不代表本服游戏内已生效。";
    private static readonly TimeSpan China=TimeSpan.FromHours(8);

    public static object? Handle(SqliteConnection db,SqliteTransaction tx,long uid,string route,
        JsonElement? body,NameValueCollection query,LocalWisdomEquipmentCatalog? equipment,Action<JsonObject>? rebaseOnlineTime=null)
    {
        var store=new Store(db,tx);
        try
        {
            return route switch
            {
                "drop-rates"=>DropRates(store,body,equipment),
                "event-center" when body==null=>Events(store,query,null,route),
                "event-center/activities" or "event-center/activities/reset" or "event-center/pc-room"
                    or "event-center/pc-room/reset" when body!=null=>Events(store,query,body,route,rebaseOnlineTime),
                "guild-hall"=>Guild(store,query,body,false),
                "guild-hall/finish-upgrade" when body!=null=>Guild(store,query,body,true),
                "accounts/adventure" when body==null=>Adventure(store,uid),
                "accounts/weekly-bindings"=>Weekly(db,tx,store,uid,body,false),
                "accounts/weekly-recommendations" when body==null=>Weekly(db,tx,store,uid,null,true),
                _=>null
            };
        }
        catch(JsonException ex){throw new InvalidDataException("原生存档 JSON 格式不受支持，未保存。",ex);}
        catch(OverflowException ex){throw new InvalidDataException("数值或版本超出可用范围，未保存。",ex);}
    }

    private sealed class Store(SqliteConnection db,SqliteTransaction tx)
    {
        public readonly long Now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private SqliteCommand Command(string sql,object?[] args)
        {
            var cmd=db.CreateCommand();
            cmd.Transaction=tx;
            cmd.CommandText=sql;
            for(int n=0;n<args.Length;n++)cmd.Parameters.AddWithValue($"@p{n}",args[n]??DBNull.Value);
            return cmd;
        }

        public List<T> Read<T>(string sql,Func<SqliteDataReader,T> project,params object?[] args)
        {
            using var cmd=Command(sql,args);
            using var reader=cmd.ExecuteReader();
            List<T> rows=[];
            while(reader.Read())rows.Add(project(reader));
            return rows;
        }

        public object? Value(string sql,params object?[] args)
        {
            using var cmd=Command(sql,args);
            return cmd.ExecuteScalar();
        }

        public int Write(string sql,params object?[] args)
        {
            using var cmd=Command(sql,args);
            return cmd.ExecuteNonQuery();
        }

        public void Account(long id)
        {
            if(id<1||Value("SELECT 1 FROM account WHERE id=@p0",id)==null)
                throw new InvalidDataException("没有找到该原生账号。");
        }

        public JsonObject? Doc(long id,string domain)
            =>Value("SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",id,domain) is string json
                ?Document(json):null;

        public void Save(long id,string domain,JsonObject document)
            =>Write("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,id,domain,document.ToJsonString(),DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture));
    }

    private static JsonObject Document(string json)
        =>JsonNode.Parse(json) as JsonObject??throw new InvalidDataException("无法识别原生存档文档。");

    private static T Field<T>(JsonObject? doc,string key,T fallback)
    {
        if(doc?[key] is not {} node)return fallback;
        return node is JsonValue value&&value.TryGetValue<T>(out var result)?result:
            throw new InvalidDataException($"无法识别原生存档字段 {key}。");
    }

    private static JsonElement? Optional(JsonElement body,string key)
        =>body.ValueKind==JsonValueKind.Object&&body.TryGetProperty(key,out var value)&&value.ValueKind!=JsonValueKind.Null
            ?value:null;
    private static string Text(JsonElement body,string key)
        =>Optional(body,key) is {ValueKind:JsonValueKind.String} value?value.GetString()!:
            throw new InvalidDataException($"需要文本字段 {key}。");
    private static bool Flag(JsonElement body,string key)
        =>Optional(body,key) is {ValueKind:JsonValueKind.True or JsonValueKind.False} value?value.GetBoolean():
            throw new InvalidDataException($"需要开关字段 {key}。");
    private static long Number(JsonElement body,string key,long min=1,long max=long.MaxValue)
    {
        var raw=Optional(body,key);
        if(raw is {ValueKind:JsonValueKind.Number} value&&value.TryGetInt64(out long n)&&n>=min&&n<=max)return n;
        if(key is "accountId" or "characterId" && raw is {ValueKind:JsonValueKind.String} text&&
            long.TryParse(text.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&id>=min&&id<=max)return id;
        throw new InvalidDataException($"字段 {key} 须为 {min} 至 {max} 的整数。");
    }
    private static long? QueryId(NameValueCollection query,string name)
        =>query[name] is not {} input?null:
            long.TryParse(input,NumberStyles.None,CultureInfo.InvariantCulture,out long id)&&id>0?id:
            throw new InvalidDataException($"无效的 {name}。");
    private static string Revision(object data)
        =>Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
    private static void Verify(JsonElement body,string revision)
    {
        if(Optional(body,"revision") is not {ValueKind:JsonValueKind.String} input||input.GetString()!=revision)
            throw new InvalidDataException("gm_revision_changed");
    }

    private sealed record Policy(long Equipment=100,long World=100,long Epic=100,long Mythic=100,long Fatigue=1,
        bool Free=false,bool Unlimited=false);

    private static object DropRates(Store db,JsonElement? body,LocalWisdomEquipmentCatalog? equipment)
    {
        Policy Read()=>db.Read("""
            SELECT equipment_drop_percent,world_drop_percent,wisdom_epic_drop_percent,wisdom_mythic_drop_percent,
                fatigue_multiplier,free_entry_materials,ignore_entry_limits FROM native_play_policy WHERE id=1
            """,r=>new Policy(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),
                r.GetInt64(4),r.GetBoolean(5),r.GetBoolean(6))).SingleOrDefault()??new();
        var p=Read();
        if(body is {} request)
        {
            Verify(request,Revision(p));
            var next=new Policy(Number(request,"equipmentDropPercent",0,10000),Number(request,"worldDropPercent",0,10000),
                Number(request,"wisdomEpicDropPercent",0,10000),Number(request,"wisdomMythicDropPercent",0,10000),
                Number(request,"fatigueMultiplier",0,10),Flag(request,"freeEntryMaterials"),Flag(request,"ignoreEntryLimits"));
            db.Write("""
                INSERT INTO native_play_policy(id,equipment_drop_percent,world_drop_percent,wisdom_epic_drop_percent,
                    wisdom_mythic_drop_percent,fatigue_multiplier,free_entry_materials,ignore_entry_limits)
                VALUES(1,@p0,@p1,@p2,@p3,@p4,@p5,@p6)
                ON CONFLICT(id) DO UPDATE SET equipment_drop_percent=excluded.equipment_drop_percent,
                    world_drop_percent=excluded.world_drop_percent,wisdom_epic_drop_percent=excluded.wisdom_epic_drop_percent,
                    wisdom_mythic_drop_percent=excluded.wisdom_mythic_drop_percent,fatigue_multiplier=excluded.fatigue_multiplier,
                    free_entry_materials=excluded.free_entry_materials,ignore_entry_limits=excluded.ignore_entry_limits
                """,next.Equipment,next.World,next.Epic,next.Mythic,next.Fatigue,next.Free,next.Unlimited);
            p=Read();
            if(p!=next)throw new InvalidDataException("掉落配置回读不符。");
        }
        return new {revision=Revision(p),equipmentDropPercent=p.Equipment,worldDropPercent=p.World,
            wisdomEpicDropPercent=p.Epic,wisdomMythicDropPercent=p.Mythic,fatigueMultiplier=p.Fatigue,
            wisdomBase=equipment?.WisdomBase,watcherBase=equipment?.WatcherBase,
            freeEntryMaterials=p.Free,ignoreEntryLimits=p.Unlimited,native=p==new Policy(),fatigueLimit=156,
            maximumDropPercent=10000,maximumFatigueMultiplier=10,gameplayApplied=true,message=body==null?"":"倍率设置已保存并生效。掉率从下一次开局起按新值计算，已经开始的副本不变。"};
    }
}
