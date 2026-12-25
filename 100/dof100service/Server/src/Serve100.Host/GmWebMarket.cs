using System.Collections.Specialized;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal static object ReadMarket(SqliteConnection db,SqliteTransaction tx,long cid,long uid,NameValueCollection query)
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
            SELECT l.id,1,c.account_id,c.id,l.template,l.quantity,l.total/l.quantity,l.expires,l.total
            FROM s9a1_auction_listing l JOIN s9a1_roster r ON r.local_id=l.seller
            JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
            WHERE l.quantity>0
            """:"";
        using var cmd=Command(db,tx,$"""
            WITH offers AS (
                SELECT id,venue,account_id,character_id,template,quantity,unit_price,expires,NULL AS total FROM native_market_listing
                {escrow}
            )
            SELECT id,template,quantity,unit_price,expires,account_id=@p1,total FROM offers
            WHERE venue=@p0 AND quantity>0 AND {scope} {filter}
            ORDER BY id DESC,total IS NULL LIMIT 51 OFFSET @p5
            """,venue,uid,cid,now,(long)item,offset);
        using var rows=cmd.ExecuteReader();
        var offers=new List<object>();
        while(rows.Read())
        {
            long template=rows.GetInt64(1),quantity=rows.GetInt64(2),price=rows.GetInt64(3),expires=rows.GetInt64(4);
            if(template is <=0 or >uint.MaxValue||quantity>uint.MaxValue||price>uint.MaxValue||expires>253402300799)
                throw new InvalidDataException("挂单数据超出可显示范围。");
            bool native=rows.IsDBNull(6);
            offers.Add(new {id=(native?"":"auction-")+rows.GetInt64(0).ToString(CultureInfo.InvariantCulture),item=template,quantity,
                unitPrice=price,totalPrice=native?(long?)null:rows.GetInt64(6),expiresAt=expires,mine=rows.GetBoolean(5)});
        }
        return new {now,offers,readOnly=true,canWrite=false,editable=false};
    }
}
