#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MineWeekStoreR33
{
    private static void RejectForeignEntryR105(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int week, int tier, int cleared)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.character_id FROM cn110_mine_entry_receipt_r103 r
            JOIN cn110_mine_week_r33 p
              ON p.account_id=r.account_id AND p.tier=r.tier AND p.week=r.week
             AND p.cleared=r.cleared AND p.token=r.token
            WHERE r.account_id=$account AND r.tier=$tier
              AND r.week=$week AND r.cleared=$cleared;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$week", week);
        q.Parameters.AddWithValue("$tier", tier);
        q.Parameters.AddWithValue("$cleared", cleared);
        object? value = q.ExecuteScalar();
        if (value is long owner && owner != character)
            throw new InvalidDataException("本档有其他角色的待结算局，请用原角色重进。");
    }
}
