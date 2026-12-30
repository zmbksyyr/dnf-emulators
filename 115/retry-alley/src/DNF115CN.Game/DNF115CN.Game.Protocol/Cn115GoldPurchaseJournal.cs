using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115GoldPurchase(string Key, string Id, long Account, long Character,
    long OrderId, long SellerAccount, long SellerCharacter, long Gold, long Price, long Created,
    long MailExpires, int Stage);
public sealed record Cn115GoldAdvance(bool Done, bool Cancel, Cn115AuctionReject Reject);

public sealed partial class Cn115AuctionStore
{
    private const string GoldPurchaseTable = """
        CREATE TABLE IF NOT EXISTS gold_purchase_journal(
          operation_key TEXT PRIMARY KEY, operation_id TEXT NOT NULL UNIQUE,
          buyer_account INTEGER NOT NULL, buyer_character INTEGER NOT NULL,
          order_id INTEGER NOT NULL, seller_account INTEGER NOT NULL, seller_character INTEGER NOT NULL,
          gold INTEGER NOT NULL, price INTEGER NOT NULL, created_at INTEGER NOT NULL,
          mail_expires INTEGER NOT NULL, stage INTEGER NOT NULL CHECK(stage BETWEEN -1 AND 3));
        CREATE UNIQUE INDEX IF NOT EXISTS gold_purchase_one_owner ON gold_purchase_journal(order_id) WHERE stage>=0;
        CREATE INDEX IF NOT EXISTS gold_purchase_pending ON gold_purchase_journal(stage,created_at);
        CREATE TABLE IF NOT EXISTS gold_purchase_rejection(
          operation_key TEXT PRIMARY KEY REFERENCES gold_purchase_journal(operation_key) ON DELETE CASCADE,
          reject INTEGER NOT NULL CHECK(reject>0));
        """;
    private const string PurchaseColumns = "operation_key,operation_id,buyer_account,buyer_character,order_id,seller_account,seller_character,gold,price,created_at,mail_expires,stage";
    private static Cn115GoldPurchase ReadPurchase(SqliteDataReader r) => new(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9),r.GetInt64(10),r.GetInt32(11));
    private static Cn115GoldPurchase? ReadPurchase(SqliteCommand q,string key)
    {
        q.CommandText="SELECT "+PurchaseColumns+" FROM gold_purchase_journal WHERE operation_key=$key";
        q.Parameters.Clear();q.Parameters.AddWithValue("$key",key);
        using var r=q.ExecuteReader(); return r.Read()?ReadPurchase(r):null;
    }
    // Keep the original journal columns stable for existing stores and older readers.
    // Only new terminal cancellations have an authoritative reason; do not invent
    // an insufficient-cash diagnosis for old stage -1 rows that lack this receipt.
    private static Cn115AuctionReject ReadGoldPurchaseRejection(SqliteCommand q,string key)
    {
        q.CommandText="SELECT reject FROM gold_purchase_rejection WHERE operation_key=$key";
        q.Parameters.Clear();q.Parameters.AddWithValue("$key",key);
        return q.ExecuteScalar() is long value ? (Cn115AuctionReject)value : Cn115AuctionReject.ListingClosed;
    }
    public Cn115GoldPurchase? ReserveGoldPurchase(long account,long character,long orderId,string key,long now,int lifetime,out Cn115AuctionReject reject)
    {
        reject=Cn115AuctionReject.InvalidRequest;
        if(string.IsNullOrWhiteSpace(key)||key.Length>128||account<=0||character<=0||lifetime<=0)return null;
        using var c=Open();using var t=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=t;
        var previous=ReadPurchase(q,key);
        if(previous is not null)
        {
            if(previous.Account!=account||previous.Character!=character||previous.OrderId!=orderId)return null;
            reject=previous.Stage<0?ReadGoldPurchaseRejection(q,key):Cn115AuctionReject.None;
            return previous;
        }
        q.CommandText="SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment WHERE order_id=$id";
        q.Parameters.Clear();q.Parameters.AddWithValue("$id",orderId);
        Cn115GoldOrder? o;using(var r=q.ExecuteReader())o=r.Read()?ReadGoldOrder(r):null;
        if(o is null){reject=Cn115AuctionReject.ListingMissing;return null;}
        if(o.Status!=0||o.ExpiresAt<=now){reject=Cn115AuctionReject.ListingClosed;return null;}
        if(o.SellerAccount==account||o.SellerCharacter==character){reject=Cn115AuctionReject.NotOwner;return null;}
        var p=new Cn115GoldPurchase(key,Guid.NewGuid().ToString("N"),account,character,orderId,o.SellerAccount,o.SellerCharacter,o.Gold,o.Price,now,checked(now+lifetime),0);
        q.CommandText="UPDATE gold_consignment SET status=1 WHERE order_id=$id AND status=0";
        if(q.ExecuteNonQuery()!=1){reject=Cn115AuctionReject.ListingClosed;return null;}
        q.CommandText="INSERT INTO gold_purchase_journal VALUES($key,$op,$account,$character,$id,$seller,$sellerCharacter,$gold,$price,$now,$expires,0)";
        q.Parameters.AddWithValue("$key",key);q.Parameters.AddWithValue("$op",p.Id);q.Parameters.AddWithValue("$account",account);q.Parameters.AddWithValue("$character",character);q.Parameters.AddWithValue("$seller",p.SellerAccount);q.Parameters.AddWithValue("$sellerCharacter",p.SellerCharacter);q.Parameters.AddWithValue("$gold",p.Gold);q.Parameters.AddWithValue("$price",p.Price);q.Parameters.AddWithValue("$now",now);q.Parameters.AddWithValue("$expires",p.MailExpires);q.ExecuteNonQuery();t.Commit();reject=Cn115AuctionReject.None;return p;
    }
    // The auction write lock serializes competing workers across processes. A main DB commit followed
    // by interruption before this transaction commits is recovered through the main DB receipt.
    public Cn115GoldPurchase AdvanceGoldPurchase(string key,Func<Cn115GoldPurchase,Cn115GoldAdvance> action,out Cn115AuctionReject reject)
    {
        using var c=Open();using var t=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=t;
        var p=ReadPurchase(q,key)??throw new InvalidOperationException("Missing gold purchase journal");
        reject=p.Stage<0?ReadGoldPurchaseRejection(q,key):Cn115AuctionReject.None;if(p.Stage<0||p.Stage==3)return p;
        var step=action(p);reject=step.Reject;
        if(step.Cancel&&p.Stage!=0)throw new InvalidOperationException("Cannot cancel a funded gold purchase");
        if(!step.Done&&!step.Cancel)return p;
        int stage=step.Cancel?-1:p.Stage+1;
        q.CommandText="UPDATE gold_purchase_journal SET stage=$stage WHERE operation_key=$key";q.Parameters.AddWithValue("$stage",stage);q.ExecuteNonQuery();
        if(step.Cancel)
        {
            // Persist the diagnosis in the same transaction as cancellation and
            // reopening, so a maintenance winner and the original request agree.
            if(reject==Cn115AuctionReject.None)reject=Cn115AuctionReject.ListingClosed;
            q.CommandText="INSERT INTO gold_purchase_rejection(operation_key,reject) VALUES($key,$reject)";
            q.Parameters.AddWithValue("$reject",(int)reject);q.ExecuteNonQuery();
            q.CommandText="UPDATE gold_consignment SET status=0 WHERE order_id=$id AND status=1";q.Parameters.AddWithValue("$id",p.OrderId);q.ExecuteNonQuery();
        }
        if(stage==3){q.CommandText="INSERT INTO gold_trade(order_id,gold,price,buyer_account,buyer_character,seller_account,seller_character,at) VALUES($id,$gold,$price,$account,$character,$seller,$sellerCharacter,$now)";q.Parameters.AddWithValue("$id",p.OrderId);q.Parameters.AddWithValue("$gold",p.Gold);q.Parameters.AddWithValue("$price",p.Price);q.Parameters.AddWithValue("$account",p.Account);q.Parameters.AddWithValue("$character",p.Character);q.Parameters.AddWithValue("$seller",p.SellerAccount);q.Parameters.AddWithValue("$sellerCharacter",p.SellerCharacter);q.Parameters.AddWithValue("$now",p.Created);q.ExecuteNonQuery();}
        t.Commit();return p with{Stage=stage};
    }
    public IReadOnlyList<Cn115GoldPurchase> PendingGoldPurchases(int limit)
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT "+PurchaseColumns+" FROM gold_purchase_journal WHERE stage BETWEEN 0 AND 2 ORDER BY created_at,operation_key LIMIT $limit";q.Parameters.AddWithValue("$limit",Math.Clamp(limit,1,500));using var r=q.ExecuteReader();var result=new List<Cn115GoldPurchase>();while(r.Read())result.Add(ReadPurchase(r));return result;
    }
    // Stable keyset paging avoids repeatedly selecting the same unresolved first batch.
    public IReadOnlyList<Cn115GoldPurchase> PendingGoldPurchasesAfter(int limit,long afterCreated,string? afterKey)
    {
        using var c=Open();using var q=c.CreateCommand();
        q.CommandText="SELECT "+PurchaseColumns+" FROM gold_purchase_journal WHERE stage BETWEEN 0 AND 2 AND ($key IS NULL OR created_at>$created OR (created_at=$created AND operation_key>$key)) ORDER BY created_at,operation_key LIMIT $limit";
        q.Parameters.AddWithValue("$key",(object?)afterKey??DBNull.Value);q.Parameters.AddWithValue("$created",afterCreated);q.Parameters.AddWithValue("$limit",Math.Clamp(limit,1,500));
        using var reader=q.ExecuteReader();var result=new List<Cn115GoldPurchase>();while(reader.Read())result.Add(ReadPurchase(reader));return result;
    }

}
