#nullable enable
using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    public const string PlaySwapReplayDdlR76 = """
        CREATE TABLE IF NOT EXISTS cn110_play_swap_receipt_r76(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          day INTEGER NOT NULL,
          slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 3),
          ticket TEXT NOT NULL CHECK(length(ticket) BETWEEN 3 AND 24),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          gold_changed INTEGER NOT NULL CHECK(gold_changed IN (0,1)),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,character_id,day,slot,ticket));
        """;

    internal static bool ValidSwapTicketR76(string ticket)
    {
        int separator = ticket.IndexOf('-');
        return separator > 0 && separator == ticket.LastIndexOf('-') && separator < ticket.Length - 1 &&
            int.TryParse(ticket.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int day) &&
            day >= 0 && int.TryParse(ticket.AsSpan(separator + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int swaps) && swaps >= 0;
    }

    private static bool TryReplaySwapR76(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int day, PlayTaskCommandR28 cmd,
        out (string Text, bool GoldChanged) receipt)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response,gold_changed FROM cn110_play_swap_receipt_r76
            WHERE account_id=$account AND character_id=$character AND day=$day
              AND slot=$slot AND ticket=$ticket;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$slot", cmd.Slot);
        q.Parameters.AddWithValue("$ticket", cmd.Ticket);
        using var reader = q.ExecuteReader();
        if (reader.Read())
        {
            receipt = (reader.GetString(0), reader.GetInt32(1) != 0);
            return true;
        }
        receipt = default;
        return false;
    }

    private static void SaveSwapReceiptR76(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int day, PlayTaskCommandR28 cmd,
        string response, bool goldChanged, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_play_swap_receipt_r76(
              account_id,character_id,day,slot,ticket,response,gold_changed,recorded_at)
            VALUES($account,$character,$day,$slot,$ticket,$response,$gold,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$slot", cmd.Slot);
        q.Parameters.AddWithValue("$ticket", cmd.Ticket);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$gold", goldChanged ? 1 : 0);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Play task swap receipt was not persisted");
    }
}
