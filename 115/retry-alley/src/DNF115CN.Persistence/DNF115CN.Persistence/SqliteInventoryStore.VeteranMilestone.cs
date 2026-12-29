using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    // [SERVER_POLICY] Optional one-time veteran milestone, independent of shop payments.
    // Only existing server settlement + kill + pickup records count. No client-supplied
    // run IDs, balance or progress. Deleting the receiving character never resets it.
    public const int VeteranGoal = 10;
    public const long VeteranAward = 10_000_000;
    public enum VeteranStatus { Ineligible, Progress, Ready, Paid, Claimed, Overflow }
    public sealed record VeteranResult(VeteranStatus Status, int Runs = 0);
    public VeteranResult VeteranMilestone(long account, long character, bool claim, Action selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (account <= 0 || character <= 0) return new(VeteranStatus.Ineligible);
        selected();
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: !claim);
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND level>=90 AND tutorial_completed=1";
        if (q.ExecuteScalar()==null) return new(VeteranStatus.Ineligible);
        q.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='local_veteran_award'";
        if (q.ExecuteScalar()!=null)
        {
            q.CommandText = "SELECT 1 FROM local_veteran_award WHERE account_id=$a";
            if (q.ExecuteScalar()!=null) return new(VeteranStatus.Claimed);
        }
        q.Parameters.AddWithValue("$goal",VeteranGoal);
        q.CommandText = """
            SELECT d.run_id FROM character_dungeon_run d
            WHERE d.character_id=$c AND d.dungeon_id>0 AND length(d.run_id)=32
              AND d.run_id NOT GLOB '*[^a-fA-F0-9]*'
              AND EXISTS (SELECT 1 FROM character_inventory_grant g WHERE g.character_id=d.character_id
                  AND g.grant_key >= 'ordinary:'||d.run_id||':kill:' AND g.grant_key < 'ordinary:'||d.run_id||':kill;')
              AND EXISTS (SELECT 1 FROM character_inventory_grant g WHERE g.character_id=d.character_id
                  AND g.grant_key >= 'ordinary:'||d.run_id||':pickup:' AND g.grant_key < 'ordinary:'||d.run_id||':pickup;')
            ORDER BY d.run_id LIMIT $goal
            """;
        var runs = new List<string>();
        using (var r = q.ExecuteReader()) while (r.Read()) runs.Add(r.GetString(0));
        if (runs.Count < VeteranGoal) return new(VeteranStatus.Progress,runs.Count);
        if (!claim) return new(VeteranStatus.Ready,runs.Count);
        selected();
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS local_veteran_award(
              account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
              character_id INTEGER NOT NULL, run_ids TEXT NOT NULL, gold INTEGER NOT NULL CHECK(gold=10000000),
              wallet_before INTEGER NOT NULL, wallet_after INTEGER NOT NULL, claimed_at INTEGER NOT NULL,
              CHECK(wallet_before>=0 AND wallet_after=wallet_before+gold AND wallet_after<=4294967295))
            """;
        q.ExecuteNonQuery();
        q.Parameters.AddWithValue("$reward",VeteranAward);q.Parameters.AddWithValue("$max",(long)uint.MaxValue);
        q.CommandText = """
            INSERT INTO character_wallet(character_id,gold) VALUES ($c,$reward)
            ON CONFLICT(character_id) DO UPDATE SET gold=gold+$reward WHERE gold BETWEEN 0 AND $max-$reward
            RETURNING gold
            """;
        object after=q.ExecuteScalar();
        if (after is not long balance) return new(VeteranStatus.Overflow,runs.Count);
        q.Parameters.AddWithValue("$after",balance);q.Parameters.AddWithValue("$runs",string.Join(',',runs));
        q.Parameters.AddWithValue("$at",Clock.GetUtcNow().ToUnixTimeSeconds());
        q.CommandText = """
            INSERT INTO local_veteran_award(account_id,character_id,run_ids,gold,wallet_before,wallet_after,claimed_at)
            VALUES ($a,$c,$runs,$reward,$after-$reward,$after,$at)
            """;
        if (q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Missing veteran award receipt");
        selected();tx.Commit();return new(VeteranStatus.Paid,runs.Count);
    }
}
