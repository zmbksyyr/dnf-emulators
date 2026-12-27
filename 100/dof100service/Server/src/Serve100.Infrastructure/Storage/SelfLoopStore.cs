using System.Collections.Immutable;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed record SelfLoopManager(long Uid,string Account);
public sealed record SelfLoopFreeze(long Uid,string Account,string Reason,string Exchange,DateTimeOffset Created);

/// <summary>自循环商店自己的库文件。不往玩家存档写任何东西，只读一次账号和角色的固定编号。</summary>
public sealed class SelfLoopStore(string database,string players) : ILocalSelfLoopStore
{
    private readonly object gate=new();
    private bool prepared;

    private static SqliteConnection Connect(string path,SqliteOpenMode mode)
    {
        SqliteWindowsLoader.Register();
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=SqliteWindowsLoader.DatabasePath(Path.GetFullPath(path)),
            Mode=mode,Pooling=false,DefaultTimeout=5}.ToString());
        try{db.Open();return db;}catch{db.Dispose();throw;}
    }
    private SqliteConnection Open()
    {
        var db=Connect(database,SqliteOpenMode.ReadWriteCreate);
        try
        {
            // 占编号必须先真正落盘，才能去动玩家存档。
            Execute(db,"PRAGMA synchronous=FULL");
            lock(gate)
            {
                if(prepared)return db;
                Execute(db,"""
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS settings(id INTEGER PRIMARY KEY CHECK(id=1),enabled INTEGER NOT NULL);
                    CREATE TABLE IF NOT EXISTS offers(id INTEGER PRIMARY KEY AUTOINCREMENT,version INTEGER NOT NULL,on_sale INTEGER NOT NULL,sort INTEGER NOT NULL,
                      cost_kind INTEGER NOT NULL,cost_item INTEGER NOT NULL,cost_name TEXT NOT NULL,cost_count INTEGER NOT NULL,
                      reward_kind INTEGER NOT NULL,reward_item INTEGER NOT NULL,reward_name TEXT NOT NULL,reward_count INTEGER NOT NULL,
                      limit_period INTEGER NOT NULL,limit_count INTEGER NOT NULL,tag INTEGER NOT NULL DEFAULT 0,jobs INTEGER NOT NULL DEFAULT 65535,
                      recipe INTEGER NOT NULL DEFAULT 0,extra TEXT NOT NULL DEFAULT '[]',chance INTEGER NOT NULL DEFAULT 10000);
                    CREATE TABLE IF NOT EXISTS tags(id INTEGER PRIMARY KEY AUTOINCREMENT,name TEXT NOT NULL UNIQUE,sort INTEGER NOT NULL);
                    CREATE TABLE IF NOT EXISTS exchanges(id TEXT PRIMARY KEY,uid INTEGER NOT NULL,cid INTEGER NOT NULL,account TEXT NOT NULL,character TEXT NOT NULL,
                      offer INTEGER NOT NULL,version INTEGER NOT NULL,times INTEGER NOT NULL,
                      cost_kind INTEGER NOT NULL,cost_item INTEGER NOT NULL,cost_name TEXT NOT NULL,cost_count INTEGER NOT NULL,
                      reward_kind INTEGER NOT NULL,reward_item INTEGER NOT NULL,reward_name TEXT NOT NULL,reward_count INTEGER NOT NULL,
                      state INTEGER NOT NULL,reason TEXT NOT NULL,created INTEGER NOT NULL,extra TEXT NOT NULL DEFAULT '[]');
                    CREATE INDEX IF NOT EXISTS exchanges_limit ON exchanges(uid,offer,created);
                    CREATE INDEX IF NOT EXISTS exchanges_time ON exchanges(created);
                    CREATE TABLE IF NOT EXISTS managers(uid INTEGER PRIMARY KEY,account TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS freezes(uid INTEGER PRIMARY KEY,account TEXT NOT NULL,reason TEXT NOT NULL,exchange TEXT NOT NULL,created INTEGER NOT NULL);
                    """);
                // 早先建的库没有这两列。
                if(Scalar(db,"SELECT count(*) FROM pragma_table_info('offers') WHERE name='tag'")==0)
                    Execute(db,"ALTER TABLE offers ADD COLUMN tag INTEGER NOT NULL DEFAULT 0;ALTER TABLE offers ADD COLUMN jobs INTEGER NOT NULL DEFAULT 65535");
                // 早先建的库没有配方。只有一种装备的回收规则就是单材料配方。
                if(Scalar(db,"SELECT count(*) FROM pragma_table_info('offers') WHERE name='recipe'")==0)
                    Execute(db,"ALTER TABLE offers ADD COLUMN recipe INTEGER NOT NULL DEFAULT 0;ALTER TABLE offers ADD COLUMN extra TEXT NOT NULL DEFAULT '[]';ALTER TABLE offers ADD COLUMN chance INTEGER NOT NULL DEFAULT 10000;UPDATE offers SET recipe=1 WHERE cost_kind=3");
                if(Scalar(db,"SELECT count(*) FROM pragma_table_info('exchanges') WHERE name='extra'")==0)
                    Execute(db,"ALTER TABLE exchanges ADD COLUMN extra TEXT NOT NULL DEFAULT '[]'");
                prepared=true;
            }
            return db;
        }
        catch{db.Dispose();throw;}
    }
    private static SqliteCommand Command(SqliteConnection db,string sql,params object?[] values)
    {
        var command=db.CreateCommand();command.CommandText=sql;
        for(int at=0;at<values.Length;at++)command.Parameters.AddWithValue("@p"+at,values[at]??DBNull.Value);
        return command;
    }
    private static int Execute(SqliteConnection db,string sql,params object?[] values)
    {using var command=Command(db,sql,values);return command.ExecuteNonQuery();}
    private static long Scalar(SqliteConnection db,string sql,params object?[] values)
    {using var command=Command(db,sql,values);return Convert.ToInt64(command.ExecuteScalar()??0L,CultureInfo.InvariantCulture);}
    private static T[] Read<T>(SqliteConnection db,Func<SqliteDataReader,T> row,string sql,params object?[] values)
    {
        using var command=Command(db,sql,values);using var reader=command.ExecuteReader();var rows=new List<T>();
        while(reader.Read())rows.Add(row(reader));
        return rows.ToArray();
    }
    private static LocalSelfLoopLine Line(SqliteDataReader r,int at)
        =>new((LocalSelfLoopKind)r.GetInt64(at),checked((uint)r.GetInt64(at+1)),r.GetString(at+2),checked((uint)r.GetInt64(at+3)));
    // 中文照原样存，流水才能按材料名搜索。
    private static readonly JsonSerializerOptions Plain=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private static string Pack(ImmutableArray<LocalSelfLoopLine> lines)=>JsonSerializer.Serialize(lines,Plain);
    private static ImmutableArray<LocalSelfLoopLine> Lines(string text)=>JsonSerializer.Deserialize<ImmutableArray<LocalSelfLoopLine>>(text);
    private static object?[] Fields(LocalSelfLoopLine line)=>[(int)line.Kind,(long)line.Item,line.Name,(long)line.Count];
    private static DateTimeOffset Time(long value)=>DateTimeOffset.FromUnixTimeMilliseconds(value);

    private const string OfferColumns="id,version,on_sale,sort,cost_kind,cost_item,cost_name,cost_count,reward_kind,reward_item,reward_name,reward_count,limit_period,limit_count,tag,jobs,recipe,extra,chance";
    private static LocalSelfLoopOffer Offer(SqliteDataReader r)=>new(r.GetInt64(0),checked((uint)r.GetInt64(1)),r.GetInt64(2)!=0,checked((int)r.GetInt64(3)),
        Line(r,4),Line(r,8),(LocalSelfLoopLimit)r.GetInt64(12),checked((uint)r.GetInt64(13))){Tag=r.GetInt64(14),Jobs=checked((ushort)r.GetInt64(15)),
            Recipe=r.GetInt64(16)!=0,Extra=Lines(r.GetString(17)),Chance=checked((uint)r.GetInt64(18))};
    private const string ExchangeColumns="id,uid,cid,account,character,offer,version,times,cost_kind,cost_item,cost_name,cost_count,reward_kind,reward_item,reward_name,reward_count,state,reason,created,extra";
    private static LocalSelfLoopExchange Exchange(SqliteDataReader r)=>new(Guid.ParseExact(r.GetString(0),"N"),r.GetInt64(1),r.GetInt64(2),r.GetString(3),r.GetString(4),
        r.GetInt64(5),checked((uint)r.GetInt64(6)),checked((uint)r.GetInt64(7)),Line(r,8),Line(r,12),(LocalSelfLoopState)r.GetInt64(16),r.GetString(17),Time(r.GetInt64(18))){Extra=Lines(r.GetString(19))};

    // ── 兑换 ──
    public (long Uid,long Cid)? Identity(string account,ushort character)
    {
        if(!Path.GetFileName(players).Equals("players.sqlite3",StringComparison.OrdinalIgnoreCase))return null;
        using var db=Connect(players,SqliteOpenMode.ReadOnly);
        return Read(db,r=>((long,long)?)(r.GetInt64(0),r.GetInt64(1)),"""
            SELECT a.native_id,c.id FROM s9a1_accounts a JOIN character c ON c.account_id=a.native_id
            JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id
            WHERE a.local_key=@p0 AND a.foreign_only=0 AND r.local_id=@p1
            """,account,(long)character).SingleOrDefault();
    }
    public LocalSelfLoopExchange? Find(Guid id)
    {using var db=Open();return Read(db,Exchange,$"SELECT {ExchangeColumns} FROM exchanges WHERE id=@p0",id.ToString("N")).SingleOrDefault();}
    public LocalSelfLoopOffer Check(long uid,LocalSelfLoopCommand command)
    {using var db=Open();return Check(db,uid,command.Offer,command.Version,command.Times,DateTimeOffset.UtcNow);}
    private static LocalSelfLoopOffer Check(SqliteConnection db,long uid,long id,uint version,uint times,DateTimeOffset now)
    {
        if(!Enabled(db))throw new LocalSelfLoopRejectedException("自循环商店没有开放。");
        if(Scalar(db,"SELECT count(*) FROM freezes WHERE uid=@p0",uid)!=0)throw new LocalSelfLoopRejectedException("兑换已暂停，请联系 GM。");
        var offer=Read(db,Offer,$"SELECT {OfferColumns} FROM offers WHERE id=@p0",id).SingleOrDefault();
        if(offer is not {OnSale:true})throw new LocalSelfLoopRejectedException("这件商品已经下架。");
        if(offer.Version!=version)throw new LocalSelfLoopRejectedException("商品刚刚改过，请重新打开商店。");
        if(offer.Limit!=LocalSelfLoopLimit.None)
        {
            long left=Math.Max(0,offer.LimitCount-Used(db,uid,offer,now));
            if(times>left)throw new LocalSelfLoopRejectedException(left==0?"已经达到限购次数。":$"超出限购，还能兑换 {left} 次。");
        }
        return offer;
    }
    // 待核对的也占次数：结果不明时宁可少换。
    private static long Used(SqliteConnection db,long uid,LocalSelfLoopOffer offer,DateTimeOffset now)
    {
        long start=offer.Limit switch
        {
            LocalSelfLoopLimit.Daily=>LocalCashPurchaseLimits.DayStart(now),LocalSelfLoopLimit.Weekly=>LocalCashPurchaseLimits.WeekStart(now),
            LocalSelfLoopLimit.Monthly=>LocalCashPurchaseLimits.MonthStart(now),_=>0
        };
        return Scalar(db,"SELECT COALESCE(sum(times),0) FROM exchanges WHERE uid=@p0 AND offer=@p1 AND created>=@p2 AND state<>@p3",
            uid,offer.Id,start*1000,(int)LocalSelfLoopState.Failed);
    }
    public void Reserve(LocalSelfLoopExchange x)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        var offer=Check(db,x.Uid,x.Offer,x.Version,x.Times,x.Created);
        var full=LocalSelfLoopRules.Total(offer.Reward,x.Times);
        if(!offer.Costs.Select(row=>LocalSelfLoopRules.Total(row,x.Times)).SequenceEqual(x.Costs)
            ||(offer.Chance==LocalSelfLoopRules.Certain?x.Reward!=full:x.Reward with {Count=full.Count}!=full||x.Reward.Count>full.Count||x.Reward.Count%offer.Reward.Count!=0))
            throw new LocalSelfLoopRejectedException("商品刚刚改过，请重新打开商店。");
        // 编号是主键，同一编号第二次写入直接失败，不会覆盖。
        if(Scalar(db,"SELECT count(*) FROM exchanges WHERE id=@p0",x.Id.ToString("N"))!=0)throw new LocalSelfLoopRejectedException("兑换编号重复，请重新打开商店。");
        Execute(db,$"INSERT INTO exchanges({ExchangeColumns}) VALUES({string.Join(',',Enumerable.Range(0,20).Select(n=>"@p"+n))})",
            [x.Id.ToString("N"),x.Uid,x.Cid,x.Account,x.Character,x.Offer,(long)x.Version,(long)x.Times,..Fields(x.Cost),..Fields(x.Reward),
                (int)LocalSelfLoopState.Pending,"",x.Created.ToUnixTimeMilliseconds(),Pack(x.Extra)]);
        tx.Commit();
    }
    public void Finish(Guid id)=>Settle(id,LocalSelfLoopState.Done,"");
    public void Fail(Guid id,string reason)=>Settle(id,LocalSelfLoopState.Failed,reason);
    private void Settle(Guid id,LocalSelfLoopState state,string reason)
    {
        using var db=Open();
        Execute(db,"UPDATE exchanges SET state=@p1,reason=@p2 WHERE id=@p0 AND state=@p3",id.ToString("N"),(int)state,reason,(int)LocalSelfLoopState.Pending);
    }
    /// <summary>GM 核对完一笔结果不明的兑换。只能标记一次；刚发生的不能标，免得还在写入就被补发。</summary>
    public bool Handle(Guid id)
    {
        using var db=Open();
        return Execute(db,"UPDATE exchanges SET state=@p1,reason=@p2 WHERE id=@p0 AND state=@p3 AND created<@p4",id.ToString("N"),(int)LocalSelfLoopState.Handled,
            "GM 已核对处理。",(int)LocalSelfLoopState.Pending,DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds())!=0;
    }
    public void Freeze(long uid,Guid exchange,string reason)
    {
        using var db=Open();
        Execute(db,"INSERT INTO freezes(uid,account,reason,exchange,created) VALUES(@p0,@p1,@p2,@p3,@p4) ON CONFLICT(uid) DO NOTHING",
            uid,AccountName(uid),reason,exchange.ToString("N"),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    // ── GM ──
    public LocalSelfLoopLine? Reward(long id)
    {using var db=Open();return Read(db,Offer,$"SELECT {OfferColumns} FROM offers WHERE id=@p0",id).SingleOrDefault()?.Reward;}
    private static bool Enabled(SqliteConnection db)=>Scalar(db,"SELECT COALESCE((SELECT enabled FROM settings WHERE id=1),1)")!=0;
    public bool Enabled(){using var db=Open();return Enabled(db);}
    public void SaveEnabled(bool value)
    {using var db=Open();Execute(db,"INSERT INTO settings VALUES(1,@p0) ON CONFLICT(id) DO UPDATE SET enabled=excluded.enabled",value?1:0);}
    public LocalSelfLoopOffer[] Offers(){using var db=Open();return Read(db,Offer,$"SELECT {OfferColumns} FROM offers ORDER BY sort,id");}
    public long SaveOffer(LocalSelfLoopOffer value)
    {
        using var db=Open();
        object?[] fields=[value.OnSale?1:0,value.Sort,..Fields(value.Cost),..Fields(value.Reward),(int)value.Limit,(long)value.LimitCount,value.Tag,(long)value.Jobs,
            value.Recipe||value.Cost.Kind==LocalSelfLoopKind.Gear?1:0,Pack(value.Extra),(long)value.Chance];
        string[] names=OfferColumns.Split(',')[2..];
        if(value.Id==0)
            return Scalar(db,$"INSERT INTO offers(version,{string.Join(',',names)}) VALUES(1,{string.Join(',',names.Select((_,n)=>"@p"+n))}) RETURNING id",fields);
        if(Execute(db,$"UPDATE offers SET version=version+1,{string.Join(',',names.Select((name,n)=>$"{name}=@p{n}"))} WHERE id=@p{names.Length} AND version=@p{names.Length+1}",
            [..fields,value.Id,(long)value.Version])==0)throw new InvalidDataException("商品已在别处改过或删除，请刷新后再改。");
        return value.Id;
    }
    /// <summary>按给定顺序重新排。不动版本，玩家手里的货架照样能用。</summary>
    public void SaveOrder(IReadOnlyList<long> ids)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        for(int at=0;at<ids.Count;at++)Execute(db,"UPDATE offers SET sort=@p1 WHERE id=@p0",ids[at],at);
        tx.Commit();
    }
    // ── 标签 ──
    // 游戏窗口的标签条只有这么宽，再多就画到窗口外面。
    public const int MaximumTags=6,MaximumTagName=4,MaximumTagText=14;
    private static LocalSelfLoopTag[] Tags(SqliteConnection db)=>Read(db,r=>new LocalSelfLoopTag(r.GetInt64(0),r.GetString(1)),"SELECT id,name FROM tags ORDER BY sort,id");
    public LocalSelfLoopTag[] Tags(){using var db=Open();return Tags(db);}
    /// <summary>编号为 0 就新建，否则改名。</summary>
    public long SaveTag(long id,string name)
    {
        name=name.Trim();
        if(name.Length is 0 or >MaximumTagName)throw new InvalidDataException($"标签名要 1–{MaximumTagName} 个字。");
        using var db=Open();using var tx=db.BeginTransaction();var others=Tags(db).Where(row=>row.Id!=id).ToArray();
        if(others.Any(row=>row.Name==name)||name=="商店")throw new InvalidDataException($"已经有“{name}”标签了。");
        if(others.Length>=MaximumTags||others.Sum(row=>row.Name.Length)+name.Length>MaximumTagText)
            throw new InvalidDataException($"游戏窗口放不下了：标签最多 {MaximumTags} 个，名字加起来最多 {MaximumTagText} 个字。");
        if(id==0)id=Scalar(db,"INSERT INTO tags(name,sort) VALUES(@p0,(SELECT COALESCE(max(sort),-1)+1 FROM tags)) RETURNING id",name);
        else if(Execute(db,"UPDATE tags SET name=@p1 WHERE id=@p0",id,name)==0)throw new InvalidDataException("这个标签已经删除，请刷新。");
        tx.Commit();return id;
    }
    /// <summary>只删标签，里面的商品变成没有分类。</summary>
    public void DeleteTag(long id)
    {using var db=Open();using var tx=db.BeginTransaction();Execute(db,"UPDATE offers SET tag=0 WHERE tag=@p0",id);Execute(db,"DELETE FROM tags WHERE id=@p0",id);tx.Commit();}
    public void SaveTagOrder(IReadOnlyList<long> ids)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        for(int at=0;at<ids.Count;at++)Execute(db,"UPDATE tags SET sort=@p1 WHERE id=@p0",ids[at],at);
        tx.Commit();
    }
    /// <summary>换标签不影响价格，所以不动版本，玩家手里的货架照样能买。</summary>
    public void MoveOffer(long id,long tag)
    {
        using var db=Open();
        if(Execute(db,"UPDATE offers SET tag=@p1 WHERE id=@p0 AND (@p1=0 OR EXISTS(SELECT 1 FROM tags WHERE id=@p1))",id,tag)==0)throw new InvalidDataException("商品或标签已经删除，请刷新。");
    }
    /// <summary>可以在游戏里上架、下架的账号，同样只认 UID。</summary>
    public SelfLoopManager[] Managers(){using var db=Open();return Read(db,r=>new SelfLoopManager(r.GetInt64(0),r.GetString(1)),"SELECT uid,account FROM managers ORDER BY account");}
    public bool IsManager(long uid){using var db=Open();return Scalar(db,"SELECT count(*) FROM managers WHERE uid=@p0",uid)!=0;}
    public void AddManager(string account)
    {
        long uid;
        using(var source=Connect(players,SqliteOpenMode.ReadOnly))uid=Scalar(source,"SELECT native_id FROM s9a1_accounts WHERE local_key=@p0 AND foreign_only=0",account);
        if(uid==0)throw new InvalidDataException($"没有找到账号“{account}”，要先登录过一次游戏。");
        using var db=Open();Execute(db,"INSERT INTO managers VALUES(@p0,@p1) ON CONFLICT(uid) DO UPDATE SET account=excluded.account",uid,account);
    }
    public void RemoveManager(long uid){using var db=Open();Execute(db,"DELETE FROM managers WHERE uid=@p0",uid);}
    public void DeleteOffer(long id){using var db=Open();Execute(db,"DELETE FROM offers WHERE id=@p0",id);}
    /// <param name="state">为空表示全部。</param>
    public (int Total,LocalSelfLoopExchange[] Items) Exchanges(string text,LocalSelfLoopState? state,int offset,int limit)
    {
        using var db=Open();
        const string where="""
            FROM exchanges WHERE (@p0='' OR CAST(uid AS TEXT)=@p0 OR instr(lower(account),@p0)>0 OR instr(lower(character),@p0)>0
              OR instr(cost_name,@p0)>0 OR instr(extra,@p0)>0 OR instr(reward_name,@p0)>0 OR instr(id,@p0)=1) AND (@p1 IS NULL OR state=@p1)
            """;
        object? value=state is {} known?(int)known:null;text=text.Trim().ToLowerInvariant();
        return ((int)Scalar(db,"SELECT count(*) "+where,text,value),
            Read(db,Exchange,$"SELECT {ExchangeColumns} {where} ORDER BY created DESC,id LIMIT @p2 OFFSET @p3",text,value,limit,offset));
    }
    public SelfLoopFreeze[] Freezes()
    {
        using var db=Open();
        return Read(db,r=>new SelfLoopFreeze(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),Time(r.GetInt64(4))),
            "SELECT uid,account,reason,exchange,created FROM freezes ORDER BY created DESC");
    }
    public bool Unfreeze(long uid){using var db=Open();return Execute(db,"DELETE FROM freezes WHERE uid=@p0",uid)!=0;}
    private string AccountName(long uid)
    {
        try{using var db=Connect(players,SqliteOpenMode.ReadOnly);return Read(db,r=>r.GetString(0),"SELECT local_key FROM s9a1_accounts WHERE native_id=@p0",uid).SingleOrDefault()??"";}
        catch(SqliteException){return "";}
    }
}
