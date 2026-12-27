#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110ScriptShopOrderR122(string Verb, long Listing = 0, uint Item = 0,
    int Count = 0, int Price = 0, long Request = 0)
{
    public static Cn110ScriptShopOrderR122? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#stall"u8) || title.Length > 64 || title.Any(b => b < 32 || b > 126)) return null;
        string[] p = Encoding.ASCII.GetString(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static long N(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (p.Length == 1 || (p.Length == 2 && p[1] == "list")) return new("list");
        if (p.Length == 6 && p[1] == "sell")
        {
            long item = N(p[2]), count = N(p[3]), price = N(p[4]), request = N(p[5]);
            if (item is > 1 and <= uint.MaxValue && count is > 0 and <= int.MaxValue &&
                price is > 0 and <= 400000000 && request > 0)
                return new("sell", Item: (uint)item, Count: (int)count, Price: (int)price, Request: request);
        }
        if (p.Length == 5 && p[1] == "buy")
        {
            long listing = N(p[2]), count = N(p[3]), request = N(p[4]);
            if (listing > 0 && count is > 0 and <= int.MaxValue && request > 0)
                return new("buy", listing, Count: (int)count, Request: request);
        }
        if (p.Length == 4 && p[1] == "cancel")
        {
            long listing = N(p[2]), request = N(p[3]);
            if (listing > 0 && request > 0) return new("cancel", listing, Request: request);
        }
        return new("help");
    }
}

public sealed partial class Cn110ScriptShopStoreR122(SqliteConnectionFactory factory, TimeProvider clock,
    Func<uint, uint> tradableLimit)
{
    public const string Ddl = """
CREATE TABLE IF NOT EXISTS cn110_script_shop_listing_r122(
 listing_id INTEGER PRIMARY KEY AUTOINCREMENT,
 seller_account INTEGER NOT NULL REFERENCES account(account_id) ON DELETE RESTRICT,
 seller_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE RESTRICT,
 item_id INTEGER NOT NULL,
 stock INTEGER NOT NULL CHECK(stock>=0),
 unit_price INTEGER NOT NULL CHECK(unit_price>0),
 created_at INTEGER NOT NULL,
 closed_at INTEGER);
CREATE TABLE IF NOT EXISTS cn110_script_shop_request_r122(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 request_id INTEGER NOT NULL,
 fingerprint TEXT NOT NULL,
 response TEXT NOT NULL,
 refresh INTEGER NOT NULL CHECK(refresh IN (0,1)),
 created_at INTEGER NOT NULL,
 PRIMARY KEY(account_id,request_id));
""";

    public static void EnsureTables(SqliteConnection db)
    {
        using var q = db.CreateCommand();
        q.CommandText = Ddl;
        q.ExecuteNonQuery();
    }

    public (string Text, bool Refresh) Execute(long account, long character, Cn110ScriptShopOrderR122 order)
    {
        if (order.Verb == "list") return List();
        if (order.Verb == "help") return ("#stall list；sell 物品 数量 单价 请求号；buy 挂单 数量 请求号；cancel 挂单 请求号", false);
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        if (Scalar("SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c") != 1)
            return ("角色已经切换。", false);

        string fingerprint = Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { Character = character, Order = order })));
        q.Parameters.AddWithValue("$request", order.Request);
        q.CommandText = "SELECT fingerprint,response,refresh FROM cn110_script_shop_request_r122 WHERE account_id=$a AND request_id=$request";
        using (var replay = q.ExecuteReader())
        {
            if (replay.Read())
            {
                if (!string.Equals(replay.GetString(0), fingerprint, StringComparison.Ordinal)) return ("请求号已用于其他交易。", false);
                return (replay.GetString(1), replay.GetInt32(2) != 0);
            }
        }

        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        q.Parameters.AddWithValue("$now", now);
        (string Text, bool Refresh) result;
        if (order.Verb == "sell") result = Sell();
        else if (order.Verb == "buy") result = Buy();
        else if (order.Verb == "cancel") result = Cancel();
        else return ("脚本商店命令无效。", false);
        SaveReceipt(result);
        tx.Commit();
        return result;

        (string, bool) Sell()
        {
            if (order.Count <= 0 || order.Price <= 0 || (long)order.Count * order.Price > 400000000L ||
                tradableLimit(order.Item) < (uint)order.Count || !SqliteAccountMaterialStore.Contains(order.Item))
                return ("物品、数量或价格不允许上架。", false);
            q.Parameters.AddWithValue("$item", (long)order.Item);
            q.Parameters.AddWithValue("$count", order.Count);
            q.Parameters.AddWithValue("$price", order.Price);
            if (Write("UPDATE account_material SET count=count-$count WHERE account_id=$a AND item_id=$item AND count>=$count") != 1)
                return ("卖家库存不足。", false);
            Write("INSERT INTO cn110_script_shop_listing_r122(seller_account,seller_character,item_id,stock,unit_price,created_at) VALUES($a,$c,$item,$count,$price,$now)");
            long id = Scalar("SELECT last_insert_rowid()");
            return ($"脚本商店挂单 #{id} 已上架。", true);
        }

        (string, bool) Buy()
        {
            q.Parameters.AddWithValue("$listing", order.Listing);
            q.CommandText = "SELECT seller_account,seller_character,item_id,stock,unit_price FROM cn110_script_shop_listing_r122 WHERE listing_id=$listing AND closed_at IS NULL";
            long sellerAccount, sellerCharacter; uint item; int stock, price;
            using (var row = q.ExecuteReader())
            {
                if (!row.Read()) return ("挂单不存在或已结束。", false);
                sellerAccount = row.GetInt64(0); sellerCharacter = row.GetInt64(1); item = checked((uint)row.GetInt64(2));
                stock = row.GetInt32(3); price = row.GetInt32(4);
            }
            if (sellerAccount == account || order.Count <= 0 || order.Count > stock || tradableLimit(item) < (uint)order.Count)
                return ("不能购买自己的挂单，或库存已经变化。", false);
            long total = checked((long)price * order.Count);
            q.Parameters.AddWithValue("$total", total);
            q.Parameters.AddWithValue("$seller", sellerCharacter);
            q.Parameters.AddWithValue("$item", (long)item);
            q.Parameters.AddWithValue("$count", order.Count);
            if (Write("UPDATE character_wallet SET gold=gold-$total WHERE character_id=$c AND gold>=$total") != 1)
                return ("买家金币不足。", false);
            if (Write("UPDATE character_wallet SET gold=gold+$total WHERE character_id=$seller AND gold<=4294967295-$total") != 1)
                return ("卖家金币已达上限。", false);
            if (Write("INSERT INTO account_material(account_id,item_id,count) VALUES($a,$item,$count) ON CONFLICT(account_id,item_id) DO UPDATE SET count=count+$count WHERE count<=2147483647-$count") != 1)
                return ("买家材料库存已达上限。", false);
            if (Write("UPDATE cn110_script_shop_listing_r122 SET stock=stock-$count,closed_at=CASE WHEN stock=$count THEN $now ELSE NULL END WHERE listing_id=$listing AND closed_at IS NULL AND stock>=$count") != 1)
                return ("挂单库存并发变化。", false);
            return ($"购买成功：物品{item}×{order.Count}，金币{total}已原子转移。", true);
        }

        (string, bool) Cancel()
        {
            q.Parameters.AddWithValue("$listing", order.Listing);
            q.CommandText = "SELECT item_id,stock FROM cn110_script_shop_listing_r122 WHERE listing_id=$listing AND seller_account=$a AND seller_character=$c AND closed_at IS NULL";
            uint item; int stock;
            using (var row = q.ExecuteReader())
            {
                if (!row.Read()) return ("仅卖家可以撤销有效挂单。", false);
                item = checked((uint)row.GetInt64(0)); stock = row.GetInt32(1);
            }
            q.Parameters.AddWithValue("$item", (long)item);
            q.Parameters.AddWithValue("$count", stock);
            if (stock > 0 && Write("INSERT INTO account_material(account_id,item_id,count) VALUES($a,$item,$count) ON CONFLICT(account_id,item_id) DO UPDATE SET count=count+$count WHERE count<=2147483647-$count") != 1)
                return ("卖家材料库存已达上限，挂单保持。", false);
            if (Write("UPDATE cn110_script_shop_listing_r122 SET stock=0,closed_at=$now WHERE listing_id=$listing AND closed_at IS NULL") != 1)
                return ("挂单并发变化。", false);
            return ("撤单成功，剩余材料已原子退回。", true);
        }

        void SaveReceipt((string Text, bool Refresh) response)
        {
            q.Parameters.AddWithValue("$hash", fingerprint);
            q.Parameters.AddWithValue("$response", response.Text);
            q.Parameters.AddWithValue("$refresh", response.Refresh ? 1 : 0);
            Write("INSERT INTO cn110_script_shop_request_r122(account_id,request_id,fingerprint,response,refresh,created_at) VALUES($a,$request,$hash,$response,$refresh,$now)");
        }
        int Write(string sql) { q.CommandText = sql; return q.ExecuteNonQuery(); }
        long Scalar(string sql) { q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture); }
    }

    private (string, bool) List()
    {
        using var db = factory.Open(); using var q = db.CreateCommand();
        q.CommandText = "SELECT listing_id,item_id,stock,unit_price FROM cn110_script_shop_listing_r122 WHERE closed_at IS NULL ORDER BY listing_id LIMIT 4";
        using var rows = q.ExecuteReader(); var text = new StringBuilder();
        while (rows.Read())
        {
            if (text.Length > 0) text.Append(" / ");
            text.AppendFormat(CultureInfo.InvariantCulture, "#{0} 物品{1}×{2} 单价{3}",
                rows.GetInt64(0), rows.GetInt64(1), rows.GetInt32(2), rows.GetInt32(3));
        }
        return ($"脚本商店：{(text.Length == 0 ? "暂无挂单" : text)}", false);
    }
}
