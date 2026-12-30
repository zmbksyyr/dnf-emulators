using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 点券账本抽象。金币寄售的「买家付点券」这一步必须落在一个能扣点的账本上；
/// 默认实现使用独立幂等 DebitOnce，不附带金币或物品投递。
/// </summary>
public interface ICn115CashLedger
{
	/// <summary>给账号加钱（卖家所得）。必须幂等：同一个 key 只生效一次。</summary>
	bool Credit(long account, string key, long amount);

	/// <summary>从角色账号扣钱（买家支付）。必须幂等：同一个 key 只生效一次。</summary>
	bool Debit(long account, long character, string key, long amount);
}

/// <summary>默认账本：Credit → SqliteCashShopStore.CreditOnce，Debit → SqliteCashShopStore.DebitOnce。</summary>
public interface ICn115RecoverableCashLedger : ICn115CashLedger
{
 CashShopStatus DebitRecoverable(long account,long character,string key,long amount);
 CashShopStatus CreditRecoverable(long account,string key,long amount);
}

public sealed class Cn115CashShopLedger(SqliteCashShopStore cash, Cn115GoldConsignmentOptions options) : ICn115RecoverableCashLedger
{
	public bool Credit(long account, string key, long amount)
	{
		if (amount <= 0 || amount > int.MaxValue)
		{
			return false;
		}
		return cash.CreditOnce(account, key, (int)amount).Status == CashShopStatus.Applied;
	}

	/// <summary>
	/// 只扣点券，不投递金币或占用背包格；金币只由 Buy 的订单邮件投递一次。
	/// </summary>
	public bool Debit(long account, long character, string key, long amount)
	{
		if (amount <= 0 || amount > int.MaxValue)
		{
			return false;
		}
		return cash.DebitOnce(account, character, key, (int)amount).Status == CashShopStatus.Applied;
	}

 public CashShopStatus DebitRecoverable(long account,long character,string key,long amount) => amount<=0||amount>int.MaxValue ? CashShopStatus.ServiceRefused : cash.DebitOnce(account,character,key,(int)amount).Status;
 public CashShopStatus CreditRecoverable(long account,string key,long amount) => amount<=0||amount>int.MaxValue ? CashShopStatus.ServiceRefused : cash.CreditOnce(account,key,(int)amount).Status;

	internal static byte[] GoldState(long amount)
	{
		byte[] state = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), 1u);
		BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), (uint)amount);
		return state;
	}
}







public sealed class Cn115GoldConsignmentOptions
{
	/// <summary>寄售单时长（秒）。扩展功能，默认 24 小时。</summary>
	public int OrderSeconds { get; init; } = 86400;

	/// <summary>单笔最少金币。</summary>
	public long MinimumGold { get; init; } = 1_000_000L;

	/// <summary>单笔最多金币。</summary>
	public long MaximumGold { get; init; } = uint.MaxValue;

	/// <summary>同一角色在售寄售单上限。</summary>
	public int MaxOrders { get; init; } = 5;

	/// <summary>保留旧扩展配置兼容；独立 DebitOnce 账本不依赖商城商品号。</summary>
	public uint Commodity { get; init; }

	/// <summary>金币投递格（备用投递位，默认背包第一格）。</summary>
	public ItemAddress DeliveryAddress { get; init; } = new ItemAddress(0, 0);

	public int MailLifetimeSeconds { get; init; } = 2592000;
}

