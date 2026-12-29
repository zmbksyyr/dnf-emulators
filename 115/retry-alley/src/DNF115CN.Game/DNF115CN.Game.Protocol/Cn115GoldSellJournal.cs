using System;
using System.Collections.Generic;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol;

public sealed record Cn115GoldSell(string Key,string Id,long Account,long Character,long Gold,long Price,long Created,long Expires,int Stage,long? OrderId,int Reject);

public sealed partial class Cn115AuctionStore
{
    private const string GoldSellTable="""
      CREATE TABLE IF NOT EXISTS gold_sell_journal(
        operation_key TEXT PRIMARY KEY,operation_id TEXT NOT NULL UNIQUE,
        seller_account INTEGER NOT NULL,seller_character INTEGER NOT NULL,
        gold INTEGER NOT NULL CHECK(gold BETWEEN 1 AND 4294967295),price INTEGER NOT NULL CHECK(price BETWEEN 1 AND 2147483647),
        created_at INTEGER NOT NULL,expires_at INTEGER NOT NULL,stage INTEGER NOT NULL CHECK(stage IN (-1,0,1)),
        order_id INTEGER UNIQUE,reject INTEGER NOT NULL DEFAULT 0,
        CHECK((stage=1 AND order_id IS NOT NULL) OR (stage<>1 AND order_id IS NULL)));
      CREATE INDEX IF NOT EXISTS gold_sell_pending ON gold_sell_journal(stage,created_at,operation_key);
      CREATE INDEX IF NOT EXISTS gold_sell_seller ON gold_sell_journal(seller_character,stage);
      """;
    private const string SellColumns="operation_key,operation_id,seller_account,seller_character,gold,price,created_at,expires_at,stage,order_id,reject";
    private static Cn115GoldSell ReadSell(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7),r.GetInt32(8),r.IsDBNull(9)?null:r.GetInt64(9),r.GetInt32(10));
    private static Cn115GoldSell? ReadSell(SqliteCommand q,string key)
    {
        q.Parameters.Clear();q.Parameters.AddWithValue("$key",key);q.CommandText="SELECT "+SellColumns+" FROM gold_sell_journal WHERE operation_key=$key";
        using var r=q.ExecuteReader();return r.Read()?ReadSell(r):null;
    }
    public Cn115GoldSell? ReserveGoldSell(long account,long character,long gold,long price,string key,long now,int lifetime,int maxOrders,out Cn115AuctionReject reject)
    {
        reject=Cn115AuctionReject.InvalidRequest;
        if(account<=0||character<=0||gold<1||gold>uint.MaxValue||price<1||price>int.MaxValue||string.IsNullOrWhiteSpace(key)||key.Length>128||lifetime<=0||maxOrders<=0)return null;
        using var c=Open();using var t=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=t;
        var existing=ReadSell(q,key);
        if(existing is not null)
        {
            if(existing.Account!=account||existing.Character!=character||existing.Gold!=gold||existing.Price!=price)return null;
            reject=(Cn115AuctionReject)existing.Reject;return existing;
        }
        // Durable reservations and visible orders share this SQLite write lock across processes.
        q.CommandText="SELECT (SELECT COUNT(*) FROM gold_consignment WHERE seller_character=$character AND status=0)+(SELECT COUNT(*) FROM gold_sell_journal WHERE seller_character=$character AND stage=0)";
        q.Parameters.AddWithValue("$character",character);
        if(Convert.ToInt64(q.ExecuteScalar())>=maxOrders){reject=Cn115AuctionReject.TooManyListings;return null;}
        var p=new Cn115GoldSell(key,Guid.NewGuid().ToString("N"),account,character,gold,price,now,checked(now+lifetime),0,null,0);
        q.CommandText="INSERT INTO gold_sell_journal VALUES($key,$op,$account,$character,$gold,$price,$created,$expires,0,NULL,0)";
        q.Parameters.AddWithValue("$op",p.Id);q.Parameters.AddWithValue("$account",account);q.Parameters.AddWithValue("$gold",gold);q.Parameters.AddWithValue("$price",price);q.Parameters.AddWithValue("$created",now);q.Parameters.AddWithValue("$expires",p.Expires);q.ExecuteNonQuery();t.Commit();reject=Cn115AuctionReject.None;return p;
    }
    public Cn115GoldSell AdvanceGoldSell(string key,Func<Cn115GoldSell,GoldSellDebitStatus> debit)
    {
        using var c=Open();using var t=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=t;
        var p=ReadSell(q,key)??throw new InvalidOperationException("Missing gold sell journal");
        if(p.Stage!=0)return p;
        var result=debit(p);
        if(result==GoldSellDebitStatus.Conflict)return p;
        if(result is GoldSellDebitStatus.InsufficientGold or GoldSellDebitStatus.InvalidOwner)
        {
            var reject=result==GoldSellDebitStatus.InsufficientGold?Cn115AuctionReject.NotEnoughGold:Cn115AuctionReject.NotOwner;
            q.CommandText="UPDATE gold_sell_journal SET stage=-1,reject=$reject WHERE operation_key=$key AND stage=0";q.Parameters.AddWithValue("$reject",(int)reject);q.ExecuteNonQuery();t.Commit();return p with{Stage=-1,Reject=(int)reject};
        }
        if(result is not (GoldSellDebitStatus.Applied or GoldSellDebitStatus.Replayed))return p;
        // No compensating SetGold. If this commit fails, the main receipt keeps the debit provable.
        q.CommandText="INSERT INTO gold_consignment(seller_account,seller_character,gold,price,created_at,expires_at,status) VALUES($account,$character,$gold,$price,$created,$expires,0); SELECT last_insert_rowid();";
        q.Parameters.AddWithValue("$account",p.Account);q.Parameters.AddWithValue("$character",p.Character);q.Parameters.AddWithValue("$gold",p.Gold);q.Parameters.AddWithValue("$price",p.Price);q.Parameters.AddWithValue("$created",p.Created);q.Parameters.AddWithValue("$expires",p.Expires);
        long order=Convert.ToInt64(q.ExecuteScalar());
        q.CommandText="UPDATE gold_sell_journal SET stage=1,order_id=$order WHERE operation_key=$key AND stage=0";q.Parameters.AddWithValue("$order",order);q.ExecuteNonQuery();t.Commit();return p with{Stage=1,OrderId=order};
    }
    public IReadOnlyList<Cn115GoldSell> PendingGoldSellsAfter(int limit,long created,string? key)
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT "+SellColumns+" FROM gold_sell_journal WHERE stage=0 AND ($key IS NULL OR created_at>$created OR (created_at=$created AND operation_key>$key)) ORDER BY created_at,operation_key LIMIT $limit";
        q.Parameters.AddWithValue("$created",created);q.Parameters.AddWithValue("$key",(object?)key??DBNull.Value);q.Parameters.AddWithValue("$limit",Math.Clamp(limit,1,500));using var r=q.ExecuteReader();var rows=new List<Cn115GoldSell>();while(r.Read())rows.Add(ReadSell(r));return rows;
    }
}
