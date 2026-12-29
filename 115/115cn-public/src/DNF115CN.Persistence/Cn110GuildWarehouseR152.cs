#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110GuildWarehouseOrderR152(
    string Verb, long Request = 0, long Source = 0, int Destination = 0)
{
    public static Cn110GuildWarehouseOrderR152? Parse(byte[] title)
    {
        if (title.Length is < 9 or > 48 || !title.AsSpan().StartsWith("#guildbox"u8)) return null;
        string text;
        try { text = Encoding.ASCII.GetString(title); }
        catch (DecoderFallbackException) { return null; }
        string[] p = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 2 && p[0] == "#guildbox" && p[1] is "list" or "log")
            return new(p[1]);
        if (p.Length == 3 && p[0] == "#guildbox" && p[1] is "list" or "log" &&
            int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out int after) && after >= 0)
            return new(p[1], Source: after);
        if (p.Length == 5 && p[0] == "#guildbox" && p[1] is "put" or "take" or "move" &&
            long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out long request) && request > 0 &&
            long.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out long source) && source >= 0 &&
            int.TryParse(p[4], NumberStyles.None, CultureInfo.InvariantCulture, out int destination) && destination >= 0)
            return new(p[1], request, source, destination);
        return null;
    }
}

public sealed record Cn110GuildWarehouseResultR152(string Notice, bool RefreshInventory);

