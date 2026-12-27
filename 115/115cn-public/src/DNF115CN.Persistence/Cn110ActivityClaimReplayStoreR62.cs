using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteActivityEventStore
{
    public string? FindClaimFingerprint(long account, int eventId, string edition, string claimKey)
    {
        if (eventId is < 1 or > ushort.MaxValue || string.IsNullOrWhiteSpace(edition) ||
            string.IsNullOrWhiteSpace(claimKey) || claimKey.Length > 256)
            return null;

        using SqliteConnection db = factory.Open();
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = """
            SELECT fingerprint
            FROM account_activity_event_claim
            WHERE account_id=$account AND event_id=$event AND edition=$edition AND claim_key=$key
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$event", eventId);
        q.Parameters.AddWithValue("$edition", edition);
        q.Parameters.AddWithValue("$key", claimKey);
        return q.ExecuteScalar() as string;
    }
}
