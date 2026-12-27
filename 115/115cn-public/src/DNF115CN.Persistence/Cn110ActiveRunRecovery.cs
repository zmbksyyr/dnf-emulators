using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteSpecialDungeonStore
{
    // History L858 plus the existing active-owner invariant: released history
    // must remain readable by run id, but must not be restored as live occupancy.
    public IReadOnlyList<(string RunId, SpecialDungeonOwner Owner)> OpenRuns(string content)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT r.run_id,m.account_id,m.character_id
            FROM special_dungeon_run r
            JOIN special_dungeon_member m ON m.run_id=r.run_id
            JOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id
            WHERE r.closed=0 AND r.content=$content AND m.active=1
            ORDER BY r.run_id,m.character_id
            """;
        command.Parameters.AddWithValue("$content", content);
        var result = new List<(string RunId, SpecialDungeonOwner Owner)>();
        string? previous = null;
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            string id = rows.GetString(0);
            if (id == previous) continue;
            previous = id;
            result.Add((id, new SpecialDungeonOwner(rows.GetInt64(1), rows.GetInt64(2))));
        }
        return result;
    }
}
