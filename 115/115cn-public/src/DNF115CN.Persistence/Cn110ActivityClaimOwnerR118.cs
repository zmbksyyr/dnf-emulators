#nullable enable
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public readonly record struct ActivityClaimReceiptR118(long Character, string Fingerprint);

public sealed partial class SqliteActivityEventStore
{
    public ActivityClaimReceiptR118? FindClaimReceiptR118(
        long account, int eventId, string edition, string claimKey)
    {
        if (account <= 0 || eventId is < 1 or > ushort.MaxValue ||
            string.IsNullOrWhiteSpace(edition) || string.IsNullOrWhiteSpace(claimKey) ||
            claimKey.Length > 256)
            return null;

        using SqliteConnection db = factory.Open();
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = """
            SELECT character_id,fingerprint
            FROM account_activity_event_claim
            WHERE account_id=$account AND event_id=$event
              AND edition=$edition AND claim_key=$key;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$event", eventId);
        q.Parameters.AddWithValue("$edition", edition);
        q.Parameters.AddWithValue("$key", claimKey);
        using SqliteDataReader row = q.ExecuteReader();
        return row.Read()
            ? new ActivityClaimReceiptR118(row.GetInt64(0), row.GetString(1))
            : null;
    }

    public bool IsClaimOwnerR118(long account, long character, int eventId,
        string edition, string claimKey, string fingerprint)
    {
        ActivityClaimReceiptR118? receipt = FindClaimReceiptR118(account,eventId,edition,claimKey);
        return receipt is { } found && found.Character == character &&
            string.Equals(found.Fingerprint,fingerprint,System.StringComparison.Ordinal);
    }
}
