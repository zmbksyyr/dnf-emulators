#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110FriendGiftOrderR124(long Target, uint Item, int Count, uint Gold, long Request)
{
    public static Cn110FriendGiftOrderR124? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#give "u8) || title.Length > 64 ||
            title.Any(b => b < 32 || b > 126)) return null;
        string[] p = Encoding.ASCII.GetString(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 6 || !long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out long target) ||
            !uint.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint item) ||
            !int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            !uint.TryParse(p[4], NumberStyles.None, CultureInfo.InvariantCulture, out uint gold) ||
            !long.TryParse(p[5], NumberStyles.None, CultureInfo.InvariantCulture, out long request) ||
            target <= 0 || item <= 1 || count <= 0 || gold > int.MaxValue || request <= 0) return null;
        return new(target, item, count, gold, request);
    }
}

public sealed partial class Cn110FriendGiftStoreR124(SqliteConnectionFactory factory, TimeProvider clock,
    Func<uint, uint> tradableLimit)
{
    public const string Ddl = """
CREATE TABLE IF NOT EXISTS cn110_friend_gift_receipt_r124(
 sender_account INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 request_id INTEGER NOT NULL CHECK(request_id>0),
 sender_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 target_account INTEGER NOT NULL REFERENCES account(account_id) ON DELETE RESTRICT,
 target_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE RESTRICT,
 item_id INTEGER NOT NULL CHECK(item_id>1),
 quantity INTEGER NOT NULL CHECK(quantity>0),
 gold INTEGER NOT NULL CHECK(gold>=0),
 fingerprint TEXT NOT NULL,
 mail_request TEXT NOT NULL,
 response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
 committed_at INTEGER NOT NULL CHECK(committed_at>=0),
 PRIMARY KEY(sender_account,request_id));
""";

    public static void EnsureTables(SqliteConnection db)
    {
        using var q = db.CreateCommand();
        q.CommandText = Ddl;
        q.ExecuteNonQuery();
    }

    public (string Text, bool Refresh) Execute(long account, long character, Cn110FriendGiftOrderR124 order)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$request", order.Request);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Sender = character, Order = order })));
        q.CommandText = "SELECT fingerprint,response FROM cn110_friend_gift_receipt_r124 WHERE sender_account=$a AND request_id=$request";
        using (var replay = q.ExecuteReader())
        {
            if (replay.Read())
            {
                if (!string.Equals(replay.GetString(0), fingerprint, StringComparison.Ordinal))
                    return ("请求号已用于其他赠礼。", false);
                return (replay.GetString(1), true);
            }
        }

        if (Scalar("SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c") != 1)
            return ("角色已切换。", false);
        q.Parameters.AddWithValue("$target", order.Target);
        q.CommandText = "SELECT account_id FROM character WHERE character_id=$target";
        object? owner = q.ExecuteScalar();
        if (owner == null) return ("收件角色不存在。", false);
        long targetAccount = Convert.ToInt64(owner, CultureInfo.InvariantCulture);
        if (targetAccount == account) return ("不能向本账号其他角色赠礼。", false);
        q.Parameters.AddWithValue("$ta", targetAccount);
        if (Scalar("SELECT count(*) FROM cn110_pal_peer x JOIN cn110_pal_peer y ON y.owner=x.peer AND y.peer=x.owner WHERE x.owner=$a AND x.peer=$ta AND x.state='friend' AND y.state='friend'") != 1)
            return ("仅能向已双向确认的好友赠礼。", false);
        if (!SqliteAccountMaterialStore.Contains(order.Item) || tradableLimit(order.Item) < (uint)order.Count)
            return ("该物品不是当前 PVF 允许交易的账号材料。", false);

        q.Parameters.AddWithValue("$item", (long)order.Item);
        q.Parameters.AddWithValue("$count", order.Count);
        q.Parameters.AddWithValue("$gold", (long)order.Gold);
        if (Write("UPDATE account_material SET count=count-$count WHERE account_id=$a AND item_id=$item AND count>=$count") != 1)
            return ("可用账号材料不足。", false);
        if (order.Gold > 0 && Write("UPDATE character_wallet SET gold=gold-$gold WHERE character_id=$c AND gold>=$gold") != 1)
            return ("角色金币不足。", false);

        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), order.Item);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), checked((uint)order.Count));
        var attachments = new List<MailAttachment>
        {
            new(order.Item, checked((uint)order.Count), state, [], [])
        };
        if (order.Gold > 0) attachments.Add(MailAttachment.Gold(order.Gold));
        byte[] requestBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"R124|{account}|{order.Request}"));
        Guid mailRequest = new(requestBytes.AsSpan(0, 16));
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        try
        {
            if (!SqliteInventoryStore.QueueMail(db, tx, targetAccount, order.Target, mailRequest,
                    "好友赠礼", attachments, now, checked(now + 30L * 86400)))
                return ("收件角色已变更，本次赠礼未扣除。", false);
        }
        catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
        {
            return ("收件人邮箱已满，本次赠礼未扣除。", false);
        }

        string response = $"赠礼已寄出：角色{order.Target}，物品{order.Item}×{order.Count}" +
            (order.Gold > 0 ? $"，金币{order.Gold}" : "") + "。";
        q.Parameters.AddWithValue("$hash", fingerprint);
        q.Parameters.AddWithValue("$mail", mailRequest.ToString("N"));
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (Write("""
            INSERT INTO cn110_friend_gift_receipt_r124(sender_account,request_id,sender_character,target_account,target_character,item_id,quantity,gold,fingerprint,mail_request,response,committed_at)
            VALUES($a,$request,$c,$ta,$target,$item,$count,$gold,$hash,$mail,$response,$now)
            """) != 1) throw new InvalidOperationException("Friend gift receipt was not persisted");
        tx.Commit();
        return (response, true);

        int Write(string sql) { q.CommandText = sql; return q.ExecuteNonQuery(); }
        long Scalar(string sql) { q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture); }
    }
}
