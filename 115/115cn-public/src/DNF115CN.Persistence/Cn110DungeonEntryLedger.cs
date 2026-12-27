using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Reconstructed durable reservations: a refund targets the original period,
// never today's usage and never an inferred pre-upgrade deduction.
internal static class Cn110DungeonEntryLedger
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = Statement(db, tx, """
            CREATE TABLE special_dungeon_entry_reservation(
                run_id TEXT NOT NULL REFERENCES special_dungeon_run(run_id) ON DELETE CASCADE,
                account_id INTEGER NOT NULL,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                content TEXT NOT NULL CHECK(content='oculus'),
                period TEXT NOT NULL, counter TEXT NOT NULL CHECK(counter IN ('daily','weekly')),
                stage INTEGER NOT NULL, amount INTEGER NOT NULL CHECK(amount=1),
                refunded INTEGER NOT NULL DEFAULT 0 CHECK(refunded IN (0,1)),
                PRIMARY KEY(run_id,character_id,counter));
            """);
        command.ExecuteNonQuery();
    }

    // Called after all normal economy updates and before the same transaction's
    // receipt/commit. Returning false rolls back run state, counters and fatigue.
    internal static bool Apply(SqliteConnection db, SqliteTransaction tx,
        SpecialDungeonCheckpoint state, IReadOnlyList<SpecialDungeonOwner> roster,
        IReadOnlyList<SpecialDungeonEconomy> economy)
    {
        if (!state.ReserveEntryUsage && !state.RefundEntryUsage) return true;
        if (state.Content != "oculus" || state.ReserveEntryUsage == state.RefundEntryUsage)
            throw new InvalidDataException("Invalid entry reservation operation");
        using var payload = JsonDocument.Parse(state.Payload);
        var run = payload.RootElement.GetProperty("State");
        if (!run.GetProperty("EntryUsageReserved").GetBoolean() ||
            !run.GetProperty("AdmissionCommitted").GetBoolean())
            throw new InvalidDataException("Reservation requires a paid checkpoint");
        int phase = run.GetProperty("State").GetInt32();
        if (state.ReserveEntryUsage)
        {
            if (state.Closed || (phase != 1 && phase != 2) || economy.Count != roster.Count ||
                !economy.Select(e => e.Owner).ToHashSet().SetEquals(roster))
                throw new InvalidDataException("Invalid reservation roster/phase");
            foreach (var entry in economy)
            foreach (var usage in entry.Usage)
            {
                if (usage.AccountScope || usage.CheckOnly || usage.Amount != 1 ||
                    (usage.Counter != "daily" && usage.Counter != "weekly"))
                    throw new InvalidDataException("Invalid reserved entry counter");
                using var insert = Statement(db, tx, """
                    INSERT OR IGNORE INTO special_dungeon_entry_reservation
                    (run_id,account_id,character_id,content,period,counter,stage,amount)
                    VALUES($r,$a,$c,'oculus',$p,$k,$s,1)
                    """, ("$r", state.RunId), ("$a", entry.Owner.Account), ("$c", entry.Owner.Character),
                    ("$p", usage.Period), ("$k", usage.Counter), ("$s", usage.Stage));
                if (insert.ExecuteNonQuery() != 1) return false;
            }
            return true;
        }
        if (!state.Closed || phase != 7 || economy.Count != 0)
            throw new InvalidDataException("Entry refund requires abandoned challenge without economy");
        var rows = new List<(long Account, long Character, string Period, string Counter, int Stage)>();
        using (var select = Statement(db, tx, """
            SELECT account_id,character_id,period,counter,stage
            FROM special_dungeon_entry_reservation WHERE run_id=$r AND refunded=0
            """, ("$r", state.RunId)))
        using (var reader = select.ExecuteReader())
            while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetInt64(1),
                reader.GetString(2), reader.GetString(3), reader.GetInt32(4)));
        foreach (var row in rows)
        {
            if (!roster.Contains(new SpecialDungeonOwner(row.Account, row.Character)))
                throw new InvalidDataException("Entry refund owner changed");
            using var refund = Statement(db, tx, """
                UPDATE special_dungeon_usage SET count=count-1
                WHERE character_id=$c AND content='oculus' AND period=$p AND counter=$k
                    AND stage=$s AND count>=1
                """, ("$c", row.Character), ("$p", row.Period), ("$k", row.Counter), ("$s", row.Stage));
            if (refund.ExecuteNonQuery() != 1) return false;
            using var mark = Statement(db, tx, """
                UPDATE special_dungeon_entry_reservation SET refunded=1
                WHERE run_id=$r AND character_id=$c AND counter=$k AND refunded=0
                """, ("$r", state.RunId), ("$c", row.Character), ("$k", row.Counter));
            if (mark.ExecuteNonQuery() != 1) return false;
        }
        return true;
    }

    private static SqliteCommand Statement(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = db.CreateCommand(); command.Transaction = tx; command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return command;
    }
}
