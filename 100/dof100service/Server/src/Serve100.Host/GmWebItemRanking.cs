using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    // 排行只查数量，不给每个物品重复读取角色、邮箱和槽位。分页在同一短时快照内完成。
    internal sealed record ItemRank(long Id,string Name,int Rarity,int Characters,long Bag,long Storage,
        long Equipped,long AccountVault,long Mail)
    {
        public long Total=>Bag+Storage+Equipped+AccountVault+Mail;
    }

    private sealed record Holdings(object? Item, object Summary, object[] Characters, object[] Accounts, object[] Mails)
    {
        public IResult Page(string query,List<object> matches,IQueryCollection? args)
        {
            int limit=args is null ? int.MaxValue : Limit(args);
            object[] Slice(object[] values,string key)=>args is null ? values :
                values.Skip(Position(args,key)).Take(limit).ToArray();
            var characters=Slice(Characters,"characterOffset");
            var accounts=Slice(Accounts,"accountOffset");
            var counts=new {characters=Characters.Length,accounts=Accounts.Length,mails=Mails.Length};
            if(Item is null) return JsonResult(new {success=true,totals=Summary,characters,accounts,counts});
            return JsonResult(new {success=true,query,item=Item,matches,summary=Summary,characters,
                accountVault=accounts,mails=Slice(Mails,"mailOffset"),counts});
        }
    }

    private static int Limit(IQueryCollection args)=>int.TryParse(args["limit"],out int value)?Math.Clamp(value,1,100):10;
    private static int Position(IQueryCollection args,string key)=>int.TryParse(args[key],out int value)?Math.Max(0,value):0;
    private readonly object rankSync=new(), reportSync=new();
    private (long Until,ItemRank[] Rows)? ranking;
    private (long Until,long Id,Holdings Data)? report;

    private IResult ItemReportPage(HttpContext context,long id,string q,List<object> matches,Func<Holdings> read)
    {
        var args=context.Request.Query;
        // 旧接口保留全量返回。分页窗口仅保留最近查看的一个物品或金币明细。
        if(!args.ContainsKey("limit")) return read().Page(q,matches,null);
        Holdings data;
        lock(reportSync)
        {
            if(report is {} hit&&hit.Id==id&&hit.Until>Environment.TickCount64&&args["refresh"]!="1") data=hit.Data;
            else
            {
                data=read();
                report=(Environment.TickCount64+20000,id,data);
            }
        }
        return data.Page(q,matches,args);
    }

    private async Task<IResult> ItemRankingAsync(HttpContext context)
    {
        if(!NativeEditing)return Error("道具排行仅在当前 players.sqlite3 模式可用。",501,true);
        var args=context.Request.Query;
        var catalog=await CatalogByIdAsync();
        int offset=Position(args,"offset"), limit=Limit(args);
        ItemRank[] rows;
        lock(rankSync)
        {
            if(ranking is {} hit&&hit.Until>Environment.TickCount64&&args["refresh"]!="1") rows=hit.Rows;
            else
            {
                using var db=Open();
                rows=RankItems(db,catalog);
                ranking=(Environment.TickCount64+20000,rows);
            }
        }
        string q=args["q"].ToString().Trim();
        if(q.Length>0)
        {
            bool exact=long.TryParse(q,out long id);
            rows=rows.Where(r=>exact?r.Id==id:r.Name.Contains(q,StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return JsonResult(new {total=rows.Length,items=rows.Skip(offset).Take(limit).ToArray()});
    }

    internal static ItemRank[] RankItems(SqliteConnection db,IReadOnlyDictionary<long,GmCatalogItem> catalog)
    {
        using var tx=db.BeginTransaction(deferred:true);
        // data 对堆叠物是数量，对装备是属性。共享材料和当前邮箱附件直接记录实际数量。
        using var cmd=Command(db,tx,$"""
            {ItemQuerySources(db,tx)},
            inventory AS (
                SELECT i.template id,COUNT(DISTINCT r.cid) holders,
                    SUM(CASE WHEN i.list=0 THEN MAX(0,i.data) ELSE 0 END) bag,
                    SUM(CASE WHEN i.list=2 THEN MAX(0,i.data) ELSE 0 END) storage,
                    SUM(CASE WHEN i.list=3 THEN MAX(0,i.data) ELSE 0 END) equipped,
                    COUNT(*) FILTER(WHERE i.list=0) bag_slots,
                    COUNT(*) FILTER(WHERE i.list=2) storage_slots,
                    COUNT(*) FILTER(WHERE i.list=3) equipped_slots
                FROM native_item i JOIN roles r ON r.cid=i.character_id
                WHERE i.template>0 AND i.list IN (0,2,3) GROUP BY i.template
            ),
            outside AS (
                SELECT v.template id,0 source,MAX(0,v.data) qty FROM native_account_vault_item v
                JOIN accounts a ON a.uid=v.account_id
                UNION ALL SELECT c.template,1,MAX(0,c.amount) FROM native_account_common_item c JOIN accounts a ON a.uid=c.account_id
                UNION ALL SELECT template,2,data FROM legacy_mail
                UNION ALL SELECT json_extract(t.value,'$.Asset.Template.TemplateId'),3,json_extract(t.value,'$.Asset.Count')
                FROM letters l JOIN json_each(l.letter,'$.Attachments') t
                WHERE json_extract(t.value,'$.Claimed')=0
                    AND COALESCE(json_extract(t.value,'$.Asset.Attributes.ExpiresAt'),@p0+1)>@p0
            ),
            extra AS (
                SELECT id,SUM(qty) FILTER(WHERE source IN (0,1)) vault,COUNT(*) FILTER(WHERE source=0) vault_slots,
                    SUM(qty) FILTER(WHERE source=1) common,SUM(qty) FILTER(WHERE source IN (2,3)) mail,
                    COUNT(*) FILTER(WHERE source=2) legacy_slots,SUM(qty) FILTER(WHERE source=3) current_mail
                FROM outside WHERE id>0 GROUP BY id
            )
            SELECT k.id,i.holders,i.bag,i.storage,i.equipped,i.bag_slots,i.storage_slots,i.equipped_slots,
                e.vault,e.vault_slots,e.common,e.mail,e.legacy_slots,e.current_mail
            FROM (SELECT id FROM inventory UNION SELECT id FROM extra) k
            LEFT JOIN inventory i ON i.id=k.id LEFT JOIN extra e ON e.id=k.id
            """,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var reader=cmd.ExecuteReader();
        var rows=new List<ItemRank>();
        long Value(int index)=>reader.IsDBNull(index)?0:reader.GetInt64(index);
        while(reader.Read())
        {
            long id=Value(0);
            if(!catalog.TryGetValue(id,out var item)) continue;
            bool stack=item.Kind=="stackable";
            int start=stack?2:5;
            var row=new ItemRank(id,DisplayName(item),item.Rarity,(int)Value(1),Value(start),Value(start+1),Value(start+2),
                stack?Value(8):Value(9)+Value(10),stack?Value(11):Value(12)+Value(13));
            if(row.Total>0)rows.Add(row);
        }
        return rows.OrderByDescending(x=>x.Total).ThenBy(x=>x.Id).ToArray();
    }
}
