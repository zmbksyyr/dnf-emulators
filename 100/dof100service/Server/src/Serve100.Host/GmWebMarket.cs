using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal static object ReadMarket(SqliteConnection db,SqliteTransaction tx,long cid,long uid,NameValueCollection query,bool writable=false)
    {
        int venue=query["venue"] switch
        {
            null or "auction"=>1,"stall"=>0,
            _=>throw new InvalidDataException("请选择拍卖或摆摊。")
        };
        bool mine=query["mine"] switch
        {
            null or "false"=>false,"true"=>true,
            _=>throw new InvalidDataException("请选择市场在售或当前角色挂单。")
        };
        if(!uint.TryParse(query["item"]??"0",NumberStyles.None,CultureInfo.InvariantCulture,out uint item))
            throw new InvalidDataException("物品 ID 无效。");
        if(!int.TryParse(query["offset"]??"0",NumberStyles.None,CultureInfo.InvariantCulture,out int offset))
            throw new InvalidDataException("挂单分页位置无效。");

        // Expired listings remain visible to their owner. Do not expose serialized item state or seller IDs.
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string scope=mine?"account_id=@p1 AND character_id=@p2":"expires>@p3";
        string filter=item==0?"":"AND template=@p4";
        using var exists=Command(db,tx,"SELECT 1 FROM sqlite_schema WHERE name='s9a1_auction_listing'");
        // Local roster IDs and native character IDs need not match. Resolve the
        // current account through the native character, including after transfer.
        string escrow=venue==1&&exists.ExecuteScalar() is 1L?"""
            UNION ALL
            SELECT l.id,1,COALESCE(c.account_id,0),COALESCE(c.id,0),l.template,l.quantity,l.total/l.quantity,l.expires,l.total,
                COALESCE(b.bidder,0)<>0
            FROM s9a1_auction_listing l JOIN s9a1_local_entry_characters s ON s.id=l.seller
            LEFT JOIN s9a1_roster r ON r.local_id=l.seller
            LEFT JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
            LEFT JOIN s9a1_auction_bid b ON b.listing=l.id
            WHERE l.quantity>0 AND (c.id IS NOT NULL OR s.account=@p6)
            """:"";
        using var cmd=Command(db,tx,$"""
            WITH offers AS (
                SELECT id,venue,account_id,character_id,template,quantity,unit_price,expires,NULL AS total,0 AS has_bid FROM native_market_listing
                {escrow}
            )
            SELECT id,template,quantity,unit_price,expires,account_id=@p1,total,has_bid FROM offers
            WHERE venue=@p0 AND quantity>0 AND {scope} {filter}
            ORDER BY id DESC,total IS NULL LIMIT 51 OFFSET @p5
            """,venue,uid,cid,now,(long)item,offset,Serve100.Infrastructure.Storage.SqliteStateStore.AuctionBotAccount);
        using var rows=cmd.ExecuteReader();
        var offers=new List<object>();
        bool canWrite=writable&&venue==1;
        while(rows.Read())
        {
            long template=rows.GetInt64(1),quantity=rows.GetInt64(2),price=rows.GetInt64(3),expires=rows.GetInt64(4);
            if(template is <=0 or >uint.MaxValue||quantity>uint.MaxValue||price>uint.MaxValue||expires>253402300799)
                throw new InvalidDataException("挂单数据超出可显示范围。");
            bool native=rows.IsDBNull(6);
            bool hasBid=rows.GetBoolean(7);
            bool editable=canWrite&&!native&&(mine?!hasBid:!rows.GetBoolean(5)&&rows.GetInt64(6)!=uint.MaxValue);
            offers.Add(new {id=(native?"":"auction-")+rows.GetInt64(0).ToString(CultureInfo.InvariantCulture),item=template,quantity,editable,hasBid,
                unitPrice=price,totalPrice=native?(long?)null:rows.GetInt64(6),expiresAt=expires,mine=rows.GetBoolean(5)});
        }
        return new {now,offers,readOnly=!canWrite,canWrite,editable=canWrite,localAuction=writable};
    }

    internal static LocalGmAuctionCommand ParseMarket(string account,ushort character,JsonElement input)
    {
        if(Text(input,"venue")!="auction")throw new InvalidDataException("本服摆摊记录仅供查询。");
        if(!Guid.TryParse(Text(input,"requestId"),out var request)||request==Guid.Empty||
            !long.TryParse(Text(input,"revision"),NumberStyles.None,CultureInfo.InvariantCulture,out var revision))
            throw new InvalidDataException("请刷新拍卖挂单后重试。");
        uint U(string key)=>Number(input,key,-1) is >=0 and <=uint.MaxValue?(uint)Number(input,key):throw new InvalidDataException("拍卖参数无效。");
        var action=Text(input,"action");
        if(action=="offer")
        {
            if(Number(input,"list",-1)!=0||U("slot")>ushort.MaxValue||!Guid.TryParse(Text(input,"instance"),out var instance)||instance==Guid.Empty)
                throw new InvalidDataException("请选择普通背包中的可交易物品。");
            return new(account,character,request,revision,action,U("item"),U("count"),U("unitPrice"),(ushort)U("slot"),instance);
        }
        if(action is not ("buy" or "withdraw")||Text(input,"listingId") is not {} listing||
            !listing.StartsWith("auction-",StringComparison.Ordinal)||
            !long.TryParse(listing.AsSpan(8),NumberStyles.None,CultureInfo.InvariantCulture,out long id)||id<=0)
            throw new InvalidDataException("只能操作本服拍卖行的挂单。");
        return new(account,character,request,revision,action,U("item"),U("count"),U("unitPrice"),
            ListingId:id,Quantity:U("quantity"),TotalPrice:U("totalPrice"));
    }

    private async Task<IResult> EditMarket(long local,JsonElement input,CancellationToken token)
    {
        if(local>ushort.MaxValue||ReadCharacter(local) is not {} row)return NotFound();
        var op=ParseMarket(row.Account,(ushort)local,input);
        var (result,notified)=await operators.EditMarketAsync(op,token);
        if(result.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return Error(result.Reason switch
            {
                "Auction requires a transferable inventory item and valid prices"=>"请检查物品数量、锁定状态和交易限制。",
                "Wallet funds are insufficient or overflow"=>"金币不足或超出上限。",
                "Cannot cancel this listing"=>"只能取回当前角色未被竞价的挂单。",
                "Auction item unavailable or belongs to this account"=>"挂单已失效或属于本账号。",
                "Auction listing changed" or "Auction listing absent" or "Auction quote no longer matches"=>"挂单已变化，请重新查询。",
                {Length:>0} reason when reason[0]>127=>reason,
                _=>"拍卖操作未成功，请核对物品、背包空间与挂单状态。"
            },409);
        string message=op.Action switch{"offer"=>"已上架，挂单有效期 24 小时。","withdraw"=>"已取回至背包。",_=>"购买成功，物品已发至邮箱。"};
        if(!notified)message+="客户端未同步，请重新选择角色查看。";
        return JsonResult(new {success=true,replay=result.Result==LocalGmStatus.Replay,message});
    }
}
