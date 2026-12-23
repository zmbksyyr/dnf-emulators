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
        web.MapGet("/api/item-query/gold", () => ItemGoldQueryAsync());
    }

    private sealed class ItemHolder
    {
        public long CharacterId;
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
        if (!operators.LocalGmEnabled) return Error(AuthorizationMessage, 403);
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

        bool stackable = item.Kind == "stackable";
        using var db = Open();
        bool local = LocalTablePrefix(db).Length > 0;
        string acctJoin = local
            ? "LEFT JOIN s9a1_accounts sa ON sa.native_id=c.account_id LEFT JOIN s9a1_local_entry_accounts la ON la.account=sa.local_key"
            : "";
        string charJoin = local
            ? "LEFT JOIN s9a1_roster r ON r.native_id=c.id LEFT JOIN s9a1_local_entry_characters lc ON lc.id=r.local_id"
            : "";
        string accountNameExpr = local ? "COALESCE(la.account,a.name)" : "a.name";
        string charIdExpr = local ? "COALESCE(lc.id,c.id)" : "c.id";
        string charNameExpr = local ? "COALESCE(lc.name,c.name)" : "c.name";
        string charLevelExpr = local ? "COALESCE(lc.level,0)" : "0";
        string charJobExpr = local ? "COALESCE(lc.job,0)" : "0";

        var holders = new Dictionary<long, ItemHolder>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT c.id,{charIdExpr},a.id,{accountNameExpr},{charNameExpr},{charLevelExpr},{charJobExpr},i.list,i.slot,i.data
                FROM native_item i
                JOIN character c ON c.id=i.character_id
                JOIN account a ON a.id=c.account_id
                {acctJoin} {charJoin}
                WHERE i.template=@item AND i.list IN (0,2,3)
                ORDER BY c.id,i.list,i.slot
                """;
            cmd.Parameters.AddWithValue("@item", id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long nativeChar = reader.GetInt64(0);
                long cid = reader.GetInt64(1);
                string acct = reader.GetString(3);
                string cname = reader.GetString(4);
                int level = reader.GetInt32(5), job = reader.GetInt32(6);
                int list = reader.GetInt32(7), slot = reader.GetInt32(8);
                long data = reader.GetInt64(9);
                long count = stackable ? data : 1;
                if (count < 0) count = 0;
                if (!holders.TryGetValue(nativeChar, out var holder))
                {
                    holder = new ItemHolder
                    {
                        CharacterId = cid, Name = cname, AccountName = acct,
                        Uid = reader.GetInt64(2).ToString(CultureInfo.InvariantCulture), Level = level, Job = job
                    };
                    if (cid is > 0 and <= ushort.MaxValue) holder.Online = operators.IsCharacterOnline(acct, (ushort)cid);
                    holders[nativeChar] = holder;
                }
                if (list == 0) { holder.Bag += count; holder.BagSlots.Add(slot); }
                else if (list == 2) { holder.Storage += count; holder.StorageSlots.Add(slot); }
                else if (list == 3) { holder.Equipped += count; holder.EquippedSlots.Add(slot); }
            }
        }
        var characters = holders.Values.OrderBy(h => h.CharacterId).Select(h => new
        {
            characterId = h.CharacterId, name = h.Name, accountName = h.AccountName, accountId = h.Uid, uid = h.Uid,
            level = h.Level, job = h.Job,
            jobName = h.Job >= 0 && h.Job < JobNames.Length ? JobNames[h.Job] : $"职业 {h.Job}",
            online = h.Online,
            bag = h.Bag, storage = h.Storage, equipped = h.Equipped, total = h.Bag + h.Storage + h.Equipped,
            bagSlots = h.BagSlots.Order().ToArray(), storageSlots = h.StorageSlots.Order().ToArray(),
            equippedSlots = h.EquippedSlots.Order().ToArray()
        }).ToArray();
        long bag = holders.Values.Sum(h => h.Bag), storage = holders.Values.Sum(h => h.Storage), equipped = holders.Values.Sum(h => h.Equipped);

        var accountVault = new List<object>();
        long vaultTotal = 0, commonTotal = 0;
        string vaultJoin = local
            ? "LEFT JOIN s9a1_accounts sa ON sa.native_id=a.id LEFT JOIN s9a1_local_entry_accounts la ON la.account=sa.local_key"
            : "";
        string vaultAcct = local ? "COALESCE(la.account,a.name)" : "a.name";
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT a.id,{vaultAcct},v.slot,v.data
                FROM native_account_vault_item v JOIN account a ON a.id=v.account_id
                {vaultJoin}
                WHERE v.template=@item ORDER BY a.id,v.slot
                """;
            cmd.Parameters.AddWithValue("@item", id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long acctId = reader.GetInt64(0);
                string acct = reader.GetString(1);
                int slot = reader.GetInt32(2);
                long count = stackable ? reader.GetInt64(3) : 1;
                if (count < 0) count = 0;
                vaultTotal += count;
                string idText = acctId.ToString(CultureInfo.InvariantCulture);
                accountVault.Add(new { accountId = idText, uid = idText, accountName = acct, source = "vault",
                    sourceLabel = "账号金库", slot, count });
            }
        }
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT a.id,{vaultAcct},m.slot,m.amount
                FROM native_account_common_item m JOIN account a ON a.id=m.account_id
                {vaultJoin}
                WHERE m.template=@item ORDER BY a.id,m.slot
                """;
            cmd.Parameters.AddWithValue("@item", id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long acctId = reader.GetInt64(0);
                string acct = reader.GetString(1);
                int slot = reader.GetInt32(2);
                long count = reader.GetInt64(3);
                commonTotal += count;
                string idText = acctId.ToString(CultureInfo.InvariantCulture);
                accountVault.Add(new { accountId = idText, uid = idText, accountName = acct, source = "common",
                    sourceLabel = "账号金库（共享材料）", slot, count });
            }
        }

        var mails = new List<object>();
        long mailTotal = 0;
        string now = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT m.id,{vaultAcct},c.id,COALESCE(lc.name,c.name),m.data,m.expires_utc
                FROM native_mail m
                JOIN account a ON a.id=m.account_id
                LEFT JOIN character c ON c.id=m.character_id
                {vaultJoin}
                LEFT JOIN s9a1_roster r ON r.native_id=c.id
                LEFT JOIN s9a1_local_entry_characters lc ON lc.id=r.local_id
                WHERE m.template=@item AND m.claimed_utc IS NULL AND m.deleted_utc IS NULL
                  AND julianday(m.expires_utc) > julianday(@now)
                ORDER BY m.id
                """;
            if (!local)
            {
                cmd.CommandText = """
                    SELECT m.id,a.name,m.character_id,c.name,m.data,m.expires_utc
                    FROM native_mail m
                    JOIN account a ON a.id=m.account_id
                    LEFT JOIN character c ON c.id=m.character_id
                    WHERE m.template=@item AND m.claimed_utc IS NULL AND m.deleted_utc IS NULL
                      AND julianday(m.expires_utc) > julianday(@now)
                    ORDER BY m.id
                    """;
            }
            cmd.Parameters.AddWithValue("@item", id);
            cmd.Parameters.AddWithValue("@now", now);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long mailId = reader.GetInt64(0);
                string acct = reader.GetString(1);
                long? charId = reader.IsDBNull(2) ? null : reader.GetInt64(2);
                string? charName = reader.IsDBNull(3) ? null : reader.GetString(3);
                long count = stackable ? reader.GetInt64(4) : 1;
                if (count < 0) count = 0;
                mailTotal += count;
                mails.Add(new { mailId, accountName = acct, characterId = charId, characterName = charName,
                    count, expiresAt = reader.IsDBNull(5) ? null : reader.GetString(5) });
            }
        }

        long accountVaultTotal = vaultTotal + commonTotal;
        return JsonResult(new
        {
            success = true, query = q,
            item = new
            {
                id, name = DisplayName(item), kind = item.Kind, kindLabel = item.Kind,
                type = item.Kind == "equipment" ? EquipmentType(item.Path) : item.Group,
                level = item.Level, rarity = item.Rarity,
                rarityName = item.Rarity >= 0 && item.Rarity < RarityNames.Length ? RarityNames[item.Rarity] : $"品质 {item.Rarity}",
                path = item.Path
            },
            matches,
            summary = new
            {
                characters = characters.Length, bag, storage, equipped,
                vault = vaultTotal, common = commonTotal, accountVault = accountVaultTotal,
                mail = mailTotal, total = bag + storage + equipped + accountVaultTotal + mailTotal
            },
            characters, accountVault, mails
        });
    }

    private sealed class GoldAccount
    {
        public long NativeId;
        public string Name = "";
        public long Bag;
        public long Vault;
        public long Mail;
        public int Characters;
    }

    private async Task<IResult> ItemGoldQueryAsync()
    {
        if (!NativeEditing) return Error("金币查询仅在当前 players.sqlite3 模式可用。", 501, true);
        if (!operators.LocalGmEnabled) return Error(AuthorizationMessage, 403);
        using var db = Open();
        bool local = LocalTablePrefix(db).Length > 0;
        string acctJoin = local
            ? "LEFT JOIN s9a1_accounts sa ON sa.native_id=a.id LEFT JOIN s9a1_local_entry_accounts la ON la.account=sa.local_key"
            : "";
        string accountName = local ? "COALESCE(la.account,a.name)" : "a.name";
        string vaultJoin = local
            ? "LEFT JOIN s9a1_accounts sa ON sa.native_id=a.id LEFT JOIN s9a1_local_entry_accounts la ON la.account=sa.local_key"
            : "";

        var accounts = new Dictionary<long, GoldAccount>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT a.id,{accountName} FROM account a {acctJoin} ORDER BY a.id
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                accounts[id] = new GoldAccount { NativeId = id, Name = reader.GetString(1) };
            }
        }
        var characters = new List<object>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT c.id,a.id,{accountName},c.name,COALESCE(inv.gold,0)
                FROM character c JOIN account a ON a.id=c.account_id
                LEFT JOIN native_inventory inv ON inv.character_id=c.id
                {acctJoin}
                ORDER BY c.id
                """;
            if (!local)
            {
                cmd.CommandText = """
                    SELECT c.id,a.id,a.name,c.name,COALESCE(inv.gold,0)
                    FROM character c JOIN account a ON a.id=c.account_id
                    LEFT JOIN native_inventory inv ON inv.character_id=c.id
                    ORDER BY c.id
                    """;
            }
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long cid = reader.GetInt64(0), acctId = reader.GetInt64(1);
                string acct = reader.GetString(2), cname = reader.GetString(3);
                long gold = reader.GetInt64(4);
                if (!accounts.TryGetValue(acctId, out var account))
                {
                    account = new GoldAccount { NativeId = acctId, Name = acct };
                    accounts[acctId] = account;
                }
                account.Characters++;
                account.Bag += gold;
                string idText = acctId.ToString(CultureInfo.InvariantCulture);
                characters.Add(new { characterId = cid, name = cname, accountId = idText, uid = idText, accountName = acct, gold });
            }
        }
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT v.account_id,{accountName},v.money
                FROM native_account_vault v JOIN account a ON a.id=v.account_id
                {acctJoin}
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long acctId = reader.GetInt64(0);
                string acct = reader.GetString(1);
                long money = reader.GetInt64(2);
                if (!accounts.TryGetValue(acctId, out var account))
                {
                    account = new GoldAccount { NativeId = acctId, Name = acct };
                    accounts[acctId] = account;
                }
                account.Vault = money;
            }
        }
        string now = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT m.account_id,{accountName},COALESCE(SUM(m.gold),0)
                FROM native_mail m JOIN account a ON a.id=m.account_id
                {acctJoin}
                WHERE m.gold>0 AND m.claimed_utc IS NULL AND m.deleted_utc IS NULL
                  AND julianday(m.expires_utc) > julianday(@now)
                GROUP BY m.account_id,{accountName}
                """;
            cmd.Parameters.AddWithValue("@now", now);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long acctId = reader.GetInt64(0);
                string acct = reader.GetString(1);
                long gold = reader.GetInt64(2);
                if (!accounts.TryGetValue(acctId, out var account))
                {
                    account = new GoldAccount { NativeId = acctId, Name = acct };
                    accounts[acctId] = account;
                }
                account.Mail = gold;
            }
        }
        var rows = accounts.Values.Where(a => a.Characters > 0 || a.Vault != 0 || a.Mail != 0)
            .OrderByDescending(a => a.Bag + a.Vault + a.Mail).ThenBy(a => a.NativeId)
            .Select(a => new
            {
                accountId = a.NativeId.ToString(CultureInfo.InvariantCulture), uid = a.NativeId.ToString(CultureInfo.InvariantCulture),
                accountName = a.Name, characters = a.Characters, bagGold = a.Bag, vaultGold = a.Vault, mailGold = a.Mail,
                total = a.Bag + a.Vault + a.Mail
            }).ToArray();
        return JsonResult(new
        {
            success = true,
            accounts = rows,
            characters,
            totals = new
            {
                accounts = rows.Length, characters = characters.Count,
                bagGold = rows.Sum(r => r.bagGold), vaultGold = rows.Sum(r => r.vaultGold),
                mailGold = rows.Sum(r => r.mailGold), total = rows.Sum(r => r.total)
            }
        });
    }
}
