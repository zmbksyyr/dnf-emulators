#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110FriendsR27
{
    public const string FriendDurableSchemaR1200 = """
        CREATE TABLE IF NOT EXISTS cn110_friend_receipt_r1200(
            operation_key TEXT PRIMARY KEY,
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            authentication INTEGER NOT NULL,
            selection INTEGER NOT NULL,
            sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
            fingerprint TEXT NOT NULL,
            notice TEXT NOT NULL,
            whisper TEXT,
            delivery_confirmed INTEGER NOT NULL DEFAULT 0 CHECK(delivery_confirmed IN (0,1)),
            committed_at INTEGER NOT NULL,
            confirmed_at INTEGER);
        """;

    private static bool DurableFriendVerbR1200(string verb) => verb is
        "invite" or "accept" or "remove" or
        "add" or "ok" or "del" or "block" or "unblock" or
        "note" or "group" or "msg";

    public static bool RequiresDurableReceiptR1200(Cn110FriendCommand command)
        => DurableFriendVerbR1200(command.Verb);

    public static byte[] StableRequestR1200(Cn110FriendCommand command)
        => Encoding.UTF8.GetBytes($"{command.Verb.Length}:{command.Verb}|{command.Peer}|{command.Text.Length}:{command.Text}");

    private static string FriendFingerprintR1200(Cn110FriendCommand command)
    {
        return Convert.ToHexString(SHA256.HashData(StableRequestR1200(command)));
    }

    private static bool TryReplayFriendR1200(
        SqliteConnection db,
        SqliteTransaction tx,
        string operationKey,
        long account,
        long character,
        Cn110FriendCommand command,
        out Cn110FriendResult result)
    {
        result = default!;
        if (!DurableFriendVerbR1200(command.Verb)) return false;
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT fingerprint,notice,whisper,delivery_confirmed
            FROM cn110_friend_receipt_r1200
            WHERE operation_key=$key AND account_id=$a AND character_id=$c
            """;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        using SqliteDataReader reader = q.ExecuteReader();
        if (!reader.Read()) return false;
        if (!string.Equals(reader.GetString(0), FriendFingerprintR1200(command), StringComparison.Ordinal))
        {
            result = new("相同请求序号已用于其他好友操作。");
            return true;
        }
        string? whisper = reader.IsDBNull(2) || reader.GetInt64(3) != 0 ? null : reader.GetString(2);
        result = new(reader.GetString(1), whisper);
        return true;
    }

    private static void SaveFriendReceiptR1200(
        SqliteConnection db,
        SqliteTransaction tx,
        string operationKey,
        long account,
        long character,
        long authentication,
        long selection,
        ushort sequence,
        Cn110FriendCommand command,
        Cn110FriendResult result)
    {
        if (!DurableFriendVerbR1200(command.Verb)) return;
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_friend_receipt_r1200(
                operation_key,account_id,character_id,authentication,selection,sequence,
                fingerprint,notice,whisper,delivery_confirmed,committed_at)
            VALUES($key,$a,$c,$auth,$selection,$sequence,$fingerprint,$notice,$whisper,$confirmed,unixepoch())
            """;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$auth", authentication);
        q.Parameters.AddWithValue("$selection", selection);
        q.Parameters.AddWithValue("$sequence", sequence);
        q.Parameters.AddWithValue("$fingerprint", FriendFingerprintR1200(command));
        q.Parameters.AddWithValue("$notice", result.Notice);
        q.Parameters.AddWithValue("$whisper", (object?)result.Whisper ?? DBNull.Value);
        q.Parameters.AddWithValue("$confirmed", result.Whisper is null ? 1 : 0);
        q.ExecuteNonQuery();
    }

    public bool ConfirmFriendDeliveryR1200(
        long account,
        long character,
        string operationKey,
        Cn110FriendCommand command)
    {
        if (command.Verb != "msg") return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            UPDATE cn110_friend_receipt_r1200
            SET delivery_confirmed=1,confirmed_at=coalesce(confirmed_at,unixepoch())
            WHERE operation_key=$key AND account_id=$a AND character_id=$c AND fingerprint=$fingerprint
              AND whisper IS NOT NULL AND delivery_confirmed=0
            """;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$fingerprint", FriendFingerprintR1200(command));
        bool changed = q.ExecuteNonQuery() == 1;
        tx.Commit();
        return changed;
    }
}
