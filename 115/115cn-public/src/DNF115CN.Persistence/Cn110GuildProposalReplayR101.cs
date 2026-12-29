#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string ProposalReplayDdlR101 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_proposal_receipt_r101(
          founder_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          actor_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          operation TEXT NOT NULL CHECK(operation IN('back','withdraw')),
          proposal_name TEXT NOT NULL CHECK(length(proposal_name) BETWEEN 1 AND 32),
          fee INTEGER NOT NULL CHECK(fee>0),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(founder_character,operation));
        """;

    private static bool TryReplayProposalR101(SqliteConnection db, SqliteTransaction tx,
        long founder, long actor, string operation, out string response)
    {
        response = string.Empty;
        if (founder <= 0 || actor <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = operation == "back"
            ? """
                SELECT r.response FROM cn110_guild_proposal_receipt_r101 r
                JOIN cn110_guild_proposal_r28 p
                  ON p.character_id=r.founder_character AND p.name=r.proposal_name
                 AND p.fee=r.fee AND p.supporter=r.actor_character
                WHERE r.founder_character=$founder AND r.actor_character=$actor
                  AND r.operation='back';
                """
            : """
                SELECT r.response FROM cn110_guild_proposal_receipt_r101 r
                WHERE r.founder_character=$founder AND r.actor_character=$actor
                  AND r.operation='withdraw'
                  AND NOT EXISTS(SELECT 1 FROM cn110_guild_proposal_r28 p
                                 WHERE p.character_id=r.founder_character);
                """;
        q.Parameters.AddWithValue("$founder", founder);
        q.Parameters.AddWithValue("$actor", actor);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveProposalReceiptR101(SqliteConnection db, SqliteTransaction tx,
        long founder, long actor, string operation, string name, long fee, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_proposal_receipt_r101(
              founder_character,actor_character,operation,proposal_name,fee,response,committed_at)
            VALUES($founder,$actor,$operation,$name,$fee,$response,$now)
            ON CONFLICT(founder_character,operation) DO UPDATE SET
              actor_character=excluded.actor_character,proposal_name=excluded.proposal_name,
              fee=excluded.fee,response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$founder", founder);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$name", name);
        q.Parameters.AddWithValue("$fee", fee);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild proposal receipt was not persisted");
    }

    private static void ClearProposalReceiptsR101(SqliteConnection db, SqliteTransaction tx, long founder)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "DELETE FROM cn110_guild_proposal_receipt_r101 WHERE founder_character=$founder";
        q.Parameters.AddWithValue("$founder", founder);
        q.ExecuteNonQuery();
    }
}
