using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ExpertExtractionTransactions
{
    internal static bool RetainedToolMatches(SqliteConnection db, SqliteTransaction tx, long character, InventoryItemRecord tool)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND instance_id=$instance
              AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets
              AND auxiliary=$auxiliary AND fusion=X'')
            """;
        cmd.Parameters.AddWithValue("$character", character);
        cmd.Parameters.AddWithValue("$instance", tool.Instance);
        cmd.Parameters.AddWithValue("$item", tool.Item);
        cmd.Parameters.AddWithValue("$space", tool.Address.Space);
        cmd.Parameters.AddWithValue("$slot", tool.Address.Slot);
        cmd.Parameters.AddWithValue("$state", tool.State);
        cmd.Parameters.AddWithValue("$sockets", tool.Sockets);
        cmd.Parameters.AddWithValue("$auxiliary", tool.Auxiliary);
        return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
    }
}
