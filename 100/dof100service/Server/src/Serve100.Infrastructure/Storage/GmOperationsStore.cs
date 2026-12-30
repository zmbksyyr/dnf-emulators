using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>一类角色收到的赠送邮件。</summary>
public sealed record GmGiftMail(bool Enabled,string Title,string Body,uint Gold,LocalGiftMailItem[] Items);
/// <summary>一次赠送活动。开始时间之后创建的算新角色，其余算老角色；账号级看账号最早的角色。</summary>
public sealed record GmGiftCampaign(long Id,string Name,bool Enabled,bool PerAccount,DateTimeOffset Starts,DateTimeOffset? Ends,
    GmGiftMail NewMail,GmGiftMail OldMail)
{
    public bool Active(DateTimeOffset now)=>Enabled&&now>=Starts&&(Ends is null||now<Ends);
}
public sealed record GmGiftClaim(long Campaign,string Scope,string Account,ushort Character,string CharacterName,bool New,string State,string Reason,
    DateTimeOffset Updated);
public sealed record GmClearMember(string Account,ushort Character,string Name);
public sealed record GmClearRecord(long Id,DateTimeOffset Cleared,string Account,ushort Character,string Name,uint Dungeon,string DungeonName,
    byte Difficulty,uint ElapsedMilliseconds,GmClearMember[] Members,bool Broadcast,bool Abandoned=false);
public sealed record GmClearRule(string Kind,string Value,string Label,bool White);
public sealed record GmClearSettings(bool Broadcast,bool DungeonWhitelist,bool PlayerWhitelist,GmClearRule[] Rules)
{
    public static GmClearSettings Default {get;}=new(true,false,false,[]);
    private bool Listed(string kind,string value,bool white)
        =>Rules.Any(rule=>rule.White==white&&rule.Kind==kind&&string.Equals(rule.Value,value,StringComparison.OrdinalIgnoreCase));
    private bool Player(GmClearMember member,bool white)
        =>Listed("character",member.Character.ToString(CultureInfo.InvariantCulture),white)||Listed("account",member.Account,white);
    /// <summary>可以播报出来的队员。副本或全部队员不允许播报时为空。</summary>
    public GmClearMember[] Announced(uint dungeon,IEnumerable<GmClearMember> members)
    {
        string id=dungeon.ToString(CultureInfo.InvariantCulture);
        if(!Broadcast||Listed("dungeon",id,false)||DungeonWhitelist&&!Listed("dungeon",id,true))return [];
        return members.Where(member=>!Player(member,false)&&(!PlayerWhitelist||Player(member,true))).ToArray();
    }
}
public sealed record GmClearQuery(string Text="",uint Dungeon=0,int Difficulty=-1,uint MaximumMilliseconds=0,
    DateTimeOffset? From=null,DateTimeOffset? To=null,string Sort="time",int Offset=0,int Limit=30,bool? Abandoned=null);

/// <summary>赠送、领取、通关和配置随玩家存档保存。装备拾取流水在同目录的独立库中追加。</summary>
public sealed partial class GmOperationsStore(string database)
{
    public const int MaximumDailyCharacterCreation=CharacterCreationLimitStore.Maximum;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private readonly object gate=new();
    private GmGiftCampaign[]? campaigns;
    private int? characterCreationLimit;
    private GmClearSettings? settings;
    private bool? assist;
    private bool prepared;

