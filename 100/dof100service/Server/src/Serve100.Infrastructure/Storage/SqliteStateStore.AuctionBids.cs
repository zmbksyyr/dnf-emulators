using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed record LocalAuctionBid(long Id,uint Template,uint Amount):LocalAuctionAction;
public enum LocalAuctionLogKind:byte{Buy,Sell,Bid,Consign,Refund,Expired}
public sealed record LocalAuctionLogRow(LocalAuctionLogKind Kind,uint Template,uint Quantity,uint Gold,uint Cera,long At);
public sealed record LocalAuctionQuote(uint Price,uint[] Prices,uint[] Volumes);

public sealed partial class SqliteStateStore
{
    // A buyer's available balance excludes their entire standing bid. Refunds
    // and awards are collected under the recipient's own session lease.
    private volatile bool _auctionReady;
    private const string AuctionBidSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_auction_bid(
            listing INTEGER PRIMARY KEY REFERENCES s9a1_auction_listing(id) ON DELETE RESTRICT,
            opening INTEGER NOT NULL CHECK(opening>0),
            bidder INTEGER REFERENCES local_entry_characters(id) ON DELETE RESTRICT,
            amount INTEGER NOT NULL DEFAULT 0 CHECK(amount>=0),
            CHECK((bidder IS NULL AND amount=0) OR (bidder IS NOT NULL AND amount>=opening))
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_bidder ON s9a1_auction_bid(bidder);
        CREATE TABLE IF NOT EXISTS s9a1_auction_refund(
            recipient INTEGER PRIMARY KEY REFERENCES local_entry_characters(id) ON DELETE RESTRICT,
            gold INTEGER NOT NULL CHECK(gold>0)
        );
        CREATE TABLE IF NOT EXISTS s9a1_auction_award(
            listing INTEGER PRIMARY KEY,
            recipient INTEGER NOT NULL REFERENCES local_entry_characters(id) ON DELETE RESTRICT,
            template INTEGER NOT NULL, quantity INTEGER NOT NULL, item TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_award_owner ON s9a1_auction_award(recipient);
        CREATE TABLE IF NOT EXISTS s9a1_auction_history(
            listing INTEGER NOT NULL, template INTEGER NOT NULL, quantity INTEGER NOT NULL,
            paid INTEGER NOT NULL, settled INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_price ON s9a1_auction_history(template,settled);
        CREATE TABLE IF NOT EXISTS s9a1_auction_bot_sales(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            template INTEGER NOT NULL, quantity INTEGER NOT NULL,
            paid INTEGER NOT NULL, at INTEGER NOT NULL,
            processed INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS s9a1_auction_log(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            owner INTEGER NOT NULL REFERENCES local_entry_characters(id) ON DELETE CASCADE,
            kind INTEGER NOT NULL, template INTEGER NOT NULL, quantity INTEGER NOT NULL,
            gold INTEGER NOT NULL, cera INTEGER NOT NULL, at INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_log_owner ON s9a1_auction_log(owner,id);
        """;

    private long AuctionNow()=>OnlineClock.GetUtcNow().ToUnixTimeSeconds();

    private async Task OpenAuctionAsync(CancellationToken token)
    {
        if(_auctionReady)return;
        using var db=await OpenLocal(token);using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx,db is NativeStorageSql.PlayersConnection);
        sql.Execute(AuctionSchema);sql.Execute(AuctionBidSchema);sql.Execute(AuctionTraitsSchema);sql.Execute(AuctionGoldSchema);
        tx.CommitWrite();_auctionReady=true;
    }

    private static void RefundBid(Db sql,LocalAuctionLot lot)
    {
        if(lot.Bidder==0)return;
        sql.Execute("""
            INSERT INTO s9a1_auction_refund(recipient,gold) VALUES(@p0,@p1)
            ON CONFLICT(recipient) DO UPDATE SET gold=gold+excluded.gold
            """,lot.Bidder,lot.Bid);
    }

    private static void RecordSale(Db sql,long id,uint template,uint quantity,uint paid,long settled)
        =>sql.Execute("INSERT INTO s9a1_auction_history(listing,template,quantity,paid,settled) VALUES(@p0,@p1,@p2,@p3,@p4)",
            id,template,quantity,paid,settled);

    // 拍卖记录窗口显示角色最近 20 条，旧记录随新记录删除。
    private static void LogAuction(Db sql,long owner,LocalAuctionLogKind kind,uint template,uint quantity,long gold,long cera,long at)
    {
        sql.Execute("INSERT INTO s9a1_auction_log(owner,kind,template,quantity,gold,cera,at) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
            owner,(int)kind,template,quantity,gold,cera,at);
        sql.Execute("DELETE FROM s9a1_auction_log WHERE owner=@p0 AND id NOT IN (SELECT id FROM s9a1_auction_log WHERE owner=@p0 ORDER BY id DESC LIMIT 20)",owner);
    }
    public async Task<IReadOnlyList<LocalAuctionLogRow>> AuctionLogAsync(ushort owner,CancellationToken token)
    {
        await OpenAuctionAsync(token);
        using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
        return new Db(db,tx).Read("SELECT kind,template,quantity,gold,cera,at FROM s9a1_auction_log WHERE owner=@p0 ORDER BY id DESC LIMIT 20",
            r=>new LocalAuctionLogRow((LocalAuctionLogKind)r.GetInt32(0),(uint)r.GetInt64(1),(uint)r.GetInt64(2),(uint)r.GetInt64(3),(uint)r.GetInt64(4),r.GetInt64(5)),owner);
    }

    // A closed bid is crystallized once, independently of which participant
    // visits first. The winner's item survives the seller collecting all gold.
    private async Task SettleAuctionBidsAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token);using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx);
        long now=AuctionNow();
        foreach(var won in sql.Read("""
            SELECT l.seller,b.bidder,l.template,l.quantity,b.amount,l.expires FROM s9a1_auction_listing l
            JOIN s9a1_auction_bid b ON b.listing=l.id WHERE l.expires<=@p0 AND b.bidder IS NOT NULL
            """,r=>(Seller:r.GetInt64(0),Bidder:r.GetInt64(1),Template:(uint)r.GetInt64(2),Quantity:(uint)r.GetInt64(3),Paid:r.GetInt64(4),At:r.GetInt64(5)),now).ToArray())
        {
            LogAuction(sql,won.Seller,LocalAuctionLogKind.Sell,won.Template,won.Quantity,won.Paid,0,won.At);
            LogAuction(sql,won.Bidder,LocalAuctionLogKind.Buy,won.Template,won.Quantity,won.Paid,0,won.At);
        }
        sql.Execute("""
            INSERT INTO s9a1_auction_award(listing,recipient,template,quantity,item)
            SELECT l.id,b.bidder,l.template,l.quantity,l.item FROM s9a1_auction_listing l
            JOIN s9a1_auction_bid b ON b.listing=l.id WHERE l.expires<=@p0 AND b.bidder IS NOT NULL
            """,now);
        sql.Execute("""
            INSERT INTO s9a1_auction_history(listing,template,quantity,paid,settled)
            SELECT l.id,l.template,l.quantity,b.amount,l.expires FROM s9a1_auction_listing l
            JOIN s9a1_auction_bid b ON b.listing=l.id WHERE l.expires<=@p0 AND b.bidder IS NOT NULL
            """,now);
        sql.Execute("""
            UPDATE s9a1_auction_listing AS l SET quantity=0,total=0,proceeds=proceeds+b.amount
            FROM s9a1_auction_bid AS b WHERE b.listing=l.id AND l.expires<=@p0 AND b.bidder IS NOT NULL
            """,now);
        sql.Execute("DELETE FROM s9a1_auction_bid WHERE listing IN (SELECT id FROM s9a1_auction_listing WHERE expires<=@p0)",now);
        token.ThrowIfCancellationRequested();tx.CommitWrite();
    }

    public async Task<LocalAuctionQuote> AuctionQuoteAsync(uint template,CancellationToken token,bool gold=false)
    {
        await OpenAuctionAsync(token);
        if(!gold)await SettleAuctionBidsAsync(token);
        using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        long now=AuctionNow();
        long start=(now+28800)/86400*86400-28800-5*86400;
        uint[] prices=new uint[6],volumes=new uint[6];
        var history=sql.Read("""
            SELECT (settled-@p0)/86400,SUM(paid),SUM(quantity) FROM s9a1_auction_history
            WHERE template=@p1 AND settled>=@p0 AND settled<=@p2 AND (listing<0)=@p3 GROUP BY 1 ORDER BY 1
            """,r=>(Day:r.GetInt32(0),Paid:r.GetInt64(1),Count:r.GetInt64(2)),start,template,now,gold?1:0);
        foreach(var row in history)
        {
            prices[row.Day]=(uint)(row.Paid/row.Count);
            volumes[row.Day]=(uint)Math.Min(row.Count,uint.MaxValue);
        }
        uint current=history.Count>0?(uint)(history.Sum(x=>x.Paid)/history.Sum(x=>x.Count)):
            Convert.ToUInt32(sql.Value(gold?
                "SELECT MIN(price) FROM s9a1_auction_gold WHERE template=@p0 AND expires>@p1 AND sold=0":
                """
                SELECT MIN(total/quantity) FROM s9a1_auction_listing
                WHERE template=@p0 AND expires>@p1 AND quantity>0 AND total<4294967295
                """,template,now) is long asking?asking:0L);
        return new(current,prices,volumes);
    }
}
