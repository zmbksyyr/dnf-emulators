#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MineWeekStoreR33
{
    public const string SettlementReplayDdlR86 = """
        CREATE TABLE IF NOT EXISTS cn110_mine_settlement_receipt_r86(
          run_token TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          week INTEGER NOT NULL,
          tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 3),
          stage INTEGER NOT NULL CHECK(stage BETWEEN 1 AND 4),
          final_bag INTEGER NOT NULL CHECK(final_bag BETWEEN 0 AND 4294967295),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    private static bool TryReplaySettlementR86(SqliteConnection db, SqliteTransaction tx,
        Entry entry, uint finalBag)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT account_id,character_id,week,tier,stage,final_bag
            FROM cn110_mine_settlement_receipt_r86 WHERE run_token=$token;
            """;
        q.Parameters.AddWithValue("$token", entry.Token.ToString("N"));
        using var row = q.ExecuteReader();
        if (!row.Read()) return false;
        bool matches = row.GetInt64(0) == entry.Account && row.GetInt64(1) == entry.Character &&
            row.GetInt32(2) == entry.Week && row.GetInt32(3) == entry.Tier &&
            row.GetInt32(4) == entry.Stage && checked((uint)row.GetInt64(5)) == finalBag;
        if (!matches) throw new InvalidDataException("铁矿场次令牌与既有结算回执冲突。");
        return true;
    }

    private static void SaveSettlementReceiptR86(SqliteConnection db, SqliteTransaction tx,
        Entry entry, uint finalBag, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_mine_settlement_receipt_r86(
              run_token,account_id,character_id,week,tier,stage,final_bag,committed_at)
            VALUES($token,$account,$character,$week,$tier,$stage,$bag,$now);
            """;
        q.Parameters.AddWithValue("$token", entry.Token.ToString("N"));
        q.Parameters.AddWithValue("$account", entry.Account);
        q.Parameters.AddWithValue("$character", entry.Character);
        q.Parameters.AddWithValue("$week", entry.Week);
        q.Parameters.AddWithValue("$tier", entry.Tier);
        q.Parameters.AddWithValue("$stage", entry.Stage);
        q.Parameters.AddWithValue("$bag", finalBag);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Mine settlement receipt was not persisted");
    }
}