// C12 compatibility entry for the already documented guild warehouse.  It is
// deliberately limited to plain stackable bag items until the native window,
// rank mask and bound/equipment transfer rules have static evidence.
public sealed partial class Cn110GuildWarehouseR152(
    SqliteConnectionFactory factory, TimeProvider clock, Func<uint, uint> stackLimit)
{
    public const string Ddl = """
CREATE TABLE IF NOT EXISTS cn110_guild_storage_item_r152(
    instance_id INTEGER PRIMARY KEY,
    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),
    state BLOB NOT NULL CHECK(length(state)=212),
    sockets BLOB NOT NULL CHECK(length(sockets)<=65536),
    auxiliary BLOB NOT NULL CHECK(length(auxiliary)<=65536),
    fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144),
    avatar_suffix INTEGER NOT NULL DEFAULT 0 CHECK(avatar_suffix BETWEEN 0 AND 4294967295),
    UNIQUE(guild_id,slot));
CREATE TABLE IF NOT EXISTS cn110_guild_storage_log_r152(
    log_id INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
    at INTEGER NOT NULL CHECK(at>=0),
    action INTEGER NOT NULL CHECK(action IN (1,2)),
    character_id INTEGER NOT NULL,
    name TEXT NOT NULL CHECK(length(name) BETWEEN 1 AND 64),
    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
    count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295));
CREATE INDEX IF NOT EXISTS ix_cn110_guild_storage_log_r152_guild
ON cn110_guild_storage_log_r152(guild_id,log_id);
CREATE TABLE IF NOT EXISTS cn110_guild_storage_receipt_r152(
    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
    request_id INTEGER NOT NULL CHECK(request_id>0),
    character_id INTEGER NOT NULL,
    guild_id INTEGER NOT NULL,
    fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
    response TEXT NOT NULL,
    refresh_inventory INTEGER NOT NULL CHECK(refresh_inventory IN (0,1)),
    committed_at INTEGER NOT NULL,
    PRIMARY KEY(account_id,request_id));
""";

    public Cn110GuildWarehouseResultR152 Execute(long account, long character, Cn110GuildWarehouseOrderR152 order)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.CommandText = """
SELECT m.guild_id,CASE WHEN m.rank<=2 THEN 1 ELSE 0 END
FROM cn110_guild_member_r28 m JOIN cn110_guild_r28 g USING(guild_id)
JOIN character c ON c.character_id=m.character_id
WHERE c.account_id=$account AND m.character_id=$character
""";
        using SqliteDataReader membership = q.ExecuteReader();
        if (!membership.Read()) return new("需要公会成员身份。", false);
        long guild = membership.GetInt64(0);
        bool officer = membership.GetInt32(1) != 0;
        membership.Close();
        q.Parameters.AddWithValue("$guild", guild);

        if (order.Verb is "list" or "log")
        {
            q.Parameters.AddWithValue("$after", order.Source);
            if (order.Verb == "list")
            {
                q.CommandText = """
SELECT slot,item_id,state FROM cn110_guild_storage_item_r152
WHERE guild_id=$guild AND slot>$after ORDER BY slot LIMIT 8
""";
                using SqliteDataReader listReader = q.ExecuteReader();
                StringBuilder text = new();
                while (listReader.Read())
                {
                    if (text.Length != 0) text.Append(" / ");
                    byte[] state = (byte[])listReader[2];
                    uint count = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6,4));
                    text.Append(CultureInfo.InvariantCulture, $"{listReader.GetInt32(0)}:{listReader.GetInt64(1)}x{count}");
                }
                listReader.Close(); tx.Commit();
                return new(text.Length == 0 ? "无匹配记录。" : text.ToString(), false);
            }
            q.CommandText = """
SELECT group_concat(log_id||':'||name||CASE action WHEN 1 THEN ' 存入 ' ELSE ' 取出 ' END||item_id||'x'||count,' / ')
FROM (SELECT log_id,name,action,item_id,count FROM cn110_guild_storage_log_r152
      WHERE guild_id=$guild AND log_id>$after ORDER BY log_id LIMIT 8)
""";
            string rows = Convert.ToString(q.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            tx.Commit();
            return new(rows.Length == 0 ? "无匹配记录。" : rows, false);
        }

        byte[] fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture,
                $"{guild}|{character}|{order.Verb}|{order.Source}|{order.Destination}")));
        q.Parameters.AddWithValue("$request", order.Request);
        q.CommandText = """
SELECT fingerprint,response,refresh_inventory FROM cn110_guild_storage_receipt_r152
WHERE account_id=$account AND request_id=$request
""";
        using (SqliteDataReader replay = q.ExecuteReader())
        {
            if (replay.Read())
            {
                if (!((byte[])replay[0]).AsSpan().SequenceEqual(fingerprint))
                    return new("请求号已被不同操作使用。", false);
                var result = new Cn110GuildWarehouseResultR152(replay.GetString(1), replay.GetInt32(2) != 0);
                replay.Close(); tx.Commit(); return result;
            }
        }

        string response;
        bool refresh;
        if (order.Verb == "put")
        {
            if (order.Source <= 0 || order.Destination > 32767)
                return new("存入参数无效。", false);
            q.Parameters.AddWithValue("$instance", order.Source);
            q.Parameters.AddWithValue("$slot", order.Destination);
            q.CommandText = """
SELECT item_id,state,sockets,auxiliary,fusion,avatar_suffix
FROM character_item WHERE character_id=$character AND instance_id=$instance AND space=0
""";
            uint item; byte[] state; byte[] sockets; byte[] auxiliary; byte[] fusion; uint suffix;
            using (SqliteDataReader source = q.ExecuteReader())
            {
                if (!source.Read()) return new("背包物品不存在。", false);
                item = checked((uint)source.GetInt64(0)); state = (byte[])source[1]; sockets = (byte[])source[2];
                auxiliary = (byte[])source[3]; fusion = (byte[])source[4]; suffix = checked((uint)source.GetInt64(5));
            }
            uint count = state.Length == 212 ? BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6,4)) : 0;
            if (count == 0 || count > stackLimit(item) || state[96] != 0 || sockets.Length != 0 ||
                auxiliary.Length != 0 || fusion.Length != 0 || suffix != 0)
                return new("当前仅允许未蓝锁、无附加数据且由PVF确认的普通堆叠物。", false);
            q.Parameters.AddWithValue("$item", (long)item); q.Parameters.AddWithValue("$state", state);
            q.Parameters.AddWithValue("$sockets", sockets); q.Parameters.AddWithValue("$auxiliary", auxiliary);
            q.Parameters.AddWithValue("$fusion", fusion); q.Parameters.AddWithValue("$suffix", (long)suffix);
            q.CommandText = """
INSERT INTO cn110_guild_storage_item_r152(instance_id,guild_id,item_id,slot,state,sockets,auxiliary,fusion,avatar_suffix)
SELECT $instance,$guild,$item,$slot,$state,$sockets,$auxiliary,$fusion,$suffix
WHERE NOT EXISTS(SELECT 1 FROM cn110_guild_storage_item_r152 WHERE guild_id=$guild AND slot=$slot)
""";
            if (q.ExecuteNonQuery() != 1) return new("公会仓库目标格已有物品。", false);
            q.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance AND space=0";
            if (q.ExecuteNonQuery() != 1) throw new System.Data.DBConcurrencyException("Guild deposit source changed");
            AddLog(q, guild, character, 1, item, count);
            response = $"已存入公会仓库格 {order.Destination}。"; refresh = true;
        }
        else if (order.Verb == "take")
        {
            if (!officer) return new("仅会长或副会长可取出物品。", false);
            if (order.Source > 32767 || order.Destination > 32767)
                return new("取出参数无效。", false);
            q.Parameters.AddWithValue("$slot", order.Source); q.Parameters.AddWithValue("$bag", order.Destination);
            q.CommandText = """
SELECT instance_id,item_id,state,sockets,auxiliary,fusion,avatar_suffix
FROM cn110_guild_storage_item_r152 WHERE guild_id=$guild AND slot=$slot
""";
            long instance; uint item; byte[] state; byte[] sockets; byte[] auxiliary; byte[] fusion; uint suffix;
            using (SqliteDataReader source = q.ExecuteReader())
            {
                if (!source.Read()) return new("公会仓库物品不存在。", false);
                instance=source.GetInt64(0); item=checked((uint)source.GetInt64(1)); state=(byte[])source[2];
                sockets=(byte[])source[3]; auxiliary=(byte[])source[4]; fusion=(byte[])source[5]; suffix=checked((uint)source.GetInt64(6));
            }
            uint count=BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6,4));
            q.Parameters.AddWithValue("$instance",instance);q.Parameters.AddWithValue("$item",(long)item);
            q.Parameters.AddWithValue("$state",state);q.Parameters.AddWithValue("$sockets",sockets);
            q.Parameters.AddWithValue("$auxiliary",auxiliary);q.Parameters.AddWithValue("$fusion",fusion);
            q.Parameters.AddWithValue("$suffix",(long)suffix);
            q.Parameters.AddWithValue("$grant",$"guild-r152:{guild}:{instance}");
            q.CommandText = """
INSERT INTO character_item(instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix)
SELECT $instance,$character,$grant,$item,0,$bag,$state,$sockets,$auxiliary,$fusion,$suffix
WHERE NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND space=0 AND slot=$bag)
""";
            if(q.ExecuteNonQuery()!=1) return new("背包目标格已有物品。",false);
            q.CommandText="DELETE FROM cn110_guild_storage_item_r152 WHERE guild_id=$guild AND slot=$slot AND instance_id=$instance";
            if(q.ExecuteNonQuery()!=1) throw new System.Data.DBConcurrencyException("Guild withdrawal source changed");
            AddLog(q,guild,character,2,item,count);
            response=$"已取出到背包格 {order.Destination}。";refresh=true;
        }
        else if (order.Verb == "move")
        {
            if (!officer) return new("仅会长或副会长可整理仓库。", false);
            if (order.Source > 32767 || order.Destination > 32767 || order.Source == order.Destination)
                return new("移动参数无效。", false);
            q.Parameters.AddWithValue("$from",order.Source);q.Parameters.AddWithValue("$to",order.Destination);
            q.CommandText="""
UPDATE cn110_guild_storage_item_r152 SET slot=$to
WHERE guild_id=$guild AND slot=$from
  AND NOT EXISTS(SELECT 1 FROM cn110_guild_storage_item_r152 WHERE guild_id=$guild AND slot=$to)
""";
            if(q.ExecuteNonQuery()!=1) return new("源格为空或目标格已有物品。",false);
            response=$"仓库物品已移动到格 {order.Destination}。";refresh=false;
        }
        else return new("无此公会仓库命令。",false);

        q.Parameters.AddWithValue("$fingerprint",fingerprint);q.Parameters.AddWithValue("$response",response);
        q.Parameters.AddWithValue("$refresh",refresh?1:0);q.Parameters.AddWithValue("$now",clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText="""
INSERT INTO cn110_guild_storage_receipt_r152
 (account_id,request_id,character_id,guild_id,fingerprint,response,refresh_inventory,committed_at)
VALUES($account,$request,$character,$guild,$fingerprint,$response,$refresh,$now)
""";
        q.ExecuteNonQuery(); tx.Commit(); return new(response,refresh);
    }

    private void AddLog(SqliteCommand q,long guild,long character,int action,uint item,uint count)
    {
        q.Parameters.AddWithValue("$action",action);q.Parameters.AddWithValue("$count",(long)count);
        q.Parameters.AddWithValue("$at",clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText="""
INSERT INTO cn110_guild_storage_log_r152(guild_id,at,action,character_id,name,item_id,count)
SELECT $guild,$at,$action,$character,name,$item,$count FROM character WHERE character_id=$character
""";
        if(q.ExecuteNonQuery()!=1) throw new System.Data.DBConcurrencyException("Guild warehouse log was not saved");
    }
}
