#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxBattleStoreR26
{
    public const string SettlementReplayDdlR87 = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_settlement_receipt_r87(
          run_token TEXT PRIMARY KEY,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          region INTEGER NOT NULL,
          preset INTEGER NOT NULL,
          cell INTEGER NOT NULL CHECK(cell BETWEEN 0 AND 34),
          reward_item INTEGER NOT NULL CHECK(reward_item BETWEEN 0 AND 4294967295),
          reward_quantity INTEGER NOT NULL CHECK(reward_quantity BETWEEN 0 AND 4294967295),
          center_delta INTEGER NOT NULL,
          side_delta INTEGER NOT NULL,
          discovery_delta INTEGER NOT NULL,
          next_region INTEGER NOT NULL,
          next_preset INTEGER NOT NULL,
          hunt_reset INTEGER NOT NULL CHECK(hunt_reset>=0),
          relic TEXT NULL,
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    public bool HasSettlementReceipt(Entry entry)
    {
        using var db = factory.Open();
        return TryReplaySettlementR87(db, null, entry);
    }

    private static bool TryReplaySettlementR87(SqliteConnection db, SqliteTransaction? tx, Entry entry)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT account_id,character_id,region,preset,cell
            FROM cn110_paradox_settlement_receipt_r87 WHERE run_token=$token;
            """;
        q.Parameters.AddWithValue("$token", entry.Token.ToString("N"));
        using var row = q.ExecuteReader();
        if (!row.Read()) return false;
        bool matches = row.GetInt64(0) == entry.Account && row.GetInt64(1) == entry.Character &&
            row.GetInt32(2) == entry.Region && row.GetInt32(3) == entry.Preset && row.GetInt32(4) == entry.Cell;
        if (!matches) throw new InvalidDataException("悖论迷宫场次令牌与既有结算回执冲突。");
        return true;
    }

    private static void SaveSettlementReceiptR87(SqliteConnection db, SqliteTransaction tx, Entry entry,
        MailAttachment? reward, int center, int side, int discovery, int nextRegion, int nextPreset,
        long huntReset, string? relic, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_paradox_settlement_receipt_r87(
              run_token,account_id,character_id,region,preset,cell,reward_item,reward_quantity,
              center_delta,side_delta,discovery_delta,next_region,next_preset,hunt_reset,relic,committed_at)
            VALUES($token,$account,$character,$region,$preset,$cell,$item,$quantity,
              $center,$side,$discovery,$nextRegion,$nextPreset,$huntReset,$relic,$now);
            """;
        q.Parameters.AddWithValue("$token", entry.Token.ToString("N"));
        q.Parameters.AddWithValue("$account", entry.Account);
        q.Parameters.AddWithValue("$character", entry.Character);
        q.Parameters.AddWithValue("$region", entry.Region);
        q.Parameters.AddWithValue("$preset", entry.Preset);
        q.Parameters.AddWithValue("$cell", entry.Cell);
        q.Parameters.AddWithValue("$item", reward?.Item ?? 0u);
        q.Parameters.AddWithValue("$quantity", reward?.Quantity ?? 0u);
        q.Parameters.AddWithValue("$center", center);
        q.Parameters.AddWithValue("$side", side);
        q.Parameters.AddWithValue("$discovery", discovery);
        q.Parameters.AddWithValue("$nextRegion", nextRegion);
        q.Parameters.AddWithValue("$nextPreset", nextPreset);
        q.Parameters.AddWithValue("$huntReset", huntReset);
        q.Parameters.AddWithValue("$relic", (object?)relic ?? DBNull.Value);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Paradox settlement receipt was not persisted");
    }
}
