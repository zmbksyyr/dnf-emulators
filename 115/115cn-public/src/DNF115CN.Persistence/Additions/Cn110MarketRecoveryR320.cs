#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MaterialMarketR30
{
    public const string RecoveryDdlR320 = """
CREATE TABLE IF NOT EXISTS cn110_market_settlement_r320(
 listing INTEGER PRIMARY KEY,
 operation TEXT NOT NULL CHECK(operation IN('expire')),
 seller_account INTEGER NOT NULL REFERENCES account(account_id) ON DELETE RESTRICT,
 seller_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE RESTRICT,
 item INTEGER NOT NULL CHECK(item>1 AND item<=4294967295),
 quantity INTEGER NOT NULL CHECK(quantity>0),
 mail_request TEXT NOT NULL UNIQUE CHECK(length(mail_request)=32),
 settled_at INTEGER NOT NULL CHECK(settled_at>=0));
""";

    private sealed record ExpiredR320(long Listing, long Account, long Character,
        uint Item, int Quantity, long Expires);

    // A bounded startup/opportunistic sweep.  Mail, audit receipt and listing
    // removal share one BEGIN IMMEDIATE transaction, so a process stop can
    // expose either the original listing or the complete settlement, never a
    // refund without its durable confirmation.
    public (int Settled, int Blocked) RecoverExpiredR320(int limit = 128)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit));
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        var candidates = new List<ExpiredR320>();
        using (var db = factory.Open())
        using (var q = db.CreateCommand())
        {
            q.CommandText = """
SELECT m.listing,c.account_id,m.seller,m.item,m.quantity,m.expires
FROM cn110_material_market_r30 m
JOIN character c ON c.character_id=m.seller
LEFT JOIN cn110_market_settlement_r320 s ON s.listing=m.listing
WHERE m.expires<=$now AND s.listing IS NULL
ORDER BY m.expires,m.listing LIMIT $limit
""";
            q.Parameters.AddWithValue("$now", now);
            q.Parameters.AddWithValue("$limit", limit);
            using var rows = q.ExecuteReader();
            while (rows.Read()) candidates.Add(new(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2),
                checked((uint)rows.GetInt64(3)), rows.GetInt32(4), rows.GetInt64(5)));
        }

        int settled = 0, blocked = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                if (SettleExpiredR320(candidate, now)) settled++;
            }
            catch (InvalidDataException ex) when (ex.Message == "Mailbox is full") { blocked++; }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) { blocked++; }
        }
        return (settled, blocked);
    }

    private bool SettleExpiredR320(ExpiredR320 expected, long now)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
SELECT c.account_id,m.seller,m.item,m.quantity,m.expires
FROM cn110_material_market_r30 m JOIN character c ON c.character_id=m.seller
WHERE m.listing=$listing AND m.expires<=$now
""";
        q.Parameters.AddWithValue("$listing", expected.Listing);
        q.Parameters.AddWithValue("$now", now);
        long account, character, expires; uint item; int quantity;
        using (var row = q.ExecuteReader())
        {
            if (!row.Read()) { tx.Commit(); return false; }
            account = row.GetInt64(0); character = row.GetInt64(1);
            item = checked((uint)row.GetInt64(2)); quantity = row.GetInt32(3); expires = row.GetInt64(4);
        }
        if (account != expected.Account || character != expected.Character || item != expected.Item ||
            quantity != expected.Quantity || expires != expected.Expires)
            throw new InvalidDataException("Market listing changed during expiry settlement");

        Guid request = ExpiryRequestR320(expected);
        byte[] state = new byte[212];
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), checked((uint)quantity));
        var attachment = new MailAttachment(item, checked((uint)quantity), state, [], []);
        if (!SqliteInventoryStore.QueueMail(db, tx, account, character, request, "拍卖行", [attachment],
            now, checked(now + 30L * 86400)))
            throw new InvalidDataException("Market expiry recipient no longer exists");

        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$item", (long)item);
        q.Parameters.AddWithValue("$quantity", quantity);
        q.Parameters.AddWithValue("$request", request.ToString("N", CultureInfo.InvariantCulture));
        q.CommandText = """
INSERT INTO cn110_market_settlement_r320(
 listing,operation,seller_account,seller_character,item,quantity,mail_request,settled_at)
VALUES($listing,'expire',$account,$character,$item,$quantity,$request,$now)
""";
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Market settlement receipt was not persisted");
        q.CommandText = "DELETE FROM cn110_material_market_r30 WHERE listing=$listing AND expires=$expires";
        q.Parameters.AddWithValue("$expires", expires);
        if (q.ExecuteNonQuery() != 1) throw new InvalidDataException("Market listing changed before expiry commit");
        tx.Commit();
        return true;
    }

    private static Guid ExpiryRequestR320(ExpiredR320 entry)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"cn110-market-expire-r320|{entry.Listing}|{entry.Account}|{entry.Character}|{entry.Item}|{entry.Quantity}|{entry.Expires}")));
        return new Guid(hash.AsSpan(0, 16));
    }
}
