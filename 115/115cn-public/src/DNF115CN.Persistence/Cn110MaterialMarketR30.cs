#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial record MaterialMarketOrderR30(string Verb, long Id=0, int Quantity=0, int Price=0, int Hours=0, long Ticket=0)
{
    public static MaterialMarketOrderR30? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#ah"u8) || title.Length>3 && title[3]!=32) return null;
        if (title.AsSpan().StartsWith("#ah find "u8)) return FindByName(title);
        if (title.Length>48 || title.Any(b=>b<32 || b>126)) return new("help");
        var p=Encoding.ASCII.GetString(title).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        long N(int i)=>i<p.Length && long.TryParse(p[i],NumberStyles.None,CultureInfo.InvariantCulture,out var n) ? n : -1;
        if (p.Length==1) return new("list",1);
        if (p.Length is 3 or 4 && p[1] is "item" or "trades" && N(2) is >1 and <=uint.MaxValue &&
            (p.Length==3 || N(3) is >=1 and <=1000000)) return new(p[1],N(2),p.Length==3 ? 1 : (int)N(3));
        if (p.Length==3 && p[1]=="price" && N(2) is >1 and <=uint.MaxValue) return new("price",N(2),1);
        if (p[1] is "list" or "mine" && (p.Length==2 || p.Length==3 && N(2) is >=1 and <=1000000)) return new(p[1],p.Length==2?1:N(2));
        if (p.Length==3 && p[1] is "buy" or "cancel" && N(2)>0) return new(p[1],N(2));
        if (p.Length==7 && p[1]=="sell" && N(2) is >1 and <=uint.MaxValue && N(3) is >0 and <=int.MaxValue && N(4) is >0 and <=400000000 && N(5) is 24 or 48 && N(6)>0)
            return new("sell",N(2),(int)N(3),(int)N(4),(int)N(5),N(6));
        return new("help");
    }
}

