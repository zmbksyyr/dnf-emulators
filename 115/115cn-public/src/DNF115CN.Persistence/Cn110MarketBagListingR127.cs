#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110MarketBagOrderR127(int Slot,int Quantity,int Price,int Hours,long Ticket,long Request)
{
    public static Cn110MarketBagOrderR127? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#ah bagsell "u8)) return null;
        if (title.Length>96 || title.Any(b=>b<32 || b>126)) return new(-1,0,0,0,0,0);
        var p=Encoding.ASCII.GetString(title).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        long N(int i)=>i<p.Length && long.TryParse(p[i],NumberStyles.None,CultureInfo.InvariantCulture,out var n) ? n : -1;
        if (p.Length==8 && N(2) is >=0 and <=255 && N(3) is >0 and <=int.MaxValue &&
            N(4) is >0 and <=400000000 && N(5) is 24 or 48 && N(6)>0 && N(7)>0)
            return new((int)N(2),(int)N(3),(int)N(4),(int)N(5),N(6),N(7));
        return new(-1,0,0,0,0,0);
    }
}

public sealed partial class Cn110MarketBagListingR127(SqliteConnectionFactory factory,TimeProvider clock,Func<uint,uint> tradableLimit)
{
    public const string Schema="""
        CREATE TABLE IF NOT EXISTS cn110_market_bag_receipt_r127(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            request_id INTEGER NOT NULL CHECK(request_id>0),
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
            ticket INTEGER NOT NULL, slot INTEGER NOT NULL, instance_id INTEGER NOT NULL, item_id INTEGER NOT NULL,
            quantity INTEGER NOT NULL, price INTEGER NOT NULL, hours INTEGER NOT NULL, listing INTEGER NOT NULL,
            response TEXT NOT NULL, committed_at INTEGER NOT NULL,
            PRIMARY KEY(account_id,request_id));
        CREATE INDEX IF NOT EXISTS cn110_market_bag_receipt_character_r127
            ON cn110_market_bag_receipt_r127(character_id,committed_at DESC);
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var q=db.CreateCommand(); q.CommandText=Schema; q.ExecuteNonQuery();
    }

    public (string Text,bool Refresh) Execute(long account,long character,Cn110MarketBagOrderR127 order)
    {
        if(order.Slot<0 || order.Quantity<=0 || order.Price<=0 || order.Hours is not (24 or 48) ||
           order.Ticket<=0 || order.Request<=0 || (long)order.Quantity*order.Price>400000000)
            return ("用法：#ah bagsell 背包格 数量 单价 24或48 上架序号 请求号。",false);

        byte[] fingerprint=SHA256.HashData(Encoding.ASCII.GetBytes(
            $"r127|{character}|{order.Slot}|{order.Quantity}|{order.Price}|{order.Hours}|{order.Ticket}"));
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false); using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account); q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$request",order.Request); q.Parameters.AddWithValue("$fingerprint",fingerprint);

        q.CommandText="SELECT character_id,fingerprint,response FROM cn110_market_bag_receipt_r127 WHERE account_id=$a AND request_id=$request";
        using(var r=q.ExecuteReader())
        {
            if(r.Read())
            {
                bool exact=r.GetInt64(0)==character && CryptographicOperations.FixedTimeEquals((byte[])r[1],fingerprint);
                string replayResponse=exact ? r.GetString(2) : "请求号已被另一笔上架使用。";
                r.Close(); tx.Commit(); return (replayResponse,exact);
            }
        }

        q.CommandText="SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)!=1) return ("角色已切换。",false);
        q.CommandText="SELECT COUNT(*) FROM cn110_material_market_r30 WHERE seller=$c";
        if(Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture)>=20) return ("挂单已满，请先查看 mine。",false);

        q.Parameters.AddWithValue("$slot",order.Slot);
        q.CommandText="SELECT instance_id,item_id,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c AND space=0 AND slot=$slot";
        long instance; uint item; byte[] state,sockets,auxiliary,fusion; long suffix;
        using(var r=q.ExecuteReader())
        {
            if(!r.Read()) return ("该背包格没有物品。",false);
            instance=r.GetInt64(0); item=checked((uint)r.GetInt64(1)); state=(byte[])r[2]; sockets=(byte[])r[3];
            auxiliary=(byte[])r[4]; fusion=(byte[])r[5]; suffix=r.GetInt64(6);
        }
        if(state.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2))!=item ||
           sockets.Length!=0 || auxiliary.Length!=0 || fusion.Length!=0 || suffix!=0)
            return ("仅支持无附加数据的规范堆叠物，装备与定制物品不能由此入口上架。",false);
        uint owned=BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
        if(owned<(uint)order.Quantity || tradableLimit(item)<(uint)order.Quantity)
            return ("数量不足，或当前资源不允许该物品交易。",false);

        q.CommandText="INSERT OR IGNORE INTO cn110_market_ticket_r30(character_id,ticket) VALUES($c,1)"; q.ExecuteNonQuery();
        q.Parameters.AddWithValue("$ticket",order.Ticket);
        q.CommandText="UPDATE cn110_market_ticket_r30 SET ticket=ticket+1 WHERE character_id=$c AND ticket=$ticket";
        if(q.ExecuteNonQuery()!=1) return ("上架序号已失效，查看 mine 获取新序号。",false);

        q.Parameters.AddWithValue("$instance",instance); q.Parameters.AddWithValue("$item",item);
        q.Parameters.AddWithValue("$state",state); q.Parameters.AddWithValue("$sockets",sockets);
        q.Parameters.AddWithValue("$aux",auxiliary); q.Parameters.AddWithValue("$fusion",fusion); q.Parameters.AddWithValue("$suffix",suffix);
        if(owned==(uint)order.Quantity)
            q.CommandText="DELETE FROM character_item WHERE character_id=$c AND instance_id=$instance AND item_id=$item AND space=0 AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion AND avatar_suffix=$suffix";
        else
        {
            byte[] remaining=(byte[])state.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),owned-(uint)order.Quantity);
            q.Parameters.AddWithValue("$remaining",remaining);
            q.CommandText="UPDATE character_item SET state=$remaining WHERE character_id=$c AND instance_id=$instance AND item_id=$item AND space=0 AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion AND avatar_suffix=$suffix";
        }
        if(q.ExecuteNonQuery()!=1) return ("物品状态已变化，请刷新后重试。",false);

        long now=clock.GetUtcNow().ToUnixTimeSeconds();
        q.Parameters.AddWithValue("$n",order.Quantity); q.Parameters.AddWithValue("$p",order.Price);
        q.Parameters.AddWithValue("$exp",checked(now+order.Hours*3600));
        q.CommandText="INSERT INTO cn110_material_market_r30(seller,item,quantity,price,expires,ticket) VALUES($c,$item,$n,$p,$exp,$ticket)";
        q.ExecuteNonQuery(); q.CommandText="SELECT last_insert_rowid()"; long listing=Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture);
        string response=$"背包物品已上架 #{listing}（物品{item}×{order.Quantity}）。";
        q.Parameters.AddWithValue("$listing",listing); q.Parameters.AddWithValue("$hours",order.Hours);
        q.Parameters.AddWithValue("$response",response); q.Parameters.AddWithValue("$now",now);
        q.CommandText="""
            INSERT INTO cn110_market_bag_receipt_r127(account_id,request_id,character_id,fingerprint,ticket,slot,instance_id,item_id,quantity,price,hours,listing,response,committed_at)
            VALUES($a,$request,$c,$fingerprint,$ticket,$slot,$instance,$item,$n,$p,$hours,$listing,$response,$now)
            """;
        q.ExecuteNonQuery(); tx.Commit(); return (response,true);
    }
}
