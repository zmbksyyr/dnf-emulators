#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial record MaterialMarketOrderR30
{
    public string Search { get; init; }="";
    internal static MaterialMarketOrderR30 FindByName(byte[] title)
    {
        if(title.Length>48) return new("help");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            var p=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)
                .GetString(title).Split(' ',4,StringSplitOptions.RemoveEmptyEntries);
            if (p.Length==4 && int.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out var page) &&
                page is >=1 and <=1000000 && p[3].Trim() is {Length: >=1 and <=24} term && !term.Any(char.IsControl))
                return new("find",page) {Search=term};
        }
        catch(DecoderFallbackException) { }
        return new("help");
    }
}

public sealed partial class Cn110MaterialMarketR30
{
    public Func<uint,string?>? MaterialName { get; set; }
    public const string HistoryDdl="""
        CREATE TABLE IF NOT EXISTS cn110_market_trade_r32(
          listing INTEGER PRIMARY KEY, item INTEGER NOT NULL, quantity INTEGER NOT NULL CHECK(quantity>0),
          price INTEGER NOT NULL CHECK(price>0 AND quantity*price<=400000000), traded INTEGER NOT NULL,
          related INTEGER NOT NULL CHECK(related IN(0,1)));
        CREATE INDEX IF NOT EXISTS cn110_market_trade_item_r32 ON cn110_market_trade_r32(item,traded DESC,listing DESC);
        """;
    private const long Window=30L*86400;
    private const string AddTrade="""
        INSERT INTO cn110_market_trade_r32(listing,item,quantity,price,traded,related)
        VALUES($listing,$asset,$sold,$unit,$now,$related)
        """;
    private const string Prices="""
        SELECT count(*),coalesce(sum(quantity),0),coalesce(sum(quantity*price),0)
        FROM cn110_market_trade_r32 WHERE item=$asset AND traded BETWEEN $since AND $now AND related=0
        """;
    private const string Trades="""
        SELECT listing,quantity,price,related FROM cn110_market_trade_r32
        WHERE item=$asset AND traded BETWEEN $since AND $now ORDER BY traded DESC,listing DESC LIMIT 3 OFFSET $offset
        """;

    // Called after both native mails succeeded and before deleting the live offer in the same transaction.
    private static void RecordTrade(SqliteCommand q,Offer offer,long buyerAccount)
    {
        q.Parameters.AddWithValue("$listing",offer.Id);q.Parameters.AddWithValue("$asset",(long)offer.Item);
        q.Parameters.AddWithValue("$sold",offer.Count);q.Parameters.AddWithValue("$unit",offer.Price);
        q.Parameters.AddWithValue("$related",offer.Account==buyerAccount?1:0);
        q.CommandText=AddTrade;q.ExecuteNonQuery();
    }

    private (string Text,bool Refresh) Browse(long account,long character,MaterialMarketOrderR30 order)
    {
        bool find=order.Verb=="find";
        if ((find && (order.Search.Length is <1 or >24 || order.Id is <1 or >1000000)) ||
            (!find && (order.Id is <2 or >uint.MaxValue || !SqliteAccountMaterialStore.Contains((uint)order.Id))))
            return ("请输入共享材料物品号，或使用 #ah find 页码 关键词。",false);
        int page=find?(int)order.Id:order.Quantity;
        if(page is <1 or >1000000) return ("页码无效。",false);
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:true);using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        if((long)q.ExecuteScalar()! !=1) return ("角色已切换。",false);
        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        q.Parameters.AddWithValue("$now",now);q.Parameters.AddWithValue("$offset",(page-1)*3);
        var lines=new List<string>();
        if(order.Verb is "item" or "find")
        {
            var ids=find ? SqliteAccountMaterialStore.ItemIds.Where(id=>
                MaterialName?.Invoke(id)?.Contains(order.Search,StringComparison.OrdinalIgnoreCase)==true).ToArray()
                : new[]{(uint)order.Id};
            if(ids.Length==0) return ("当前材料目录没有匹配名称。",false);
            var terms=ids.Select((id,i)=>{string p="$m"+i;q.Parameters.AddWithValue(p,(long)id);return p;}).ToArray();
            q.CommandText=$"SELECT listing,item,quantity,price FROM cn110_material_market_r30 WHERE expires>$now AND item IN ({string.Join(",",terms)}) ORDER BY price,listing LIMIT 3 OFFSET $offset";
            using var r=q.ExecuteReader();
            while(r.Read())
            {
                uint item=checked((uint)r.GetInt64(1));
                string name=MaterialName?.Invoke(item)??item.ToString(CultureInfo.InvariantCulture);
                lines.Add($"#{r.GetInt64(0)} {name}({item})×{r.GetInt32(2)} 单价{r.GetInt32(3)}");
            }
            return (lines.Count==0?"本页没有在售挂单。":string.Join(" / ",lines),false);
        }
        q.Parameters.AddWithValue("$asset",order.Id);q.Parameters.AddWithValue("$since",now-Window);
        if(order.Verb=="price")
        {
            q.CommandText=Prices;using var r=q.ExecuteReader();r.Read();long units=r.GetInt64(1);
            return (units==0 ? "近30天没有跨账号成交，暂无均价。" :
                FormattableString.Invariant($"近30天跨账号成交{r.GetInt64(0)}笔、{units}个，数量加权单价{(decimal)r.GetInt64(2)/units:0.##}金币。"),false);
        }
        q.CommandText=Trades;using var trades=q.ExecuteReader();
        while(trades.Read())
            lines.Add($"#{trades.GetInt64(0)} {trades.GetInt32(1)}个×{trades.GetInt32(2)}金币"+(trades.GetInt32(3)!=0?"（同账号）":""));
        return (lines.Count==0?"近30天本页没有成交记录。":string.Join(" / ",lines),false);
    }
}
