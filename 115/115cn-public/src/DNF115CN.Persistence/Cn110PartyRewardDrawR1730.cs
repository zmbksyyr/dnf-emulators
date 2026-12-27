#nullable enable
using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>
/// Persists the immutable per-member draw that sits between clear and reward
/// commit. 1.1.0 records this as a separate operation; keeping it separate
/// prevents reconnects from rolling a different set of cards.
/// </summary>
public sealed partial class SqliteSpecialDungeonStore
{
    public byte[]? PartyRewardDrawR1730(SpecialDungeonOwner actor, string runId)
    {
        string key = PartyMemberKeyR1725("reward-draw", actor.Character);
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT q.response
            FROM special_dungeon_receipt q
            JOIN special_dungeon_member m USING(run_id)
            WHERE q.run_id=$run AND q.operation_key=$key
              AND m.account_id=$account AND m.character_id=$character
            """;
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$account", actor.Account);
        command.Parameters.AddWithValue("$character", actor.Character);
        object? value = command.ExecuteScalar();
        return value is byte[] response ? response : null;
    }

    public bool FreezePartyRewardDrawR1730(
        SpecialDungeonOwner actor, string runId, byte[] identity, byte[] draw)
    {
        if (identity.Length is < 1 or > 65536 || draw.Length is < 1 or > 2097152)
            throw new ArgumentException("Invalid party reward draw");
        string key = PartyMemberKeyR1725("reward-draw", actor.Character);
        string prerequisite = PartyMemberKeyR1725("cleared", actor.Character);
        byte[] requestHash = SHA256.HashData(identity);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand replay = db.CreateCommand())
        {
            replay.Transaction = tx;
            replay.CommandText = """
                SELECT request_hash,response FROM special_dungeon_receipt
                WHERE run_id=$run AND operation_key=$key
                """;
            replay.Parameters.AddWithValue("$run", runId);
            replay.Parameters.AddWithValue("$key", key);
            using SqliteDataReader row = replay.ExecuteReader();
            if (row.Read())
            {
                bool same = ((byte[])row[0]).AsSpan().SequenceEqual(requestHash) &&
                    ((byte[])row[1]).AsSpan().SequenceEqual(draw);
                if (row.Read()) throw new InvalidOperationException("Duplicate party reward draw");
                return same;
            }
        }

        using (SqliteCommand receipt = db.CreateCommand())
        {
            receipt.Transaction = tx;
            receipt.CommandText = """
                INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
                SELECT r.run_id,$key,$hash,r.revision+1,$draw
                FROM special_dungeon_run r
                JOIN special_dungeon_member m USING(run_id)
                WHERE r.run_id=$run AND r.closed=0 AND m.active=1
                  AND m.account_id=$account AND m.character_id=$character
                  AND EXISTS(SELECT 1 FROM special_dungeon_receipt p
                    WHERE p.run_id=r.run_id AND p.operation_key=$prerequisite)
                """;
            receipt.Parameters.AddWithValue("$run", runId);
            receipt.Parameters.AddWithValue("$key", key);
            receipt.Parameters.AddWithValue("$hash", requestHash);
            receipt.Parameters.AddWithValue("$draw", draw);
            receipt.Parameters.AddWithValue("$account", actor.Account);
            receipt.Parameters.AddWithValue("$character", actor.Character);
            receipt.Parameters.AddWithValue("$prerequisite", prerequisite);
            if (receipt.ExecuteNonQuery() != 1) return false;
        }
        using (SqliteCommand advance = db.CreateCommand())
        {
            advance.Transaction = tx;
            advance.CommandText = """
                UPDATE special_dungeon_run SET revision=revision+1
                WHERE run_id=$run AND closed=0
                """;
            advance.Parameters.AddWithValue("$run", runId);
            if (advance.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }
}