    // 原玩家库保留同名表，历史数据不搬迁。新库单独建表，避免首次拾取也要获取玩家库写锁。
    private const string PickupSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_pickup_events(id INTEGER PRIMARY KEY AUTOINCREMENT,at INTEGER NOT NULL,account TEXT NOT NULL,
          character_id INTEGER NOT NULL,character_name TEXT NOT NULL,dungeon INTEGER NOT NULL,dungeon_name TEXT NOT NULL,
          difficulty INTEGER NOT NULL,item INTEGER NOT NULL,item_name TEXT NOT NULL,rarity INTEGER NOT NULL,
          is_equipment INTEGER NOT NULL,broadcast INTEGER NOT NULL,linked INTEGER NOT NULL,text TEXT NOT NULL DEFAULT '');
        CREATE INDEX IF NOT EXISTS s9a1_pickup_events_at ON s9a1_pickup_events(at);
        """;

    private SqliteConnection Open()
    {
        SqliteWindowsLoader.Register();
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=SqliteWindowsLoader.DatabasePath(Path.GetFullPath(database)),
            Mode=SqliteOpenMode.ReadWrite,Pooling=false,DefaultTimeout=5}.ToString());
        db.Open();
        lock(gate)
        {
            if(prepared)return db;
            Execute(db,"""
                CREATE TABLE IF NOT EXISTS s9a1_gm_gift_campaigns(id INTEGER PRIMARY KEY AUTOINCREMENT,name TEXT NOT NULL,enabled INTEGER NOT NULL,
                  per_account INTEGER NOT NULL,starts INTEGER NOT NULL,ends INTEGER NULL,new_mail TEXT NOT NULL,old_mail TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_gm_gift_claims(campaign INTEGER NOT NULL,scope TEXT NOT NULL,account TEXT NOT NULL,
                  character_id INTEGER NOT NULL,character_name TEXT NOT NULL,is_new INTEGER NOT NULL,state TEXT NOT NULL,reason TEXT NOT NULL,
                  updated INTEGER NOT NULL,PRIMARY KEY(campaign,scope)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS s9a1_gm_cdks(id INTEGER PRIMARY KEY AUTOINCREMENT,code TEXT NOT NULL UNIQUE,
                  scope TEXT NOT NULL UNIQUE,item INTEGER NOT NULL,quantity INTEGER NOT NULL,label TEXT NOT NULL,created INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_clear_records(id INTEGER PRIMARY KEY AUTOINCREMENT,cleared INTEGER NOT NULL,account TEXT NOT NULL,
                  character_id INTEGER NOT NULL,name TEXT NOT NULL,dungeon INTEGER NOT NULL,dungeon_name TEXT NOT NULL,difficulty INTEGER NOT NULL,
                  elapsed_ms INTEGER NOT NULL,members TEXT NOT NULL,broadcast INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS s9a1_clear_records_time ON s9a1_clear_records(cleared);
                CREATE TABLE IF NOT EXISTS s9a1_clear_settings(id INTEGER PRIMARY KEY CHECK(id=1),value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_pickup_settings(id INTEGER PRIMARY KEY CHECK(id=1),value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_assist_settings(id INTEGER PRIMARY KEY CHECK(id=1),enabled INTEGER NOT NULL);
                """+PickupSchema);
            CharacterCreationLimitStore.EnsureSchema(db);
            using(var column=Command(db,"SELECT 1 FROM pragma_table_info('s9a1_clear_records') WHERE name='abandoned'"))
                if(column.ExecuteScalar() is null)Execute(db,"ALTER TABLE s9a1_clear_records ADD COLUMN abandoned INTEGER NOT NULL DEFAULT 0");
            prepared=true;
        }
        return db;
    }
    private static SqliteCommand Command(SqliteConnection db,string sql,params object?[] values)
    {
        var command=db.CreateCommand();command.CommandText=sql;
        for(int at=0;at<values.Length;at++)command.Parameters.AddWithValue("@p"+at,values[at]??DBNull.Value);
        return command;
    }
    private static int Execute(SqliteConnection db,string sql,params object?[] values)
    {using var command=Command(db,sql,values);return command.ExecuteNonQuery();}
    private static DateTimeOffset Time(long milliseconds)=>DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    public GmGiftCampaign[] Campaigns()
    {
        lock(gate)if(campaigns is {} known)return known;
        using var db=Open();using var command=Command(db,"SELECT id,name,enabled,per_account,starts,ends,new_mail,old_mail FROM s9a1_gm_gift_campaigns ORDER BY id DESC");
        using var reader=command.ExecuteReader();var rows=new List<GmGiftCampaign>();
        while(reader.Read())rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2)!=0,reader.GetInt64(3)!=0,Time(reader.GetInt64(4)),
            reader.IsDBNull(5)?null:Time(reader.GetInt64(5)),JsonSerializer.Deserialize<GmGiftMail>(reader.GetString(6),Json)!,
            JsonSerializer.Deserialize<GmGiftMail>(reader.GetString(7),Json)!));
        lock(gate)return campaigns=rows.ToArray();
    }
    public long SaveCampaign(GmGiftCampaign value)
    {
        using var db=Open();
        object?[] fields=[value.Name,value.Enabled?1:0,value.PerAccount?1:0,value.Starts.ToUnixTimeMilliseconds(),value.Ends?.ToUnixTimeMilliseconds(),
            JsonSerializer.Serialize(value.NewMail,Json),JsonSerializer.Serialize(value.OldMail,Json)];
        long id=value.Id;
        if(id==0)
        {
            using var insert=Command(db,"INSERT INTO s9a1_gm_gift_campaigns(name,enabled,per_account,starts,ends,new_mail,old_mail) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6) RETURNING id",fields);
            id=(long)insert.ExecuteScalar()!;
        }
        else if(Execute(db,"UPDATE s9a1_gm_gift_campaigns SET name=@p0,enabled=@p1,per_account=@p2,starts=@p3,ends=@p4,new_mail=@p5,old_mail=@p6 WHERE id=@p7",[..fields,id])==0)
            throw new InvalidDataException("活动不存在，请刷新。");
        lock(gate)campaigns=null;
        return id;
    }
    public void DeleteCampaign(long id)
    {
        if(id<=0)throw new InvalidDataException("无效的赠送活动。");
        using var db=Open();using var tx=db.BeginTransaction();
        foreach(string sql in new[]{"DELETE FROM s9a1_gm_gift_claims WHERE campaign=@p0","DELETE FROM s9a1_gm_gift_campaigns WHERE id=@p0"})
        {using var command=Command(db,sql,id);command.Transaction=tx;command.ExecuteNonQuery();}
        tx.Commit();
        lock(gate)campaigns=null;
    }
    /// <summary>GM「创号与上线赠送」里的每日创建角色数量上限：0 表示不限制。</summary>
    public int CharacterCreationDailyLimit()
    {
        lock(gate)if(characterCreationLimit is {} known)return known;
        using var db=Open();
        int value=CharacterCreationLimitStore.Read(db);
        lock(gate)characterCreationLimit=value;
        return value;
    }

    public void SaveCharacterCreationDailyLimit(int value)
    {
        value=Math.Clamp(value,0,CharacterCreationLimitStore.Maximum);
        using var db=Open();
        CharacterCreationLimitStore.Write(db,value);
        lock(gate)characterCreationLimit=value;
    }

    /// <summary>登记领取名额。已送达，或名额正由同账号另一个角色占用时返回 false。</summary>
    public bool ReserveClaim(GmGiftClaim claim)
    {
        using var db=Open();
        Execute(db,"""
            INSERT INTO s9a1_gm_gift_claims VALUES(@p0,@p1,@p2,@p3,@p4,@p5,'pending','',@p6)
            ON CONFLICT(campaign,scope) DO UPDATE SET character_id=excluded.character_id,character_name=excluded.character_name,
              is_new=excluded.is_new,state='pending',reason='',updated=excluded.updated WHERE state='failed'
            """,claim.Campaign,claim.Scope,claim.Account,claim.Character,claim.CharacterName,claim.New?1:0,claim.Updated.ToUnixTimeMilliseconds());
        using var read=Command(db,"SELECT 1 FROM s9a1_gm_gift_claims WHERE campaign=@p0 AND scope=@p1 AND character_id=@p2 AND state='pending'",
            claim.Campaign,claim.Scope,claim.Character);
        return read.ExecuteScalar() is not null;
    }
    public void FinishClaim(long campaign,string scope,bool delivered,string reason)
    {
        using var db=Open();
        Execute(db,"UPDATE s9a1_gm_gift_claims SET state=@p2,reason=@p3,updated=@p4 WHERE campaign=@p0 AND scope=@p1",
            campaign,scope,delivered?"delivered":"failed",reason,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }
    public (int Total,GmGiftClaim[] Items) Claims(long campaign,int offset,int limit)
    {
        using var db=Open();
        using var count=Command(db,"SELECT count(*) FROM s9a1_gm_gift_claims WHERE campaign=@p0",campaign);
        int total=Convert.ToInt32(count.ExecuteScalar(),CultureInfo.InvariantCulture);
        using var command=Command(db,"SELECT scope,account,character_id,character_name,is_new,state,reason,updated FROM s9a1_gm_gift_claims WHERE campaign=@p0 ORDER BY updated DESC LIMIT @p1 OFFSET @p2",campaign,limit,offset);
        using var reader=command.ExecuteReader();var rows=new List<GmGiftClaim>();
        while(reader.Read())rows.Add(new(campaign,reader.GetString(0),reader.GetString(1),checked((ushort)reader.GetInt64(2)),reader.GetString(3),
            reader.GetInt64(4)!=0,reader.GetString(5),reader.GetString(6),Time(reader.GetInt64(7))));
        return (total,rows.ToArray());
    }
    public Dictionary<long,int> ClaimCounts()
    {
        using var db=Open();using var command=Command(db,"SELECT campaign,count(*) FROM s9a1_gm_gift_claims WHERE state='delivered' GROUP BY campaign");
        using var reader=command.ExecuteReader();var result=new Dictionary<long,int>();
        while(reader.Read())result[reader.GetInt64(0)]=reader.GetInt32(1);
        return result;
    }

    public GmClearSettings ClearSettings()
    {
        lock(gate)if(settings is {} known)return known;
        using var db=Open();using var command=Command(db,"SELECT value FROM s9a1_clear_settings WHERE id=1");
        var value=command.ExecuteScalar() is string text?JsonSerializer.Deserialize<GmClearSettings>(text,Json)!:GmClearSettings.Default;
        lock(gate)return settings=value;
    }
    public void SaveClearSettings(GmClearSettings value)
    {
        using var db=Open();
        Execute(db,"INSERT INTO s9a1_clear_settings VALUES(1,@p0) ON CONFLICT(id) DO UPDATE SET value=excluded.value",JsonSerializer.Serialize(value,Json));
        lock(gate)settings=value;
    }
    /// <summary>内辅总开关，默认打开。</summary>
    public bool AssistEnabled()
    {
        lock(gate)if(assist is {} known)return known;
        using var db=Open();using var command=Command(db,"SELECT enabled FROM s9a1_assist_settings WHERE id=1");
        bool value=command.ExecuteScalar() is not 0L;
        // 读取期间可能刚好保存了新设置，以保存的为准。
        lock(gate)return assist??=value;
    }
    public void SaveAssistEnabled(bool value)
    {
        using var db=Open();
        Execute(db,"INSERT INTO s9a1_assist_settings VALUES(1,@p0) ON CONFLICT(id) DO UPDATE SET enabled=excluded.enabled",value?1:0);
        lock(gate)assist=value;
    }
    public void AddClear(GmClearRecord row)
    {
        using var db=Open();
        Execute(db,"INSERT INTO s9a1_clear_records(cleared,account,character_id,name,dungeon,dungeon_name,difficulty,elapsed_ms,members,broadcast,abandoned) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)",
            row.Cleared.ToUnixTimeMilliseconds(),row.Account,row.Character,row.Name,row.Dungeon,row.DungeonName,row.Difficulty,row.ElapsedMilliseconds,
            JsonSerializer.Serialize(row.Members,Json),row.Broadcast?1:0,row.Abandoned?1:0);
    }
    private static (string Where,object?[] Values) Filter(GmClearQuery query)
    {
        var parts=new List<string>();var values=new List<object?>();
        void Add(string sql,object value){parts.Add(sql.Replace("?","@p"+values.Count));values.Add(value);}
        // 队员以 JSON 保存，按名称、账号或副本名包含匹配即可。
        if(query.Text.Length!=0)Add("(instr(lower(name),?)>0 OR instr(lower(account),?)>0 OR instr(lower(dungeon_name),?)>0 OR EXISTS(SELECT 1 FROM json_each(members) WHERE instr(lower(json_extract(value,'$.name')),?)>0 OR instr(lower(json_extract(value,'$.account')),?)>0))",query.Text.ToLowerInvariant());
        if(query.Dungeon!=0)Add("dungeon=?",query.Dungeon);
        if(query.Difficulty>=0)Add("difficulty=?",query.Difficulty);
        if(query.MaximumMilliseconds!=0)Add("elapsed_ms<=?",query.MaximumMilliseconds);
        if(query.Abandoned is {} abandoned)Add("abandoned=?",abandoned?1:0);
        if(query.From is {} from)Add("cleared>=?",from.ToUnixTimeMilliseconds());
        if(query.To is {} to)Add("cleared<?",to.ToUnixTimeMilliseconds());
        return (parts.Count==0?"":" WHERE "+string.Join(" AND ",parts),values.ToArray());
    }
    public (int Total,GmClearRecord[] Items) Clears(GmClearQuery query)
    {
        using var db=Open();var (where,values)=Filter(query);
        using var count=Command(db,"SELECT count(*) FROM s9a1_clear_records"+where,values);
        int total=Convert.ToInt32(count.ExecuteScalar(),CultureInfo.InvariantCulture);
        string order=query.Sort=="fast"?"abandoned,elapsed_ms,id DESC":"id DESC";
        using var command=Command(db,"SELECT id,cleared,account,character_id,name,dungeon,dungeon_name,difficulty,elapsed_ms,members,broadcast,abandoned FROM s9a1_clear_records"
            +where+" ORDER BY "+order+" LIMIT @p"+values.Length+" OFFSET @p"+(values.Length+1),[..values,query.Limit,query.Offset]);
        using var reader=command.ExecuteReader();var rows=new List<GmClearRecord>();
        while(reader.Read())rows.Add(new(reader.GetInt64(0),Time(reader.GetInt64(1)),reader.GetString(2),checked((ushort)reader.GetInt64(3)),reader.GetString(4),
            checked((uint)reader.GetInt64(5)),reader.GetString(6),checked((byte)reader.GetInt64(7)),checked((uint)reader.GetInt64(8)),
            JsonSerializer.Deserialize<GmClearMember[]>(reader.GetString(9),Json)!,reader.GetInt64(10)!=0,reader.GetInt64(11)!=0));
        return (total,rows.ToArray());
    }
    public int DeleteClears(long[] ids)
    {
        using var db=Open();
        return Execute(db,"DELETE FROM s9a1_clear_records WHERE id IN (SELECT value FROM json_each(@p0))",JsonSerializer.Serialize(ids));
    }
    public int DeleteClears(GmClearQuery query)
    {using var db=Open();var (where,values)=Filter(query);return Execute(db,"DELETE FROM s9a1_clear_records"+where,values);}
}