public sealed partial class Cn110MaterialMarketR30(SqliteConnectionFactory factory, TimeProvider clock, Func<uint,uint> tradableLimit)
{
    public const string Schema="""
        CREATE TABLE IF NOT EXISTS cn110_material_market_r30(
            listing INTEGER PRIMARY KEY AUTOINCREMENT, seller INTEGER NOT NULL REFERENCES character(character_id) ON DELETE RESTRICT,
            item INTEGER NOT NULL, quantity INTEGER NOT NULL CHECK(quantity>0), price INTEGER NOT NULL CHECK(price>0 AND quantity*price<=400000000),
            expires INTEGER NOT NULL, ticket INTEGER NOT NULL, UNIQUE(seller,ticket));
        CREATE INDEX IF NOT EXISTS cn110_material_market_exp_r30 ON cn110_material_market_r30(expires);
        CREATE TABLE IF NOT EXISTS cn110_market_ticket_r30(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
            ticket INTEGER NOT NULL CHECK(ticket>0));
        """;
    public static void EnsureTables(SqliteConnection db)
    {
        using var q=db.CreateCommand(); q.CommandText=Schema+HistoryDdl+TradeReplayDdlR88+ListingReplayDdlR89+RecoveryDdlR320; q.ExecuteNonQuery();
    }
    private sealed record Offer(long Id,long Seller,long Account,uint Item,int Count,int Price,long Expires);
    public (string Text,bool Refresh) Execute(long account,long character,MaterialMarketOrderR30 order)
    {
        if (order.Verb is "item" or "find" or "price" or "trades") return Browse(account,character,order);
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx; q.Parameters.AddWithValue("$a",account); q.Parameters.AddWithValue("$c",character);
        long now=clock.GetUtcNow().ToUnixTimeSeconds(); q.Parameters.AddWithValue("$now",now);
        int Write(string sql){q.CommandText=sql;return q.ExecuteNonQuery();}
        long Num(string sql){q.CommandText=sql;return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture);}
        if (Num("SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c")!=1) return ("角色已切换。",false);
        const string select="SELECT m.listing,m.seller,c.account_id,m.item,m.quantity,m.price,m.expires FROM cn110_material_market_r30 m JOIN character c ON c.character_id=m.seller ";
        List<Offer> Offers(string tail)
        {
            var result=new List<Offer>();q.CommandText=select+tail; using var r=q.ExecuteReader();
            while(r.Read()) result.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),checked((uint)r.GetInt64(3)),r.GetInt32(4),r.GetInt32(5),r.GetInt64(6)));
            return result;
        }
        bool Ship(long a,long c,MailAttachment item,string scope)
        {
            Guid req = new Guid(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"material-market:{scope}:{a}:{c}:{item.Item}:{item.Quantity}")).AsSpan(0, 16));
            return SqliteInventoryStore.QueueMail(db,tx,a,c,req,"拍卖行",[item],now,checked(now+30L*86400));
        }
        static MailAttachment Material(Offer o)
        {
            byte[] state=new byte[212]; BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2),o.Item);
            BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),checked((uint)o.Count)); return new(o.Item,(uint)o.Count,state,[],[]);
        }
        try
        {
            if (order.Verb is "list" or "mine")
            {
                if (order.Id is <1 or >1000000) return ("页码无效。",false);
                // Only the owner can trigger expiry mail. At most 20 rows per character, all in the same transaction.
                var expiredOffers=Offers("WHERE m.seller=$c AND expires<=$now ORDER BY listing LIMIT 20");
                int space=expiredOffers.Count==0 ? 0 : (int)Math.Max(0,100-Num("SELECT COUNT(*) FROM character_mail WHERE character_id=$c AND status=0 AND expires_at>$now"));
                foreach(var expired in expiredOffers.Take(space))
                {
                    if (!Ship(account,character,Material(expired),$"expire:{expired.Id}")) return ("到期退件未能寄出，请重试。",false);
                    q.Parameters.AddWithValue("$expired",expired.Id); Write("DELETE FROM cn110_material_market_r30 WHERE listing=$expired");q.Parameters.RemoveAt("$expired");
                }
                q.Parameters.AddWithValue("$offset",(order.Id-1)*3);
                var offers=Offers((order.Verb=="mine"?"WHERE m.seller=$c AND expires>$now ":"WHERE expires>$now ")+"ORDER BY listing LIMIT 3 OFFSET $offset");
                long ticket=Num("SELECT COALESCE((SELECT ticket FROM cn110_market_ticket_r30 WHERE character_id=$c),1)");
                string body=string.Join(" / ",offers.Select(l=>$"#{l.Id} 物品{l.Item}×{l.Count} 单价{l.Price}"));
                string pending=expiredOffers.Count>space ? $"邮箱已满，待退{expiredOffers.Count-space}单。" : "";
                tx.Commit(); return ($"拍卖第{order.Id}页：{(offers.Count==0?"无挂单":body)}。上架序号 {ticket}。{pending}",false);
            }
            if (order.Verb=="sell")
            {
                if(order.Id is <=1 or >uint.MaxValue || order.Quantity<=0 || order.Price<=0 || order.Hours is not (24 or 48) || order.Ticket is <=0 or long.MaxValue || (long)order.Price*order.Quantity>400000000)
                    return ("上架参数无效或总价超过4亿。",false);
                if (TryReplayListingR89(db,tx,account,character,order,out var listingReplay))
                {
                    tx.Commit();
                    return listingReplay;
                }
                uint item=(uint)order.Id;
                if(!SqliteAccountMaterialStore.Contains(item) || (uint)order.Quantity>tradableLimit(item)) return ("该物品无法作为可交易共享材料上架。",false);
                if(Num("SELECT count(*) FROM cn110_material_market_r30 WHERE seller=$c")>=20) return ("挂单已满，请先查看 mine 回收逾期材料。",false);
                Write("INSERT OR IGNORE INTO cn110_market_ticket_r30(character_id,ticket) VALUES($c,1)");q.Parameters.AddWithValue("$ticket",order.Ticket);
                if(Write("UPDATE cn110_market_ticket_r30 SET ticket=ticket+1 WHERE character_id=$c AND ticket=$ticket")!=1) return ("上架序号已失效，查看 mine 获取新序号。",false);
                q.Parameters.AddWithValue("$item",order.Id); q.Parameters.AddWithValue("$n",order.Quantity); q.Parameters.AddWithValue("$p",order.Price);
                q.Parameters.AddWithValue("$exp",checked(now+order.Hours*3600));
                if(Write("UPDATE account_material SET count=count-$n WHERE account_id=$a AND item_id=$item AND count>=$n")!=1) return ("可用共享材料不足。",false);
                Write("INSERT INTO cn110_material_market_r30(seller,item,quantity,price,expires,ticket) VALUES($c,$item,$n,$p,$exp,$ticket)");
                long id=Num("SELECT last_insert_rowid()");
                string listingResponse=$"共享材料已上架 #{id}。";
                SaveListingReceiptR89(db,tx,account,character,order,id,listingResponse,now);
                tx.Commit();return (listingResponse,true);
            }
            if(order.Verb is not ("buy" or "cancel")) return ("#ah list/mine [页]；find 页 关键词；item/trades 物品号 [页]；price 物品号；sell 物品号 数量 单价 24或48 序号；buy/cancel 挂单号",false);
            if (TryReplayTradeR88(db,tx,account,character,order,out var replayed))
            {
                tx.Commit();
                return replayed;
            }
            q.Parameters.AddWithValue("$id",order.Id);var offer=Offers("WHERE listing=$id").SingleOrDefault();
            if(offer==null) return ("挂单已结束。",false);
            if(order.Verb=="cancel")
            {
                if(offer.Seller!=character) return ("仅卖家可撤单。",false);
                if(!Ship(account,character,Material(offer),$"cancel:{offer.Id}")) return ("退件未能寄出。",false);
            }
            else
            {
                if(offer.Seller==character || offer.Expires<=now) return ("不能购买自己的挂单或已到期挂单。",false);
                if(tradableLimit(offer.Item)<(uint)offer.Count) return ("当前资源已不允许交易，卖家可撤单。",false);
                long total=checked((long)offer.Price*offer.Count); q.Parameters.AddWithValue("$total",total);
                if(Write("UPDATE character_wallet SET gold=gold-$total WHERE character_id=$c AND gold>=$total")!=1) return ("角色金币不足。",false);
                uint proceeds=checked((uint)(total-total*4/100));
                if(!Ship(account,character,Material(offer),$"buy-item:{offer.Id}") || !Ship(offer.Account,offer.Seller,MailAttachment.Gold(proceeds),$"buy-gold:{offer.Id}")) return ("交易邮件未能寄出，本次未成交。",false);
            }
            if(order.Verb=="buy") RecordTrade(q,offer,account);
            if(Write("DELETE FROM cn110_material_market_r30 WHERE listing=$id")!=1) return ("挂单已变化。",false);
            var response=(order.Verb=="buy"?"成交，物品及货款已分别寄出。":"撤单成功，材料已寄回。",order.Verb=="buy");
            SaveTradeReceiptR88(db,tx,account,character,order,response,now);
            tx.Commit(); return response;
        }
        catch(InvalidDataException ex) when(ex.Message=="Mailbox is full") { return ("交易邮箱已满，挂单与资产保留。",false); }
    }
}
