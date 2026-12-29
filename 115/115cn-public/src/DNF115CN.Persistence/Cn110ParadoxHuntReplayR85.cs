#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxBattleStoreR26
{
    public const string HuntReplayDdlR85 = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_hunt_receipt_r85(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          reset_at INTEGER NOT NULL CHECK(reset_at>0),
          reward_item INTEGER NOT NULL CHECK(reward_item>0),
          reward_quantity INTEGER NOT NULL CHECK(reward_quantity>0),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,character_id,reset_at));
        """;

    public bool HasHuntReceipt(long account, long character, long reset, uint item, uint quantity)
    {
        using var db = factory.Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT reward_item,reward_quantity FROM cn110_paradox_hunt_receipt_r85
            WHERE account_id=$account AND character_id=$character AND reset_at=$reset
              AND EXISTS(SELECT 1 FROM character
                         WHERE account_id=$account AND character_id=$character);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$reset", reset);
        using var row = q.ExecuteReader();
        if (!row.Read()) return false;
        if (checked((uint)row.GetInt64(0)) != item || checked((uint)row.GetInt64(1)) != quantity)
            throw new InvalidDataException("本业务日讨伐奖励规则已变化，不能重放旧回执。");
        return true;
    }

    private static bool TryReplayHuntR85(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long reset, MailAttachment reward)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT reward_item,reward_quantity FROM cn110_paradox_hunt_receipt_r85
            WHERE account_id=$account AND character_id=$character AND reset_at=$reset;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$reset", reset);
        using var row = q.ExecuteReader();
        if (!row.Read()) return false;
        if (checked((uint)row.GetInt64(0)) != reward.Item || checked((uint)row.GetInt64(1)) != reward.Quantity)
            throw new InvalidDataException("本业务日讨伐奖励规则已变化，不能重放旧回执。");
        return true;
    }

    private static void SaveHuntReceiptR85(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long reset, MailAttachment reward, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_paradox_hunt_receipt_r85(
              account_id,character_id,reset_at,reward_item,reward_quantity,committed_at)
            VALUES($account,$character,$reset,$item,$quantity,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$reset", reset);
        q.Parameters.AddWithValue("$item", reward.Item);
        q.Parameters.AddWithValue("$quantity", reward.Quantity);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Paradox hunt receipt was not persisted");
    }
}