/// <summary>
/// 金币寄售：买家支付商城点券，卖家通过邮件领取独立代币券。
///
/// 资金流（全部走既有公开 API，不碰主库表结构）：
///   挂单  —— 角色金币 SetGold 扣减（托管），落 gold_consignment 一行。
///   购买 —— 独立 journal 预留订单 → 幂等扣买家点券 → 卖家代币券邮件 → 买家金币邮件 → 完成。
///   中断后前向恢复，不退款、不重开已扣款订单；仅明确未扣款失败允许撤销预留。
///   撤单/到期由持久返还journal前向恢复；挂单跨库边界仍独立。
/// </summary>
public sealed partial class Cn115GoldConsignment(
	ICn115AuctionStore store,
	SqliteInventoryStore inventory,
	ICn115CashLedger ledger,
	IProtocolLog log,
	Cn115GoldConsignmentOptions options)
{
	public const string CommodityFree = "金币寄售";

	private readonly TimeProvider clock = TimeProvider.System;

	private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

	public Cn115GoldConsignmentOptions Options => options;

	public IReadOnlyList<Cn115GoldOrder> OnSale(uint goldHint, int limit) =>
		store.GoldOrdersOnSale(goldHint, Now, limit);

	public IReadOnlyList<Cn115GoldOrder> Mine(long account, long character) =>
		store.GoldOrdersBySeller(account, character);

    public Cn115AuctionOutcome Sell(long account,long character,long gold,long price)
        => Sell(account,character,gold,price,"sell:"+Guid.NewGuid().ToString("N"));

    public Cn115AuctionOutcome Sell(long account,long character,long gold,long price,string key)
    {
        if(gold<options.MinimumGold||gold>options.MaximumGold||price<=0||price>int.MaxValue)
            return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
        if(store is not Cn115AuctionStore durable)return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
        var p=durable.ReserveGoldSell(account,character,gold,price,key,Now,options.OrderSeconds,options.MaxOrders,out var reject);
        if(p is null)return Cn115AuctionOutcome.Fail(reject);
        return FinishGoldSell(durable,p);
    }

    private Cn115AuctionOutcome FinishGoldSell(Cn115AuctionStore durable,Cn115GoldSell p)
    {
        if(p.Stage==0)p=durable.AdvanceGoldSell(p.Key,current=>inventory.DebitGoldSellOnce(current.Account,current.Character,current.Id,current.Gold,current.Price));
        if(p.Stage!=1)return Cn115AuctionOutcome.Fail(p.Stage<0?(Cn115AuctionReject)p.Reject:Cn115AuctionReject.Unavailable);
        return new Cn115AuctionOutcome(true,Cn115AuctionReject.None,p.OrderId!.Value,p.Gold,(uint)p.Gold);
    }

    private readonly object sellRecoveryGate=new();
    private long sellRecoveryCreated;
    private string? sellRecoveryKey;
    public int RecoverPendingGoldSales(int limit)
    {
        if(store is not Cn115AuctionStore durable)return 0;
        lock(sellRecoveryGate)
        {
            var pending=durable.PendingGoldSellsAfter(limit,sellRecoveryCreated,sellRecoveryKey);
            if(pending.Count==0&&sellRecoveryKey is not null)
            {sellRecoveryCreated=0;sellRecoveryKey=null;pending=durable.PendingGoldSellsAfter(limit,0,null);}
            int completed=0;
            foreach(var p in pending)
            {
                sellRecoveryCreated=p.Created;sellRecoveryKey=p.Key;
                try{if(FinishGoldSell(durable,p).Ok)completed++;}
                catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
                {log.Write(ProtocolLogLevel.Warn,"AUCTION","Pending gold sale retained: "+p.Id+" "+ex.GetType().Name,null);}
            }
            return completed;
        }
    }

 public Cn115AuctionOutcome Buy(long account,long character,long orderId,string key)
 {
  if(store is not Cn115AuctionStore durable || ledger is not ICn115RecoverableCashLedger recoverable)
   return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
  var p=durable.ReserveGoldPurchase(account,character,orderId,key,Now,options.MailLifetimeSeconds,out var reject);
  if(p is null||p.Stage<0)return Cn115AuctionOutcome.Fail(reject);
  while(p.Stage<3)
  {
   int before=p.Stage;
   p=durable.AdvanceGoldPurchase(key,current=>
   {
    if(current.Stage==0)
    {
     var status=recoverable.DebitRecoverable(current.Account,current.Character,"gold-buy-debit:"+current.Id,current.Price);
     bool ok=status is CashShopStatus.Applied or CashShopStatus.Replayed;
     bool cancel=status is CashShopStatus.InsufficientCash;
     return new Cn115GoldAdvance(ok,cancel,ok?Cn115AuctionReject.None:cancel?Cn115AuctionReject.NotEnoughGold:Cn115AuctionReject.Unavailable);
    }
    if(current.Stage==1)
    {
     bool sellerDelivered=SendSellerTokens(current);
     return new Cn115GoldAdvance(sellerDelivered,false,sellerDelivered?Cn115AuctionReject.None:Cn115AuctionReject.MailboxFull);
    }
    bool delivered=SendGold(current.Account,current.Character,current.Gold,Cn115AuctionHouse.SenderBought,current.Created,"gold-buy-mail:"+current.Id,current.MailExpires);
    return new Cn115GoldAdvance(delivered,false,delivered?Cn115AuctionReject.None:Cn115AuctionReject.MailboxFull);
   },out reject);
   if(p.Stage<0||p.Stage==before)return Cn115AuctionOutcome.Fail(reject);
  }
  return new Cn115AuctionOutcome(true,Cn115AuctionReject.None,p.OrderId,p.Price,(uint)p.Gold);
 }

 private bool SendSellerTokens(Cn115GoldPurchase purchase)
 {
  try
  {
   long now=Now;
   long lifetime=checked(purchase.MailExpires-purchase.Created);
   return inventory.QueueGoldSaleTokenMail(purchase.SellerAccount,purchase.SellerCharacter,
    Cn115AuctionHouse.MailRequest("gold-buy-token-mail:"+purchase.Id),Cn115AuctionHouse.SenderSold,
    checked((uint)purchase.Price),now,checked(now+lifetime),"gold-buy-credit:"+purchase.Id);
  }
  catch(InvalidDataException){return false;}
 }

 private readonly object recoveryGate=new();
 private long recoveryAfterCreated;
 private string? recoveryAfterKey;
 public int RecoverPending(int limit)
 {
  if(store is not Cn115AuctionStore durable)return 0;
  int returned=RecoverPendingGoldReturns(limit);
  int sellCompleted=RecoverPendingGoldSales(limit);
  lock(recoveryGate)
  {
   var pending=durable.PendingGoldPurchasesAfter(limit,recoveryAfterCreated,recoveryAfterKey);
   if(pending.Count==0 && recoveryAfterKey is not null)
   {
    recoveryAfterCreated=0;recoveryAfterKey=null;
    pending=durable.PendingGoldPurchasesAfter(limit,0,null);
   }
   int completed=0;
   foreach(var p in pending)
   {
    // Advance before attempting: retained or exceptional poison entries cannot pin later batches.
    recoveryAfterCreated=p.Created;recoveryAfterKey=p.Key;
    try{if(Buy(p.Account,p.Character,p.OrderId,p.Key).Ok)completed++;}
    catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
    {log.Write(ProtocolLogLevel.Warn,"AUCTION","Pending gold purchase retained: "+p.Id+" "+ex.GetType().Name,null);}
   }
   return completed+returned+sellCompleted;
  }
 }

 public Cn115AuctionOutcome Cancel(long account,long character,long orderId)
  => ReturnGold(account,character,orderId,Cn115AuctionStatus.Cancelled);

 public int ExpireDue(int limit)
 {
  RecoverPending(limit);
  int handled=0;
  foreach(var order in store.GoldOrdersDueForExpiry(Now,limit))
   if(ReturnGold(order.SellerAccount,order.SellerCharacter,order.OrderId,Cn115AuctionStatus.Expired).Ok)handled++;
  return handled;
 }

	private bool SendGold(long account, long character, long gold, string sender, long now, string key, long? mailExpires = null)
	{
		try
		{
			// Preserve the reserved lifetime, but do not insert already-expired new mail after delayed recovery.
			long lifetime = mailExpires.HasValue ? checked(mailExpires.Value - now) : options.MailLifetimeSeconds;
			now = Now;
			mailExpires = checked(now + lifetime);
			long left = gold;
			int part = 0;
			while (left > 0)
			{
				uint chunk = (uint)Math.Min(left, int.MaxValue);
				if (!inventory.QueueMail(account, character, Cn115AuctionHouse.MailRequest($"{key}:{part++}"), sender, new[] { MailAttachment.Gold(chunk) }, now, mailExpires ?? checked(now + options.MailLifetimeSeconds)))
				{
					return false;
				}
				left -= chunk;
			}
			return true;
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}
}


