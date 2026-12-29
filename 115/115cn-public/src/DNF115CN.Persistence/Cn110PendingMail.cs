using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public long[] PendingMailIds(long account, long character, long now)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT m.mail_id FROM character_mail m JOIN character c USING(character_id)
            WHERE c.account_id=$a AND c.character_id=$c AND m.status=0 AND m.deleted_at IS NULL
              AND m.expires_at>$now ORDER BY m.mail_id DESC LIMIT 1000
            """;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$now", now);
        using var rows = command.ExecuteReader();
        var ids = new List<long>();
        while (rows.Read()) ids.Add(rows.GetInt64(0));
        return ids.ToArray();
    }
}
