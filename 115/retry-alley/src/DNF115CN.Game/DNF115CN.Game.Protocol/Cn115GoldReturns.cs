using System;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Game.Diagnostics;
namespace DNF115CN.Game.Protocol;
public sealed partial class Cn115GoldConsignment
{
 private readonly object returnRecoveryGate=new();
 private long returnAfterOrder;
 private Cn115AuctionOutcome ReturnGold(long account,long character,long id,Cn115AuctionStatus kind)
 {
  if(store is not Cn115AuctionStore durable)return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
  var p=durable.ReserveGoldReturn(account,character,id,kind,Now,options.MailLifetimeSeconds,out var reject);
  if(p is null)return Cn115AuctionOutcome.Fail(reject);
  return CompleteGoldReturn(durable,p.OrderId);
 }
 private Cn115AuctionOutcome CompleteGoldReturn(Cn115AuctionStore durable,long id)
 {
  while(true)
  {
   bool advanced=false;
   var p=durable.AdvanceGoldReturn(id,current=>
   {
    long left=current.Gold-(long)current.NextPart*int.MaxValue;
    if(left<=0)throw new InvalidDataException("Invalid return part");
    var sender=current.Kind==(int)Cn115AuctionStatus.Cancelled?Cn115AuctionHouse.SenderCancelled:Cn115AuctionHouse.SenderExpired;
    var prefix=current.Kind==(int)Cn115AuctionStatus.Cancelled?"gold-cancel:":"gold-expire:";
    long deliveredAt=Now;
    long deliveryExpires=checked(deliveredAt+(current.Expires-current.Created));
    try{advanced=inventory.QueueMail(current.Account,current.Character,Cn115AuctionHouse.MailRequest(prefix+current.OrderId+":"+current.NextPart),sender,new[]{MailAttachment.Gold((uint)Math.Min(left,int.MaxValue))},deliveredAt,deliveryExpires);}
    catch(InvalidDataException){advanced=false;}
    return advanced;
   });
   if(p.Complete)return new Cn115AuctionOutcome(true,Cn115AuctionReject.None,p.OrderId,p.Gold,(uint)Math.Min(p.Gold,uint.MaxValue));
   if(!advanced)return Cn115AuctionOutcome.Fail(Cn115AuctionReject.MailboxFull);
  }
 }
 public int RecoverPendingGoldReturns(int limit)
 {
  if(store is not Cn115AuctionStore durable)return 0;
  lock(returnRecoveryGate)
  {
   var pending=durable.PendingGoldReturnsAfter(limit,returnAfterOrder);
   if(pending.Count==0&&returnAfterOrder!=0){returnAfterOrder=0;pending=durable.PendingGoldReturnsAfter(limit,0);}
   int completed=0;
   foreach(var id in pending)
   {
    returnAfterOrder=id;
    try{if(CompleteGoldReturn(durable,id).Ok)completed++;}
    catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
    {try{log.Write(ProtocolLogLevel.Warn,"AUCTION","Pending gold return retained: "+id+" "+ex.GetType().Name,null);}catch{}}
   }
   return completed;
  }
 }
}
