using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapItemQuery(WebApplication web)
    {
        web.MapGet("/api/item-query", (Func<HttpContext, Task<IResult>>)ItemQueryAsync);
        web.MapGet("/api/item-query/gold", (HttpContext context) => ItemGoldQuery(context));
        web.MapGet("/api/item-query/ranking", (Func<HttpContext,Task<IResult>>)ItemRankingAsync);
    }

    private sealed class ItemHolder
    {
        public long? CharacterId;
        public string Cid = "";
        public string Name = "";
        public string AccountName = "";
        public string Uid = "";
        public int Level;
        public int Job;
        public bool Online;
        public long Bag;
        public long Storage;
        public long Equipped;
        public List<int> BagSlots = [];
        public List<int> StorageSlots = [];
        public List<int> EquippedSlots = [];
    }

    private async Task<IResult> ItemQueryAsync(HttpContext context)
    {
        if (!NativeEditing) return Error("道具查询仅在当前 players.sqlite3 模式可用。", 501, true);
        string q = (context.Request.Query["q"].FirstOrDefault() ?? "").Trim();
        if (q.Length == 0) return Error("请输入物品 ID 或名称。", 400);
        long id;
        GmCatalogItem? item = null;
        var matches = new List<object>();
        if (long.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) && parsed is > 0 and <= uint.MaxValue)
        {
            id = parsed;
            item = await CatalogItemAsync(id);
        }
        else
        {
            var names = await NamesAsync();
            var found = names.Where(pair => pair.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Value.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
                    : pair.Value.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ThenBy(pair => pair.Value.Length).ThenBy(pair => pair.Key).Take(20).ToArray();
            if (found.Length == 0) return Error($"未在物品目录找到包含“{q}”的物品。", 404);
            matches = found.Take(12).Select(pair => (object)new { id = pair.Key, name = pair.Value }).ToList();
            id = found[0].Key;
            item = await CatalogItemAsync(id);
        }
        if (item is null) return Error($"未在物品目录找到物品 #{id}。", 404);

        return ItemReportPage(context, id, q, matches, () =>
        {
            using var db = Open();
            return ReadItemHolders(db, operators.OnlineRoster().Online, item);
        });
    }

    // SQL 中保留原生 UID、CID。只用通过账号归属和建角流水核实的本服 ID 查询会话。
    // 已接管的角色以游戏当前邮箱为准，每个附件独立领取，金币按信件只计一次。
    private static string ItemQuerySources(SqliteConnection db,SqliteTransaction tx)
    {
        string actors=LocalTablePrefix(db,tx).Length==0?"""
            accounts AS (SELECT id uid,name account FROM account),
            roles AS (
                SELECT c.id cid,NULL local_id,a.uid,a.account,c.name,0 level,c.job,NULL gameplay,NULL gold
                FROM character c JOIN accounts a ON a.uid=c.account_id
            )
            """:"""
            accounts AS (
                SELECT a.id uid,COALESCE(la.account,a.name) account,la.account local_key
                FROM account a LEFT JOIN s9a1_accounts sa ON sa.native_id=a.id
                LEFT JOIN s9a1_local_entry_accounts la ON la.account=sa.local_key
            ),
            roles AS (
                SELECT c.id cid,lc.id local_id,a.uid,a.account,COALESCE(lc.name,c.name) name,
                    COALESCE(lc.level,0) level,COALESCE(lc.job,c.job) job,lc.gameplay_json gameplay,lc.gold
                FROM character c JOIN accounts a ON a.uid=c.account_id
                LEFT JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id
                LEFT JOIN s9a1_local_entry_characters lc ON lc.id=r.local_id AND lc.account=a.local_key
            )
            """;
        return $"""
            WITH {actors},
            letters AS (
                SELECT r.cid,r.local_id,r.uid,r.account,r.name,m.value letter
                FROM roles r JOIN json_each(r.gameplay,'$.Mailbox.Mails') m
                WHERE json_extract(m.value,'$.Deleted')=0
            ),
            legacy_mail AS (
                SELECT r.cid,r.local_id,r.uid,r.account,r.name,m.id,m.template,m.data,m.gold,m.expires_utc
                FROM native_mail m JOIN roles r ON r.cid=m.character_id AND r.uid=m.account_id
                WHERE r.local_id IS NULL AND m.claimed_utc IS NULL AND m.deleted_utc IS NULL
                    AND julianday(m.expires_utc)>julianday('now')
            )
            """;
    }

    internal static IResult QueryItemHolders(SqliteConnection db,Func<string,ushort,bool> isOnline,
        string q,GmCatalogItem item,List<object> matches)
        =>ReadItemHolders(db,isOnline,item).Page(q,matches,null);

    private static Holdings ReadItemHolders(SqliteConnection db,Func<string,ushort,bool> isOnline,GmCatalogItem item)
    {
        long id=item.Id;
        bool stackable=item.Kind=="stackable";
        using var tx=db.BeginTransaction(deferred:true);
        string sources=ItemQuerySources(db,tx);
        var holders=new Dictionary<long,ItemHolder>();
        using(var cmd=Command(db,tx,$"""
            {sources}
            SELECT r.cid,r.local_id,r.uid,r.account,r.name,r.level,r.job,i.list,i.slot,i.data
            FROM native_item i JOIN roles r ON r.cid=i.character_id
            WHERE i.template=@p0 AND i.list IN (0,2,3)
            ORDER BY r.cid,i.list,i.slot
            """,id))
        using(var reader=cmd.ExecuteReader())
        while(reader.Read())
        {
            long cid=reader.GetInt64(0);
            if(!holders.TryGetValue(cid,out var holder))
            {
                long? local=reader.IsDBNull(1)?null:reader.GetInt64(1);
                string account=reader.GetString(3);
                holders[cid]=holder=new ItemHolder
                {
                    CharacterId=local,Cid=cid.ToString(CultureInfo.InvariantCulture),
                    Uid=reader.GetInt64(2).ToString(CultureInfo.InvariantCulture),AccountName=account,
                    Name=reader.GetString(4),Level=reader.GetInt32(5),Job=reader.GetInt32(6),
                    Online=local is >0 and <=ushort.MaxValue&&isOnline(account,(ushort)local.Value)
                };
            }
            int list=reader.GetInt32(7),slot=reader.GetInt32(8);
            long count=stackable?Math.Max(0,reader.GetInt64(9)):1;
            if(list==0){holder.Bag+=count;holder.BagSlots.Add(slot);}
            else if(list==2){holder.Storage+=count;holder.StorageSlots.Add(slot);}
            else if(list==3){holder.Equipped+=count;holder.EquippedSlots.Add(slot);}
        }
        var characters=holders.Values.OrderByDescending(h=>h.Bag+h.Storage+h.Equipped).ThenBy(h=>h.Cid,StringComparer.Ordinal).Select(h=>new
        {
            characterId=h.CharacterId,cid=h.Cid,name=h.Name,accountName=h.AccountName,accountId=h.Uid,uid=h.Uid,
            level=h.Level,job=h.Job,jobName=h.Job>=0&&h.Job<JobNames.Length?JobNames[h.Job]:$"职业 {h.Job}",
            online=h.Online,bag=h.Bag,storage=h.Storage,equipped=h.Equipped,total=h.Bag+h.Storage+h.Equipped,
            bagSlots=h.BagSlots,storageSlots=h.StorageSlots,equippedSlots=h.EquippedSlots
        }).ToArray();
        long bag=holders.Values.Sum(h=>h.Bag),storage=holders.Values.Sum(h=>h.Storage),equipped=holders.Values.Sum(h=>h.Equipped);
        var accountVault=new List<object>();
        long vaultTotal=0,commonTotal=0;
        using(var cmd=Command(db,tx,$"""
            {sources}
            SELECT a.uid,a.account,v.slot,v.data,0 shared
            FROM native_account_vault_item v JOIN accounts a ON a.uid=v.account_id WHERE v.template=@p0
            UNION ALL
            SELECT a.uid,a.account,m.slot,m.amount,1 shared
            FROM native_account_common_item m JOIN accounts a ON a.uid=m.account_id WHERE m.template=@p0
            ORDER BY shared,uid,slot
            """,id))
        using(var reader=cmd.ExecuteReader())
        while(reader.Read())
        {
            bool shared=reader.GetBoolean(4);
            string uid=reader.GetInt64(0).ToString(CultureInfo.InvariantCulture);
            long count=shared||stackable?Math.Max(0,reader.GetInt64(3)):1;
            if(shared)commonTotal+=count;else vaultTotal+=count;
            accountVault.Add(new {accountId=uid,uid,accountName=reader.GetString(1),source=shared?"common":"vault",
                sourceLabel=shared?"账号金库（共享材料）":"账号金库",slot=reader.GetInt32(2),count});
        }
        var mails=new List<object>();
        long mailTotal=0;
        using(var cmd=Command(db,tx,$"""
            {sources},
            attachments AS (
                SELECT l.cid,l.local_id,l.uid,l.account,l.name,json_extract(l.letter,'$.MailId') mail_id,
                    json_extract(t.value,'$.Asset.Count') amount,json_extract(t.value,'$.Asset.Attributes.ExpiresAt') deadline
                FROM letters l JOIN json_each(l.letter,'$.Attachments') t
                WHERE json_extract(t.value,'$.Claimed')=0 AND json_extract(t.value,'$.Asset.Template.TemplateId')=@p0
            )
            SELECT cid,local_id,uid,account,name,mail_id,SUM(amount) quantity,datetime(deadline,'unixepoch') expires
            FROM attachments WHERE deadline IS NULL OR deadline>@p1 GROUP BY cid,mail_id,deadline
            UNION ALL
            SELECT cid,local_id,uid,account,name,id,CASE WHEN @p2 THEN data ELSE 1 END,expires_utc
            FROM legacy_mail WHERE template=@p0 ORDER BY mail_id
            """,id,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),stackable))
        using(var reader=cmd.ExecuteReader())
        while(reader.Read())
        {
            long? local=reader.IsDBNull(1)?null:reader.GetInt64(1);
            string account=reader.GetString(3),uid=reader.GetInt64(2).ToString(CultureInfo.InvariantCulture);
            long count=reader.GetInt64(6);
            mailTotal+=count;
            mails.Add(new {mailId=reader.GetInt64(5).ToString(CultureInfo.InvariantCulture),accountName=account,
                accountId=uid,uid,cid=reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),characterId=local,
                characterName=reader.GetString(4),online=local is >0 and <=ushort.MaxValue&&isOnline(account,(ushort)local.Value),
                count,expiresAt=reader.IsDBNull(7)?null:reader.GetString(7)});
        }
        long accountVaultTotal = vaultTotal + commonTotal;
        return new Holdings(new
            {
                id, name = DisplayName(item), kind = item.Kind, kindLabel = item.Kind,
                type = item.Kind == "equipment" ? EquipmentType(item.Path) : item.Group,
                level = item.Level, rarity = item.Rarity,
                rarityName = item.Rarity >= 0 && item.Rarity < RarityNames.Length ? RarityNames[item.Rarity] : $"品质 {item.Rarity}",
                path = item.Path
            },
            new
            {
                characters = characters.Length, bag, storage, equipped,
                vault = vaultTotal, common = commonTotal, accountVault = accountVaultTotal,
                mail = mailTotal, total = bag + storage + equipped + accountVaultTotal + mailTotal
            },
            characters, accountVault.ToArray(), mails.ToArray());
    }

    private IResult ItemGoldQuery(HttpContext context)
    {
        if(!NativeEditing)return Error("金币查询仅在当前 players.sqlite3 模式可用。",501,true);
        return ItemReportPage(context,0,"",[],() =>
        {
            using var db=Open();
            return ReadGoldHolders(db,operators.OnlineRoster().Online);
        });
    }

    internal static IResult QueryGoldHolders(SqliteConnection db,Func<string,ushort,bool> isOnline)
        =>ReadGoldHolders(db,isOnline).Page("",[],null);

    private static Holdings ReadGoldHolders(SqliteConnection db,Func<string,ushort,bool> isOnline)
    {
        using var tx=db.BeginTransaction(deferred:true);
        string sources=ItemQuerySources(db,tx);
        var characters=new List<object>();
        using(var cmd=Command(db,tx,$"""
            {sources}
            SELECT r.cid,r.local_id,r.uid,r.account,r.name,COALESCE(r.gold,i.gold,0)
            FROM roles r LEFT JOIN native_inventory i ON i.character_id=r.cid ORDER BY COALESCE(r.gold,i.gold,0) DESC,r.cid
            """))
        using(var reader=cmd.ExecuteReader())
        while(reader.Read())
        {
            long? local=reader.IsDBNull(1)?null:reader.GetInt64(1);
            string account=reader.GetString(3),uid=reader.GetInt64(2).ToString(CultureInfo.InvariantCulture);
            characters.Add(new {characterId=local,cid=reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),
                name=reader.GetString(4),accountId=uid,uid,accountName=account,gold=reader.GetInt64(5),
                online=local is >0 and <=ushort.MaxValue&&isOnline(account,(ushort)local.Value)});
        }
        var rows=new List<object>();
        long bagGold=0,vaultGold=0,mailGold=0;
        using(var cmd=Command(db,tx,$"""
            {sources},
            balances AS (
                SELECT r.uid,COUNT(*) n,SUM(COALESCE(r.gold,i.gold,0)) bag
                FROM roles r LEFT JOIN native_inventory i ON i.character_id=r.cid GROUP BY r.uid
            ),
            funds AS (
                SELECT uid,SUM(gold) mail FROM (
                    SELECT uid,json_extract(letter,'$.Gold') gold FROM letters WHERE json_extract(letter,'$.GoldClaimed')=0
                    UNION ALL SELECT uid,gold FROM legacy_mail
                ) GROUP BY uid
            )
            SELECT a.uid,a.account,COALESCE(b.n,0),COALESCE(b.bag,0),COALESCE(v.money,0),COALESCE(f.mail,0)
            FROM accounts a LEFT JOIN balances b ON b.uid=a.uid LEFT JOIN funds f ON f.uid=a.uid
            LEFT JOIN native_account_vault v ON v.account_id=a.uid
            WHERE b.n>0 OR v.money>0 OR f.mail>0
            ORDER BY COALESCE(b.bag,0)+COALESCE(v.money,0)+COALESCE(f.mail,0) DESC,a.uid
            """))
        using(var reader=cmd.ExecuteReader())
        while(reader.Read())
        {
            string uid=reader.GetInt64(0).ToString(CultureInfo.InvariantCulture);
            long bag=reader.GetInt64(3),vault=reader.GetInt64(4),mail=reader.GetInt64(5);
            rows.Add(new {accountId=uid,uid,accountName=reader.GetString(1),characters=reader.GetInt32(2),
                bagGold=bag,vaultGold=vault,mailGold=mail,total=bag+vault+mail});
            bagGold+=bag;
            vaultGold+=vault;
            mailGold+=mail;
        }
        return new Holdings(null,new {accounts=rows.Count,characters=characters.Count,bagGold,vaultGold,mailGold,
            total=bagGold+vaultGold+mailGold},characters.ToArray(),rows.ToArray(),[]);
    }
}
