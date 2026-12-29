using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public abstract record LocalGoldAction:LocalAuctionAction
{
    // 100CN gold market categories at 0x14381E3FA. These IDs are denomination
    // selectors. They must never be minted as inventory items.
    public static uint Tier(ushort category)=>category switch
    {
        >=40101 and <=40112=>2681725u+(uint)(category-40101),
        >=40113 and <=40115=>2683069u+(uint)(category-40113),
        _=>0
    };
    public static long Amount(uint tier)=>tier switch
    {
        >=2681725 and <=2681734=>(tier-2681724)*1_000_000L,
        2681735=>20_000_000,2681736=>30_000_000,
        2683069=>40_000_000,2683070=>50_000_000,2683071=>100_000_000,
        _=>throw new InvalidDataException("Unknown gold denomination")
    };
}
public sealed record LocalGoldList(uint Template,uint Price,uint Hours):LocalGoldAction;
public sealed record LocalGoldBuy(long Id,uint Template,uint Price):LocalGoldAction;
public sealed record LocalGoldCancel(long Id):LocalGoldAction;
public sealed record LocalGoldCollect:LocalGoldAction;

public sealed partial class SqliteStateStore
{
    private const string AuctionGoldSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_auction_gold(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            seller INTEGER NOT NULL REFERENCES local_entry_characters(id) ON DELETE RESTRICT,
            template INTEGER NOT NULL,price INTEGER NOT NULL CHECK(price>0),
            expires INTEGER NOT NULL,sold INTEGER NOT NULL DEFAULT 0 CHECK(sold IN (0,1))
        );
        CREATE INDEX IF NOT EXISTS s9a1_auction_gold_owner ON s9a1_auction_gold(seller,sold);
        """;

    public async Task<LocalAuctionPage> GoldPageAsync(ushort? seller,uint[] tiers,int offset,CancellationToken token)
    {
        await OpenAuctionAsync(token);
        long now=AuctionNow();
        using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        List<object?> args=[seller??now];
        string where=" FROM s9a1_auction_gold WHERE sold=0 AND "+(seller.HasValue?"seller=@p0":"expires>@p0");
        if(tiers.Length>0)
        {
            where+=" AND template IN ("+string.Join(',',Enumerable.Range(1,tiers.Length).Select(i=>"@p"+i))+")";
            args.AddRange(tiers.Cast<object>());
        }
        uint count=Convert.ToUInt32(sql.Value("SELECT COUNT(*)"+where,args.ToArray()));
        var rows=sql.Read($"SELECT id,template,1,price,expires {where} ORDER BY price,id LIMIT 60 OFFSET @p{args.Count}",
            ReadLot,[..args,offset]);
        return new(count,rows,now);
    }

    private async ValueTask<IPreparedLocalAssetsWrite?> PrepareGoldAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGoldAction action,ILocalPlayerMailPolicy policy,CancellationToken token)
    {
        var actor=account.Selected!;
        long gold=0,cera=0;
        Action<Db> update;
        static void Changed(Db db)
        {
            if(db.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Gold listing changed");
        }
        if(action is LocalGoldList sale)
        {
            gold=-LocalGoldAction.Amount(sale.Template);
            if(sale.Hours is not (24 or 48)||sale.Price is 0 or >int.MaxValue)
                throw new InvalidDataException("Invalid gold consignment");
            update=writer=>
            {
                writer.Execute("""
                    INSERT INTO s9a1_auction_gold(seller,template,price,expires)
                    SELECT @p0,@p1,@p2,@p3 WHERE (SELECT COUNT(*) FROM s9a1_auction_gold WHERE seller=@p0 AND sold=0)<60
                    """,actor.Id,sale.Template,sale.Price,AuctionNow()+sale.Hours*3600);
                Changed(writer);
                LogAuction(writer,actor.Id,LocalAuctionLogKind.Consign,sale.Template,1,LocalGoldAction.Amount(sale.Template),sale.Price,AuctionNow());
            };
        }
        else
        {
            using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx,db is NativeStorageSql.PlayersConnection);
            if(action is LocalGoldCollect)
            {
                var rows=sql.Read("""
                    SELECT id,template,price,sold FROM s9a1_auction_gold
                    WHERE seller=@p0 AND (sold=1 OR expires<=@p1) ORDER BY id
                    """,r=>(Id:r.GetInt64(0),Tier:checked((uint)r.GetInt64(1)),Price:r.GetInt64(2),Sold:r.GetBoolean(3)),actor.Id,AuctionNow());
                long free=Math.Max(0,Math.Min(uint.MaxValue,LocalGoldExpansionRules.CarryLimit(actor,policy))-before.Gold);
                List<(long Id,bool Sold)> claims=[];
                foreach(var row in rows)
                {
                    if(row.Sold)
                    {
                        if(row.Price>int.MaxValue-before.Cera-cera)continue;
                        cera+=row.Price;
                    }
                    else
                    {
                        long amount=LocalGoldAction.Amount(row.Tier);
                        if(amount>free-gold)continue;
                        gold+=amount;
                    }
                    claims.Add((row.Id,row.Sold));
                }
                if(claims.Count==0)return null;
                update=writer=>
                {
                    foreach(var (id,sold) in claims)
                    {
                        writer.Execute("DELETE FROM s9a1_auction_gold WHERE id=@p0 AND seller=@p1 AND sold=@p2 AND (sold=1 OR expires<=@p3)",
                            id,actor.Id,sold?1:0,AuctionNow());
                        Changed(writer);
                        if(!sold&&rows.Single(r=>r.Id==id) is var late)
                            LogAuction(writer,actor.Id,LocalAuctionLogKind.Expired,late.Tier,1,LocalGoldAction.Amount(late.Tier),late.Price,AuctionNow());
                    }
                };
            }
            else
            {
                long id=action is LocalGoldBuy p?p.Id:((LocalGoldCancel)action).Id;
                var row=sql.Read("""
                    SELECT g.id,g.template,1,g.price,g.expires,g.seller,c.account FROM s9a1_auction_gold g
                    JOIN local_entry_characters c ON c.id=g.seller WHERE g.id=@p0 AND g.sold=0
                    """,r=>(Lot:ReadLot(r),Seller:r.GetInt64(5),Account:r.GetString(6)),id).SingleOrDefault();
                var lot=row.Lot??throw new InvalidDataException("Gold consignment absent");
                gold=LocalGoldAction.Amount(lot.Template);
                if(action is LocalGoldBuy buy)
                {
                    if(row.Account==account.Account||buy.Price!=lot.Total||buy.Template!=lot.Template||lot.Expires<=AuctionNow())
                        throw new InvalidDataException("Gold quote no longer matches");
                    cera=-(long)lot.Total;
                    update=writer=>
                    {
                        long now=AuctionNow();
                        writer.Execute("UPDATE s9a1_auction_gold SET sold=1 WHERE id=@p0 AND sold=0 AND template=@p1 AND price=@p2 AND expires>@p3",
                            id,lot.Template,lot.Total,now);
                        Changed(writer);
                        RecordSale(writer,-id,lot.Template,1,lot.Total,now);
                        LogAuction(writer,row.Seller,LocalAuctionLogKind.Consign,lot.Template,1,gold,lot.Total,now);
                        LogAuction(writer,actor.Id,LocalAuctionLogKind.Buy,lot.Template,1,gold,lot.Total,now);
                    };
                }
                else
                {
                    if(row.Seller!=actor.Id)throw new InvalidDataException("Not the gold consignment owner");
                    update=writer=>
                    {
                        writer.Execute("DELETE FROM s9a1_auction_gold WHERE id=@p0 AND sold=0 AND seller=@p1",id,actor.Id);
                        Changed(writer);
                        LogAuction(writer,actor.Id,LocalAuctionLogKind.Refund,lot.Template,1,gold,lot.Total,AuctionNow());
                    };
                }
            }
        }
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:gold,Cera:cera));
        return await PrepareGameplayChangeCore(account,before,actor,next,null,token,onWrite:update);
    }
}
