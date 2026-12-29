using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol;
public sealed record Cn115GoldReturn(long OrderId,long Account,long Character,long Gold,int Kind,long Created,long Expires,int NextPart,bool Complete);
public sealed partial class Cn115AuctionStore
{
 private const string GoldReturnTable="""
 CREATE TABLE IF NOT EXISTS gold_return_journal(
 order_id INTEGER PRIMARY KEY,account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,
 gold INTEGER NOT NULL CHECK(gold>0),kind INTEGER NOT NULL CHECK(kind IN(2,3)),
 created_at INTEGER NOT NULL,mail_expires INTEGER NOT NULL,next_part INTEGER NOT NULL DEFAULT 0 CHECK(next_part>=0),
 complete INTEGER NOT NULL DEFAULT 0 CHECK(complete IN(0,1)));
 CREATE INDEX IF NOT EXISTS gold_return_pending ON gold_return_journal(complete,order_id);
 """;
 private static Cn115GoldReturn? ReadReturn(SqliteCommand q,long id)
 {
  q.Parameters.Clear();q.Parameters.AddWithValue("$id",id);
  q.CommandText="SELECT order_id,account_id,character_id,gold,kind,created_at,mail_expires,next_part,complete FROM gold_return_journal WHERE order_id=$id";
  using var r=q.ExecuteReader();return r.Read()?new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt32(4),r.GetInt64(5),r.GetInt64(6),r.GetInt32(7),r.GetInt32(8)!=0):null;
 }
 public Cn115GoldReturn? ReserveGoldReturn(long account,long character,long id,Cn115AuctionStatus kind,long now,int lifetime,out Cn115AuctionReject reject)
 {
  reject=Cn115AuctionReject.InvalidRequest;
  if(kind is not(Cn115AuctionStatus.Cancelled or Cn115AuctionStatus.Expired)||lifetime<=0)return null;
  using var c=Open();using var tx=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=tx;
  var previous=ReadReturn(q,id);
  if(previous is not null){reject=previous.Account!=account||previous.Character!=character?Cn115AuctionReject.NotOwner:previous.Kind!=(int)kind?Cn115AuctionReject.ListingClosed:Cn115AuctionReject.None;return reject==Cn115AuctionReject.None?previous:null;}
  q.CommandText="SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment WHERE order_id=$id";
  Cn115GoldOrder? o;using(var reader=q.ExecuteReader())o=reader.Read()?ReadGoldOrder(reader):null;
  if(o is null){reject=Cn115AuctionReject.ListingMissing;return null;}
  if(o.SellerAccount!=account||o.SellerCharacter!=character){reject=Cn115AuctionReject.NotOwner;return null;}
  if(o.Status!=0||(kind==Cn115AuctionStatus.Expired&&o.ExpiresAt>now)){reject=Cn115AuctionReject.ListingClosed;return null;}
  var p=new Cn115GoldReturn(id,account,character,o.Gold,(int)kind,now,checked(now+lifetime),0,false);
  q.CommandText="UPDATE gold_consignment SET status=$kind WHERE order_id=$id AND status=0";q.Parameters.AddWithValue("$kind",p.Kind);
  if(q.ExecuteNonQuery()!=1){reject=Cn115AuctionReject.ListingClosed;return null;}
  q.CommandText="INSERT INTO gold_return_journal VALUES($id,$account,$character,$gold,$kind,$now,$expires,0,0)";
  q.Parameters.AddWithValue("$account",account);q.Parameters.AddWithValue("$character",character);q.Parameters.AddWithValue("$gold",p.Gold);q.Parameters.AddWithValue("$now",p.Created);q.Parameters.AddWithValue("$expires",p.Expires);q.ExecuteNonQuery();tx.Commit();reject=Cn115AuctionReject.None;return p;
 }
 public Cn115GoldReturn AdvanceGoldReturn(long id,Func<Cn115GoldReturn,bool> deliver)
 {
  using var c=Open();using var tx=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=tx;
  var p=ReadReturn(q,id)??throw new InvalidOperationException("Missing return journal");
  if(p.Complete||!deliver(p))return p;
  int next=checked(p.NextPart+1);bool complete=(long)next*int.MaxValue>=p.Gold;
  q.CommandText="UPDATE gold_return_journal SET next_part=$part,complete=$done WHERE order_id=$id";q.Parameters.AddWithValue("$part",next);q.Parameters.AddWithValue("$done",complete?1:0);q.ExecuteNonQuery();tx.Commit();return p with{NextPart=next,Complete=complete};
 }
 public IReadOnlyList<long> PendingGoldReturnsAfter(int limit,long after)
 {
  using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT order_id FROM gold_return_journal WHERE complete=0 AND order_id>$after ORDER BY order_id LIMIT $limit";q.Parameters.AddWithValue("$after",after);q.Parameters.AddWithValue("$limit",Math.Clamp(limit,1,500));using var reader=q.ExecuteReader();var result=new List<long>();while(reader.Read())result.Add(reader.GetInt64(0));return result;
 }
}
