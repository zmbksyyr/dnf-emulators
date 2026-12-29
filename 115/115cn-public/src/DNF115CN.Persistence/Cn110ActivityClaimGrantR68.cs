using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteActivityEventStore
{
    // Commits an idempotency receipt and a second activity-state mutation in one
    // transaction.  This is intentionally mail-free: reward mail uses Claim(),
    // while progress fan-out needs the receipt and progress to share a boundary.
    public ActivityClaimStatus ClaimAndApply(
        long account,
        long character,
        int ledgerEvent,
        string ledgerEdition,
        string claimKey,
        string fingerprint,
        ActivityStateGrant grant,
        long now)
    {
        Validate(ledgerEvent, ledgerEdition, "{}");
        Validate(grant.Event, grant.Edition, "{}");
        if (ledgerEvent == grant.Event || string.IsNullOrWhiteSpace(claimKey) ||
            claimKey.Length > 256 || string.IsNullOrEmpty(fingerprint))
            throw new ArgumentException("Invalid activity progress claim");

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$event", ledgerEvent);
        q.Parameters.AddWithValue("$edition", ledgerEdition);
        q.Parameters.AddWithValue("$key", claimKey);
        q.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
        if (Convert.ToInt64(q.ExecuteScalar()) != 1)
            return ActivityClaimStatus.NotOwned;

        q.CommandText = """
            SELECT fingerprint
            FROM account_activity_event_claim
            WHERE account_id=$account AND event_id=$event AND edition=$edition AND claim_key=$key
            """;
        if (q.ExecuteScalar() is string stored)
        {
            if (stored != fingerprint) return ActivityClaimStatus.Conflict;
            EnqueueProjectionR119(db, tx, account, character, grant.Event, grant.Edition, claimKey, now);
            tx.Commit();
            return ActivityClaimStatus.Replayed;
        }

        if (!Apply(db, tx, account, grant, now))
            return ActivityClaimStatus.Conflict;

        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            INSERT INTO account_activity_event_claim(
                account_id,event_id,edition,claim_key,character_id,fingerprint,created_at)
            VALUES($account,$event,$edition,$key,$character,$fingerprint,$now)
            """;
        q.ExecuteNonQuery();
        EnqueueProjectionR119(db, tx, account, character, grant.Event, grant.Edition, claimKey, now);
        tx.Commit();
        return ActivityClaimStatus.Applied;
    }
}
