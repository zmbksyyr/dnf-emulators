using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed record LocalAuctionLot(long Id,uint Template,uint Quantity,uint Total,long Expires)
{
    public uint Opening {get;init;}
    public uint Bid {get;init;}
    public ushort Bidder {get;init;}
    public LocalItemAsset? Equipment {get;init;}
    public uint Price(uint count)=>count==Quantity?Total:checked(Total/Quantity*count);
}
public sealed record LocalAuctionPage(uint Count,List<LocalAuctionLot> Rows,long Now);
public abstract record LocalAuctionAction : SessionCommand;
public sealed record LocalAuctionList(ushort Slot,uint Template,uint Quantity,uint Total,uint Opening=0,uint Hours=24,byte Bag=0) : LocalAuctionAction;
public sealed record LocalAuctionBuy(long Id,uint Template,uint Quantity,uint Quote) : LocalAuctionAction;
public sealed record LocalAuctionCancel(long Id) : LocalAuctionAction;
public sealed record LocalAuctionCollect : LocalAuctionAction;

public sealed partial class SqliteStateStore:ILocalGmAuctionStore
{
    // Auction escrow belongs to a character. Never edit an offline or concurrently online
    // seller's wallet on a buyer command. C188 collects proceeds under the seller's own lease.
    private const string AuctionSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_auction_listing(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            seller INTEGER NOT NULL REFERENCES local_entry_characters(id) ON DELETE CASCADE,
            template INTEGER NOT NULL, item TEXT NOT NULL,
            quantity INTEGER NOT NULL CHECK(quantity>=0),
            total INTEGER NOT NULL CHECK(total>=quantity),
            expires INTEGER NOT NULL,
            proceeds INTEGER NOT NULL DEFAULT 0 CHECK(proceeds>=0)
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_seller ON s9a1_auction_listing(seller);
        CREATE INDEX IF NOT EXISTS s9a1_auction_template ON s9a1_auction_listing(template,expires);
        """;
    private static bool AuctionExists(Db sql)=>sql.Value("SELECT 1 FROM sqlite_schema WHERE name='s9a1_auction_listing'") is 1L;
    private static LocalAuctionLot ReadLot(SqliteDataReader r)=>new(r.GetInt64(0),checked((uint)r.GetInt64(1)),
        checked((uint)r.GetInt64(2)),checked((uint)r.GetInt64(3)),r.GetInt64(4));
    private const string AuctionColumns="l.id,l.template,l.quantity,l.total,l.expires,l.item,IFNULL(b.opening,0),IFNULL(b.bidder,0),IFNULL(b.amount,0)";
    private const string AuctionFrom=" FROM s9a1_auction_listing l LEFT JOIN s9a1_auction_bid b ON b.listing=l.id LEFT JOIN s9a1_auction_traits t ON t.listing=l.id ";
    private static LocalAuctionLot ReadAuctionLot(SqliteDataReader r)
    {
        var lot=ReadLot(r);
        var item=ReadEscrow(lot,r.GetString(5));
        return lot with {Opening=checked((uint)r.GetInt64(6)),Bidder=checked((ushort)r.GetInt64(7)),Bid=checked((uint)r.GetInt64(8)),
            Equipment=item.Template.Kind==LocalItemKind.Stackable?null:item};
    }

    public async Task<LocalAuctionPage> AuctionPageAsync(ushort? seller,uint[] items,int offset,CancellationToken token,ushort? bidder=null,
        LocalAuctionFilter? filter=null)
    {
        await OpenAuctionAsync(token);
        long now=AuctionNow();
        using var db=await OpenLocal(token);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        // 卖家领取页要看到已售罄但还有待领售款(proceeds>0)的行；其余页面仍只列在售。
        string where=seller.HasValue?"(l.quantity>0 OR l.proceeds>0) AND l.seller=@p0"
            :bidder.HasValue?"l.quantity>0 AND b.bidder=@p0 AND l.expires>@p1":"l.quantity>0 AND l.expires>@p0";
        List<object?> args=[seller??bidder??now];
        if(bidder.HasValue)args.Add(now);
        if(items.Length>0)
        {
            where+=" AND l.template IN ("+string.Join(',',Enumerable.Range(args.Count,items.Length).Select(i=>"@p"+i))+")";
            args.AddRange(items.Cast<object>());
        }
        string scope=AuctionFrom+" WHERE "+where;
        if(filter!=null)scope+=filter.Where(args);
        uint count=Convert.ToUInt32(sql.Value("SELECT COUNT(*) "+scope,args.ToArray()));
        var rows=sql.Read($"SELECT {AuctionColumns} {scope} ORDER BY {filter?.OrderBy??LocalAuctionFilter.DefaultOrder},l.id LIMIT 60 OFFSET @p{args.Count}",
            ReadAuctionLot,[..args,offset]);
        return new(count,rows,now);
    }

    private static bool Auctionable(LocalItemAsset row,ILocalPlayerMailPolicy policy,long listingEnd)
    {
        if(!LocalItemRules.SupportedNew(row)||row.Attributes.AccountBoundByTrade||row.Attributes.EpicExchangeInstance)return false;
        if(row.Template.AccountAfterFirstTrade)
        {
            var t=row.Template;
            return t.Kind==LocalItemKind.Stackable&&t.PvfGiftItem&&row.Location==0&&LocalItemRules.BagLocation(t)==0
                &&!LocalSharedMaterialRules.IsShared(row)&&!t.AccountCommonInventory&&!t.FateCollection&&!t.CashPackage&&!t.CashPackageReward
                &&row.Attributes is {Locked:false,Binding:0}&&row.Detail.IsEmpty
                &&policy.Attachment(t.TemplateId) is {Rule:LocalMailAttachmentRule.TradeLimit} limit
                &&limit.TemplateId==t.TemplateId&&limit.ResourceHash==t.ResourceHash
                &&(row.Attributes.ExpiresAt is {} end?end>listingEnd:!limit.LifetimeRestricted);
        }
        if(!LocalSharedMaterialRules.IsShared(row))return LocalTradeRules.Tradable(row,policy)==LocalTradeError.None;
        return LocalSharedMaterialRules.Plain(row)&&policy.Attachment(row.Template.TemplateId) is
            {Rule:LocalMailAttachmentRule.Free,LifetimeRestricted:false} material&&material.ResourceHash==row.Template.ResourceHash;
    }

    // 只绑定成交的数量。托管、部分成交余量、撤单和流拍保留卖家原始状态与期限。
    private static LocalItemAsset AuctionPurchase(LocalItemAsset item,uint count)=>item with
    {
        Count=count,
        Attributes=item.Template.AccountAfterFirstTrade?item.Attributes with {AccountBoundByTrade=true}:item.Attributes
    };

    /// <summary>
    /// 机器人装备挂牌的购买资格。封装类装备（PVF attach type = [sealing]）以
    /// InitialSealed + Binding=1 的封装实例挂牌；玩家侧交易仍只允许 Free 类型。
    /// </summary>
    private static bool AuctionBotBuyable(LocalItemAsset row,ILocalPlayerMailPolicy policy)
    {
        if(!LocalItemRules.SupportedNew(row)||row.Template.AccountAfterFirstTrade||row.Attributes.EpicExchangeInstance)return false;
        if(LocalTradeRules.Tradable(row,policy)==LocalTradeError.None)return true;
        if(!LocalItemRules.ValidTemplate(row.Template)||row.Template.Kind==LocalItemKind.Stackable)return false;
        if(row.Location!=0||LocalSharedMaterialRules.IsShared(row)||LocalItemRules.BagLocation(row.Template)!=0)return false;
        if(row.Template.AccountCommonInventory||row.Template.FateCollection||row.Template.CashPackage||row.Template.CashPackageReward)return false;
        var definition=policy.Attachment(row.Template.TemplateId);
        if(definition is null||definition.TemplateId!=row.Template.TemplateId||definition.ResourceHash!=row.Template.ResourceHash||definition.LifetimeRestricted)return false;
        return definition.Rule==LocalMailAttachmentRule.Sealed
            &&row.Template.PvfGiftItem&&row.Template.InitialSealed
            &&row.Attributes.Binding==1&&!row.Attributes.Locked&&row.Attributes.ExpiresAt is null
            &&row.Detail.IsDefaultOrEmpty&&!row.Raw119.IsDefault&&row.Raw119.Length==119&&row.Raw119[13]==1;
    }

    public ValueTask<IPreparedLocalAssetsWrite?> PrepareAuctionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAuctionAction action,CancellationToken token)
        =>PrepareAuctionCore(account,before,action,token,null,null,null);

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareWebAuctionAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalGmAuctionCommand op,LocalRewardReceipt receipt,CancellationToken token)
    {
        if(op.Request==Guid.Empty||op.Account!=account.Account||op.Character!=account.Selected?.Id||op.Revision!=assets.Revision)
            throw new LocalEntryLeaseException();
        LocalAuctionAction action;
        if(op.Action=="offer")
        {
            if(op.UnitPrice==0||op.Count==0||(ulong)op.UnitPrice*op.Count>int.MaxValue)
                throw new InvalidDataException("上架总价必须在 1 至 2147483647 金币之间。");
            if(op.Instance==Guid.Empty||!LocalItemRules.All(assets).Any(x=>x.Location==0&&x.Slot==op.Slot&&x.InstanceId==op.Instance))
                throw new InvalidDataException("背包物品已变化，请重新选择。");
            action=new LocalAuctionList(op.Slot,op.Item,op.Count,op.UnitPrice*op.Count);
        }
        else
        {
            if(op.ListingId<=0||op.Quantity==0||op.TotalPrice/op.Quantity!=op.UnitPrice)
                throw new InvalidDataException("挂单报价无效。");
            action=op.Action switch
            {
                "withdraw"=>new LocalAuctionCancel(op.ListingId),
                "buy" when op.Count>0&&op.Count<=op.Quantity=>new LocalAuctionBuy(op.ListingId,op.Item,op.Count,
                    op.Count==op.Quantity?op.TotalPrice:op.Count*op.UnitPrice),
                _=>throw new InvalidDataException("拍卖操作或数量无效。")
            };
        }
        return (await PrepareAuctionCore(account,assets,action,token,target,op,receipt))!;
    }

    private async ValueTask<IPreparedLocalAssetsWrite?> PrepareAuctionCore(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAuctionAction action,CancellationToken token,LocalGmWebTarget? target,LocalGmAuctionCommand? web,LocalRewardReceipt? receipt)
    {
        if(!before.Current(account)||account.Account!=LocalAccountContext.Current)throw new LocalEntryLeaseException();
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)throw new InvalidDataException("Auction trade policy unavailable");
        var actor=account.Selected!;
        await OpenAuctionAsync(token);
        if(action is LocalGoldAction goldAction)return await PrepareGoldAsync(account,before,goldAction,policy,token);
        if(action is LocalAuctionCollect)await SettleAuctionBidsAsync(token);
        LocalAssetsSnapshot next;
        Action<Db> update;
        LocalCharacter resultActor=actor;
        void Changed(Db sql)
        {
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Auction listing changed");
        }
        if(action is LocalAuctionList sell)
        {
            var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==sell.Slot);
            long listingEnd=AuctionNow()+sell.Hours*3600L;
            if(row is null||row.Template.TemplateId!=sell.Template||sell.Quantity==0||sell.Quantity>row.Count
                ||row.Template.Kind!=LocalItemKind.Stackable&&sell.Quantity!=1||sell.Bag is not (0 or 36)
                ||sell.Bag==36&&!LocalSharedMaterialRules.IsShared(row)||sell.Hours is not (24 or 48)
                ||sell.Total==uint.MaxValue&&sell.Opening==0||sell.Total!=uint.MaxValue&&(sell.Total<sell.Quantity||sell.Total>int.MaxValue)
                ||sell.Opening>int.MaxValue||sell.Opening>sell.Total||!Auctionable(row,policy,listingEnd))
                throw new InvalidDataException("Auction requires a transferable inventory item and valid prices");
            next=LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,sell.Quantity,row)],[],new(),receipt);
            string frozen=JsonSerializer.Serialize(row with {InstanceId=Guid.Empty,Count=sell.Quantity});
            var traits=AuctionTraits(row,policy);
            update=sql=>
            {
                sql.Execute("""
                    INSERT INTO s9a1_auction_listing(seller,template,item,quantity,total,expires)
                    SELECT @p0,@p1,@p2,@p3,@p4,@p5 WHERE
                        (SELECT COUNT(*) FROM s9a1_auction_listing WHERE seller=@p0 AND quantity>0)<60
                    """,actor.Id,sell.Template,frozen,sell.Quantity,sell.Total,listingEnd);
                Changed(sql);
                long listing=Convert.ToInt64(sql.Value("SELECT last_insert_rowid()"));
                SaveAuctionTraits(sql,listing,traits);
                LogAuction(sql,actor.Id,LocalAuctionLogKind.Sell,sell.Template,sell.Quantity,0,0,AuctionNow());
                if(sell.Opening>0)sql.Execute("INSERT INTO s9a1_auction_bid(listing,opening) VALUES(@p0,@p1)",listing,sell.Opening);
            };
        }
        else
        {
            // Plan against a short read snapshot. The conditional updates below compare the same
            // quantity and price under the asset writer lock. A losing buyer rolls back in full.
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx,db is NativeStorageSql.PlayersConnection);
            if(action is LocalAuctionCollect)
            {
                long free=Math.Max(0,Math.Min(uint.MaxValue,LocalGoldExpansionRules.CarryLimit(actor,policy))-before.Gold);
                long refund=Math.Min(free,Convert.ToInt64(sql.Value("SELECT gold FROM s9a1_auction_refund WHERE recipient=@p0",actor.Id)));
                free-=refund;
                var payouts=sql.Read("SELECT id,proceeds FROM s9a1_auction_listing WHERE seller=@p0 AND proceeds>0 ORDER BY id",
                    r=>(Id:r.GetInt64(0),Amount:r.GetInt64(1)),actor.Id);
                var claims=new List<(long Id,long Amount)>();
                foreach(var sale in payouts)
                {
                    if(free==0)break;
                    long amount=Math.Min(free,sale.Amount);
                    claims.Add((sale.Id,amount));free-=amount;
                }
                var expired=sql.Read("""
                    SELECT id,template,quantity,total,expires,item FROM s9a1_auction_listing
                    WHERE seller=@p0 AND quantity>0 AND expires<=@p1 AND id NOT IN (SELECT listing FROM s9a1_auction_bid)
                    UNION ALL
                    SELECT listing,template,quantity,0,0,item FROM s9a1_auction_award WHERE recipient=@p0
                    """,r=>(Lot:ReadLot(r),Item:r.GetString(5)),actor.Id,AuctionNow());
                var returned=new List<LocalAuctionLot>();
                long gold=refund+claims.Sum(p=>p.Amount);
                next=gold==0?before:LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:gold));
                foreach(var (lot,json) in expired)
                {
                    var item=ReadEscrow(lot,json);
                    if(lot.Expires==0)item=AuctionPurchase(item,lot.Quantity);
                    try
                    {
                        next=LocalAssetMutations.PlanGrant(account,next,new LocalAssetGrant(item.Template,lot.Quantity,item.Attributes,item.Raw119,item.Detail));
                        returned.Add(lot);
                    }
                    catch(InvalidDataException)
                    {
                        // Keep unplaceable items in escrow for the next visit. Gold can still be collected.
                    }
                }
                if(gold==0&&returned.Count==0)return null;
                update=writer=>
                {
                    if(refund>0)
                    {
                        writer.Execute("DELETE FROM s9a1_auction_refund WHERE recipient=@p0 AND gold=@p1",actor.Id,refund);
                        if(writer.Value("SELECT changes()") is 0L)
                        {
                            writer.Execute("UPDATE s9a1_auction_refund SET gold=gold-@p1 WHERE recipient=@p0 AND gold>@p1",actor.Id,refund);
                            Changed(writer);
                        }
                    }
                    foreach(var (id,amount) in claims)
                    {
                        writer.Execute("UPDATE s9a1_auction_listing SET proceeds=proceeds-@p2 WHERE id=@p0 AND seller=@p1 AND proceeds>=@p2",id,actor.Id,amount);
                        Changed(writer);
                    }
                    foreach(var lot in returned)
                    {
                        if(lot.Expires==0)
                            writer.Execute("DELETE FROM s9a1_auction_award WHERE listing=@p0 AND recipient=@p1",lot.Id,actor.Id);
                        else writer.Execute("UPDATE s9a1_auction_listing SET quantity=0,total=0 WHERE id=@p0 AND seller=@p1 AND quantity=@p2 AND expires<=@p3",
                            lot.Id,actor.Id,lot.Quantity,AuctionNow());
                        Changed(writer);
                        if(lot.Expires!=0)LogAuction(writer,actor.Id,LocalAuctionLogKind.Expired,lot.Template,lot.Quantity,0,0,lot.Expires);
                    }
                    writer.Execute("DELETE FROM s9a1_auction_listing WHERE seller=@p0 AND quantity=0 AND proceeds=0",actor.Id);
                };
            }
            else
            {
                long id=action switch {LocalAuctionBuy p=>p.Id,LocalAuctionBid b=>b.Id,LocalAuctionCancel c=>c.Id,_=>0};
                var entry=sql.Read($"SELECT {AuctionColumns},l.seller,c.account {AuctionFrom} JOIN local_entry_characters c ON c.id=l.seller WHERE l.id=@p0 AND l.quantity>0",
                    r=>(Lot:ReadAuctionLot(r),Item:r.GetString(5),Seller:r.GetInt64(9),Account:r.GetString(10)),id).SingleOrDefault();
                var lot=entry.Lot??throw new InvalidDataException("Auction listing absent");
                if(web!=null&&(web.Item!=lot.Template||web.Quantity!=lot.Quantity||web.TotalPrice!=lot.Total))
                    throw new InvalidDataException("挂单数量或价格已变化，请重新查询。");
                var item=ReadEscrow(lot,entry.Item);
                bool botSeller=entry.Account==AuctionBotAccount;
                if(action is LocalAuctionCancel)
                {
                    if(entry.Seller!=actor.Id||lot.Bidder!=0)throw new InvalidDataException("Cannot cancel this listing");
                }
                else if(entry.Account==account.Account||lot.Expires<=AuctionNow()||!(botSeller?AuctionBotBuyable(item,policy):Auctionable(item,policy,lot.Expires)))
                    throw new InvalidDataException("Auction item unavailable or belongs to this account");
                if(action is LocalAuctionBid offer)
                {
                    if(offer.Template!=lot.Template||offer.Amount is 0 or >int.MaxValue||offer.Amount>lot.Total
                        ||offer.Amount<=lot.Bid||offer.Amount<lot.Opening||offer.Amount!=lot.Total&&lot.Opening==0)
                        throw new InvalidDataException("Invalid auction bid");
                    if(offer.Amount==lot.Total)action=new LocalAuctionBuy(id,offer.Template,lot.Quantity,lot.Total);
                }
                // The same bidder only pays the increase. A replacement bidder pays the
                // full amount, and the previous hold is returned once in this transaction.
                uint credit=lot.Bidder==actor.Id?lot.Bid:0;
                if(action is LocalAuctionBid bid)
                {
                    next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:(long)credit-bid.Amount));
                    update=writer=>
                    {
                        writer.Execute("""
                            UPDATE s9a1_auction_bid SET amount=@p0,bidder=@p1
                            WHERE listing=@p2 AND amount=@p3 AND IFNULL(bidder,0)=@p4 AND opening=@p5
                              AND EXISTS(SELECT 1 FROM s9a1_auction_listing WHERE id=@p2 AND expires>@p6 AND quantity=@p7 AND total=@p8)
                            """,bid.Amount,actor.Id,id,lot.Bid,lot.Bidder,lot.Opening,AuctionNow(),lot.Quantity,lot.Total);
                        Changed(writer);
                        LogAuction(writer,actor.Id,LocalAuctionLogKind.Bid,lot.Template,lot.Quantity,bid.Amount,0,AuctionNow());
                        if(credit==0)RefundBid(writer,lot);
                    };
                }
                else
                {
                    uint count=lot.Quantity,paid=0;
                    if(action is LocalAuctionBuy buy)
                    {
                        if(buy.Template!=lot.Template||lot.Total==uint.MaxValue||buy.Quantity==0||buy.Quantity>lot.Quantity
                            ||lot.Bidder!=0&&buy.Quantity!=lot.Quantity||lot.Price(buy.Quantity)!=buy.Quote)
                            throw new InvalidDataException("Auction quote no longer matches");
                        count=buy.Quantity;paid=buy.Quote;
                    }
                    if(action is LocalAuctionBuy)
                    {
                        // 拍卖成交不直接塞进背包：按原托管实例（保留封装/强化等）寄到买家邮箱。
                        long mailNow=AuctionNow();
                        string mailKey=$"auction-buy:{lot.Id}:{actor.Id}:{lot.Quantity}:{lot.Total}";
                        var mailItem=AuctionPurchase(item,count);
                        var delivery=LocalMailboxRules.DeliverAuction(actor.Id,actor.Gameplay.Mailbox,mailKey,"拍卖行购买",mailItem,checked((uint)mailNow));
                        if(!delivery.Created)throw new InvalidDataException("Auction mail already delivered");
                        resultActor=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}};
                        next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:(long)credit-paid),receipt);
                    }
                    else
                    {
                        // 撤单：物品直接返还卖家背包（保持既有行为）。
                        next=LocalAssetMutations.PlanChange(account,before,[],[new(item.Template,count,item.Attributes,item.Raw119,item.Detail)],new(Gold:(long)credit-paid),receipt);
                    }
                    update=writer=>
                    {
                        long now=AuctionNow();
                        // 机器人卖家没有角色钱包：成交金币直接消耗，不挂 proceeds，售完即删挂牌。
                        // 成交另记一条机器人销售流水，由机器人下次 tick 调高该物品的调价倍率。
                        uint sellerProceeds=botSeller?0u:paid;
                        writer.Execute("""
                            UPDATE s9a1_auction_listing SET quantity=quantity-@p3,total=@p4,proceeds=proceeds+@p8
                            WHERE id=@p0 AND quantity=@p1 AND total=@p2 AND (@p5=0 OR expires>@p6)
                              AND IFNULL((SELECT amount FROM s9a1_auction_bid WHERE listing=@p0),0)=@p7
                            """,lot.Id,lot.Quantity,lot.Total,count,paid==0?0:lot.Total-paid,paid,now,lot.Bid,sellerProceeds);
                        Changed(writer);
                        if(credit==0)RefundBid(writer,lot);
                        if(count==lot.Quantity)writer.Execute("DELETE FROM s9a1_auction_bid WHERE listing=@p0",id);
                        else if(lot.Opening!=0)
                            writer.Execute("UPDATE s9a1_auction_bid SET opening=MAX(1,opening*@p1/@p2) WHERE listing=@p0",id,lot.Quantity-count,lot.Quantity);
                        if(paid!=0)RecordSale(writer,id,lot.Template,count,paid,now);
                        LogAuction(writer,actor.Id,paid==0?LocalAuctionLogKind.Refund:LocalAuctionLogKind.Buy,lot.Template,count,paid,0,now);
                        if(paid!=0&&!botSeller)LogAuction(writer,entry.Seller,LocalAuctionLogKind.Sell,lot.Template,count,paid,0,now);
                        if(botSeller&&paid!=0)
                            writer.Execute("INSERT INTO s9a1_auction_bot_sales(template,quantity,paid,at,processed) VALUES(@p0,@p1,@p2,@p3,0)",
                                lot.Template,count,paid,now);
                        writer.Execute("DELETE FROM s9a1_auction_listing WHERE id=@p0 AND quantity=0 AND proceeds=0",lot.Id);
                    };
                }
            }
        }
        return await PrepareGameplayChangeCore(account,before,resultActor,next,null,token,webTarget:target,onWrite:update);
    }

    private static LocalItemAsset ReadEscrow(LocalAuctionLot lot,string json)
    {
        var item=JsonSerializer.Deserialize<LocalItemAsset>(json)??throw new InvalidDataException("Auction escrow absent");
        if(item.Template.TemplateId!=lot.Template||item.Count<lot.Quantity||item.Template.Kind!=LocalItemKind.Stackable&&lot.Quantity!=1)
            throw new InvalidDataException("Auction escrow no longer matches the listing");
        return item;
    }
}
